using System.Collections.Concurrent;
using System.Data;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

public sealed class DnpServerOptions
{
    /// <summary>Default 9193; 0 takes a free one, see <see cref="DnpServer.Port"/>.</summary>
    public int Port { get; set; } = Wire.DefaultPort;
    /// <summary>Where to listen. The default is this computer only. Anything else needs a <see cref="Password"/>.</summary>
    public IPAddress Address { get; set; } = IPAddress.Loopback;
    /// <summary>What clients must have in their connection string. The password itself is never sent, but the data is not encrypted.</summary>
    public string? Password { get; set; }
    /// <summary>
    /// Where the databases are: <c>Database=name</c> is the file <c>name.db</c> in it. Without one they are in memory, live as long as the
    /// server, and are the same as those of that name in this process.
    /// </summary>
    public string? Directory { get; set; }
    /// <summary>Whether each commit to a file waits for the disk. Default false.</summary>
    public bool Sync { get; set; }
    /// <summary>
    /// Whether clients may read and write files of this computer, with COPY, read_csv and the like of the DuckDB dialect. Default false,
    /// because they could then use any file that this process can.
    /// </summary>
    public bool AllowFiles { get; set; }
}

/// <summary>Lets other processes use databases of this one, with <c>Server=localhost;Database=name</c> in their connection string.</summary>
public sealed class DnpServer : IDisposable
{
    private readonly DnpServerOptions _options;
    private readonly string? _directory;
    private readonly string _password;
    private readonly byte[] _salt = RandomNumberGenerator.GetBytes(Wire.SaltLength);
    private readonly byte[]? _key;
    private readonly TcpListener _listener;
    // Threads of its own, because those of the pool may all be blocked by clients in this process that wait for an answer
    private readonly ConcurrentDictionary<Client, Thread> _clients = new();
    // Keeps databases open between clients
    private readonly Dictionary<string, Registry.Entry> _held = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Thread _accepting;
    private volatile bool _disposed;

    private DnpServer(DnpServerOptions options)
    {
        _password = options.Password ?? "";
        if (!IPAddress.IsLoopback(options.Address) && _password.Length == 0)
            throw new ArgumentException($"A server that listens on {options.Address} can be reached from other computers, so it needs a password.");
        _options = new DnpServerOptions { Port = options.Port, Address = options.Address, Sync = options.Sync, AllowFiles = options.AllowFiles };
        if (options.Directory is { } directory) System.IO.Directory.CreateDirectory(_directory = Path.GetFullPath(directory));
        if (_password.Length > 0) _key = Wire.KeyOf(_password, _salt);
        _listener = new TcpListener(options.Address, options.Port);
        // Otherwise another program could listen on the same port, and get what is meant for this one
        if (OperatingSystem.IsWindows()) _listener.ExclusiveAddressUse = true;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = new Thread(Accept) { IsBackground = true, Name = "DnPDB server" };
        _accepting.Start();
    }

    /// <summary>Starts a server. It runs until it is disposed.</summary>
    public static DnpServer Start(DnpServerOptions? options = null) => new(options ?? new());

    public int Port { get; }

    /// <summary>A connection string for a database of this server, for this computer.</summary>
    public string ConnectionString(string database)
    {
        var address = _options.Address;
        if (address.Equals(IPAddress.Any)) address = IPAddress.Loopback;
        if (address.Equals(IPAddress.IPv6Any)) address = IPAddress.IPv6Loopback;
        var s = new DnpDbConnectionStringBuilder { Server = address.ToString(), Port = Port, Database = database };
        if (_password.Length > 0) s.Password = _password;
        return s.ConnectionString;
    }

