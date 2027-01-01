using System.Buffers.Binary;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// A database file, which is a snapshot of everything, and next to it a log with the changes since. Both have the same number;
/// a log with another number belongs to an older snapshot and is ignored.
/// <para>
/// Several processes can have it open. Each has all data in its own memory, and follows the log for what the others commit. Besides the
/// log there are then two more files: <c>.shared</c> says how far the commits go, and <c>.lock</c> is held while files are opened,
/// closed, replaced, or read by a process that catches up. A lock on the log is the right to write. Who needs both takes that one first.
/// </para>
/// </summary>
internal sealed class Store : IDisposable
{
    private const long SnapshotMark = 0x3130_4244_506E_44; // DnPDB01
    // The same, with the name of a dialect before the content. ISO databases do without, so that older versions can read them
    private const long DialectMark = 0x3230_4244_506E_44; // DnPDB02
    private const long LogMark = 0x3130_474F_4C6E_44;
    private const int HeaderSize = 16;
    private const long SmallLog = 4 * 1024 * 1024;
    private const int NameAt = 256;
    private const int Patience = 30_000;

    private readonly string _path;
    private readonly bool _sync;
    private readonly SharedFile _gate, _log, _shared;
    private readonly Board _board;
    private readonly long _me = Random.Shared.NextInt64(1, long.MaxValue);
    private long _number, _end, _snapshotSize;
    /// <summary>The state on the board that the version in use has, and the one that was read or written last.</summary>
    private long _seen = -1, _read = -1;
    private readonly Dictionary<(string, string), (long, bool)> _sequences = [];

    private string LogPath => _path + ".log";

    private Store(string path, bool sync, SharedFile gate)
    {
        (_path, _sync, _gate) = (path, sync, gate);
        SharedFile? log = null, shared = null;
        try
        {
            _log = log = SharedFile.Open(LogPath);
            _shared = shared = SharedFile.Open(path + ".shared");
            if (RandomAccess.GetLength(shared.Handle) < Board.Size) RandomAccess.SetLength(shared.Handle, Board.Size);
            _board = new Board(shared);
        }
        catch { log?.Dispose(); shared?.Dispose(); throw; }
    }

