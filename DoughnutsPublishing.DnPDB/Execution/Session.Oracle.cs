namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a session of Oracle does differently: definitions end the transaction, and ALTER SESSION sets how dates look.</summary>
internal sealed partial class Session
{
    public OracleNls Nls { get; private set; } = OracleNls.Usual;
    // What ALTER SESSION SET CONSTRAINTS says for every transaction
    private bool? _allDeferred;

    private StatementResult ExecuteOra(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        if (Array.Exists(types, t => t.Code is SqlTypeCode.Date or SqlTypeCode.Time or SqlTypeCode.Uuid)) (values, types) = Known(values, types);
        // What a program inside of it says comes at the end of it all
        if (_calls > 0) return RunStatement(s, values, types, deadline, cancel);
        _calls++;
        try { return Said(RunStatement(s, values, types, deadline, cancel)); }
        catch { _lines.Clear(); throw; }
        finally { _calls--; }
    }

    private StatementResult RunStatement(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        try
        {
            if (s is PsBlockStatement block) return RunOra(block, values, types, deadline, cancel);
            // Without a transaction there is no savepoint, and nothing to undo
            if (s is TransactionStatement { Action: TxAction.Commit or TxAction.Rollback } && _tx == null) return new StatementResult(-1);
            var defines = s.Writes && !s.Temporary && s is not (QueryStatement or ChangeStatement or CallRoutineStatement or NoStatement or CreateTableStatement { OwnSession: true });
            if (defines) Commit();
            if (_temporary != null || Current.Catalog.HasSessionTables) _temporary = Ddl.SessionTables(Current, _temporary);
            if (s is SetStatement { What: "CONSTRAINTS" }) { SetPg((SetStatement)s); return new StatementResult(-1); }
            var r = Execute(s, values, types, deadline, cancel);
            if (r.Cols != null && Array.Exists(r.Cols, k => k.Type.Shape != null || k.Type.Variant == Variant.Row)) { r.Dispose(); throw Err.Unsupported("A collection, object or cursor as a column of a result"); }
            if (s is ChangeStatement { ReturnsInto: { } into }) return Returned(r, into);
            return r.Cols == null ? r : new StatementResult(r.Affected, r.Cols, new NumberedRows(r), r.Extend, r.Watch) { Messages = r.Messages };
        }
        catch (DnpDbException ex) { throw OracleErrors.Translated(ex); }
    }

    // Types of .NET that Oracle does not have, as those that it has
    private static (SqlValue[], SqlType[]) Known(SqlValue[] values, SqlType[] types)
    {
        (values, types) = ((SqlValue[])values.Clone(), (SqlType[])types.Clone());
        for (var i = 0; i < types.Length; i++)
        {
            var (v, none) = (values[i], values[i].IsNull);
            switch (types[i].Code)
            {
                case SqlTypeCode.Date: (values[i], types[i]) = (none ? v : SqlValue.Timestamp(v.Bits * TimeSpan.TicksPerDay), SqlType.OracleDate); break;
                case SqlTypeCode.Time: (values[i], types[i]) = (none ? v : SqlValue.Span(v.Bits), SqlType.DayToSecond); break;
                case SqlTypeCode.Uuid: (values[i], types[i]) = (none ? v : SqlValue.Bytes(v.AsGuid.ToByteArray()), SqlType.VarBinary); break;
            }
        }
        return (values, types);
    }

    // Whether a constraint is checked at the end, which is when a statement commits by itself
    private bool WaitsForCommit(string name) => Current.Catalog.Tables.Any(t => Array.Exists(t.Foreign, f => f.Name == name && f.Deferrable && (_allDeferred ?? f.Deferred)) || Array.Exists(t.Indexes, i => i.Name == name && i.Deferrable && (_allDeferred ?? i.Deferred)));

    // What COMMIT still has to do: checks that waited, rows of temporary tables, and materialized views
    private void FinishOra()
    {
        try { while (_tx!.Checks.Count > 0) CheckDeferred(_ => true); }
        catch (DnpDbException ex) { Rollback(); throw Err.Make("40002", $"The transaction is rolled back: {ex.Message}").As(2091); }
        if (_temporary != null)
        {
            var root = Current.With(_temporary.Fork(null));
            EndTemporary(root);
            _temporary = root.Temporary;
        }
        if (_tx!.Work is { } work && work.Catalog.Refreshes) _tx.Work = new Ddl(Context(work, null, [], 0, default)).RefreshAll();
    }

    // RETURNING ... INTO: the values go to parameters, and the rows are only counted
    private static StatementResult Returned(StatementResult r, int[] into)
    {
        using (r)
        {
            SqlValue[]? first = null;
            var count = 0;
            for (; r.Next() is { } row; count++) first ??= row;
            return new StatementResult(count) { Messages = r.Messages, Outputs = [.. into.Select((p, i) => (p, first?[i] ?? SqlValue.Null, r.Cols![i].Type))] };
        }
    }

