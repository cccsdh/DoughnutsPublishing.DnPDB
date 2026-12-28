using System.Buffers.Binary;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// A database file, which is a snapshot of everything, and next to it a log with the changes since. Both have the same number;
/// a log with another number belongs to an older snapshot and is ignored.
/// </summary>
internal sealed class Store : IDisposable
{
    private const long SnapshotMark = 0x3130_4244_506E_44; // DnPDB01
    private const long LogMark = 0x3130_474F_4C6E_44;
    private const int HeaderSize = 16;
    private const long SmallLog = 4 * 1024 * 1024;

    private readonly string _path;
    private readonly bool _sync;
    private readonly FileStream _log;
    private long _number, _end, _snapshotSize;
    private readonly Dictionary<(string, string), (long, bool)> _sequences = [];
    private bool _failed;

    private string LogPath => _path + ".log";

    private Store(string path, bool sync, FileStream log) => (_path, _sync, _log) = (path, sync, log);

    public static (Store, Root) Open(string path, bool create, bool sync)
    {
        if (!create && !File.Exists(path)) throw Err.Make("08001", $"There is no database file {path}, and Create=false.");
        FileStream log;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Holding the log open keeps other processes out
            log = new FileStream(path + ".log", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new DnpDbException("08001", $"Cannot open {path}. Another process may be using it. {ex.Message}", -1, ex); }
        var store = new Store(path, sync, log);
        try
        {
            Root root;
            if (File.Exists(path))
            {
                root = store.ReadSnapshot();
                var end = store.Replay(root);
                store.BuildIndexes(root);
                if (end < 0) store.StartLog();
                else { store._end = end; log.SetLength(end); }
                store.Remember(root);
            }
            else
            {
                root = Root.Empty;
                store.Checkpoint(root);
            }
            return (store, root);
        }
        catch (Exception ex)
        {
            log.Dispose();
            if (ex is EndOfStreamException or IOException or ArgumentException or OverflowException or FormatException) throw new DnpDbException("XX001", $"{path} is damaged or not a DnPDB file. {ex.Message}", -1, ex);
            throw;
        }
    }

    private void BuildIndexes(Root root) { foreach (var t in root.Catalog.Tables) root.TableForWrite(t.Id).BuildIndexes(); }

    // ---- Commits

