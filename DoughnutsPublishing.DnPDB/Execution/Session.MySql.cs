using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a session of MySQL has besides: variables, settings with sql_mode, and definitions that end the transaction.</summary>
internal sealed partial class Session
{
    private static long _connections;

    public long ConnectionId { get; } = Interlocked.Increment(ref _connections);
    /// <summary>What LAST_INSERT_ID() gives: the first number that the last INSERT took.</summary>
    public long LastInsertId { get; set; }
    /// <summary>The rows of the last query.</summary>
    public long FoundRows { get; private set; }
    /// <summary>The dialect of the database, which reads text as sql_mode says.</summary>
    private Dialect? _reading;

    // ---- Variables

    private Dictionary<string, (SqlValue Value, SqlType Type)> _variables => field ??= new(StringComparer.OrdinalIgnoreCase);

    public (SqlValue Value, SqlType Type) Variable(string name) => _variables.TryGetValue(name, out var v) ? v : (SqlValue.Null, SqlType.VarChar);

    /// <summary>A variable holds a number, a text or bytes.</summary>
    public void SetVariable(string name, in SqlValue value, SqlType type) => _variables[name] = value.Kind switch
    {
        Kind.Null => (value, type.IsNull ? SqlType.VarChar : VariableType(type)),
        Kind.Boolean => (SqlValue.Int(value.Bits), SqlType.BigInt),
        Kind.Integer or Kind.Decimal or Kind.Double or Kind.Binary => (value, VariableType(type)),
        Kind.String => (value, VariableType(type)),
        _ => (SqlValue.Str(MySqlText.Text(value, type)).Marked(SqlValue.MySql), SqlType.VarChar)
    };

    public static SqlType VariableType(SqlType t) => t.IsInteger || t.Code == SqlTypeCode.Boolean ? SqlType.BigInt : t.IsFloat ? SqlType.Double : t.IsDecimal ? t : t.IsBinary ? SqlType.VarBinary
        : t.IsString ? SqlType.VarChar with { Variant = t.Variant } : SqlType.VarChar;

    // Parameters as MySQL has them. Without a value, they are variables.
    public void Given(Script script, bool assigns, ref SqlValue[] values, ref SqlType[] types)
    {
        if (values.Length == 0) return;
        (values, types) = ((SqlValue[])values.Clone(), (SqlType[])types.Clone());
        for (var i = 0; i < values.Length; i++)
        {
            var (v, t) = (values[i], types[i]);
            if (t.Variant == Variant.Variable)
            {
                (v, t) = Variable(script.Parameters[i]!);
                // While the statement sets variables, it has to look at them again and again
                if (assigns) t = t with { Domain = "@" };
            }
            else (v, t) = t.Code switch
            {
                SqlTypeCode.Boolean => (v.IsNull ? v : SqlValue.Int(v.Bits), SqlType.BigInt),
                SqlTypeCode.TimestampTz => (v.IsNull ? v : SqlValue.Timestamp(v.Bits - v.Bits % 10), new SqlType(SqlTypeCode.Timestamp, -1, 6)),
                SqlTypeCode.Timestamp => (v.IsNull ? v : SqlValue.Timestamp(v.Bits - v.Bits % 10), new SqlType(SqlTypeCode.Timestamp, -1, 6)),
                SqlTypeCode.Time or SqlTypeCode.IntervalDT => (v.IsNull ? v : SqlValue.Span(v.Bits - v.Bits % 10), MySqlText.Time(6)),
                SqlTypeCode.Uuid => (v.IsNull ? v : SqlValue.Str(v.AsGuid.ToString()), SqlType.VarChar),
                SqlTypeCode.Json => (v.IsNull ? v : MySqlJson.Read(v.AsString, true), SqlType.Jsonb),
                _ => (v, t)
            };
            (values[i], types[i]) = (v.Marked(MySqlText.MarkOf(t)), t);
        }
    }

    // ---- Names that sessions can hold, with GET_LOCK

