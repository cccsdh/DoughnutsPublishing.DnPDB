using System.Collections;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

/// <summary>The rows of a command. They show the data as it was when the statement started, whatever is written meanwhile.</summary>
public sealed class DnpDbDataReader : DbDataReader, IDbColumnSchemaGenerator
{
    private readonly DnpDbCommand _command;
    private readonly DnpDbConnection _connection;
    private readonly Script _script;
    private readonly SqlValue[] _values;
    private readonly SqlType[] _types;
    private readonly CommandBehavior _behavior;
    private readonly int _timeout;
    private readonly CancellationTokenSource _source;
    private readonly CancellationToken _outer;
    private int _next;
    private StatementResult? _result;
    // What follows in the same batch
    private Func<StatementResult?>? _more;
    private SqlValue[]? _row, _ahead;
    private bool _peeked, _hasRows, _closed, _failed, _took;
    private int _affected = -1;

    internal DnpDbDataReader(DnpDbCommand command, DnpDbConnection connection, Script script, SqlValue[] values, SqlType[] types, CommandBehavior behavior, int timeout,
        CancellationTokenSource source, CancellationToken outer)
    {
        (_command, _connection, _script, _values, _types, _behavior, _timeout, _source, _outer) = (command, connection, script, values, types, behavior, timeout, source, outer);
        connection.Track(this);
    }

    // ---- Statements

    private long Deadline => _timeout == 0 ? 0 : Environment.TickCount64 + _timeout * 1000L;

    /// <summary>Runs statements up to and including the next with rows.</summary>
    internal bool Advance()
    {
        Leave();
        while (true)
        {
            if (_more != null ? Run(-1) : _next < _script.Statements.Count && Run(_next++)) return true;
            if (_more == null && _next >= _script.Statements.Count) return false;
        }
    }

    internal async Task<bool> AdvanceAsync()
    {
        Leave();
        while (true)
        {
            if (_more != null) { if (Run(-1)) return true; continue; }
            if (_next >= _script.Statements.Count) return false;
            var index = _next++;
            try { await _connection.Require().PrepareAsync(_script, index, _values, _types, Deadline, _source.Token).ConfigureAwait(false); }
            catch (Exception ex) { throw Failed(ex); }
            if (Run(index)) return true;
        }
    }

    // A statement, or for -1 the next result of the last one
    private bool Run(int index)
    {
        try
        {
            var result = index < 0 ? _more!()! : _connection.Require().Execute(_script, index, _values, _types, Deadline, _source.Token);
            _more = result.More;
            foreach (var m in result.Messages) _connection.Tell(m);
            foreach (var (slot, value, type) in result.Outputs) _command.Take(_script, slot, value, type);
            if (result.Failure != null) throw result.Failure;
            if (result.Affected >= 0) _affected = Math.Max(_affected, 0) + result.Affected;
            if (result.Cols == null) return false;
            _result = result;
            // Errors in the first row belong to executing the command
            if (!_behavior.HasFlag(CommandBehavior.SchemaOnly)) _ahead = result.Next();
            _peeked = true;
            _hasRows = _ahead != null;
            if (_ahead != null && !_took && (_script.Dialect.Postgres || _script.Dialect.Firebird)) { _command.Take(_ahead, result.Cols); _took = true; }
            return true;
        }
        catch (Exception ex) { throw Failed(ex); }
    }

    private Exception Failed(Exception ex)
    {
        if (!_failed) Finish(ex);
        _failed = true;
        Close();
        if (ex is DnpDbException { SqlState: "57014" } or OperationCanceledException && _outer.IsCancellationRequested) return new OperationCanceledException(ex.Message, ex, _outer);
        return ex is DnpDbException e ? e.Locate(_command.CommandText) : ex;
    }

    // After most errors SQL Server goes on with the next statement
    private void Finish(Exception ex)
    {
        _failed = true;
        while (ex is DnpDbException { EndsBatch: false } && _script.Dialect.TSql && _next < _script.Statements.Count && _connection.Session is { Broken: false } session && !_source.IsCancellationRequested)
        {
            try
            {
                using var r = session.Execute(_script, _next++, _values, _types, Deadline, _source.Token);
                if (r.Cols != null) while (r.Next() != null) { }
            }
            catch (Exception next) { ex = next; }
        }
    }

    private void Leave()
    {
        if (_closed) throw new InvalidOperationException("The reader is closed.");
        _result?.Dispose();
        _result = null;
        _row = _ahead = null;
        _peeked = _hasRows = false;
    }

    public override bool NextResult() => Advance();
    public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => AdvanceAsync();

