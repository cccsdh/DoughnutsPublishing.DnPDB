using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Where a server is, and what to say to it.</summary>
internal sealed record Target(string Host, int Port, string Password)
{
    public static Target Of(DnpDbConnectionStringBuilder s) => new(s.Server!, s.Port, s.Password);
    public override string ToString() => $"{Host}:{Port}";
}

/// <summary>A network connection to a server. It outlives the sessions on it, because making one takes time.</summary>
internal sealed class Link : IDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly Lock _writing = new();
    private int _id, _busy;
    private long _idleSince;

    private Link(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, true);
    }

    public bool Broken { get; private set; }
    /// <summary>Whether the session had a transaction after the last request.</summary>
    public bool InTransaction { get; private set; }
    /// <summary>How the session reads text, after SET sql_mode of MySQL.</summary>
    public LexModes Modes { get; private set; }

    // ---- Connecting

    private static readonly ConcurrentDictionary<(string Password, string Salt), byte[]> Keys = new();
    private static readonly Dictionary<Target, Stack<Link>> Idle = [];
    private const int MaxIdle = 32, MaxIdleSeconds = 60;

    /// <summary>
    /// Makes a connection and logs in. With <paramref name="sync"/> it blocks, and needs no thread of the pool, all of which may be
    /// blocked in the same way.
    /// </summary>
    public static async ValueTask<Link> ConnectAsync(bool sync, Target target, int seconds, CancellationToken cancel)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (seconds > 0 && !sync) limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            if (sync) Connect(socket, target, seconds);
            else await socket.ConnectAsync(Address(target.Host), target.Port, limit.Token).ConfigureAwait(false);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            var link = new Link(socket);
            if (sync && seconds > 0) link._stream.ReadTimeout = link._stream.WriteTimeout = (int)Math.Min(seconds * 1000L, int.MaxValue);
            await link.LoginAsync(sync, target.Password, limit.Token).ConfigureAwait(false);
            if (sync) link._stream.ReadTimeout = link._stream.WriteTimeout = Timeout.Infinite;
            return link;
        }
        catch (Exception ex)
        {
            socket.Dispose();
            cancel.ThrowIfCancellationRequested();
            throw ex switch
            {
                OperationCanceledException or TimeoutException or IOException { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.WouldBlock } } => new DnpDbException("08001", $"The server at {target} did not answer within {seconds} s.", -1, ex),
                SocketException => new DnpDbException("08001", $"There is no DnPDB server at {target}. Start one with: dnpdb --port {target.Port} ({ex.Message})", -1, ex),
                IOException or InvalidDataException => new DnpDbException("08001", $"What answers at {target} is not a DnPDB server, or it closed the connection. ({ex.Message})", -1, ex),
                _ => ex
            };
        }
    }

    private static void Connect(Socket socket, Target target, int seconds)
    {
        // Connecting without a limit is the only way to block, so another thread does it
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { socket.Connect(Address(target.Host), target.Port); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true, Name = "DnPDB connect" };
        thread.Start();
        if (!thread.Join(seconds > 0 ? (int)Math.Min(seconds * 1000L, int.MaxValue) : Timeout.Infinite)) throw new TimeoutException();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    // "localhost" can mean ::1 too, and Windows takes two seconds to find that nothing listens there
    private static string Address(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : host;

    private async ValueTask LoginAsync(bool sync, string password, CancellationToken cancel)
    {
        ValueTask Send(ReadOnlyMemory<byte> bytes)
        {
            if (!sync) return _stream.WriteAsync(bytes, cancel);
            _stream.Write(bytes.Span);
            return default;
        }
        ValueTask<BinaryReader> Receive() => sync ? new(Wire.Read(_stream, Wire.Short)) : new(Wire.ReadAsync(_stream, Wire.Short, cancel));

        var hello = new byte[Wire.HelloLength];
        Wire.Hello.CopyTo(hello);
        BitConverter.TryWriteBytes(hello.AsSpan(Wire.HelloLength - 2), Wire.Version);
        await Send(hello).ConfigureAwait(false);

        var r = await Receive().ConfigureAwait(false);
        var version = r.ReadUInt16();
        if (version != Wire.Version)
            throw new DnpDbException("08004", $"The server speaks version {version} of the protocol, and this client version {Wire.Version}. Use the same version of DnPDB on both sides.");
        var asks = r.ReadBoolean();
        if (!asks && password.Length > 0) throw new DnpDbException("28000", "The connection string has a password, but the server does not ask for one, so it may be the wrong server.");
        if (asks && password.Length == 0) throw new DnpDbException("28000", "The server needs a password. Add Password=... to the connection string.");
        if (!asks) return;

        byte[] salt = r.ReadBytes(Wire.SaltLength), theirs = r.ReadBytes(Wire.NonceLength), ours = RandomNumberGenerator.GetBytes(Wire.NonceLength);
        var key = Keys.GetOrAdd((password, System.Convert.ToHexString(salt)), _ => Wire.KeyOf(password, salt));
        var m = new Wire.Message();
        m.Writer.Write(ours);
        m.Writer.Write(Wire.Proof(key, "client", theirs, ours));
        await Send(m.Finish()).ConfigureAwait(false);
        r = await Receive().ConfigureAwait(false);
        if (!r.ReadBoolean()) throw new DnpDbException("28000", "The password is wrong.");
        if (!CryptographicOperations.FixedTimeEquals(r.ReadBytes(32), Wire.Proof(key, "server", theirs, ours)))
            throw new DnpDbException("28000", "The server does not know the password, so it is not the right one.");
    }

    public static Link? Take(Target target)
    {
        lock (Idle)
        {
            if (!Idle.TryGetValue(target, out var links)) return null;
            while (links.TryPop(out var link))
            {
                // What can be read now is the end of the connection
                if (Environment.TickCount64 - link._idleSince < MaxIdleSeconds * 1000L && !link._socket.Poll(0, SelectMode.SelectRead)) return link;
                link.Dispose();
            }
            return null;
        }
    }

    public void Return(Target target)
    {
        lock (Idle)
        {
            if (!Idle.TryGetValue(target, out var links)) Idle[target] = links = new();
            if (!Broken && links.Count < MaxIdle)
            {
                _idleSince = Environment.TickCount64;
                links.Push(this);
                return;
            }
        }
        Dispose();
    }

    // ---- Requests

    /// <summary>Sends a request and waits for the answer. <paramref name="lost"/> is the SQLSTATE if the connection fails meanwhile.</summary>
    public BinaryReader Call(Request request, Action<BinaryWriter>? arguments = null, CancellationToken cancel = default, string lost = "08006")
    {
        var (message, id) = Start(request, arguments, cancel);
        try
        {
            lock (_writing) _stream.Write(message.Span);
            using var stop = cancel.UnsafeRegister(_ => Stop(id), null);
            return Answer(Wire.Read(_stream));
        }
        catch (Exception ex) when (IsLoss(ex)) { throw Lost(ex, lost); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    public async Task<BinaryReader> CallAsync(Request request, Action<BinaryWriter>? arguments, CancellationToken cancel, string lost = "08006")
    {
        var (message, id) = Start(request, arguments, cancel);
        try
        {
            // Not cancelled halfway: the server answers a cancelled request too, and the connection goes on
            await _stream.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
            await using var stop = cancel.UnsafeRegister(_ => Stop(id), null).ConfigureAwait(false);
            return Answer(await Wire.ReadAsync(_stream, int.MaxValue, CancellationToken.None).ConfigureAwait(false));
        }
        catch (Exception ex) when (IsLoss(ex)) { throw Lost(ex, lost); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private (ReadOnlyMemory<byte> Message, int Id) Start(Request request, Action<BinaryWriter>? arguments, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) throw Ctx.Cancelled();
        if (Broken) throw new DnpDbException("08003", "The connection to the server is lost. Close and open it again.");
        if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException("The connection is busy with another request. Use one connection for each thread.");
        try
        {
            var m = new Wire.Message();
            m.Writer.Write(++_id);
            m.Writer.Write((byte)request);
            arguments?.Invoke(m.Writer);
            return (m.Finish(), _id);
        }
        catch { Volatile.Write(ref _busy, 0); throw; }
    }

    private BinaryReader Answer(BinaryReader r)
    {
        var state = r.ReadByte();
        (InTransaction, Modes) = ((state & 1) != 0, (LexModes)(state >> 1));
        return r.ReadBoolean() ? r : throw r.ReadError();
    }

    private static bool IsLoss(Exception ex) => ex is IOException or InvalidDataException or ObjectDisposedException or SocketException;

    private DnpDbException Lost(Exception ex, string state)
    {
        Broken = true;
        return new DnpDbException(state, state == "08007" ? "The connection to the server was lost before it answered. The change may or may not have been made."
            : "The connection to the server was lost.", -1, ex);
    }

    private void Stop(int id)
    {
        var m = new Wire.Message();
        m.Writer.Write(id);
        m.Writer.Write((byte)Request.Cancel);
        try { lock (_writing) _stream.Write(m.Finish().Span); }
        catch (Exception ex) when (IsLoss(ex)) { /* whoever waits for the answer notices */ }
    }

    public void Dispose()
    {
        Broken = true;
        _stream.Dispose();
    }
}

/// <summary>A session on a server. The client reads the SQL too, to find parameters and mistakes without asking.</summary>
internal sealed class RemoteSession : ISession
{
    private readonly Target _target;
    private readonly Link _link;
    private StatementResult? _ready;

    private RemoteSession(Target target, Link link, bool strict, Dialect dialect) => (_target, _link, Strict, _dialect) = (target, link, strict, dialect);

    public bool Strict { get; }
    private readonly Dialect _dialect;
    public Dialect Dialect => _dialect.With(_link.Modes);
    public bool InTransaction => _link.InTransaction;
    public bool Broken => _link.Broken;

    // When it blocks, the task has always ended already
    public static RemoteSession Open(DnpDbConnectionStringBuilder s) => OpenAsync(true, s, default).GetAwaiter().GetResult();
    public static Task<RemoteSession> OpenAsync(DnpDbConnectionStringBuilder s, CancellationToken cancel) => OpenAsync(false, s, cancel).AsTask();

    private static ValueTask<RemoteSession> OpenAsync(bool sync, DnpDbConnectionStringBuilder s, CancellationToken cancel) =>
        WithLink(sync, s, Request.Open, w =>
        {
            w.Write(s.Database);
            w.Write(s.LockTimeout < 0 ? -1 : s.LockTimeout * 1000);
            w.Write(s.Strict);
            w.Write(s.Create);
            Wire.WriteDialect(w, s.Dialect);
        }, "08006", (link, r) => new RemoteSession(Target.Of(s), link, s.Strict, Dialect.Of((DnpDialect)r.ReadByte())), false, cancel);

    /// <summary>Asks something about a database, without opening it: Exists, Create or Delete.</summary>
    public static bool Ask(DnpDbConnectionStringBuilder s, Request request) =>
        WithLink(true, s, request, w => { w.Write(s.Database); if (request == Request.Create) Wire.WriteDialect(w, s.Dialect); }, request == Request.Exists ? "08006" : "08007", (_, r) => r.ReadBoolean(), true, default).GetAwaiter().GetResult();

    private static async ValueTask<T> WithLink<T>(bool sync, DnpDbConnectionStringBuilder s, Request request, Action<BinaryWriter> arguments, string lost, Func<Link, BinaryReader, T> use, bool giveBack, CancellationToken cancel)
    {
        var target = Target.Of(s);
        while (true)
        {
            var old = Link.Take(target);
            var link = old ?? await Link.ConnectAsync(sync, target, s.ConnectTimeout, cancel).ConfigureAwait(false);
            var kept = false;
            try
            {
                var answer = sync ? link.Call(request, arguments, cancel, lost) : await link.CallAsync(request, arguments, cancel, lost).ConfigureAwait(false);
                var result = use(link, answer);
                kept = !giveBack;
                return result;
            }
            // The server was restarted since; a new connection shows whether it is there
            catch (DnpDbException ex) when (old != null && ex.SqlState == "08006") { }
            finally { if (!kept) link.Return(target); }
        }
    }

    // ---- Transactions

    public void Begin(IsolationLevel? level) => _link.Call(Request.Begin, w => w.Write((int)(level ?? IsolationLevel.Unspecified)));
    public void Commit() => _link.Call(Request.Commit, lost: "08007");
    // Without a connection the server has rolled back already
    public void Rollback() { if (!Broken) _link.Call(Request.Rollback); }
    public void Save(string name) => _link.Call(Request.Save, w => w.Write(name));
    public void RollbackTo(string name) => _link.Call(Request.RollbackTo, w => w.Write(name));
    public void ReleaseSavepoint(string name) => _link.Call(Request.Release, w => w.Write(name));
    public void Fail() => _link.Call(Request.Fail);

    public void Lock(string name, CancellationToken cancel) => _link.Call(Request.Lock, w => w.Write(name), cancel);

    public async Task LockAsync(string name, CancellationToken cancel)
    {
        try { await _link.CallAsync(Request.Lock, w => w.Write(name), cancel).ConfigureAwait(false); }
        catch (DnpDbException ex) when (ex.SqlState == "57014" && cancel.IsCancellationRequested) { throw new OperationCanceledException(ex.Message, ex, cancel); }
    }
    public void Unlock(string name) { if (!Broken) _link.Call(Request.Unlock, w => w.Write(name)); }

    // ---- Statements

    // Time as the server counts it; 0 is without end
    private static int Left(long deadline) => deadline == 0 ? 0 : (int)Math.Clamp(deadline - Environment.TickCount64, 1, int.MaxValue);

    private static Action<BinaryWriter> Arguments(Script script, int index, SqlValue[] values, SqlType[] types, long deadline) => w =>
    {
        w.Write(script.Text);
        w.Write((byte)script.Dialect.Modes);
        w.Write(index);
        w.Write(Left(deadline));
        w.Write7BitEncodedInt(types.Length);
        foreach (var t in types) Store.WriteType(w, t);
        Store.WriteRow(w, values);
    };

    // A change outside a transaction is committed at once, so it is not known whether it was made when the connection fails
    private string Loss(Script script, int index) => script.Statements[index] is TransactionStatement { Action: TxAction.Commit } || !InTransaction && script.Statements[index].Writes ? "08007" : "08006";

    public async Task PrepareAsync(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel) =>
        _ready = Result(await _link.CallAsync(Request.Execute, Arguments(script, index, values, types, deadline), cancel, Loss(script, index)).ConfigureAwait(false), deadline, cancel);

    public StatementResult Execute(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var ready = _ready;
        _ready = null;
        return ready ?? Result(_link.Call(Request.Execute, Arguments(script, index, values, types, deadline), cancel, Loss(script, index)), deadline, cancel);
    }

    private StatementResult Result(BinaryReader r, long deadline, CancellationToken cancel)
    {
        var affected = r.ReadInt32();
        var messages = new string[r.Read7BitEncodedInt()];
        for (var i = 0; i < messages.Length; i++) messages[i] = r.ReadString();
        var outputs = new (int, SqlValue, SqlType)[r.Read7BitEncodedInt()];
        for (var i = 0; i < outputs.Length; i++)
        {
            var (slot, type) = (r.Read7BitEncodedInt(), Store.ReadType(r));
            outputs[i] = (slot, Store.ReadRow(r)[0], type);
        }
        var failure = r.ReadBoolean() ? r.ReadError() as DnpDbException : null;
        var next = r.ReadInt32();
        // Everything has run already, so what follows only has to be fetched
        Func<StatementResult?>? more = next == 0 ? null : () => Result(_link.Call(Request.Next, w => w.Write(next), cancel), deadline, cancel);
        if (!r.ReadBoolean()) return new StatementResult(affected) { Messages = messages, Outputs = outputs, Failure = failure, More = more };
        var cursor = r.ReadInt32();
        var cols = new Col[r.Read7BitEncodedInt()];
        for (var i = 0; i < cols.Length; i++) cols[i] = new Col(r.ReadString(), Store.ReadType(r), r.ReadBoolean());
        var rows = new RemoteRows(_link, cursor, r, cancel) { Deadline = deadline };
        return new StatementResult(affected, cols, rows, d => rows.Deadline = d) { Messages = messages, Outputs = outputs, Failure = failure, More = more };
    }

    /// <summary>Rows that come in portions.</summary>
    private sealed class RemoteRows(Link link, int cursor, BinaryReader reader, CancellationToken cancel) : IEnumerator<SqlValue[]>
    {
        private BinaryReader _reader = reader;
        private bool _open = true;
        public long Deadline;
        public SqlValue[] Current { get; private set; } = [];
        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            while (_open)
            {
                switch ((Mark)_reader.ReadByte())
                {
                    case Mark.Row: Current = Store.ReadRow(_reader); return true;
                    case Mark.End: _open = false; break;
                    case Mark.Error: _open = false; throw _reader.ReadError();
                    default: _reader = link.Call(Request.Fetch, w => { w.Write(cursor); w.Write(Left(Deadline)); }, cancel); break;
                }
            }
            return false;
        }

        public void Dispose()
        {
            if (!_open) return;
            _open = false;
            // If the portion at hand has the end, the server has dropped the rows; it does not mind being told again
            if (link.Broken) return;
            try { link.Call(Request.Drop, w => w.Write(cursor)); }
            catch (DnpDbException) { /* they are gone in any case */ }
        }

        public void Reset() => throw new NotSupportedException();
    }

    public void Dispose()
    {
        try { if (!Broken) _link.Call(Request.End); }
        // A connection in an unknown state must not serve someone else
        catch (Exception) { _link.Dispose(); }
        _link.Return(_target);
    }
}