    public bool TakeName(string name, double seconds, Ctx c)
    {
        var until = seconds < 0 ? long.MaxValue : Environment.TickCount64 + (long)Math.Min(seconds * 1000, 1e12);
        while (true)
        {
            lock (database.Names)
            {
                var held = database.Names.TryGetValue(name, out var now);
                if (!held || now.Holder == this) { database.Names[name] = (this, now.Count + 1); return true; }
            }
            if (Environment.TickCount64 >= until) return false;
            c.Tick();
            Thread.Sleep(5);
        }
    }

    /// <summary>Null if nobody holds the name, and false if another session does.</summary>
    public bool? LeaveName(string name)
    {
        lock (database.Names)
        {
            if (!database.Names.TryGetValue(name, out var held)) return null;
            if (held.Holder != this) return false;
            if (held.Count == 1) database.Names.Remove(name);
            else database.Names[name] = (this, held.Count - 1);
            return true;
        }
    }

    public int LeaveNames()
    {
        lock (database.Names)
        {
            var mine = database.Names.Where(n => n.Value.Holder == this).ToList();
            foreach (var (name, _) in mine) database.Names.Remove(name);
            return mine.Sum(n => n.Value.Count);
        }
    }

    public long? HolderOf(string name) { lock (database.Names) return database.Names.TryGetValue(name, out var held) ? held.Holder.ConnectionId : null; }

    // ---- Settings

    private static Dictionary<string, object> MySettings => MySettings_.All;
    private static class MySettings_
    {
        public static readonly Dictionary<string, object> All = new()
        {
            ["autocommit"] = 1L, ["foreign_key_checks"] = 1L, ["unique_checks"] = 1L, ["sql_notes"] = 1L, ["sql_warnings"] = 0L, ["sql_safe_updates"] = 0L, ["sql_auto_is_null"] = 0L, ["big_tables"] = 0L, ["sql_quote_show_create"] = 1L,
            ["sql_mode"] = UsualMode,
            ["time_zone"] = "SYSTEM", ["system_time_zone"] = "UTC", ["version"] = "9.7.0", ["version_comment"] = "DnPDB", ["version_compile_os"] = "", ["version_compile_machine"] = "", ["protocol_version"] = 10L, ["hostname"] = "localhost", ["port"] = 0L,
            ["license"] = "", ["datadir"] = "", ["basedir"] = "", ["socket"] = "", ["server_id"] = 1L, ["server_uuid"] = "00000000-0000-0000-0000-000000000000", ["init_connect"] = "", ["event_scheduler"] = "OFF", ["performance_schema"] = 0L,
            ["character_set_client"] = "utf8mb4", ["character_set_connection"] = "utf8mb4", ["character_set_results"] = "utf8mb4", ["character_set_server"] = "utf8mb4", ["character_set_database"] = "utf8mb4", ["character_set_system"] = "utf8mb3",
            ["collation_connection"] = "utf8mb4_0900_ai_ci", ["collation_server"] = "utf8mb4_0900_ai_ci", ["collation_database"] = "utf8mb4_0900_ai_ci", ["default_collation_for_utf8mb4"] = "utf8mb4_0900_ai_ci",
            ["lower_case_table_names"] = 2L, ["lower_case_file_system"] = 1L, ["max_allowed_packet"] = 67108864L, ["net_buffer_length"] = 16384L, ["net_write_timeout"] = 60L, ["net_read_timeout"] = 30L, ["wait_timeout"] = 28800L, ["interactive_timeout"] = 28800L,
            ["lock_wait_timeout"] = 31536000L, ["innodb_lock_wait_timeout"] = 50L, ["max_execution_time"] = 0L, ["group_concat_max_len"] = 1024L, ["sql_select_limit"] = 18446744073709551615m, ["max_connections"] = 151L, ["max_sp_recursion_depth"] = 0L,
            ["cte_max_recursion_depth"] = 1000L, ["auto_increment_increment"] = 1L, ["auto_increment_offset"] = 1L, ["div_precision_increment"] = 4L, ["default_week_format"] = 0L, ["lc_time_names"] = "en_US", ["lc_messages"] = "en_US",
            ["default_storage_engine"] = "InnoDB", ["default_tmp_storage_engine"] = "InnoDB", ["explicit_defaults_for_timestamp"] = 1L, ["transaction_isolation"] = "REPEATABLE-READ", ["transaction_read_only"] = 0L, ["completion_type"] = "NO_CHAIN",
            ["log_bin"] = 0L, ["sql_log_bin"] = 1L, ["log_bin_trust_function_creators"] = 0L, ["innodb_strict_mode"] = 1L, ["optimizer_switch"] = "", ["tmp_table_size"] = 16777216L, ["max_heap_table_size"] = 16777216L, ["sort_buffer_size"] = 262144L,
            ["join_buffer_size"] = 262144L, ["read_buffer_size"] = 131072L, ["innodb_version"] = "9.7.0", ["have_ssl"] = "DISABLED", ["identity"] = 0L, ["last_insert_id"] = 0L, ["insert_id"] = 0L, ["warning_count"] = 0L, ["error_count"] = 0L, ["timestamp"] = 0d,
            ["information_schema_stats_expiry"] = 86400L, ["sql_require_primary_key"] = 0L, ["gtid_purged"] = "", ["gtid_mode"] = "OFF", ["gtid_next"] = "AUTOMATIC", ["sql_generate_invisible_primary_key"] = 0L, ["block_encryption_mode"] = "aes-128-ecb"
        };
    }

