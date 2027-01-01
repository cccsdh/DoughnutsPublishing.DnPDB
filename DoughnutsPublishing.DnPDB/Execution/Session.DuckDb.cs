using System.Collections.Immutable;
using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a statement of DuckDB can ask while it is planned. A view has no Run, because what it is must not depend on the data.</summary>
internal sealed record Asker(Session Session, SqlValue[] Values, Func<Binder, Bound_, List<SqlValue[]>>? Run);

/// <summary>What a session of DuckDB has besides: transactions that an error ends, and settings.</summary>
internal sealed partial class Session
{
    /// <summary>The text that runs, for current_query().</summary>
    public string Query { get; private set; } = "";

    private StatementResult ExecuteDuck(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var s = script.Statements[index];
        Query = script.Text;
        try
        {
            if (Doomed && s is not TransactionStatement { Action: TxAction.Commit or TxAction.Rollback or TxAction.RollbackTo }) throw Err.Make("25P02", "TransactionContext Error: Current transaction is aborted (please ROLLBACK)");
            StatementResult r;
            switch (s)
            {
                case TransactionStatement { Action: TxAction.Commit or TxAction.Rollback } t when _tx == null:
                    throw Err.Make("25P01", $"TransactionContext Error: cannot {(t.Action == TxAction.Commit ? "commit" : "rollback")} - no transaction is active");
                case SetStatement { What: "BEGIN" } begin:
                    if (_tx != null) throw Err.Make("25001", "TransactionContext Error: cannot start a transaction within a transaction");
                    Begin(IsolationLevel.Snapshot);
                    _tx!.ReadOnly = begin.Value is true;
                    return new StatementResult(-1);
                case SetStatement { What: "SETTING" } set:
                    var (name, value) = ((string, SqlValue?))set.Value!;
                    ConfigureDuck(name, value?.AsString);
                    return new StatementResult(-1);
                case DuckStatement step: return Step(step, values, types, deadline, cancel);
                default:
                    if (_tx is { ReadOnly: true } && s.Writes) throw Err.Make("25006", $"TransactionContext Error: Cannot write to database \"{DatabaseName}\" - transaction is launched in read-only mode");
                    r = Execute(s, values, types, deadline, cancel);
                    break;
            }
            return r.Cols == null ? r : new StatementResult(r.Affected, r.Cols, new WatchedDuck(this, r), r.Extend, r.Watch) { Messages = r.Messages };
        }
        catch (DnpDbException ex)
        {
            Fail();
            throw DuckDbText.Translated(ex);
        }
        catch (OperationCanceledException) { Fail(); throw; }
    }

    /// <summary>Lets a statement ask for what it needs while it is being planned: the rows of a query, for PIVOT, and what the session has.</summary>
    public Asker Asking(Root root, SqlValue[] values, long deadline, CancellationToken cancel) => new(this, values, (b, q) =>
    {
        var c = new Ctx { Root = root, Session = this, Params = values, Rows = new SqlValue[]?[b.Slots], Cache = new object?[b.Caches], Now = _tx?.Now ?? DateTimeOffset.UtcNow, Cancel = cancel, Deadline = deadline };
        var rows = new List<SqlValue[]>();
        foreach (var _ in q.Op.Run(c)) rows.Add(c.Rows[q.Slot]!);
        return rows;
    });

