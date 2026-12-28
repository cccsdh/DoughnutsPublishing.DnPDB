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
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Client, Task> _clients = new();
    // Keeps databases open between clients
    private readonly Dictionary<string, Registry.Entry> _held = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Task _accepting;
    private bool _disposed;

    private DnpServer(DnpServerOptions options)
    {
        _password = options.Password ?? "";
        if (!IPAddress.IsLoopback(options.Address) && _password.Length == 0)
            throw new ArgumentException($"A server that listens on {options.Address} can be reached from other computers, so it needs a password.");
        _options = new DnpServerOptions { Port = options.Port, Address = options.Address, Sync = options.Sync };
        if (options.Directory is { } directory) System.IO.Directory.CreateDirectory(_directory = Path.GetFullPath(directory));
        if (_password.Length > 0) _key = Wire.KeyOf(_password, _salt);
        _listener = new TcpListener(options.Address, options.Port);
        // Otherwise another program could listen on the same port, and get what is meant for this one
        if (OperatingSystem.IsWindows()) _listener.ExclusiveAddressUse = true;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync();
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

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket socket;
            try { socket = await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false); }
            catch (SocketException) when (!_stop.IsCancellationRequested) { await Task.Delay(50).ConfigureAwait(false); continue; }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            var client = new Client(this, socket);
            var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _clients[client] = RunAsync(client, go.Task);
            go.SetResult();
        }
    }

    private async Task RunAsync(Client client, Task listed)
    {
        await listed.ConfigureAwait(false);
        // Whatever a client sends, only its own connection ends
        try { await client.RunAsync(_stop.Token).ConfigureAwait(false); }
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
        _stop.Cancel();
        _listener.Stop();
        _accepting.Wait();
        Task.WhenAll(_clients.Values).Wait();
        lock (_held)
        {
            foreach (var e in _held.Values) Registry.Release(e);
            _held.Clear();
        }
        _stop.Dispose();
    }

    // ---- Databases

    private DnpDbConnectionStringBuilder Settings(string database, bool create)
    {
        if (_directory == null) return new DnpDbConnectionStringBuilder { Database = database };
        // A name must not lead out of the directory, or to a device
        var stem = database.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (database.Length is 0 or > 100 || !database.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ') || database[0] is '.' or ' ' || database[^1] is '.' or ' '
            || stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && !char.IsAsciiLetter(stem[3]))
            throw new DnpDbException("08004", $"'{database}' cannot be the name of a database on this server. Use letters, digits, '_', '-', '.' and spaces.");
        return new DnpDbConnectionStringBuilder { File = Path.Combine(_directory, database + ".db"), Create = create, Sync = _options.Sync, CloseDelay = 0 };
    }

    private Registry.Entry? Acquire(string database, bool create)
    {
        var s = Private(database) ? new DnpDbConnectionStringBuilder() : Settings(database, create);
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

    private bool Create(string database)
    {
        if (Private(database)) return false;
        var s = Settings(database, true);
        var isNew = !Registry.Exists(s);
        Registry.Release(Acquire(database, true)!);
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
        private int _nextCursor;

        // A portion of rows ends with whichever comes first
        private const int PortionBytes = 128 * 1024, PortionMilliseconds = 100;

        public async Task RunAsync(CancellationToken stop)
        {
            socket.NoDelay = true;
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                if (!await LoginAsync(limit.Token).ConfigureAwait(false)) return;
            }
            var running = Task.CompletedTask;
            CancellationTokenSource? current = null;
            var id = 0;
            try
            {
                while (true)
                {
                    var r = await Wire.ReadAsync(_stream, int.MaxValue, stop).ConfigureAwait(false);
                    var number = r.ReadInt32();
                    var request = (Request)r.ReadByte();
                    if (request == Request.Cancel)
                    {
                        if (number == id) current?.Cancel();
                        continue;
                    }
                    // Its answer is on the way at least, or the client would not ask for more
                    await running.ConfigureAwait(false);
                    current?.Dispose();
                    var source = current = new CancellationTokenSource();
                    id = number;
                    running = Task.Run(() => AnswerAsync(request, r, source.Token), CancellationToken.None);
                }
            }
            finally
            {
                // The client is gone, so nobody waits for what still runs
                current?.Cancel();
                try { await running.ConfigureAwait(false); } catch (Exception) { }
                current?.Dispose();
                End();
            }
        }

        private async Task<bool> LoginAsync(CancellationToken cancel)
        {
            var hello = new byte[Wire.HelloLength];
            await _stream.ReadExactlyAsync(hello, cancel).ConfigureAwait(false);
            if (!hello.AsSpan(0, Wire.Hello.Length).SequenceEqual(Wire.Hello)) return false;
            var nonce = RandomNumberGenerator.GetBytes(Wire.NonceLength);
            var m = new Wire.Message();
            m.Writer.Write(Wire.Version);
            m.Writer.Write(server._key != null);
            m.Writer.Write(server._salt);
            m.Writer.Write(nonce);
            await _stream.WriteAsync(m.Finish(), cancel).ConfigureAwait(false);
            if (BitConverter.ToUInt16(hello, Wire.HelloLength - 2) != Wire.Version) return false;
            if (server._key == null) return true;

            var r = await Wire.ReadAsync(_stream, Wire.Short, cancel).ConfigureAwait(false);
            var theirs = r.ReadBytes(Wire.NonceLength);
            var known = theirs.Length == Wire.NonceLength && CryptographicOperations.FixedTimeEquals(r.ReadBytes(32), Wire.Proof(server._key, "client", nonce, theirs));
            // Slows down guessing
            if (!known) await Task.Delay(500, cancel).ConfigureAwait(false);
            m = new Wire.Message();
            m.Writer.Write(known);
            if (known) m.Writer.Write(Wire.Proof(server._key, "server", nonce, theirs));
            await _stream.WriteAsync(m.Finish(), cancel).ConfigureAwait(false);
            return known;
        }

        private async Task AnswerAsync(Request request, BinaryReader r, CancellationToken cancel)
        {
            var m = new Wire.Message();
            m.Writer.Write(false);
            try
            {
                m.Writer.Write(true);
                await DoAsync(request, r, m, cancel).ConfigureAwait(false);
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
            m.First(_session?.InTransaction == true);
            await _stream.WriteAsync(m.Finish(), CancellationToken.None).ConfigureAwait(false);
        }

        private Session Session => _session ?? throw new DnpDbException("08003", "No database is open.");

        private async Task DoAsync(Request request, BinaryReader r, Wire.Message m, CancellationToken cancel)
        {
            var w = m.Writer;
            switch (request)
            {
                case Request.Open:
                {
                    var (name, lockTimeout, strict, create) = (r.ReadString(), r.ReadInt32(), r.ReadBoolean(), r.ReadBoolean());
                    End();
                    _entry = server.Acquire(name, create);
                    _session = new Session(_entry?.Database ?? Registry.NewPrivate(), lockTimeout, strict);
                    break;
                }
                case Request.End: End(); break;
                case Request.Begin: Session.Begin((IsolationLevel)r.ReadInt32() is var level && level == IsolationLevel.Unspecified ? null : level); break;
                case Request.Commit: Session.Commit(); break;
                case Request.Rollback: Session.Rollback(); break;
                case Request.Save: Session.Save(r.ReadString()); break;
                case Request.RollbackTo: Session.RollbackTo(r.ReadString()); break;
                case Request.Release: Session.ReleaseSavepoint(r.ReadString()); break;
                case Request.Lock: await Session.LockAsync(r.ReadString(), cancel).ConfigureAwait(false); break;
                case Request.Unlock: Session.Unlock(r.ReadString()); break;
                case Request.Exists: w.Write(server.Exists(r.ReadString())); break;
                case Request.Create: w.Write(server.Create(r.ReadString())); break;
                case Request.Delete: w.Write(server.Delete(r.ReadString())); break;
                case Request.Execute: await ExecuteAsync(r, m, cancel).ConfigureAwait(false); break;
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

        private async Task ExecuteAsync(BinaryReader r, Wire.Message m, CancellationToken cancel)
        {
            var script = Database.ScriptFor(r.ReadString(), Session.Strict);
            var index = r.ReadInt32();
            var deadline = Deadline(r.ReadInt32());
            var types = new SqlType[r.Read7BitEncodedInt()];
            for (var i = 0; i < types.Length; i++) types[i] = Store.ReadType(r);
            var values = Store.ReadRow(r);
            await Session.PrepareAsync(script, index, values, types, deadline, cancel).ConfigureAwait(false);
            var result = Session.Execute(script, index, values, types, deadline, cancel);

            var w = m.Writer;
            w.Write(result.Affected);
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
            _session?.Dispose();
            _session = null;
            if (_entry != null) Registry.Release(_entry);
            _entry = null;
        }

        public void Dispose() => _stream.Dispose();
    }
}