    /// <summary>Gives errors that come while rows are read the numbers of Oracle, too.</summary>
    private sealed class NumberedRows(StatementResult rows) : IEnumerator<SqlValue[]>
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
            catch (DnpDbException ex) { throw OracleErrors.Translated(ex); }
        }
    }

    // Those that change nothing here, with the only values that are true
    private static Dictionary<string, string[]> Settled => Settled_.All;
    private static class Settled_
    {
        public static readonly Dictionary<string, string[]> All = new()
        {
            ["NLS_LANGUAGE"] = ["AMERICAN", "ENGLISH"], ["NLS_TERRITORY"] = ["AMERICA"], ["NLS_DATE_LANGUAGE"] = ["AMERICAN", "ENGLISH"], ["NLS_CALENDAR"] = ["GREGORIAN"], ["NLS_NUMERIC_CHARACTERS"] = [".,", ". "],
            ["NLS_SORT"] = ["BINARY"], ["NLS_COMP"] = ["BINARY"], ["NLS_CURRENCY"] = ["$"], ["NLS_ISO_CURRENCY"] = ["AMERICA"], ["NLS_NCHAR_CONV_EXCP"] = ["FALSE", "TRUE"]
        };
    }
    // Those that say nothing about results
    private static HashSet<string> Ignored => Ignored_.All;
    private static class Ignored_
    {
        public static readonly HashSet<string> All =
        [
            "OPTIMIZER_MODE", "CURSOR_SHARING", "STATISTICS_LEVEL", "SQL_TRACE", "TRACEFILE_IDENTIFIER", "PLSQL_WARNINGS", "PLSQL_OPTIMIZE_LEVEL", "PLSQL_CODE_TYPE", "PLSQL_CCFLAGS", "DDL_LOCK_TIMEOUT", "WORKAREA_SIZE_POLICY",
            "SORT_AREA_SIZE", "HASH_AREA_SIZE", "SKIP_UNUSABLE_INDEXES", "OPTIMIZER_INDEX_COST_ADJ", "RECYCLEBIN", "MAX_DUMP_FILE_SIZE", "TIMED_STATISTICS", "CONTAINER", "NLS_LENGTH_SEMANTICS"
        ];
    }

    private void SetOra((string Name, string Value)[] all)
    {
        foreach (var (name, value) in all)
        {
            switch (name)
            {
                case "CONSTRAINTS" or "CONSTRAINT":
                    _allDeferred = value.ToUpperInvariant() switch { "DEFERRED" => true, "IMMEDIATE" => false, "DEFAULT" => null, _ => throw Err.Make("42601", "CONSTRAINTS can be IMMEDIATE, DEFERRED or DEFAULT.").As(2248) };
                    break;
                case "NLS_DATE_FORMAT": Nls = Nls with { Date = Tried(value, SqlType.OracleDate) }; break;
                case "NLS_TIMESTAMP_FORMAT": Nls = Nls with { Timestamp = Tried(value, SqlType.Timestamp) }; break;
                case "NLS_TIMESTAMP_TZ_FORMAT": Nls = Nls with { TimestampTz = Tried(value, SqlType.Timestamp) }; break;
                case "TIME_ZONE": Zone = value.ToUpperInvariant() is "LOCAL" or "DBTIMEZONE" ? TimeZoneInfo.Utc : Binder.Zone(value); break;
                case "CURRENT_SCHEMA": Schema = Current.Catalog.Schema(value) ?? throw Err.Make("3F000", $"The user {value} does not exist.").As(1435); break;
                case "ISOLATION_LEVEL":
                    _levelGiven = true;
                    _level = value.ToUpperInvariant() == "SERIALIZABLE" ? System.Data.IsolationLevel.Serializable : System.Data.IsolationLevel.ReadCommitted;
                    break;
                default:
                    if (Settled.TryGetValue(name, out var values))
                    {
                        if (!values.Contains(value.ToUpperInvariant())) throw Err.Unsupported($"{name} = '{value}'");
                    }
                    // NLS_LENGTH_SEMANTICS = CHAR would change what VARCHAR2(10) is
                    else if (!Ignored.Contains(name) || name == "NLS_LENGTH_SEMANTICS" && !value.Equals("BYTE", StringComparison.OrdinalIgnoreCase)) throw Err.Make("42601", $"{name} is not known, or not supported.").As(922);
                    break;
            }
        }

        string Tried(string format, SqlType type)
        {
            OracleFormat.Write(format, SqlValue.Timestamp(0), type, Zone);
            return format;
        }
    }
}