    // The settings that say what the server is, and cannot be set
    private static HashSet<string> Fixed_ => Fixed__.All;
    private static class Fixed__
    {
        public static readonly HashSet<string> All = ["version", "version_comment", "hostname", "port", "datadir", "basedir", "socket", "license", "lower_case_table_names", "system_time_zone", "innodb_version", "protocol_version", "warning_count", "error_count"];
    }

    private readonly Dictionary<string, object> _own = [];
    // Whether the level was set. MySQL begins with another one than DnPDB.
    private bool _levelGiven;

    private static string Plain(string name)
    {
        name = name.ToLowerInvariant();
        return name.IndexOf('.') is >= 0 and var dot && name[..dot] is "global" or "session" or "local" or "persist" ? name[(dot + 1)..] : name;
    }

    private static object Known(string name, int position = -1) => MySettings.GetValueOrDefault(name) ?? throw Err.Make("HY000", $"Unknown system variable '{name}'.", position).As(1193);

    public static SqlType SettingType(string name, int position) => Known(Plain(name), position) switch { long => SqlType.BigInt, decimal => MySqlText.UnsignedLong, double => MySqlText.Decimals(6), _ => SqlType.VarChar };

    private object Own(string name) => _own.GetValueOrDefault(name) ?? Known(name);

    public SqlValue SettingMy(string name)
    {
        var global = name.StartsWith("global.", StringComparison.OrdinalIgnoreCase);
        name = Plain(name);
        if (!global) switch (name)
        {
            case "identity" or "last_insert_id": return SqlValue.Int(LastInsertId);
            case "timestamp": return SqlValue.Dec((DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.Ticks) / 10 / 1000000m);
            case "transaction_isolation": return SqlValue.Str((_tx?.Level ?? _level) switch { IsolationLevel.ReadCommitted when !_levelGiven => "REPEATABLE-READ", IsolationLevel.Serializable => "SERIALIZABLE", IsolationLevel.ReadCommitted => "READ-COMMITTED", IsolationLevel.ReadUncommitted => "READ-UNCOMMITTED", _ => "REPEATABLE-READ" });
            case "transaction_read_only": return SqlValue.Int(_tx is { ReadOnly: true } ? 1 : 0);
        }
        return (global ? Known(name) : Own(name)) switch { long n => SqlValue.Int(n), decimal d => SqlValue.Dec(d), double d => SqlValue.Dec((decimal)d), var s => SqlValue.Str((string)s).Marked(SqlValue.MySql) };
    }