    private sealed class WatchedDuck(Session session, StatementResult rows) : IEnumerator<SqlValue[]>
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
            catch (DnpDbException ex) { session.Fail(); throw DuckDbText.Translated(ex); }
        }
    }

    // ---- Settings

    // Those that DuckDB has, with their types. Most of them change nothing here.
    private static Dictionary<string, (SqlType Type, string? Value)> DuckSettings => DuckSettings_.All;
    private static class DuckSettings_
    {
        public static readonly Dictionary<string, (SqlType Type, string? Value)> All = new()
        {
            ["timezone"] = (SqlType.VarChar, null), ["default_null_order"] = (SqlType.VarChar, "NULLS_LAST"), ["default_order"] = (SqlType.VarChar, "ASCENDING"), ["error_on_division_by_zero"] = (SqlType.Boolean, "true"), ["search_path"] = (SqlType.VarChar, ""),
            ["schema"] = (SqlType.VarChar, "main"), ["threads"] = (SqlType.BigInt, Environment.ProcessorCount.ToString()), ["worker_threads"] = (SqlType.BigInt, Environment.ProcessorCount.ToString()), ["memory_limit"] = (SqlType.VarChar, "25.0 GiB"), ["max_memory"] = (SqlType.VarChar, "25.0 GiB"),
            ["access_mode"] = (SqlType.VarChar, "automatic"), ["enable_external_access"] = (SqlType.Boolean, "true"), ["preserve_insertion_order"] = (SqlType.Boolean, "true"), ["preserve_identifier_case"] = (SqlType.Boolean, "true"), ["enable_progress_bar"] = (SqlType.Boolean, "false"),
            ["temp_directory"] = (SqlType.VarChar, ".tmp"), ["max_temp_directory_size"] = (SqlType.VarChar, "90% of available disk space"), ["lambda_syntax"] = (SqlType.VarChar, "DEFAULT"), ["scalar_subquery_error_on_multiple_rows"] = (SqlType.Boolean, "true"), ["integer_division"] = (SqlType.Boolean, "false"),
            ["old_implicit_casting"] = (SqlType.Boolean, "false"), ["ieee_floating_point_ops"] = (SqlType.Boolean, "true"), ["calendar"] = (SqlType.VarChar, "gregorian"), ["default_collation"] = (SqlType.VarChar, ""), ["autoinstall_known_extensions"] = (SqlType.Boolean, "true"), ["autoload_known_extensions"] = (SqlType.Boolean, "true"),
            ["checkpoint_threshold"] = (SqlType.VarChar, "16.0 MiB"), ["wal_autocheckpoint"] = (SqlType.VarChar, "16.0 MiB"), ["max_expression_depth"] = (DuckDbText.Ubigint, "1000"), ["pivot_limit"] = (DuckDbText.Ubigint, "100000"), ["file_search_path"] = (SqlType.VarChar, ""), ["home_directory"] = (SqlType.VarChar, ""),
            ["order_by_non_integer_literal"] = (SqlType.Boolean, "false"), ["regex_match_operator_semantics"] = (SqlType.VarChar, "partial"), ["arrow_large_buffer_size"] = (SqlType.Boolean, "false"), ["enable_object_cache"] = (SqlType.Boolean, "false"), ["enable_profiling"] = (SqlType.VarChar, null), ["log_query_path"] = (SqlType.VarChar, null),
            ["lock_configuration"] = (SqlType.Boolean, "false"), ["immediate_transaction_mode"] = (SqlType.Boolean, "false"), ["legacy_disable_null_type"] = (SqlType.Boolean, "false"), ["default_transaction_invalidation_policy"] = (SqlType.VarChar, "ALL_ERRORS")
        };
    }

    private ImmutableDictionary<string, string> _duck = ImmutableDictionary<string, string>.Empty;

    public static SqlType? TypeOfSetting(string name) => DuckSettings.TryGetValue(name, out var s) ? s.Type : null;
    public static IEnumerable<string> SettingsOfDuck => DuckSettings.Keys.Order(StringComparer.Ordinal);

    public string? SettingDuck(string name) => name switch
    {
        "timezone" => Zone.HasIanaId ? Zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(Zone.Id, out var iana) ? iana : Zone.Id,
        "schema" => ShownSchema,
        "enable_external_access" => FilesAllowed ? "true" : "false",
        _ => _duck.GetValueOrDefault(name) ?? (DuckSettings.TryGetValue(name, out var s) ? s.Value : null)
    };

    /// <summary>SET. Without a value, the setting gets its default.</summary>
    private void ConfigureDuck(string name, string? value)
    {
        if (!DuckSettings.TryGetValue(name, out var s)) throw Err.Make("42704", $"Catalog Error: unrecognized configuration parameter \"{name}\"");
        switch (name)
        {
            case "timezone": Zone = value == null ? TimeZoneInfo.Local : Binder.ZoneDuck(value); return;
            case "schema" or "search_path":
                var wanted = (value ?? "main").Split(',')[0].Trim().Trim('"');
                if (wanted.Length == 0) wanted = "main";
                Schema = PlaceDuck(name, wanted);
                return;
            case "enable_external_access" when value?.ToLowerInvariant() is not ("false" or "0" or "off"):
                if (!FilesAllowed) throw Err.Make("42501", "Invalid Input Error: Cannot enable external access while database is running");
                return;
            case "enable_external_access": FilesAllowed = false; return;
            case "default_null_order" or "null_order" when value != null:
                value = value.ToLowerInvariant().Replace(' ', '_') switch { "nulls_first" or "first" or "null_first" or "sqlite" or "mysql" => "NULLS_FIRST", "nulls_last" or "last" or "null_last" or "postgres" => "NULLS_LAST", _ => throw Err.Make("22023", $"Parser Error: Unrecognized parameter for option NULL_ORDER \"{value}\", expected either NULLS FIRST, NULLS LAST, SQLite, MySQL or Postgres") };
                break;
            case "default_order" when value != null:
                value = value.ToLowerInvariant() switch { "ascending" or "asc" => "ASCENDING", "descending" or "desc" => "DESCENDING", _ => throw Err.Make("22023", $"Invalid Input Error: Unrecognized parameter for option DEFAULT_ORDER \"{value}\". Expected ASC or DESC.") };
                break;
            default:
                if (value != null && !DuckDbText.IsText(s.Type))
                {
                    try { value = DuckDbText.Write(DuckDbText.Read(value, s.Type, null), s.Type, null); }
                    catch (DnpDbException) { throw Err.Make("22023", $"Invalid Input Error: Failed to cast value: Could not convert string '{value}' to {DuckDbText.NameOf(s.Type)}"); }
                }
                break;
        }
        _duck = value == null ? _duck.Remove(name) : _duck.SetItem(name, value);
        // Both change what a query means, so its plan has to know
        _order = (SettingDuck("default_null_order") == "NULLS_FIRST" ? "\u0003" : "") + (SettingDuck("default_order") == "DESCENDING" ? "\u0004" : "");
    }

    private string _order = "";
    public string SortingDuck => _order;
}
