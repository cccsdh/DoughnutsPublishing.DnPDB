using System.Collections.Immutable;
using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a session of PostgreSQL has besides: transactions that an error ends, scripts that are one transaction, and settings.</summary>
internal sealed partial class Session
{
    /// <summary>Whether the transaction belongs to a script with several statements, and ends with it.</summary>
    private bool _implicit;
    /// <summary>When the statement began that runs. now() is when its transaction did.</summary>
    public DateTimeOffset StatementTime { get; private set; }

    private StatementResult ExecutePg(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var s = script.Statements[index];
        var last = index == script.Statements.Count - 1;
        // Left over from a reader that was given up
        if (index == 0 && _implicit) Commit();
        StatementTime = DateTimeOffset.UtcNow;
        try
        {
            if (Doomed && !(s is TransactionStatement { Action: TxAction.Commit or TxAction.Rollback or TxAction.RollbackTo })) throw Err.Make("25P02", "An error has ended the transaction, and nothing is done until ROLLBACK.");
            if (script.Statements.Count > 1 && _tx == null && s is not (TransactionStatement or SetStatement { What: "BEGIN" })) { Begin(null); _implicit = true; }
            StatementResult r;
            switch (s)
            {
                case TransactionStatement t: TransactPg(t); r = new StatementResult(-1); break;
                case SetStatement set: SetPg(set); r = new StatementResult(-1); break;
                default:
                    if (_tx is { ReadOnly: true } && s.Writes) throw Err.Make("25006", "The transaction is read only.");
                    r = Execute(s, values, types, deadline, cancel);
                    break;
            }
            if (last && _implicit)
            {
                // What is still to read belongs to the transaction
                if (r.Cols != null && _tx!.Work != null)
                {
                    var rows = new List<SqlValue[]>();
                    using (r) while (r.Next() is { } row) rows.Add(row);
                    r = new StatementResult(r.Affected, r.Cols, rows.GetEnumerator());
                }
                Commit();
                return r;
            }
            return r.Cols != null && _tx != null ? new StatementResult(r.Affected, r.Cols, new WatchedPg(this, r), r.Extend, r.Watch) : r;
        }
        catch (DnpDbException ex)
        {
            Fail();
            throw Translated(ex);
        }
        catch (OperationCanceledException) { Fail(); throw; }
    }

    private void Fail()
    {
        if (_implicit) Rollback();
        else if (_tx != null) Doomed = true;
    }

    // Where PostgreSQL has another code for what went wrong than ISO SQL
    private static DnpDbException Translated(DnpDbException ex)
    {
        var state = ex.SqlState switch { "23513" => "23514", "42826" => "42601", "42811" => "42601", "22018" => "22P02", "22009" => "22023", "07001" => "08P01", _ => null };
        return state == null ? ex : Err.Make(state, ex.Message, ex.Position);
    }