    /// <summary>All settings by name, as SHOW VARIABLES gives them.</summary>
    public IEnumerable<(string Name, string Value)> SettingsMy() => MySettings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s =>
        (s.Key, SettingMy(s.Key) is var v && s.Value is long && Switches.Contains(s.Key) ? v.Bits != 0 ? "ON" : "OFF" : MySqlText.Text(v, MySqlText.TypeOf(v))));

    // The settings that are on or off
    private static HashSet<string> Switches => Switches_.All;
    private static class Switches_
    {
        public static readonly HashSet<string> All =
        [
            "autocommit", "foreign_key_checks", "unique_checks", "sql_notes", "sql_warnings", "sql_safe_updates", "sql_auto_is_null", "big_tables", "sql_quote_show_create", "lower_case_file_system", "explicit_defaults_for_timestamp", "transaction_read_only",
            "log_bin", "sql_log_bin", "log_bin_trust_function_creators", "innodb_strict_mode", "sql_require_primary_key", "sql_generate_invisible_primary_key"
        ];
    }

    /// <summary>What went wrong with the last statement, for SHOW WARNINGS.</summary>
    public DnpDbException? FailedMy { get; set; }

    private const string UsualMode = "ONLY_FULL_GROUP_BY,STRICT_TRANS_TABLES,NO_ZERO_IN_DATE,NO_ZERO_DATE,ERROR_FOR_DIVISION_BY_ZERO,NO_ENGINE_SUBSTITUTION";
    private string _mode = UsualMode;

    /// <summary>Whether values that do not fit are errors when data is changed.</summary>
    public bool IsStrict { get; private set; } = true;
    public bool FullGroupBy { get; private set; } = true;
    /// <summary>Whether 0 is a value like any other for AUTO_INCREMENT.</summary>
    public bool KeepsZero { get; private set; }
    /// <summary>Whether foreign keys are not looked at, as while loading data.</summary>
    public bool SkipsReferences => Dialect.MySql && _own.TryGetValue("foreign_key_checks", out var on) && on is 0L;

    private static Dictionary<string, string> Combined => Combined_.All;
    private static class Combined_
    {
        public static readonly Dictionary<string, string> All = new()
        {
            ["ANSI"] = "REAL_AS_FLOAT,PIPES_AS_CONCAT,ANSI_QUOTES,IGNORE_SPACE,ONLY_FULL_GROUP_BY,ANSI",
            ["TRADITIONAL"] = "STRICT_TRANS_TABLES,STRICT_ALL_TABLES,NO_ZERO_IN_DATE,NO_ZERO_DATE,ERROR_FOR_DIVISION_BY_ZERO,TRADITIONAL,NO_ENGINE_SUBSTITUTION"
        };
    }

    // In the order in which MySQL shows them
    private static string[] Modes => Modes_.All;
    private static class Modes_
    {
        public static readonly string[] All =
        [
            "REAL_AS_FLOAT", "PIPES_AS_CONCAT", "ANSI_QUOTES", "IGNORE_SPACE", "ONLY_FULL_GROUP_BY", "NO_UNSIGNED_SUBTRACTION", "NO_DIR_IN_CREATE", "ANSI", "NO_AUTO_VALUE_ON_ZERO", "NO_BACKSLASH_ESCAPES", "STRICT_TRANS_TABLES", "STRICT_ALL_TABLES",
            "NO_ZERO_IN_DATE", "NO_ZERO_DATE", "ALLOW_INVALID_DATES", "ERROR_FOR_DIVISION_BY_ZERO", "TRADITIONAL", "HIGH_NOT_PRECEDENCE", "NO_ENGINE_SUBSTITUTION", "PAD_CHAR_TO_FULL_LENGTH", "TIME_TRUNCATE_FRACTIONAL"
        ];
    }

    private void SetMode(string text)
    {
        var all = text.ToUpperInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).SelectMany(m => Combined.TryGetValue(m, out var more) ? more.Split(',') : [m]).ToHashSet();
        if (all.FirstOrDefault(m => !Modes.Contains(m)) is { } unknown) throw Err.Make("42000", $"'{unknown}' is no sql_mode.").As(1231);
        _mode = string.Join(',', Modes.Where(all.Contains));
        IsStrict = all.Contains("STRICT_TRANS_TABLES") || all.Contains("STRICT_ALL_TABLES");
        FullGroupBy = all.Contains("ONLY_FULL_GROUP_BY");
        KeepsZero = all.Contains("NO_AUTO_VALUE_ON_ZERO");
        _reading = database.Dialect.With((all.Contains("ANSI_QUOTES") ? LexModes.AnsiQuotes : 0) | (all.Contains("PIPES_AS_CONCAT") ? LexModes.PipesAsConcat : 0) | (all.Contains("NO_BACKSLASH_ESCAPES") ? LexModes.NoBackslashEscapes : 0));
        _own["sql_mode"] = _mode;
    }

    private void SetMy(string name, SqlValue v, SqlType type)
    {
        var known = Known(name);
        if (Fixed_.Contains(name)) throw Err.Make("HY000", $"The variable '{name}' can only be read.").As(1238);
        switch (name)
        {
            case "sql_mode": SetMode(v.IsNull ? "" : MySqlText.Text(v, type)); return;
            case "time_zone":
            {
                var zone = v.IsNull ? "" : MySqlText.Text(v, type);
                try { Zone = zone.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) ? TimeZoneInfo.Utc : Binder.Zone(zone); }
                catch (DnpDbException) { throw Err.Make("HY000", $"Unknown or incorrect time zone: '{zone}'.").As(1298); }
                _own[name] = zone;
                return;
            }
            case "identity" or "last_insert_id": LastInsertId = v.Bits; return;
            case "transaction_isolation":
                _levelGiven = true;
                _level = MySqlText.Text(v, type).ToUpperInvariant() switch
                {
                    "READ-COMMITTED" => IsolationLevel.ReadCommitted, "READ-UNCOMMITTED" => IsolationLevel.ReadUncommitted, "REPEATABLE-READ" => IsolationLevel.RepeatableRead, "SERIALIZABLE" => IsolationLevel.Serializable,
                    var other => throw Err.Make("42000", $"Variable 'transaction_isolation' can't be set to the value of '{other}'.").As(1231)
                };
                return;
        }
        if (known is string) { _own[name] = v.IsNull ? "" : MySqlText.Text(v, type); return; }
        var word = v.Kind == Kind.String ? v.AsString.ToUpperInvariant() : null;
        // Names of columns count, too: SET autocommit = ON
        if (word is "ON" or "TRUE") v = SqlValue.Int(1);
        else if (word is "OFF" or "FALSE") v = SqlValue.Int(0);
        else if (word != null || v.IsNull) throw Err.Make("42000", $"Incorrect argument type to variable '{name}'.").As(1232);
        if (known is long) _own[name] = MySqlText.To(v, MySqlText.TypeOf(v), SqlType.BigInt, Fit.Loose).Bits;
        else _own[name] = known is decimal ? v.AsDecimal : v.AsDouble;
        if (name == "autocommit" && _own[name] is 1L) Commit();
    }

    private bool AutoCommits => !_own.TryGetValue("autocommit", out var on) || on is not 0L;

    // ---- Statements

    private StatementResult ExecuteMy(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        try { return RunMy(script, index, values, types, deadline, cancel); }
        catch (DnpDbException ex) { throw Noted(ex); }
    }

    private StatementResult RunMy(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var s = script.Statements[index];
        if (s is MyStep step) return ProgramRun.Step(this, script, step, values, types, deadline, cancel);
        Given(script, s.Assigns, ref values, ref types);
        return RunMy(s, values, types, deadline, cancel);
    }

    private StatementResult RunMy(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        switch (s)
        {
            case TransactionStatement t: TransactMy(t); RowCount = 0; return new StatementResult(-1);
            case SetStatement set: Set(set); RowCount = 0; return new StatementResult(-1);
            case SettingsStatement settings: SetAll(settings, q => One(q, values, types, deadline, cancel)); return new StatementResult(-1);
            case SelectIntoStatement into: return IntoMy(into, values, types, deadline, cancel);
        }
        var defines = s.Writes && s is not (QueryStatement or ChangeStatement or CallRoutineStatement);
        // A definition ends the transaction, before and after
        if (defines && !s.Temporary) Commit();
        else if (_tx == null && !AutoCommits && s is not NoStatement) Begin(null);
        var r = Execute(s, values, types, deadline, cancel);
        if (r.Cols == null) { FailedMy = null; RowCount = Math.Max(0, r.Affected); return r; }
        return new StatementResult(r.Affected, r.Cols, new WatchedMy(this, r), r.Extend, r.Watch) { Messages = r.Messages };
    }

    /// <summary>SET of variables and settings. All values are found before the first is set.</summary>
    public void SetAll(SettingsStatement s, Func<QueryStatement, (SqlValue, SqlType)> one)
    {
        var found = s.Items.ConvertAll(i => i.Value == null ? (SqlValue.Null, SqlType.Null) : one(i.Value));
        foreach (var ((name, variable, query), (value, type)) in s.Items.Zip(found))
        {
            if (variable) SetVariable(name, value, type);
            else if (name.Length == 0) { }
            else if (name == "names") { foreach (var n in new[] { "character_set_client", "character_set_connection", "character_set_results" }) _own[n] = value.AsString.ToLowerInvariant(); }
            else if (query != null) SetMy(name, value, type);
            else SetMy(name, Known(name) switch { long n => SqlValue.Int(n), decimal d => SqlValue.Dec(d), double d => SqlValue.Dbl(d), var text => SqlValue.Str((string)text) }, SqlType.Null);
        }
        RowCount = 0;
        FailedMy = null;
    }

    private StatementResult IntoMy(SelectIntoStatement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        using var r = Execute(s.Query, values, types, deadline, cancel);
        if (r.Cols!.Length != s.Variables.Count) throw Err.Make("21000", "The query and INTO have a different number of columns.").As(1222);
        // Without a row, the variables stay as they are
        if (r.Next() is not { } row) { RowCount = 0; return new StatementResult(0); }
        row = [.. row];
        if (r.Next() != null) throw Err.Make("42000", "The query for INTO gave more than one row.").As(1172);
        for (var i = 0; i < s.Variables.Count; i++) SetVariable(s.Variables[i][1..], row[i], r.Cols[i].Type);
        RowCount = 1;
        return new StatementResult(1);
    }

    private (SqlValue, SqlType) One(QueryStatement q, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        using var r = Execute(q, values, types, deadline, cancel);
        return (r.Next()?[0] ?? SqlValue.Null, r.Cols![0].Type);
    }

    private sealed class WatchedMy(Session session, StatementResult rows) : IEnumerator<SqlValue[]>
    {
        public SqlValue[] Current { get; private set; } = [];
        object System.Collections.IEnumerator.Current => Current;
        public void Reset() => throw new NotSupportedException();
        private long _count;

        // Until its end, the query still sees what the statement before did
        public void Dispose()
        {
            rows.Dispose();
            if (_count < 0) return;
            (session.RowCount, session.FoundRows, _count) = (-1, _count, -1);
        }

        public bool MoveNext()
        {
            try
            {
                if (rows.Next() is not { } row) return false;
                Current = row;
                _count++;
                return true;
            }
            catch (DnpDbException ex) { throw MySqlErrors.Translated(ex); }
        }
    }

    private void TransactMy(TransactionStatement t)
    {
        switch (t.Action)
        {
            // Beginning another one commits the one before
            case TxAction.Begin: Commit(); Begin(null); _tx!.ReadOnly = t.ReadOnly; break;
            case TxAction.Commit: Commit(); if (t.Chain) Begin(null); break;
            case TxAction.Rollback: Rollback(); if (t.Chain) Begin(null); break;
            // Without a transaction, a savepoint is gone at once
            case TxAction.Savepoint: if (_tx == null && !AutoCommits) Begin(null); if (_tx != null) Save(t.Savepoint!.ToLowerInvariant()); break;
            case TxAction.RollbackTo: RollbackTo(t.Savepoint!.ToLowerInvariant()); break;
            case TxAction.Release: ReleaseSavepoint(t.Savepoint!.ToLowerInvariant()); break;
        }
    }
}