    private void Accept()
    {
        while (!_disposed)
        {
            Socket socket;
            try { socket = _listener.AcceptSocket(); }
            catch (SocketException) when (!_disposed) { Thread.Sleep(50); continue; }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException) { return; }
            var client = new Client(this, socket);
            var thread = new Thread(() => Serve(client)) { IsBackground = true, Name = "DnPDB client" };
            _clients[client] = thread;
            thread.Start();
        }
    }

    private void Serve(Client client)
    {
        // Whatever a client sends, only its own connection ends
        try { client.Run(); }
        catch (Exception) { }
        finally
        {
            client.Dispose();
            _clients.TryRemove(client, out _);
        }
    }

    /// <summary>Ends all connections, rolls back what they have not committed, and closes the files.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _listener.Stop();
        _accepting.Join();
        foreach (var (client, thread) in _clients.ToArray())
        {
            client.Dispose();
            thread.Join();
        }
        lock (_held)
        {
            foreach (var e in _held.Values) Registry.Release(e);
            _held.Clear();
        }
    }

    // ---- Databases

    private DnpDbConnectionStringBuilder Settings(string database, bool create, DnpDialect? dialect = null)
    {
        if (_directory == null) return new DnpDbConnectionStringBuilder { Database = database, Dialect = dialect };
        // A name must not lead out of the directory, or to a device
        var stem = database.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (database.Length is 0 or > 100 || !database.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ') || database[0] is '.' or ' ' || database[^1] is '.' or ' '
            || stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && !char.IsAsciiLetter(stem[3]))
            throw new DnpDbException("08004", $"'{database}' cannot be the name of a database on this server. Use letters, digits, '_', '-', '.' and spaces.");
        return new DnpDbConnectionStringBuilder { File = Path.Combine(_directory, database + ".db"), Create = create, Sync = _options.Sync, CloseDelay = 0, Dialect = dialect };
    }

    private Registry.Entry? Acquire(string database, bool create, DnpDialect? dialect)
    {
        var s = Private(database) ? new DnpDbConnectionStringBuilder() : Settings(database, create, dialect);
        var entry = Registry.Acquire(s);
        if (entry == null) return null;
        Hold(database, s);
        return entry;
    }

    private static bool Private(string database) => database.Equals(DnpDbConnectionStringBuilder.Memory, StringComparison.OrdinalIgnoreCase);

    private void Hold(string database, DnpDbConnectionStringBuilder s)
    {
        lock (_held) if (!_held.ContainsKey(database)) _held[database] = Registry.Acquire(s)!;
    }

    private bool Exists(string database) => Private(database) || Registry.Exists(Settings(database, false));

    private bool Create(string database, DnpDialect? dialect)
    {
        if (Private(database)) return false;
        var s = Settings(database, true);
        var isNew = !Registry.Exists(s);
        Registry.Release(Acquire(database, true, dialect)!);
        return isNew;
    }

    private bool Delete(string database)
    {
        if (Private(database)) return false;
        var s = Settings(database, false);
        var existed = Registry.Exists(s);
        lock (_held) if (_held.Remove(database, out var held)) Registry.Release(held);
        Registry.Delete(s);
        return existed;
    }

    // ---- Clients

    private sealed class Client(DnpServer server, Socket socket) : IDisposable
    {
        private readonly NetworkStream _stream = new(socket, true);
        private Session? _session;
        private Registry.Entry? _entry;
        private readonly Dictionary<int, StatementResult> _cursors = [];
        // What follows in batches that gave a result already
        private readonly Dictionary<int, StatementResult> _following = [];
        private int _nextCursor;

        // A portion of rows ends with whichever comes first
        private const int PortionBytes = 128 * 1024, PortionMilliseconds = 100;

        // One thread reads, so that it notices a request to cancel, and another one does the work
        private readonly SemaphoreSlim _free = new(1, 1), _given = new(0, 1);
        private (Request Request, BinaryReader Arguments, CancellationToken Cancel)? _work;

        public void Run()
        {
            socket.NoDelay = true;
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            _stream.ReadTimeout = _stream.WriteTimeout = 10_000;
            if (!Login()) return;
            _stream.ReadTimeout = _stream.WriteTimeout = Timeout.Infinite;

            var worker = new Thread(Work) { IsBackground = true, Name = "DnPDB client work" };
            worker.Start();
            CancellationTokenSource? current = null;
            var id = 0;
            try
            {
                while (true)
                {
                    var r = Wire.Read(_stream);
                    var number = r.ReadInt32();
                    var request = (Request)r.ReadByte();
                    if (request == Request.Cancel)
                    {
                        if (number == id) current?.Cancel();
                        continue;
                    }
                    // Its answer is on the way at least, or the client would not ask for more
                    _free.Wait();
                    current?.Dispose();
                    current = new CancellationTokenSource();
                    id = number;
                    _work = (request, r, current.Token);
                    _given.Release();
                }
            }
            finally
            {
                // The client is gone, so nobody waits for what still runs
                current?.Cancel();
                _free.Wait();
                _work = null;
                _given.Release();
                worker.Join();
                current?.Dispose();
                End();
            }
        }

        private void Work()
        {
            while (true)
            {
                _given.Wait();
                if (_work is not var (request, arguments, cancel)) return;
                try { Answer(request, arguments, cancel); }
                // The reader notices that the connection is gone
                catch (Exception) { Dispose(); }
                finally { _free.Release(); }
            }
        }

        private bool Login()
        {
            var hello = new byte[Wire.HelloLength];
            _stream.ReadExactly(hello);
            if (!hello.AsSpan(0, Wire.Hello.Length).SequenceEqual(Wire.Hello)) return false;
            var nonce = RandomNumberGenerator.GetBytes(Wire.NonceLength);
            var m = new Wire.Message();
            m.Writer.Write(Wire.Version);
            m.Writer.Write(server._key != null);
            m.Writer.Write(server._salt);
            m.Writer.Write(nonce);
            _stream.Write(m.Finish().Span);
            if (BitConverter.ToUInt16(hello, Wire.HelloLength - 2) != Wire.Version) return false;
            if (server._key == null) return true;

            var r = Wire.Read(_stream, Wire.Short);
            var theirs = r.ReadBytes(Wire.NonceLength);
            var known = theirs.Length == Wire.NonceLength && CryptographicOperations.FixedTimeEquals(r.ReadBytes(32), Wire.Proof(server._key, "client", nonce, theirs));
            // Slows down guessing
            if (!known) Thread.Sleep(500);
            m = new Wire.Message();
            m.Writer.Write(known);
            if (known) m.Writer.Write(Wire.Proof(server._key, "server", nonce, theirs));
            _stream.Write(m.Finish().Span);
            return known;
        }

        private void Answer(Request request, BinaryReader r, CancellationToken cancel)
        {
            var m = new Wire.Message();
            m.Writer.Write(false);
            try
            {
                m.Writer.Write(true);
                Do(request, r, m, cancel);
            }
            catch (Exception ex)
            {
                m.Cut();
                m.Writer.Write(false);
                m.Writer.Write(false);
                m.Writer.Write(ex);
            }
            // Known only now
            m.Writer.Flush();
            m.First((byte)((_session?.InTransaction == true ? 1 : 0) | (int)(_session?.Dialect.Modes ?? 0) << 1));
            _stream.Write(m.Finish().Span);
        }

        private Session Session => _session ?? throw new DnpDbException("08003", "No database is open.");

        private void Do(Request request, BinaryReader r, Wire.Message m, CancellationToken cancel)
        {
            var w = m.Writer;
            switch (request)
            {
                case Request.Open:
                {
                    var (name, lockTimeout, strict, create) = (r.ReadString(), r.ReadInt32(), r.ReadBoolean(), r.ReadBoolean());
                    var dialect = Wire.ReadDialect(r);
                    End();
                    _entry = server.Acquire(name, create, dialect);
                    _session = new Session(_entry?.Database ?? Registry.NewPrivate(dialect), lockTimeout, strict) { FilesAllowed = server._options.AllowFiles };
                    if (strict && _session.Dialect != Dialect.Iso) { var other = _session.Dialect; End(); throw Err.Make("08004", $"The database {name} has the dialect {other.Name}, and Strict=true allows only ISO SQL."); }
                    try { _session.Connected(); }
                    catch { End(); throw; }
                    // The client reads the SQL too
                    w.Write((byte)_session.Dialect.Id);
                    break;
                }
                case Request.End: End(); break;
                case Request.Begin: Session.Begin((IsolationLevel)r.ReadInt32() is var level && level == IsolationLevel.Unspecified ? null : level); break;
                case Request.Commit: Session.Commit(); break;
                case Request.Rollback: Session.Rollback(); break;
                case Request.Save: Session.Save(r.ReadString()); break;
                case Request.RollbackTo: Session.RollbackTo(r.ReadString()); break;
                case Request.Release: Session.ReleaseSavepoint(r.ReadString()); break;
                case Request.Fail: Session.Fail(); break;
                case Request.Lock: Session.Lock(r.ReadString(), cancel); break;
                case Request.Unlock: Session.Unlock(r.ReadString()); break;
                case Request.Exists: w.Write(server.Exists(r.ReadString())); break;
                case Request.Create: w.Write(server.Create(r.ReadString(), Wire.ReadDialect(r))); break;
                case Request.Delete: w.Write(server.Delete(r.ReadString())); break;
                case Request.Execute: Execute(r, m, cancel); break;
                case Request.Next: Write(_following.Remove(r.ReadInt32(), out var following) ? following : throw Err.Make("24000", "The results are not available any more."), m); break;
                case Request.Drop: if (_cursors.Remove(r.ReadInt32(), out var dropped)) dropped.Dispose(); break;
                case Request.Fetch:
                {
                    var cursor = r.ReadInt32();
                    if (!_cursors.TryGetValue(cursor, out var result)) throw Err.Make("24000", "The rows are not available any more.");
                    result.Extend(Deadline(r.ReadInt32()));
                    // The token of the statement has ended with its answer, so this one takes its place
                    result.Watch(cancel);
                    Rows(cursor, result, m);
                    break;
                }
                default: throw Err.Make("08P01", $"Unknown request {(int)request}.");
            }
        }

        private static long Deadline(int milliseconds) => milliseconds == 0 ? 0 : Environment.TickCount64 + milliseconds;

        private void Execute(BinaryReader r, Wire.Message m, CancellationToken cancel)
        {
            var text = r.ReadString();
            // As the client read it, since a statement of the same text can have changed that
            var script = Database.ScriptFor(text, Session.Strict, Session.Dialect.With((LexModes)r.ReadByte()));
            var index = r.ReadInt32();
            var deadline = Deadline(r.ReadInt32());
            var types = new SqlType[r.Read7BitEncodedInt()];
            for (var i = 0; i < types.Length; i++) types[i] = Store.ReadType(r);
            var values = Store.ReadRow(r);
            var result = Session.Execute(script, index, values, types, deadline, cancel);

            Write(result, m);
        }

        private void Write(StatementResult result, Wire.Message m)
        {
            var w = m.Writer;
            w.Write(result.Affected);
            w.Write7BitEncodedInt(result.Messages.Length);
            foreach (var s in result.Messages) w.Write(s);
            w.Write7BitEncodedInt(result.Outputs.Length);
            foreach (var (slot, value, type) in result.Outputs)
            {
                w.Write7BitEncodedInt(slot);
                Store.WriteType(w, type);
                Store.WriteRow(w, [value]);
            }
            w.Write(result.Failure != null);
            if (result.Failure != null) w.Write(result.Failure);
            var next = result.More?.Invoke();
            if (next != null) _following[++_nextCursor] = next;
            w.Write(next == null ? 0 : _nextCursor);
            w.Write(result.Cols != null);
            if (result.Cols == null) return;
            var cursor = ++_nextCursor;
            _cursors[cursor] = result;
            w.Write(cursor);
            w.Write7BitEncodedInt(result.Cols.Length);
            foreach (var c in result.Cols)
            {
                w.Write(c.Name);
                Store.WriteType(w, c.Type);
                w.Write(c.Nullable);
            }
            Rows(cursor, result, m);
        }

        private void Rows(int cursor, StatementResult result, Wire.Message m)
        {
            var start = Environment.TickCount64;
            var from = m.Length;
            try
            {
                while (result.Next() is { } row)
                {
                    m.Writer.Write((byte)Mark.Row);
                    Store.WriteRow(m.Writer, row);
                    if (m.Length - from < PortionBytes && Environment.TickCount64 - start < PortionMilliseconds) continue;
                    m.Writer.Write((byte)Mark.More);
                    return;
                }
                m.Writer.Write((byte)Mark.End);
            }
            catch (Exception ex)
            {
                // After the rows that came before it, as without a server
                m.Writer.Write((byte)Mark.Error);
                m.Writer.Write(ex);
            }
            _cursors.Remove(cursor);
            result.Dispose();
        }

        private void End()
        {
            foreach (var c in _cursors.Values) c.Dispose();
            _cursors.Clear();
            _following.Clear();
            _session?.Dispose();
            _session = null;
            if (_entry != null) Registry.Release(_entry);
            _entry = null;
        }

        public void Dispose()
        {
            // Ends a read that another thread is waiting in
            try { socket.Shutdown(SocketShutdown.Both); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
            _stream.Dispose();
        }
    }
}