    /// <summary>Makes a commit permanent. When this returns, the changes survive the end of the process.</summary>
    public void Commit(Root root, List<(int Table, SqlValue[] Row, bool Deleted)> changes, bool definitions)
    {
        if (_failed) throw Err.Make("58030", $"An earlier write to {_path} failed. Close the database and open it again.");
        if (definitions || _end > Math.Max(SmallLog, _snapshotSize)) { Checkpoint(root); return; }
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
            var moved = Sequences(root).Where(s => !_sequences.TryGetValue(s.Key, out var known) || known != (s.State.Next, s.State.Exhausted)).ToList();
            if (changes.Count == 0 && moved.Count == 0) return;
            w.Write7BitEncodedInt(moved.Count);
            foreach (var (key, state) in moved)
            {
                w.Write(key.Item1);
                w.Write(key.Item2);
                w.Write(state.Next);
                w.Write(state.Exhausted);
                _sequences[key] = (state.Next, state.Exhausted);
            }
        }
        var bytes = body.GetBuffer().AsSpan(0, (int)body.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], Crc.Of(bytes[8..]));
        try
        {
            _log.Position = _end;
            _log.Write(bytes);
            _log.Flush(_sync);
            _end += bytes.Length;
        }
        catch (IOException ex)
        {
            // What was written of the record must not count
            try { _log.SetLength(_end); }
            catch (IOException) { _failed = true; }
            throw new DnpDbException("58030", $"Cannot write to {LogPath}: {ex.Message}", -1, ex);
        }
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
    public void Checkpoint(Root root)
    {
        var temporary = _path + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                using (var crc = new Crc(file))
                using (var w = new BinaryWriter(crc, Encoding.UTF8, true))
                {
                    w.Write(SnapshotMark);
                    w.Write(_number + 1);
                    WriteRoot(w, root);
                    w.Flush();
                    Span<byte> sum = stackalloc byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(sum, crc.Value);
                    file.Write(sum);
                }
                file.Flush(true);
                _snapshotSize = file.Length;
            }
            File.Move(temporary, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new DnpDbException("58030", $"Cannot write {_path}: {ex.Message}", -1, ex); }
        _number++;
        try { StartLog(); }
        catch (IOException) { _failed = true; }
        Remember(root);
    }

    private void StartLog()
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        BinaryPrimitives.WriteInt64LittleEndian(header, LogMark);
        BinaryPrimitives.WriteInt64LittleEndian(header[8..], _number);
        _log.SetLength(0);
        _log.Position = 0;
        _log.Write(header);
        _log.Flush(_sync);
        _end = HeaderSize;
    }

    // ---- Opening

    /// <returns>Where the last complete record ends, or -1 if the log does not belong to the snapshot.</returns>
    private long Replay(Root root)
    {
        _log.Position = 0;
        using var r = new BinaryReader(new BufferedStream(_log, 1 << 16), Encoding.UTF8, true);
        if (_log.Length < HeaderSize || r.ReadInt64() != LogMark || r.ReadInt64() != _number) return -1;
        long end = HeaderSize;
        var sequences = Sequences(root).ToDictionary(s => s.Key, s => s.State);
        while (end + 8 <= _log.Length)
        {
            var size = r.ReadInt32();
            var sum = r.ReadUInt32();
            if (size <= 0 || size > _log.Length - end - 8) break;
            var bytes = r.ReadBytes(size);
            if (bytes.Length != size || Crc.Of(bytes) != sum) break;
            using var record = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            for (var n = record.Read7BitEncodedInt(); n > 0; n--)
            {
                var table = root.TableForWrite(record.Read7BitEncodedInt());
                if (record.ReadBoolean()) table.Unload(record.ReadInt64());
                else table.Load(ReadRow(record));
            }
            for (var n = record.Read7BitEncodedInt(); n > 0; n--)
            {
                var state = sequences[(record.ReadString(), record.ReadString())];
                state.Restore(record.ReadInt64(), record.ReadBoolean());
            }
            end += 8 + size;
        }
        return end;
    }

    private Root ReadSnapshot()
    {
        using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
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
        if (r.ReadInt64() != SnapshotMark) throw new FormatException("The file has another format.");
        _number = r.ReadInt64();
        return ReadRoot(r);
    }

    // ---- Content

    private static void WriteRoot(BinaryWriter w, Root root)
    {
        var catalog = root.Catalog;
        Many(w, [.. catalog.Schemas.Where(s => s != Catalog.DefaultSchema)], w.Write);
        Many(w, [.. catalog.Sequences], s =>
        {
            w.Write(s.Schema);
            w.Write(s.Name);
            WriteType(w, s.Type);
            foreach (var n in new[] { s.Start, s.Increment, s.Min, s.Max }) w.Write(n);
            w.Write(s.Cycle);
            WriteState(w, s.State);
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
                w.Write(c.Identity != null);
                if (c.Identity is not { } i) return;
                foreach (var n in new[] { i.Start, i.Increment, i.Min, i.Max }) w.Write(n);
                w.Write(i.Cycle);
                w.Write(i.Always);
            });
            Many(w, t.Indexes, i =>
            {
                w.Write(i.Name);
                Many(w, i.Columns, w.Write7BitEncodedInt);
                foreach (var b in new[] { i.Unique, i.Constraint, i.Primary, i.NullsDistinct }) w.Write(b);
            });
            Many(w, t.Checks, k => { w.Write(k.Name); w.Write(k.Sql); });
            Many(w, t.Foreign, f =>
            {
                w.Write(f.Name);
                Many(w, f.Columns, w.Write7BitEncodedInt);
                w.Write7BitEncodedInt(f.Target);
                Many(w, f.TargetColumns, w.Write7BitEncodedInt);
                w.Write((byte)f.OnDelete);
                w.Write((byte)f.OnUpdate);
            });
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
        });
    }

    private static Root ReadRoot(BinaryReader r)
    {
        var root = Root.Empty;
        var catalog = root.Catalog;
        foreach (var s in Many(r, r.ReadString)) catalog = catalog.WithSchema(s);
        foreach (var s in Many(r, () => new SequenceDef(r.ReadString(), r.ReadString(), ReadType(r), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadBoolean(), ReadState(r)))) catalog = catalog.With(s.Schema, s.Name, s);
        root = root.WithCatalog(catalog);
        for (var n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            var t = new TableDef(r.Read7BitEncodedInt(), r.ReadString(), r.ReadString(), Many(r, () => new ColumnDef(r.ReadString(), ReadType(r))
            {
                Nullable = r.ReadBoolean(), Default = Text(r), Generated = Text(r),
                Identity = r.ReadBoolean() ? new IdentityDef(r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadBoolean(), r.ReadBoolean()) : null
            }))
            {
                Indexes = Many(r, () => new IndexDef(r.ReadString(), Many(r, r.Read7BitEncodedInt), r.ReadBoolean()) { Constraint = r.ReadBoolean(), Primary = r.ReadBoolean(), NullsDistinct = r.ReadBoolean() }),
                Checks = Many(r, () => new CheckDef(r.ReadString(), r.ReadString())),
                Foreign = Many(r, () => new ForeignDef(r.ReadString(), Many(r, r.Read7BitEncodedInt), r.Read7BitEncodedInt(), Many(r, r.Read7BitEncodedInt), (RefAction)r.ReadByte(), (RefAction)r.ReadByte()))
            };
            t = t with { RowIdColumn = TableDef.ChooseRowId(t.Columns, t.Indexes) };
            var identity = t.IdentityColumn >= 0 ? ReadState(r) : null;
            root = root.WithTable(root.Catalog.With(t.Schema, t.Name, t), t, token =>
            {
                var data = new TableData(t, token, identity);
                for (var k = r.ReadInt32(); k > 0; k--) data.Load(ReadRow(r));
                return data;
            });
        }
        catalog = root.Catalog;
        foreach (var v in Many(r, () => new ViewDef(r.ReadString(), r.ReadString(), Many(r, r.ReadString), r.ReadString()))) catalog = catalog.With(v.Schema, v.Name, v);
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
        w.Write((byte)t.From);
        w.Write((byte)t.To);
    }

    internal static SqlType ReadType(BinaryReader r) => new((SqlTypeCode)r.ReadByte(), r.ReadInt32(), r.ReadByte(), (IntervalField)r.ReadByte(), (IntervalField)r.ReadByte());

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
                _ => throw new FormatException("Unknown kind of value.")
            };
        }
        return row;
    }

    /// <summary>Closes the files, after moving the log into the snapshot, so that one file has everything.</summary>
    public void Finish(Root root)
    {
        try
        {
            if (_end > HeaderSize) Checkpoint(root);
            Dispose();
            if (!_failed) File.Delete(LogPath);
        }
        // The log still has what the snapshot lacks
        catch (Exception ex) when (ex is DnpDbException or IOException or UnauthorizedAccessException) { Dispose(); }
    }

    public void Dispose() => _log.Dispose();

    public static void Delete(string path)
    {
        File.Delete(path);
        File.Delete(path + ".log");
        File.Delete(path + ".tmp");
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