    private sealed class WatchedPg(Session session, StatementResult rows) : IEnumerator<SqlValue[]>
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
            catch (DnpDbException ex) { session.Fail(); throw Translated(ex); }
        }
    }

    // ---- Transactions

    private void TransactPg(TransactionStatement t)
    {
        switch (t.Action)
        {
            case TxAction.Commit: Commit(); break;
            case TxAction.Rollback: Rollback(); break;
            case TxAction.Savepoint: Within("SAVEPOINT"); Save(t.Savepoint!); break;
            case TxAction.RollbackTo: Within("ROLLBACK TO SAVEPOINT"); RollbackTo(t.Savepoint!); break;
            case TxAction.Release: Within("RELEASE SAVEPOINT"); ReleaseSavepoint(t.Savepoint!); break;
        }

        void Within(string what) { if (_tx == null || _implicit) throw Err.Make("25P01", $"{what} can only be used in a transaction."); }
    }

    // ---- Settings

    private static readonly ImmutableDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        ["timezone"] = "UTC", ["search_path"] = "\"$user\", public", ["client_encoding"] = "UTF8", ["server_encoding"] = "UTF8", ["standard_conforming_strings"] = "on", ["datestyle"] = "ISO, MDY", ["intervalstyle"] = "postgres",
        ["server_version"] = "18.0", ["server_version_num"] = "180000", ["application_name"] = "", ["bytea_output"] = "hex", ["statement_timeout"] = "0", ["lock_timeout"] = "0", ["idle_in_transaction_session_timeout"] = "0",
        ["transaction_timeout"] = "0", ["row_security"] = "on", ["client_min_messages"] = "notice", ["extra_float_digits"] = "1", ["max_identifier_length"] = "63", ["integer_datetimes"] = "on", ["default_tablespace"] = "",
        ["default_table_access_method"] = "heap", ["xmloption"] = "content", ["check_function_bodies"] = "on", ["default_transaction_isolation"] = "read committed", ["default_transaction_read_only"] = "off", ["session_replication_role"] = "origin",
        ["work_mem"] = "4MB", ["maintenance_work_mem"] = "64MB", ["synchronous_commit"] = "on", ["enable_seqscan"] = "on", ["enable_indexscan"] = "on", ["jit"] = "on", ["escape_string_warning"] = "on", ["plpgsql.variable_conflict"] = "error"
    }.ToImmutableDictionary();

    private ImmutableDictionary<string, string> _settings = Defaults;

    public IEnumerable<string> Settings => _settings.Keys.Order(StringComparer.Ordinal);

    public string? Setting(string name)
    {
        name = name.ToLowerInvariant();
        return name switch
        {
            "transaction_isolation" => (_tx?.Level ?? _level) switch { IsolationLevel.Serializable => "serializable", IsolationLevel.RepeatableRead or IsolationLevel.Snapshot => "repeatable read", IsolationLevel.ReadUncommitted => "read uncommitted", _ => "read committed" },
            "transaction_read_only" => _tx is { ReadOnly: true } ? "on" : "off",
            _ => _settings.GetValueOrDefault(name)
        };
    }

    /// <summary>SET. Without a value, the setting gets its default.</summary>
    public void Configure(string name, string? value, bool local)
    {
        if (value == null && !Defaults.ContainsKey(name)) _settings = _settings.Remove(name);
        else
        {
            if (!Defaults.ContainsKey(name) && !name.Contains('.')) throw Err.Make("42704", $"There is no setting \"{name}\".");
            if (name is "server_version" or "server_version_num" or "server_encoding" or "integer_datetimes" or "max_identifier_length") throw Err.Make("55P02", $"The setting \"{name}\" cannot be changed.");
            value ??= Defaults[name];
            if (name == "timezone") PostgreSqlFunctions.Zone(value);
            _settings = _settings.SetItem(name, value);
        }
        // SET LOCAL lasts as long as the transaction
        if (!local && _tx != null) _tx.After = value == null ? _tx.After.Remove(name) : _tx.After.SetItem(name, value);
        Apply();
    }

    private void Apply()
    {
        Zone = PostgreSqlFunctions.Zone(_settings["timezone"]);
        _path = [.. _settings["search_path"].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(s => s[0] == '"' ? s.Trim('"').Replace("\"\"", "\"") : s.ToLowerInvariant()).Select(s => s == "$user" ? "postgres" : s).Where(s => s.Length > 0)];
        _searchPath = string.Concat(_path.Select(s => s + "\0"));
        if (_searchPath.Length == 0) _searchPath = "\0";
        _level = _settings["default_transaction_isolation"] switch { "serializable" => IsolationLevel.Serializable, "repeatable read" => IsolationLevel.RepeatableRead, _ => IsolationLevel.ReadCommitted };
    }

    /// <summary>The schemas in which names without one are looked for.</summary>
    public string[] Path => _path;
    private string[] _path = ["postgres", "public"];
    private string _searchPath = "postgres\0public\0";
    private string CurrentSchema => Array.Find(_path, s => Current.Catalog.Schema(s) != null) ?? "";

    // ---- Constraints that wait for the end of the transaction

    public bool IsDeferred(string name, bool normally) => _tx != null && (_tx.Deferred.TryGetValue(name, out var said) ? said : _tx.AllDeferred ?? normally);
    public void Defer(string name, Action<Writer> check) => _tx!.Checks.Add((name, check));

    private void CheckDeferred(Func<string, bool> which)
    {
        var now = _tx!.Checks.FindAll(k => which(k.Name));
        if (now.Count == 0) return;
        _tx.Checks.RemoveAll(k => which(k.Name));
        var root = _temporary == null ? Current : Current.With(_temporary);
        var w = new Writer(new Ctx { Root = root, Session = this, Params = [], Rows = [], Cache = [], Now = _tx.Now ?? DateTimeOffset.UtcNow });
        foreach (var (_, check) in now) check(w);
    }

    // What COMMIT does before the changes count
    private void FinishPg()
    {
        try { CheckDeferred(_ => true); }
        catch (DnpDbException) { Rollback(); throw; }
        if (!ReferenceEquals(_settings, _tx!.After)) { _settings = _tx.After; Apply(); }
    }

    private void SetPg(SetStatement s)
    {
        switch (s.What)
        {
            case "BEGIN":
            {
                var (level, readOnly) = ((IsolationLevel?, bool?))s.Value!;
                // Statements of a script that came before BEGIN are part of it
                if (_tx == null) Begin(level);
                else if (_implicit && level is { } other) _tx.Level = other;
                _implicit = false;
                _tx!.ReadOnly = readOnly ?? _tx.ReadOnly;
                break;
            }
            case "TRANSACTION":
            {
                // Outside a transaction it does nothing
                if (_tx == null || _implicit) break;
                var (level, readOnly) = ((IsolationLevel?, bool?))s.Value!;
                if (level is { } wanted && wanted != _tx.Level) _tx.Level = _tx is { Work: null, Snapshot: null } ? wanted : throw Err.Make("25001", "SET TRANSACTION ISOLATION LEVEL must come before the first query.");
                _tx.ReadOnly = readOnly ?? _tx.ReadOnly;
                break;
            }
            case "CHARACTERISTICS":
            {
                var (level, _) = ((IsolationLevel?, bool?))s.Value!;
                if (level is { } l) Configure("default_transaction_isolation", l switch { IsolationLevel.Serializable => "serializable", IsolationLevel.RepeatableRead => "repeatable read", _ => "read committed" }, false);
                break;
            }
            case "PARAMETER":
            {
                var (name, value, local) = ((string, string?, bool))s.Value!;
                Configure(name, value, local);
                break;
            }
            case "RESET ALL":
                _settings = Defaults;
                if (_tx != null) _tx.After = Defaults;
                Apply();
                break;
            case "CONSTRAINTS":
            {
                var (names, deferred) = ((List<string>?, bool))s.Value!;
                foreach (var n in names ?? [])
                {
                    var known = Current.Catalog.Tables.SelectMany(t => t.Foreign.Where(f => f.Name == n).Select(f => f.Deferrable).Concat(t.Indexes.Where(i => i.Constraint && i.Name == n).Select(i => i.Deferrable))).ToList();
                    if (known.Count == 0) throw Err.Make("42704", $"There is no constraint {n}.");
                    if (!known.Contains(true)) throw Err.Make("42809", $"Constraint {n} is not deferrable.");
                    if (_tx != null) _tx.Deferred[n] = deferred;
                }
                if (_tx == null) break;
                if (names == null) { _tx.Deferred.Clear(); _tx.AllDeferred = deferred; }
                if (!deferred) CheckDeferred(n => names == null || names.Contains(n));
                break;
            }
            default: Set(s); break;
        }
    }
}