    public static (Store, Root) Open(string path, bool create, bool sync, DnpDialect? dialect)
    {
        SharedFile? gate = null;
        Store? store = null;
        var alone = false;
        try
        {
            if (!create && !File.Exists(path)) throw Err.Make("08001", $"There is no database file {path}, and Create=false.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            gate = TakeGate(path);
            store = new Store(path, sync, gate);
            alone = store._shared.TryLock();
            Root root;
            if (alone)
            {
                store.SignIn();
                if (File.Exists(path)) root = store.Recover();
                else
                {
                    root = Root.Empty(Dialect.Of(dialect ?? DnpDialect.Iso));
                    store.Checkpoint(root, false, true);
                }
                store._shared.Unlock();
            }
            else
            {
                store.CheckComputer();
                root = store.Load(store._board.State);
            }
            root.Catalog.Dialect.Check(dialect, path);
            if (!store._shared.TryLock(true)) throw new IOException("Its lock is not free.");
            store.Settle();
            gate.Unlock();
            return (store, root);
        }
        catch (Exception ex)
        {
            store?.CloseFiles();
            if (alone) try { File.Delete(path + ".shared"); File.Delete(path + ".lock"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            gate?.Dispose();
            if (store == null && ex is IOException or UnauthorizedAccessException) throw new DnpDbException("08001", $"Cannot open {path}. {ex.Message}", -1, ex);
            if (ex is IOException or ArgumentException or OverflowException or FormatException) throw new DnpDbException("XX001", $"{path} is damaged or not a DnPDB file. {ex.Message}", -1, ex);
            throw;
        }
    }

    // The memory in common does not reach another computer, so two that share a folder would not see each other's commits
    private void SignIn()
    {
        var name = Encoding.UTF8.GetBytes(Environment.MachineName);
        var page = new byte[Board.Size];
        page[NameAt] = (byte)name.Length;
        name.CopyTo(page, NameAt + 1);
        RandomAccess.Write(_shared.Handle, page, 0);
    }

    private void CheckComputer()
    {
        var page = new byte[Board.Size];
        RandomAccess.Read(_shared.Handle, page, 0);
        var name = Encoding.UTF8.GetString(page, NameAt + 1, page[NameAt]);
        if (name != Environment.MachineName)
            throw Err.Make("08001", $"{_path} is in use on another computer or in another container ({name}). Only processes on one computer can share a file; use a DnPDB server for others.");
    }

    // ---- Waiting for other processes

    /// <summary>Pauses between two attempts: at first hardly, because most locks are held for microseconds.</summary>
    private static void Pause(int attempt)
    {
        if (attempt < 100) Thread.SpinWait(20);
        else if (attempt < 1000) Thread.Yield();
        else Thread.Sleep(1);
    }

    /// <summary>
    /// Tries for a while, because on Windows a virus scanner or an indexer that looks at a file keeps others from it. So does a process
    /// that was killed while it replaced the file: its locks can be free before its hold on the file ends.
    /// </summary>
    private static T Insist<T>(Func<T> action)
    {
        var start = Environment.TickCount64;
        while (true)
        {
            try { return action(); }
            catch (Exception ex) when (ex is IOException and not FileNotFoundException or UnauthorizedAccessException && OperatingSystem.IsWindows() && Environment.TickCount64 - start < 2000) { Thread.Sleep(5); }
        }
    }

    private static void Insist(Action action) => Insist(() => { action(); return true; });

    private static SharedFile TakeGate(string path)
    {
        var start = Environment.TickCount64;
        for (var i = 0; ; i++)
        {
            try { if (SharedFile.TryTake(path + ".lock") is { } gate) return gate; }
            // While a file is being deleted, Windows refuses to open it
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 - start < 1000) { }
            if (Environment.TickCount64 - start > Patience) throw Err.Make("08001", $"Cannot open {path}, because another process does not finish opening or closing it.");
            Pause(i + 900);
        }
    }

    private void EnterGate()
    {
        var start = Environment.TickCount64;
        for (var i = 0; !_gate.TryLock(); i++)
        {
            if (Environment.TickCount64 - start > Patience) throw Err.Make("HYT00", $"Another process does not finish its work on {_path}.");
            Pause(i);
        }
    }

    // A process that writes without a break would nearly always win from one that looks now and then, so it lets such a one go first
    private bool TryEnter(long start, out long waited)
    {
        var now = Environment.TickCount64;
        waited = now - start;
        if (_board.Writer != _me || now - _board.Wanted > 40 || waited > 40)
        {
            if (_log.TryLock())
            {
                _board.Writer = _me;
                if (waited > 50) _board.Wanted = 0;
                return true;
            }
        }
        if (waited > 50) _board.Wanted = now;
        return false;
    }

    /// <summary>Waits until no other process writes.</summary>
    public bool Enter(int milliseconds, CancellationToken cancel)
    {
        var start = Environment.TickCount64;
        for (var i = 0; !TryEnter(start, out var waited); i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (milliseconds >= 0 && waited >= milliseconds) return false;
            Pause(i);
        }
        return true;
    }

    public async Task<bool> EnterAsync(int milliseconds, CancellationToken cancel)
    {
        var start = Environment.TickCount64;
        for (var i = 0; !TryEnter(start, out var waited); i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (milliseconds >= 0 && waited >= milliseconds) return false;
            if (i < 1000) Pause(i);
            else await Task.Delay(1, cancel).ConfigureAwait(false);
        }
        return true;
    }

    public void Leave() => _log.Unlock();

    /// <summary>A lock with a name, among processes.</summary>
    public IDisposable LockName(string name, CancellationToken cancel)
    {
        for (var failures = 0; ; )
        {
            if (TryLockName(name, ref failures) is { } held) return held;
            cancel.WaitHandle.WaitOne(20);
            cancel.ThrowIfCancellationRequested();
        }
    }

    public async Task<IDisposable> LockNameAsync(string name, CancellationToken cancel)
    {
        for (var failures = 0; ; )
        {
            if (TryLockName(name, ref failures) is { } held) return held;
            await Task.Delay(20, cancel).ConfigureAwait(false);
        }
    }

    private Named? TryLockName(string name, ref int failures)
    {
        var path = $"{_path}.{Crc.Of(Encoding.UTF8.GetBytes(name)):x8}.lock";
        try { return SharedFile.TryTake(path) is { } file ? new Named(path, file) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (failures++ < 50) return null;
            throw;
        }
    }

    private sealed class Named(string path, SharedFile file) : IDisposable
    {
        public void Dispose()
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            file.Dispose();
        }
    }

    // ---- Following other processes

    private static long Pack(long number, long end) => number << 40 | end;

    /// <summary>Whether nobody has committed since the last time that this process looked.</summary>
    public bool IsCurrent => _board.Gone || _board.State == Volatile.Read(ref _seen);

    /// <summary>Says that the version last read or written is in use now. The board may be further already.</summary>
    public void Settle() => Volatile.Write(ref _seen, _read);

    private void Publish()
    {
        _read = Pack(_number, _end);
        _board.State = _read;
        _board.Busy = false;
    }

    /// <summary>The version with what other processes have committed. Does not wait for a transaction that is still writing.</summary>
    public Root CatchUp(Root root)
    {
        EnterGate();
        try { return Follow(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or OverflowException) { throw Damaged(ex); }
        finally { _gate.Unlock(); }
    }

    /// <summary>The same for a writer, who also repairs what one that ended halfway has left.</summary>
    public Root Begin(Root root)
    {
        if (!_board.Busy) return IsCurrent ? root : CatchUp(root);
        EnterGate();
        try { return Recover(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or OverflowException) { throw Damaged(ex); }
        finally { _gate.Unlock(); }
    }

    private DnpDbException Damaged(Exception ex) => new("XX001", $"Cannot read what another process wrote to {_path}. {ex.Message}", -1, ex);

    private Root Follow(Root root)
    {
        var state = _read = _board.State;
        if (state == Pack(_number + 1, state & (1L << 40) - 1) && _board.Before == _end)
        {
            // Another process moved the log into the snapshot, and all of it is known here
            _number++;
            _end = HeaderSize;
            _snapshotSize = new FileInfo(_path).Length;
        }
        var end = state & (1L << 40) - 1;
        if (state != Pack(_number, end) || end < _end) return Load(state);
        if (end == _end) return root;
        var known = root;
        var changes = new Dictionary<int, Dictionary<long, SqlValue[]?>>();
        foreach (var bytes in Records(_end, end))
        {
            changes.Clear();
            ReadRecord(bytes, root, (table, id, row) =>
            {
                if (!changes.TryGetValue(table, out var rows)) changes[table] = rows = [];
                rows[id] = row;
            });
            // Sequences alone do not make a new version, which a repeatable read would take for a conflict
            if (changes.Count > 0 && root == known) root = root.Fork(null);
            foreach (var (table, rows) in changes) root.TableForWrite(table).Apply(rows);
            _end += 8 + bytes.Length;
        }
        // A writer that ended while it replaced the files has made the log shorter, and then the snapshot has everything
        return _end == end ? root : Load(state);
    }

    /// <summary>Reads everything, up to what is published.</summary>
    private Root Load(long state)
    {
        _read = state;
        var root = ReadSnapshot();
        var end = state & (1L << 40) - 1;
        // Another number means that a writer ended between replacing the snapshot and saying so. Then the log has nothing yet
        var known = Pack(_number, end) == state;
        if (known && Replay(root, end) != end) throw new FormatException("The log is not complete.");
        _end = known ? end : HeaderSize;
        BuildIndexes(root);
        Remember(root);
        return root;
    }

    /// <summary>Reads everything there is, and puts the files in order. The caller is the only one who writes, and has the gate.</summary>
    private Root Recover()
    {
        var root = ReadSnapshot();
        var end = Replay(root, RandomAccess.GetLength(_log.Handle));
        BuildIndexes(root);
        if (end < 0) StartLog();
        else { _end = end; RandomAccess.SetLength(_log.Handle, end); }
        Remember(root);
        _board.Before = -1;
        Publish();
        return root;
    }

    private static void BuildIndexes(Root root) { foreach (var t in root.Catalog.Tables) root.TableForWrite(t.Id).BuildIndexes(); }

    // ---- Commits

    /// <summary>Makes a commit permanent. When this returns, the changes survive the end of the process, and others can see them.</summary>
    public void Commit(Root root, List<(int Table, SqlValue[] Row, bool Deleted)> changes, bool definitions)
    {
        if (definitions) { Checkpoint(root, false, false); return; }
        var moved = Sequences(root).Where(s => !_sequences.TryGetValue(s.Key, out var known) || known != (s.State.Next, s.State.Exhausted)).ToList();
        if (changes.Count == 0 && moved.Count == 0) return;
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, Encoding.UTF8, true))
        {
            w.Write(0L);
            w.Write7BitEncodedInt(changes.Count);
            foreach (var (table, row, deleted) in changes)
            {
                w.Write7BitEncodedInt(table);
                w.Write(deleted);
                if (deleted) w.Write(row[^1].Bits);
                else WriteRow(w, row);
            }
            w.Write7BitEncodedInt(moved.Count);
            foreach (var (key, state) in moved)
            {
                w.Write(key.Item1);
                w.Write(key.Item2);
                w.Write(state.Next);
                w.Write(state.Exhausted);
            }
        }
        var bytes = body.GetBuffer().AsSpan(0, (int)body.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], Crc.Of(bytes[8..]));
        _board.Busy = true;
        try
        {
            RandomAccess.Write(_log.Handle, bytes, _end);
            if (_sync) RandomAccess.FlushToDisk(_log.Handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What was written of the record must not count. If this fails too, the next writer finds Busy and repairs it
            try { RandomAccess.SetLength(_log.Handle, _end); _board.Busy = false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw new DnpDbException("58030", $"Cannot write to {LogPath}: {ex.Message}", -1, ex);
        }
        _end += bytes.Length;
        Publish();
        foreach (var (key, state) in moved) _sequences[key] = (state.Next, state.Exhausted);
        if (_end <= Math.Max(SmallLog, _snapshotSize)) return;
        // The commit is in the log, so this can also be done another time
        try { Checkpoint(root, true, false); }
        catch (DnpDbException) { }
    }

    private static IEnumerable<((string, string) Key, SequenceState State)> Sequences(Root root)
    {
        foreach (var s in root.Catalog.Sequences) yield return ((s.Schema, s.Name), s.State);
        // A name cannot contain this, so it does not meet a sequence
        foreach (var t in root.Catalog.Tables) if (root.Table(t.Id).Identity is { } identity) yield return (("\0", t.Id.ToString()), identity);
    }

    private void Remember(Root root)
    {
        _sequences.Clear();
        foreach (var (key, state) in Sequences(root)) _sequences[key] = (state.Next, state.Exhausted);
    }

    /// <summary>Writes everything into a new snapshot and starts an empty log.</summary>
    /// <param name="root">The version to write.</param>
    /// <param name="same">Whether the snapshot gets nothing that the log does not have.</param>
    /// <param name="inside">Whether the caller has the gate.</param>
    private void Checkpoint(Root root, bool same, bool inside)
    {
        var temporary = _path + ".tmp";
        var entered = false;
        try
        {
            long size;
            using (var file = Insist(() => new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)))
            {
                using (var crc = new Crc(file))
                using (var w = new BinaryWriter(crc, Encoding.UTF8, true))
                {
                    var iso = root.Catalog.Dialect == Dialect.Iso;
                    w.Write(iso ? SnapshotMark : DialectMark);
                    w.Write(_number + 1);
                    if (!iso) w.Write(root.Catalog.Dialect.Name);
                    WriteRoot(w, root);
                    w.Flush();
                    Span<byte> sum = stackalloc byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(sum, crc.Value);
                    file.Write(sum);
                }
                file.Flush(true);
                size = file.Length;
            }
            // Nobody may be reading the files that are replaced
            if (!inside) { EnterGate(); entered = true; }
            _board.Busy = true;
            try { Insist(() => File.Move(temporary, _path, true)); }
            catch { _board.Busy = false; throw; }
            // From here on the commit counts. If the rest fails, Busy stays, and the next writer finishes the work
            _snapshotSize = size;
            _read = _board.State;
            _board.Before = same ? _end : -1;
            _number++;
            _end = HeaderSize;
            Remember(root);
            try
            {
                StartLog();
                Publish();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new DnpDbException("58030", $"Cannot write {_path}: {ex.Message}", -1, ex); }
        finally { if (entered) _gate.Unlock(); }
    }

    private void StartLog()
    {
        var header = new byte[HeaderSize];
        BinaryPrimitives.WriteInt64LittleEndian(header, LogMark);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8), _number);
        RandomAccess.SetLength(_log.Handle, 0);
        RandomAccess.Write(_log.Handle, header, 0);
        if (_sync) RandomAccess.FlushToDisk(_log.Handle);
        _end = HeaderSize;
    }

