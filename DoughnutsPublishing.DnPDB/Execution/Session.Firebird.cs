namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a session of Firebird does differently: its numbers for errors, and what it makes of values from .NET.</summary>
internal sealed partial class Session
{
    private StatementResult ExecuteFb(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        (values, types) = KnownFb(values, types);
        var defines = s.Writes && s is not (QueryStatement or ChangeStatement or CallRoutineStatement);
        try
        {
            if (s is TransactionStatement t)
            {
                switch (t.Action)
                {
                    case TxAction.Begin:
                        if (_tx != null) throw Err.Make("25001", "A transaction is active already.").As(335544569);
                        Begin(t.Isolation);
                        _tx!.ReadOnly = t.ReadOnly;
                        return new StatementResult(0);
                    case TxAction.Commit or TxAction.Rollback when _tx == null: return new StatementResult(0);
                    case TxAction.Commit or TxAction.Rollback when t.Chain:
                        var (level, only) = (_tx.Level, _tx.ReadOnly);
                        if (t.Action == TxAction.Commit) Commit(); else Rollback();
                        Begin(level);
                        _tx!.ReadOnly = only;
                        return new StatementResult(0);
                }
            }
            if (_temporary != null || Current.Catalog.HasSessionTables) _temporary = Ddl.SessionTables(Current, _temporary);
            var r = _tx == null && HasOnTransaction && s is not (TransactionStatement or NoStatement or SetStatement) ? Enclosed(s, values, types, deadline, cancel) : Execute(s, values, types, deadline, cancel);
            // The provider counts 0 rows for what changes none
            return r.Cols == null ? r.Affected < 0 ? new StatementResult(0) { Messages = r.Messages } : r : new StatementResult(r.Affected, r.Cols, new StatedRows(r), r.Extend, r.Watch) { Messages = r.Messages };
        }
        catch (DnpDbException ex) { throw FirebirdErrors.Shown(FirebirdErrors.Translated(ex, defines)); }
    }

    // Values of .NET as Firebird has them: times have four decimals, and a Guid is 16 bytes
    private static (SqlValue[], SqlType[]) KnownFb(SqlValue[] values, SqlType[] types)
    {
        for (var i = 0; i < types.Length; i++)
        {
            var (v, t) = (values[i], types[i]);
            switch (t.Code)
            {
                case SqlTypeCode.Uuid: (v, t) = (v.IsNull ? v : SqlValue.Bytes(v.AsGuid.ToByteArray(true)), new SqlType(SqlTypeCode.Binary, 16)); break;
                case SqlTypeCode.Numeric when t.Variant == Variant.None && t.Length < 0: t = v.IsNull ? SqlType.DecFloat : FirebirdText.Exact(FirebirdText.Holds(v.AsDecimal, FirebirdText.Exact(2, v.AsDecimal.Scale, 1)) ? 2 : 3, v.AsDecimal.Scale); break;
                case SqlTypeCode.TinyInt: t = SqlType.SmallInt; break;
                case SqlTypeCode.Time when t.Scale != 4: (v, t) = (v.IsNull ? v : SqlValue.Time(v.Bits - v.Bits % FirebirdText.Tick), FirebirdText.Time); break;
                case SqlTypeCode.IntervalDT: (v, t) = (v.IsNull ? v : SqlValue.Time(v.Bits is >= 0 and < TimeSpan.TicksPerDay ? v.Bits - v.Bits % FirebirdText.Tick : throw Err.Make("22008", "A TIME is less than a day.").As(335544810)), FirebirdText.Time); break;
                case SqlTypeCode.Timestamp when t.Scale != 4: (v, t) = (v.IsNull ? v : SqlValue.Timestamp(v.Bits - v.Bits % FirebirdText.Tick), FirebirdText.Timestamp); break;
                case SqlTypeCode.TimestampTz when t.Scale != 4: (v, t) = (v.IsNull ? v : SqlValue.TimestampTz(v.Bits - v.Bits % FirebirdText.Tick, v.OffsetMinutes), FirebirdText.TimestampTz); break;
                case SqlTypeCode.Json: (v, t) = (v.IsNull ? v : SqlValue.Str(v.AsString), SqlType.VarChar); break;
                default: continue;
            }
            // What was given stays as it was, for when the statement runs again
            if (ReferenceEquals(t, types[i])) continue;
            (values, types) = ((SqlValue[])values.Clone(), (SqlType[])types.Clone());
            (values[i], types[i]) = (v, t);
        }
        return (values, types);
    }

    /// <summary>Gives errors that come while rows are read the numbers of Firebird, too.</summary>
    private sealed class StatedRows(StatementResult rows) : IEnumerator<SqlValue[]>
    {
        public SqlValue[] Current { get; private set; } = [];
        object System.Collections.IEnumerator.Current => Current;
        public void Reset() => throw new NotSupportedException();
        public void Dispose() => rows.Dispose();

        public bool MoveNext()
        {
            try
            {
                if (rows.Next() is not { } row) return false;
                Current = row;
                return true;
            }
            catch (DnpDbException ex) { throw FirebirdErrors.Shown(FirebirdErrors.Translated(ex)); }
        }
    }
}

internal sealed partial class Session
{
    private Dictionary<string, string>? _ofSession, _ofTransaction;
    private object? _whose;

    /// <summary>RDB$SET_CONTEXT; whether the variable was there before. Those of a transaction go away with it.</summary>
    public bool SetContext(string space, string name, string? value)
    {
        var all = ContextOf(space) ?? throw Err.Make("HY000", $"Invalid namespace name '{space}' passed to RDB$SET_CONTEXT").As(335544844);
        var had = all.Remove(name);
        if (value != null) all[name] = value;
        return had;
    }

    public string? GetContext(string space, string name) => space == "DDL_TRIGGER"
        ? (_defining ?? throw Err.Make("42000", "Invalid usage of context namespace DDL_TRIGGER").As(335545009)).GetValueOrDefault(name)
        : ContextOf(space)?.GetValueOrDefault(name);

    private Dictionary<string, string>? ContextOf(string space)
    {
        if (space == "USER_SESSION") return _ofSession ??= [];
        if (space != "USER_TRANSACTION") return null;
        if (!ReferenceEquals(_whose, _tx)) (_whose, _ofTransaction) = (_tx, []);
        return _ofTransaction ??= [];
    }
}