    public override bool Read()
    {
        if (_peeked)
        {
            _peeked = false;
            _row = _ahead;
            _ahead = null;
            return _row != null;
        }
        if (_closed) throw new InvalidOperationException("The reader is closed.");
        if (_result == null || _row == null) return false;
        try
        {
            if (_behavior.HasFlag(CommandBehavior.SingleRow)) { _row = null; return false; }
            _result.Extend(Deadline);
            return (_row = _result.Next()) != null;
        }
        catch (Exception ex) { throw Failed(ex); }
    }

    public override Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<bool>(cancellationToken);
        try { return Read() ? Yes : No; }
        catch (Exception ex) { return Task.FromException<bool>(ex); }
    }

    private static readonly Task<bool> Yes = Task.FromResult(true), No = Task.FromResult(false);

    public override int RecordsAffected => _affected;
    public override int Depth => 0;
    public override bool IsClosed => _closed;
    public override bool HasRows => _hasRows;
    public override int FieldCount => _result?.Cols!.Length ?? 0;

    // ---- Columns

    private Col[] Cols => _closed ? throw new InvalidOperationException("The reader is closed.") : _result?.Cols ?? throw new InvalidOperationException("The statement returned no rows.");
    private Col At(int ordinal) => (uint)ordinal < (uint)Cols.Length ? Cols[ordinal] : throw new IndexOutOfRangeException($"There is no column {ordinal}.");

    public override string GetName(int ordinal) => At(ordinal).Name;
    public override string GetDataTypeName(int ordinal) => NameOf(At(ordinal).Type);
    private string NameOf(SqlType t) => _script.Dialect.MySql ? MySqlText.NameOf(t) : _script.Dialect.Oracle ? OracleText.NameOf(t) : _script.Dialect.Duck ? DuckDbText.NameOf(t) : _script.Dialect.Firebird ? FirebirdText.NameOf(t) : t.ToString();
    public override Type GetFieldType(int ordinal) => _script.Dialect.Duck ? Clr.TypeOfDuck(At(ordinal).Type) : _script.Dialect.Firebird ? Clr.TypeOfFb(At(ordinal).Type) : Clr.TypeOf(At(ordinal).Type);

    public override int GetOrdinal(string name)
    {
        var cols = Cols;
        var i = Array.FindIndex(cols, c => c.Name == name);
        if (i < 0) i = Array.FindIndex(cols, c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? i : throw new IndexOutOfRangeException($"There is no column '{name}'.");
    }

    // ---- Values

    private ref readonly SqlValue Value(int ordinal)
    {
        var row = _row ?? throw new InvalidOperationException(_closed ? "The reader is closed." : "There is no row. Call Read first.");
        At(ordinal);
        return ref row[ordinal];
    }

    private ref readonly SqlValue NotNull(int ordinal)
    {
        ref readonly var v = ref Value(ordinal);
        if (v.IsNull) throw new InvalidCastException($"Column '{GetName(ordinal)}' is NULL.");
        return ref v;
    }

    public override bool IsDBNull(int ordinal) => Value(ordinal).IsNull;
    public override object GetValue(int ordinal) => _script.Dialect.Duck ? Clr.ToObjectDuck(Value(ordinal), Cols[ordinal].Type) : _script.Dialect.Firebird ? Clr.ToObjectFb(Value(ordinal), Cols[ordinal].Type) : Clr.ToObject(Value(ordinal), Cols[ordinal].Type);
    public override int GetValues(object[] values)
    {
        var n = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < n; i++) values[i] = GetValue(i);
        return n;
    }

    public override T GetFieldValue<T>(int ordinal)
    {
        ref readonly var v = ref Value(ordinal);
        if (v.IsNull)
        {
            if (typeof(T) == typeof(DBNull) || typeof(T) == typeof(object)) return (T)(object)DBNull.Value;
            if (default(T) is null && Nullable.GetUnderlyingType(typeof(T)) != null) return default!;
            throw new InvalidCastException($"Column '{GetName(ordinal)}' is NULL.");
        }
        // Without boxing
        if (typeof(T) == typeof(int) && v.Kind == Kind.Integer) return (T)(object)checked((int)v.Bits);
        if (typeof(T) == typeof(long) && v.Kind == Kind.Integer) return (T)(object)v.Bits;
        // In MySQL, conditions are numbers
        if (_script.Dialect.MySql && (typeof(T) == typeof(bool) || typeof(T) == typeof(bool?)) && v.Kind is Kind.Integer or Kind.Decimal) return (T)(object)(v.AsDecimal != 0);
        return (T)Clr.To(typeof(T), v, Cols[ordinal].Type);
    }

    public override bool GetBoolean(int ordinal) => NotNull(ordinal) is { Kind: Kind.Boolean } v ? v.IsTrue : GetFieldValue<bool>(ordinal);
    public override byte GetByte(int ordinal) => GetFieldValue<byte>(ordinal);
    public override short GetInt16(int ordinal) => NotNull(ordinal) is { Kind: Kind.Integer } v ? checked((short)v.Bits) : GetFieldValue<short>(ordinal);
    public override int GetInt32(int ordinal) => NotNull(ordinal) is { Kind: Kind.Integer } v ? checked((int)v.Bits) : GetFieldValue<int>(ordinal);
    public override long GetInt64(int ordinal) => NotNull(ordinal) is { Kind: Kind.Integer } v ? v.Bits : GetFieldValue<long>(ordinal);
    public override float GetFloat(int ordinal) => GetFieldValue<float>(ordinal);
    public override double GetDouble(int ordinal) => NotNull(ordinal) is { Kind: Kind.Double } v ? v.AsDouble : GetFieldValue<double>(ordinal);
    public override decimal GetDecimal(int ordinal) => NotNull(ordinal) is { Kind: Kind.Decimal } v ? v.AsDecimal : GetFieldValue<decimal>(ordinal);
    public override string GetString(int ordinal) => GetFieldValue<string>(ordinal);
    public override Guid GetGuid(int ordinal) => GetFieldValue<Guid>(ordinal);
    public override DateTime GetDateTime(int ordinal) => NotNull(ordinal) is { Kind: Kind.Timestamp } v ? new DateTime(v.Bits) : GetFieldValue<DateTime>(ordinal);
    public override char GetChar(int ordinal) => GetFieldValue<char>(ordinal);
    public override Stream GetStream(int ordinal) => GetFieldValue<Stream>(ordinal);
    public override TextReader GetTextReader(int ordinal) => GetFieldValue<TextReader>(ordinal);
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
        NotNull(ordinal) is { Kind: Kind.Binary } v ? Copy(v.AsBytes, dataOffset, buffer, bufferOffset, length) : throw new InvalidCastException("The column is not binary.");
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
        Copy(GetString(ordinal).ToCharArray(), dataOffset, buffer, bufferOffset, length);

    private static long Copy<T>(T[] data, long offset, T[]? buffer, int bufferOffset, int length)
    {
        if (buffer == null) return data.Length;
        var n = Math.Max(0, Math.Min(length, data.Length - offset));
        Array.Copy(data, offset, buffer, bufferOffset, n);
        return n;
    }

    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, false);

    // ---- Schema

    private sealed class Column : DbColumn
    {
        public Column(Col c, int ordinal, string type, Type clr)
        {
            ColumnName = c.Name;
            ColumnOrdinal = ordinal;
            AllowDBNull = c.Nullable;
            DataType = clr;
            DataTypeName = type;
            ColumnSize = (c.Type.IsString || c.Type.IsBinary) && c.Type.Length >= 0 ? c.Type.Length : null;
            NumericPrecision = c.Type.IsDecimal ? c.Type.Length >= 0 ? c.Type.Length : SqlType.MaxPrecision : null;
            NumericScale = c.Type.IsDecimal && c.Type.Length >= 0 ? c.Type.Scale : null;
            IsLong = c.Type.Code is SqlTypeCode.Clob or SqlTypeCode.Blob;
        }
    }

    public ReadOnlyCollection<DbColumn> GetColumnSchema() => new([.. Cols.Select((c, i) => (DbColumn)new Column(c, i, NameOf(c.Type), GetFieldType(i)))]);

    public override DataTable GetSchemaTable()
    {
        var t = new DataTable("SchemaTable");
        foreach (var (name, type) in new[]
        {
            ("ColumnName", typeof(string)), ("ColumnOrdinal", typeof(int)), ("ColumnSize", typeof(int)), ("NumericPrecision", typeof(short)), ("NumericScale", typeof(short)),
            ("DataType", typeof(Type)), ("DataTypeName", typeof(string)), ("AllowDBNull", typeof(bool)), ("IsLong", typeof(bool))
        }) t.Columns.Add(name, type);
        foreach (var c in GetColumnSchema())
            t.Rows.Add(c.ColumnName, c.ColumnOrdinal, c.ColumnSize ?? -1, (object?)c.NumericPrecision ?? DBNull.Value, (object?)c.NumericScale ?? DBNull.Value, c.DataType, c.DataTypeName, c.AllowDBNull, c.IsLong);
        return t;
    }

    // ---- End

    public override void Close()
    {
        if (_closed) return;
        // Statements after the last result that was read run too, as with other providers
        if (!_failed && !_source.IsCancellationRequested) while (Advance()) { }
        End();
        if (_behavior.HasFlag(CommandBehavior.CloseConnection)) _connection.Close();
    }

    /// <summary>For when the connection closes first.</summary>
    internal void Abandon() => End();

    private void End()
    {
        if (_closed) return;
        _closed = true;
        _result?.Dispose();
        _result = null;
        _row = null;
        _peeked = false;
        _connection.Forget(this);
        _source.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }
}