    // ---- Reading

    /// <returns>Where the last complete record ends, or -1 if the log does not belong to the snapshot.</returns>
    private long Replay(Root root, long limit)
    {
        var header = new byte[HeaderSize];
        if (RandomAccess.Read(_log.Handle, header, 0) < HeaderSize || BinaryPrimitives.ReadInt64LittleEndian(header) != LogMark || BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8)) != _number) return -1;
        long end = HeaderSize;
        foreach (var bytes in Records(end, limit))
        {
            ReadRecord(bytes, root, (id, key, row) =>
            {
                var table = root.TableForWrite(id);
                if (row == null) table.Unload(key);
                else table.Load(row);
            });
            end += 8 + bytes.Length;
        }
        return end;
    }

    /// <summary>The complete records in a part of the log, without their length and checksum.</summary>
    private IEnumerable<byte[]> Records(long from, long to)
    {
        var buffer = new byte[(int)Math.Clamp(to - from, 8, 1 << 20)];
        var (start, count) = (0, 0);

        // Makes sure that so many bytes are in the buffer
        bool Have(int n)
        {
            if (count >= n) return true;
            if (n - count > to - from) return false;
            var target = n > buffer.Length ? new byte[n] : buffer;
            Buffer.BlockCopy(buffer, start, target, 0, count);
            (buffer, start) = (target, 0);
            while (count < n)
            {
                var got = RandomAccess.Read(_log.Handle, buffer.AsSpan(count, (int)Math.Min(buffer.Length - count, to - from)), from);
                if (got == 0) return false;
                count += got;
                from += got;
            }
            return true;
        }

        while (Have(8))
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(start));
            var sum = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(start + 4));
            if (size <= 0 || size > int.MaxValue - 64 || !Have(8 + size)) yield break;
            var bytes = buffer.AsSpan(start + 8, size).ToArray();
            if (Crc.Of(bytes) != sum) yield break;
            start += 8 + size;
            count -= 8 + size;
            yield return bytes;
        }
    }

    /// <summary>Gives each change in a record, with null for a deleted row, and sets the sequences.</summary>
    private void ReadRecord(byte[] bytes, Root root, Action<int, long, SqlValue[]?> change)
    {
        using var record = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
        for (var n = record.Read7BitEncodedInt(); n > 0; n--)
        {
            var table = record.Read7BitEncodedInt();
            if (record.ReadBoolean()) change(table, record.ReadInt64(), null);
            else
            {
                var row = root.Catalog.Dialect.MySql || root.Catalog.Dialect.Duck ? root.Table(table).Def.Own(ReadRow(record)) : root.Catalog.Dialect.Own(ReadRow(record));
                change(table, row[^1].Bits, row);
            }
        }
        var moved = record.Read7BitEncodedInt();
        if (moved == 0) return;
        var sequences = Sequences(root).ToDictionary(s => s.Key, s => s.State);
        for (; moved > 0; moved--)
        {
            var key = (record.ReadString(), record.ReadString());
            var (next, exhausted) = (record.ReadInt64(), record.ReadBoolean());
            sequences[key].Restore(next, exhausted);
            _sequences[key] = (next, exhausted);
        }
    }

    private Root ReadSnapshot()
    {
        using var file = Insist(() => new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16));
        _snapshotSize = file.Length;
        if (file.Length < 20) throw new FormatException("The file is too short.");
        // The checksum first, so that nothing below has to expect nonsense
        var (sum, rest) = (0u, file.Length - 4);
        var buffer = new byte[1 << 16];
        using (var crc = new Crc(file))
        {
            while (rest > 0) rest -= crc.Read(buffer, 0, (int)Math.Min(buffer.Length, rest)) is > 0 and var n ? n : throw new EndOfStreamException();
            sum = crc.Value;
        }
        file.ReadExactly(buffer, 0, 4);
        if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != sum) throw new FormatException("The checksum is wrong.");
        file.Position = 0;
        using var r = new BinaryReader(file, Encoding.UTF8, true);
        var mark = r.ReadInt64();
        if (mark is not (SnapshotMark or DialectMark)) throw new FormatException("The file has another format.");
        _number = r.ReadInt64();
        var dialect = mark == SnapshotMark ? Dialect.Iso : r.ReadString() is var name ? Dialect.Find(name) ?? throw new FormatException($"This version of DnPDB does not know the dialect {name}.") : null!;
        return ReadRoot(r, dialect);
    }

    // ---- Content

    private static void WriteRoot(BinaryWriter w, Root root)
    {
        var catalog = root.Catalog;
        // What only databases with a dialect have, so that files with ISO SQL stay as they were
        var more = catalog.Dialect != Dialect.Iso;
        var pg = catalog.Dialect.Postgres;
        var my = catalog.Dialect.MySql;
        var ora = catalog.Dialect.Oracle;
        var extra = my || ora;
        var duck = catalog.Dialect.Duck;
        var fire = catalog.Dialect.Firebird;
        Many(w, [.. catalog.Schemas.Where(s => s != catalog.Dialect.DefaultSchema)], w.Write);
        Many(w, [.. catalog.Sequences], s =>
        {
            w.Write(s.Schema);
            w.Write(s.Name);
            WriteType(w, s.Type);
            foreach (var n in new[] { s.Start, s.Increment, s.Min, s.Max }) w.Write(n);
            w.Write(s.Cycle);
            WriteState(w, s.State);
            if (!pg) return;
            w.Write(s.Owner != null);
            if (s.Owner is { } o) { w.Write(o.Table); w.Write(o.Column); }
        });
        Many(w, [.. catalog.Tables], t =>
        {
            w.Write7BitEncodedInt(t.Id);
            w.Write(t.Schema);
            w.Write(t.Name);
            Many(w, t.Columns, c =>
            {
                w.Write(c.Name);
                WriteType(w, c.Type);
                w.Write(c.Nullable);
                Text(w, c.Default);
                Text(w, c.Generated);
                if (more) Text(w, c.DefaultName);
                if (pg || fire) { Text(w, c.Domain); w.Write(c.Hidden); }
                if (fire) Text(w, c.Collation);
                if (duck) { w.Write(c.Hidden); Text(w, c.Comment); Text(w, c.Collation); }
                if (extra) { w.Write(c.Hidden); w.Write(c.Stored); Text(w, c.OnUpdate); Text(w, c.Comment); }
                if (ora) w.Write(c.Invisible);
                w.Write(c.Identity != null);
                if (c.Identity is not { } i) return;
                foreach (var n in new[] { i.Start, i.Increment, i.Min, i.Max }) w.Write(n);
                w.Write(i.Cycle);
                w.Write(i.Always);
                if (pg) Text(w, i.Sequence);
            });
            Many(w, t.Indexes, i =>
            {
                w.Write(i.Name);
                Many(w, i.Columns, w.Write7BitEncodedInt);
                foreach (var b in new[] { i.Unique, i.Constraint, i.Primary, i.NullsDistinct }) w.Write(b);
                if (more) Text(w, i.Filter);
                if (!pg && !extra && !fire) return;
                w.Write(i.Method);
                Many(w, i.Options ?? [], w.Write);
                Many(w, i.Include, w.Write7BitEncodedInt);
                w.Write(i.Deferrable);
                w.Write(i.Deferred);
            });
            Many(w, t.Checks, k => { w.Write(k.Name); w.Write(k.Sql); if (more) w.Write(k.Disabled); });
            Many(w, t.Foreign, f =>
            {
                w.Write(f.Name);
                Many(w, f.Columns, w.Write7BitEncodedInt);
                w.Write7BitEncodedInt(f.Target);
                Many(w, f.TargetColumns, w.Write7BitEncodedInt);
                w.Write((byte)f.OnDelete);
                w.Write((byte)f.OnUpdate);
                if (more) w.Write(f.Disabled);
                if (pg || ora) { w.Write(f.Deferrable); w.Write(f.Deferred); }
                if (!my) return;
                w.Write(f.Missing != null);
                if (f.Missing is { } gone) { w.Write(gone.Schema); w.Write(gone.Name); Many(w, gone.Columns, w.Write); }
            });
            if (duck) WriteTriggers(w, t.Triggers);
            if (pg) { Text(w, t.Materialized); WriteTriggers(w, t.Triggers); }
            if (extra) Text(w, t.Comment);
            if (fire) Text(w, t.OnCommit);
            if (ora) { Text(w, t.Materialized); Text(w, t.OnCommit); w.Write(t.ReadOnly); }
            if (my) { w.Write((byte)t.Collation); Many(w, t.Triggers, g => WriteProgram(w, g.Program!)); }
            var data = root.Table(t.Id);
            if (data.Identity != null) WriteState(w, data.Identity);
            w.Write(data.Rows.Count);
            var cursor = data.Rows.First();
            while (cursor.Next()) WriteRow(w, cursor.Value);
        });
        Many(w, [.. catalog.Views], v =>
        {
            w.Write(v.Schema);
            w.Write(v.Name);
            Many(w, v.Columns ?? [], w.Write);
            w.Write(v.Sql);
            if (pg) { Text(w, v.Path); WriteTriggers(w, v.Triggers); }
            if (ora) foreach (var x in new[] { v.Check, v.CheckName, v.Comment }) Text(w, x);
            if (fire) Text(w, v.Check);
        });
        if (more) Many(w, [.. catalog.Procedures], p => { w.Write(p.Schema); w.Write(p.Name); w.Write(p.Sql); });
        if (my) Many(w, [.. catalog.Programs], p => WriteProgram(w, p));
        if (ora) Many(w, [.. catalog.Synonyms], y => { w.Write(y.Schema); w.Write(y.Name); w.Write(y.Target); w.Write(y.TargetName); });
        if (ora || fire) Many(w, [.. catalog.Units], u =>
        {
            foreach (var x in new[] { u.Schema, u.Name, u.Kind, u.Sql }) w.Write(x);
            Text(w, u.On?.Schema);
            Text(w, u.On?.Name);
            w.Write(u.Disabled);
            w.Write(u.Number);
        });
        if (duck) Many(w, [.. "TVISNGYMF".SelectMany(catalog.Ducks)], Note);
        if (fire) Many(w, [.. "VGXLC".SelectMany(catalog.Ducks)], Note);
        if (fire) Many(w, [.. catalog.Domains], d => { Domain(d); Text(w, d.Charset); });
        if (!pg) return;
        Many(w, [.. catalog.AllRoutines], p => { w.Write(p.Schema); w.Write(p.Name); w.Write(p.Sql); w.Write(p.Path); });
        Many(w, [.. catalog.Enums], e => WriteEnum(w, e));
        Many(w, [.. catalog.Domains], Domain);

        void Note(DuckDef d) { w.Write(d.Schema); w.Write(d.Kind); w.Write(d.Name); w.Write(d.Sql); Text(w, d.Comment); w.Write(d.Made); }
        void Domain(DomainDef d)
        {
            w.Write(d.Schema);
            w.Write(d.Name);
            WriteType(w, d.Type);
            w.Write(d.NotNull);
            Text(w, d.Default);
            Many(w, d.Checks, k => { w.Write(k.Name); w.Write(k.Sql); });
        }
    }

    private static void WriteProgram(BinaryWriter w, ProgramDef p)
    {
        foreach (var s in new[] { p.Schema, p.Name, p.Sql, p.Mode, p.Comment, p.Access }) w.Write(s);
        w.Write((byte)p.Kind);
        w.Write(p.AsInvoker);
    }
    private static ProgramDef ReadProgram(BinaryReader r)
    {
        var (schema, name, sql, mode, comment, access) = (r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString());
        return new ProgramDef(schema, name, (char)r.ReadByte(), sql, mode) { Comment = comment, Access = access, AsInvoker = r.ReadBoolean() };
    }

    private static void WriteTriggers(BinaryWriter w, TriggerDef[] triggers) => Many(w, triggers, g =>
    {
        foreach (var s in new[] { g.Name, g.Schema, g.Function }) w.Write(s);
        w.Write((byte)g.Time);
        w.Write((byte)g.Events);
        foreach (var b in new[] { g.Row, g.Constraint, g.Deferrable, g.Deferred, g.Disabled }) w.Write(b);
        Many(w, g.Arguments, w.Write);
        Many(w, g.Columns, w.Write);
        foreach (var s in new[] { g.When, g.OldTable, g.NewTable }) Text(w, s);
    });
    private static TriggerDef[] ReadTriggers(BinaryReader r) => Many(r, () =>
    {
        var (name, schema, function) = (r.ReadString(), r.ReadString(), r.ReadString());
        var (time, events) = ((TriggerTime)r.ReadByte(), (TriggerEvent)r.ReadByte());
        return new TriggerDef(name, time, events, r.ReadBoolean(), schema, function)
        {
            Constraint = r.ReadBoolean(), Deferrable = r.ReadBoolean(), Deferred = r.ReadBoolean(), Disabled = r.ReadBoolean(),
            Arguments = Many(r, r.ReadString), Columns = Many(r, r.ReadString), When = Text(r), OldTable = Text(r), NewTable = Text(r)
        };
    });

    private static Root ReadRoot(BinaryReader r, Dialect dialect)
    {
        var root = Root.Empty(dialect);
        var catalog = root.Catalog;
        var more = dialect != Dialect.Iso;
        var pg = dialect.Postgres;
        var my = dialect.MySql;
        var ora = dialect.Oracle;
        var extra = my || ora;
        var duck = dialect.Duck;
        var fire = dialect.Firebird;
        foreach (var s in Many(r, r.ReadString)) catalog = catalog.WithSchema(s);
        foreach (var s in Many(r, () => new SequenceDef(r.ReadString(), r.ReadString(), ReadType(r), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadBoolean(), ReadState(r)) { Owner = pg && r.ReadBoolean() ? (r.ReadInt32(), r.ReadString()) : null })) catalog = catalog.With(s.Schema, catalog.SequenceName(s.Name), s);
        root = root.WithCatalog(catalog);
        for (var n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            var t = new TableDef(r.Read7BitEncodedInt(), r.ReadString(), r.ReadString(), Many(r, () => new ColumnDef(r.ReadString(), ReadType(r))
            {
                Nullable = r.ReadBoolean(), Default = Text(r), Generated = Text(r), DefaultName = more ? Text(r) : null, Domain = pg || fire ? Text(r) : null, Hidden = (pg || extra || duck || fire) && r.ReadBoolean(),
                Stored = extra && r.ReadBoolean(), OnUpdate = extra ? Text(r) : null, Comment = extra || duck ? Text(r) : null, Collation = duck || fire ? Text(r) : null, Invisible = ora && r.ReadBoolean(),
                Identity = r.ReadBoolean() ? new IdentityDef(r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadBoolean(), r.ReadBoolean()) { Sequence = pg ? Text(r) : null } : null
            }))
            {
                Dialect = dialect,
                Indexes = Many(r, () => new IndexDef(r.ReadString(), Many(r, r.Read7BitEncodedInt), r.ReadBoolean()) { Constraint = r.ReadBoolean(), Primary = r.ReadBoolean(), NullsDistinct = r.ReadBoolean(), Filter = more ? Text(r) : null } is var i && (pg || extra || fire) ? i with { Method = r.ReadString(), Options = Many(r, r.ReadString) is { Length: > 0 } o ? o : null, Include = Many(r, r.Read7BitEncodedInt), Deferrable = r.ReadBoolean(), Deferred = r.ReadBoolean() } : i),
                Checks = Many(r, () => new CheckDef(r.ReadString(), r.ReadString()) { Disabled = more && r.ReadBoolean() }),
                Foreign = Many(r, () => new ForeignDef(r.ReadString(), Many(r, r.Read7BitEncodedInt), r.Read7BitEncodedInt(), Many(r, r.Read7BitEncodedInt), (RefAction)r.ReadByte(), (RefAction)r.ReadByte()) { Disabled = more && r.ReadBoolean(), Deferrable = (pg || ora) && r.ReadBoolean(), Deferred = (pg || ora) && r.ReadBoolean(), Missing = my && r.ReadBoolean() ? new MissingTable(r.ReadString(), r.ReadString(), Many(r, r.ReadString)) : null }),
                Materialized = pg ? Text(r) : null, Triggers = pg || duck ? ReadTriggers(r) : [], Comment = extra ? Text(r) : null, Collation = my ? (Variant)r.ReadByte() : Variant.None
            };
            if (my) t = t with { Triggers = Many(r, () => ReadProgram(r).AsTrigger()) };
            if (ora) t = t with { Materialized = Text(r), OnCommit = Text(r), ReadOnly = r.ReadBoolean() };
            if (fire) t = t with { OnCommit = Text(r) };
            t = t with { RowIdColumn = TableDef.ChooseRowId(t.Columns, t.Indexes) };
            var identity = t.IdentityColumn >= 0 ? ReadState(r) : null;
            root = root.WithTable(root.Catalog.With(t.Schema, t.Name, t), t, token =>
            {
                var data = new TableData(t, token, identity);
                for (var k = r.ReadInt32(); k > 0; k--) data.Load(t.Own(ReadRow(r)));
                return data;
            });
        }
        catalog = root.Catalog;
        foreach (var v in Many(r, () => new ViewDef(r.ReadString(), r.ReadString(), Many(r, r.ReadString), r.ReadString()) { Path = pg ? Text(r) : null, Triggers = pg ? ReadTriggers(r) : [], Check = ora || fire ? Text(r) : null, CheckName = ora ? Text(r) : null, Comment = ora ? Text(r) : null })) catalog = catalog.With(v.Schema, v.Name, v);
        if (more) foreach (var p in Many(r, () => new ProcedureDef(r.ReadString(), r.ReadString(), r.ReadString()))) catalog = catalog.With(p.Schema, p.Name, p);
        if (ora) foreach (var y in Many(r, () => new SynonymDef(r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString()))) catalog = catalog.With(y.Schema, y.Name, y);
        if (ora || fire) foreach (var u in Many(r, () =>
        {
            var u = new UnitDef(r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString());
            var (schema, name) = (Text(r), Text(r));
            return u with { IsFb = fire, On = name == null ? null : (schema!, name), Disabled = r.ReadBoolean(), Number = r.ReadInt64() };
        })) catalog = catalog.With(u.Schema, u.OwnKey, u);
        if (my) foreach (var p in Many(r, () => ReadProgram(r))) catalog = catalog.With(p.Schema, ProgramDef.Key(p.Kind, p.Name), p);
        if (duck || fire) foreach (var d in Many(r, () => new DuckDef(r.ReadString(), r.ReadChar(), r.ReadString(), r.ReadString(), Text(r), r.ReadInt64()))) catalog = catalog.With(d.Schema, DuckDef.Key(d.Kind, d.Name), d);
        if (fire) foreach (var d in Many(r, () => new DomainDef(r.ReadString(), r.ReadString(), ReadType(r), r.ReadBoolean(), Text(r), Many(r, () => new CheckDef(r.ReadString(), r.ReadString()))) { Charset = Text(r) }))
                catalog = catalog.With(d.Schema, Catalog.TypeName(d.Name), d);
        if (pg)
        {
            foreach (var set in Many(r, () => new RoutineDef(r.ReadString(), r.ReadString(), r.ReadString()) { Path = r.ReadString() }).GroupBy(p => (p.Schema, p.Name)))
                catalog = catalog.With(set.Key.Schema, Catalog.RoutineName(set.Key.Name), new RoutineSet(set.Key.Schema, set.Key.Name, [.. set]));
            foreach (var e in Many(r, () => ReadEnum(r))) catalog = catalog.With(e.Schema, Catalog.TypeName(e.Name), e);
            foreach (var d in Many(r, () => new DomainDef(r.ReadString(), r.ReadString(), ReadType(r), r.ReadBoolean(), Text(r), Many(r, () => new CheckDef(r.ReadString(), r.ReadString())))))
                catalog = catalog.With(d.Schema, Catalog.TypeName(d.Name), d);
        }
        return root.WithCatalog(catalog);
    }

    private static void Many<T>(BinaryWriter w, IReadOnlyCollection<T> items, Action<T> one)
    {
        w.Write7BitEncodedInt(items.Count);
        foreach (var i in items) one(i);
    }

    private static T[] Many<T>(BinaryReader r, Func<T> one)
    {
        var items = new T[r.Read7BitEncodedInt()];
        for (var i = 0; i < items.Length; i++) items[i] = one();
        return items;
    }

    private static void Text(BinaryWriter w, string? s)
    {
        w.Write(s != null);
        if (s != null) w.Write(s);
    }

    private static string? Text(BinaryReader r) => r.ReadBoolean() ? r.ReadString() : null;

    private static void WriteState(BinaryWriter w, SequenceState s)
    {
        w.Write(s.Next);
        w.Write(s.Exhausted);
    }

    private static SequenceState ReadState(BinaryReader r)
    {
        var s = new SequenceState(0);
        s.Restore(r.ReadInt64(), r.ReadBoolean());
        return s;
    }

    internal static void WriteType(BinaryWriter w, SqlType t)
    {
        w.Write((byte)t.Code);
        w.Write(t.Length);
        w.Write((byte)t.Scale);
        w.Write(t.IsInterval ? (byte)t.From : (byte)t.Variant);
        w.Write((byte)t.To);
        if (t.Code == SqlTypeCode.Array)
        {
            if (DuckDbText.IsNested(t)) Many(w, t.Fields!, f => { w.Write(f.Name); WriteType(w, f.Type); });
            else WriteType(w, t.Element!);
        }
        if (t.Code != SqlTypeCode.Enum) return;
        w.Write(t.Enum != null);
        if (t.Enum is { } e) WriteEnum(w, e);
    }

    internal static SqlType ReadType(BinaryReader r)
    {
        var t = new SqlType((SqlTypeCode)r.ReadByte(), r.ReadInt32(), r.ReadByte());
        byte from = r.ReadByte(), to = r.ReadByte();
        if (t.Code == SqlTypeCode.Array)
        {
            if (!DuckDbText.IsNested(t with { Variant = (Variant)from })) return t with { Element = ReadType(r) };
            var nested = new SqlType(SqlTypeCode.Array) { Variant = (Variant)from, Fields = Many(r, () => new Col(r.ReadString(), ReadType(r))) };
            return DuckDbText.WithFields(nested, nested.Fields.Select(f => f.Type));
        }
        if (t.Code == SqlTypeCode.Enum) return t with { Variant = (Variant)from, Enum = r.ReadBoolean() ? ReadEnum(r) : null };
        return t.IsInterval ? t with { From = (IntervalField)from, To = (IntervalField)to } : from == 0 ? t : t with { Variant = (Variant)from, Scale = from == (byte)Variant.Number ? (sbyte)t.Scale : t.Scale };
    }

    private static void WriteEnum(BinaryWriter w, EnumDef e)
    {
        w.Write(e.Schema);
        w.Write(e.Name);
        Many(w, e.Values, v => { w.Write(v.Label); w.Write(v.Order); });
    }

    private static EnumDef ReadEnum(BinaryReader r) => new(r.ReadString(), r.ReadString(), Many(r, () => (r.ReadString(), r.ReadInt64())));

    internal static void WriteRow(BinaryWriter w, SqlValue[] row)
    {
        w.Write7BitEncodedInt(row.Length);
        foreach (var v in row)
        {
            w.Write((byte)v.Kind);
            switch (v.Kind)
            {
                case Kind.Null: break;
                case Kind.String or Kind.Json: w.Write(v.AsString); break;
                case Kind.Binary: w.Write7BitEncodedInt(v.AsBytes.Length); w.Write((ReadOnlySpan<byte>)v.AsBytes); break;
                case Kind.Uuid: w.Write(v.AsGuid.ToByteArray()); break;
                case Kind.Decimal: w.Write(v.AsDecimal); break;
                case Kind.TimestampTz: w.Write(v.Bits); w.Write((short)v.OffsetMinutes); break;
                case Kind.Interval: w.Write(v.IntervalMonths); w.Write(v.IntervalDays); w.Write(v.Bits); break;
                case Kind.Array: WriteRow(w, v.AsArray); break;
                case Kind.Enum: w.Write(v.Bits); w.Write(v.AsString); break;
                default: w.Write7BitEncodedInt64(v.Bits); break;
            }
        }
    }

    internal static SqlValue[] ReadRow(BinaryReader r)
    {
        var row = new SqlValue[r.Read7BitEncodedInt()];
        for (var i = 0; i < row.Length; i++)
        {
            var kind = (Kind)r.ReadByte();
            row[i] = kind switch
            {
                Kind.Null => SqlValue.Null,
                Kind.String => SqlValue.Str(r.ReadString()),
                Kind.Json => SqlValue.Json(r.ReadString()),
                Kind.Binary => SqlValue.Bytes(r.ReadBytes(r.Read7BitEncodedInt())),
                Kind.Uuid => SqlValue.Uuid(new Guid(r.ReadBytes(16))),
                Kind.Decimal => SqlValue.Dec(r.ReadDecimal()),
                Kind.TimestampTz => SqlValue.TimestampTz(r.ReadInt64(), r.ReadInt16()),
                Kind.Boolean => SqlValue.Bool(r.Read7BitEncodedInt64() != 0),
                Kind.Integer => SqlValue.Int(r.Read7BitEncodedInt64()),
                Kind.Double => SqlValue.Dbl(BitConverter.Int64BitsToDouble(r.Read7BitEncodedInt64())),
                Kind.Date => SqlValue.Date(DateOnly.FromDayNumber((int)r.Read7BitEncodedInt64())),
                Kind.Time => SqlValue.Time(r.Read7BitEncodedInt64()),
                Kind.Timestamp => SqlValue.Timestamp(r.Read7BitEncodedInt64()),
                Kind.IntervalYM => SqlValue.Months(r.Read7BitEncodedInt64()),
                Kind.IntervalDT => SqlValue.Span(r.Read7BitEncodedInt64()),
                Kind.Interval => SqlValue.Interval(r.ReadInt32(), r.ReadInt32(), r.ReadInt64()),
                Kind.Array => SqlValue.Array(ReadRow(r)),
                Kind.Enum => SqlValue.Enum(r.ReadInt64(), r.ReadString()),
                _ => throw new FormatException("Unknown kind of value.")
            };
        }
        return row;
    }

    // ---- Closing

    /// <summary>Closes the files. The last process first moves the log into the snapshot, so that one file has everything.</summary>
    public void Finish(Root root)
    {
        try
        {
            EnterGate();
            // Opening and closing need the gate, so nobody can come in between
            _shared.Unlock();
            if (!_shared.TryLock()) return;
            var whole = false;
            try
            {
                root = _board.Busy ? Recover() : Follow(root);
                if (_end > HeaderSize) Checkpoint(root, true, true);
                whole = !_board.Busy;
            }
            // The log still has what the snapshot lacks
            catch (Exception ex) when (ex is DnpDbException or IOException or UnauthorizedAccessException or FormatException) { }
            CloseFiles();
            if (whole) File.Delete(LogPath);
            File.Delete(_path + ".shared");
            File.Delete(_path + ".lock");
        }
        catch (Exception ex) when (ex is DnpDbException or IOException or UnauthorizedAccessException) { }
        finally { Dispose(); }
    }

    private void CloseFiles()
    {
        _board.Dispose();
        _shared.Dispose();
        _log.Dispose();
    }

    public void Dispose()
    {
        CloseFiles();
        _gate.Dispose();
    }

    /// <summary>Deletes the files, unless another process has them open.</summary>
    public static bool Delete(string path)
    {
        using var gate = TakeGate(path);
        using (var shared = SharedFile.Open(path + ".shared"))
            if (!shared.TryLock()) return false;
        foreach (var end in new[] { "", ".log", ".tmp", ".shared", ".lock" }) Insist(() => File.Delete(path + end));
        return true;
    }

    /// <summary>CRC-32 of what passes through.</summary>
    private sealed class Crc(Stream inner) : Stream
    {
        private static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(i =>
        {
            var c = (uint)i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            return c;
        })];

        private uint _c = uint.MaxValue;
        public uint Value => ~_c;

        private static uint Add(uint c, ReadOnlySpan<byte> data)
        {
            foreach (var b in data) c = Table[(byte)(c ^ b)] ^ c >> 8;
            return c;
        }

        public static uint Of(ReadOnlySpan<byte> data) => ~Add(uint.MaxValue, data);

        public override void Write(ReadOnlySpan<byte> data) { _c = Add(_c, data); inner.Write(data); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var n = inner.Read(buffer);
            _c = Add(_c, buffer[..n]);
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override void Flush() => inner.Flush();
        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
