using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

/// <summary>One or more statements, separated by semicolons. Outside a transaction each one commits by itself.</summary>
public sealed class DnpDbCommand : DbCommand
{
    private int? _timeout;
    private volatile CancellationTokenSource? _running;
    private sealed record Parsed(string Text, bool Strict, Dialect Dialect, Script Script);
    private Parsed? _parsed;

    public DnpDbCommand() { }
    public DnpDbCommand(string commandText, DnpDbConnection? connection = null) { CommandText = commandText; Connection = connection; }

    [AllowNull] public override string CommandText { get; set => field = value ?? ""; } = "";
    /// <summary>In seconds; 0 is no limit. Applies to getting the first row, and again to each further one.</summary>
    public override int CommandTimeout
    {
        get => _timeout ?? Connection?.DefaultTimeout ?? 30;
        set => _timeout = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    /// <summary>Only databases with the dialect of SQL Server, PostgreSQL, MySQL, Oracle or Firebird have procedures.</summary>
    public override CommandType CommandType
    {
        get;
        set => field = value is CommandType.Text or CommandType.StoredProcedure ? value : throw new NotSupportedException($"CommandType.{value} is not supported.");
    } = CommandType.Text;
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    public new DnpDbConnection? Connection { get; set; }
    protected override DbConnection? DbConnection { get => Connection; set => Connection = (DnpDbConnection?)value; }
    public new DnpDbParameterCollection Parameters { get; } = new();
    protected override DbParameterCollection DbParameterCollection => Parameters;
    /// <summary>For ADO.NET only; a command always takes part in the transaction of its connection.</summary>
    protected override DbTransaction? DbTransaction { get; set; }

    protected override DbParameter CreateDbParameter() => new DnpDbParameter();
    public override void Cancel()
    {
        try { _running?.Cancel(); }
        catch (ObjectDisposedException) { /* it has ended */ }
    }

    /// <summary>Checks the syntax. Plans are kept by command text anyway.</summary>
    public override void Prepare() => Script();

    private Script Script()
    {
        if (string.IsNullOrWhiteSpace(CommandText)) throw new InvalidOperationException("The command has no text.");
        var session = (Connection ?? throw new InvalidOperationException("The command has no connection.")).Require();
        if (!session.Dialect.TSql && !session.Dialect.Postgres && !session.Dialect.MySql && !session.Dialect.Oracle && !session.Dialect.Firebird && (CommandType != CommandType.Text || Parameters.HasOutput)) throw new NotSupportedException("Only databases with the dialect of SQL Server, PostgreSQL, MySQL or Oracle have procedures and output parameters.");
        var text = CommandType == CommandType.StoredProcedure ? Call(session.Dialect) : CommandText;
        if (_parsed is { } last && ReferenceEquals(last.Text, text) && last.Strict == session.Strict && ReferenceEquals(last.Dialect, session.Dialect)) return last.Script;
        try
        {
            var script = Database.ScriptFor(text, session.Strict, session.Dialect);
            _parsed = new Parsed(text, session.Strict, session.Dialect, script);
            return script;
        }
        catch (DnpDbException ex)
        {
            // There, any error ends the transaction
            if ((session.Dialect.Postgres || session.Dialect.Duck) && session is { InTransaction: true, Broken: false }) session.Fail();
            throw (session.Dialect.MySql ? MySqlErrors.Translated(ex) : session.Dialect.Oracle ? OracleErrors.Translated(ex) : session.Dialect.Duck ? DuckDbText.Translated(ex) : session.Dialect.Firebird ? FirebirdErrors.Translated(ex) : ex).Locate(text);
        }
    }

    private const string Returned = "RETURN_VALUE";

    // EXEC @RETURN_VALUE = [dbo].[p] @a = @a, @b = @b OUTPUT
    private string Call(Dialect dialect)
    {
        if (dialect.Postgres) return CallPg();
        if (dialect.MySql) return CallMy();
        if (dialect.Oracle) return CallOra(dialect);
        if (dialect.Firebird) return CallFb(dialect);
        var name = Parser.TryName(CommandText.Trim(), dialect) ?? throw Err.Syntax($"'{CommandText}' is not the name of a procedure.", 0);
        var text = new System.Text.StringBuilder("EXEC ");
        var arguments = new List<string>();
        foreach (DnpDbParameter p in Parameters)
        {
            if (p.PlainName.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '$' or '#' or '@'))) throw new ArgumentException($"'{p.ParameterName}' cannot be the name of a parameter.");
            if (p.Direction == ParameterDirection.ReturnValue) text.Append('@').Append(p.PlainName.Length == 0 ? Returned : p.PlainName).Append(" = ");
            else if (p.PlainName.Length == 0) throw new InvalidOperationException("The parameters of a procedure need names.");
            // As with SqlClient, null is not NULL but an argument that is left out
            else if (p.Direction != ParameterDirection.Input || p.Value != null) arguments.Add($"@{p.PlainName} = @{p.PlainName}{(p.Direction == ParameterDirection.Input ? "" : " OUTPUT")}");
        }
        if (name.Schema != null) text.Append('[').Append(name.Schema.Replace("]", "]]")).Append("].");
        text.Append('[').Append(name.Name.Replace("]", "]]")).Append("] ");
        return text.AppendJoin(", ", arguments).ToString();
    }

    // CALL p(`a` => @`a`), or for a function, CALL @`r` := f(...). The program knows which of them it has.
    private string CallMy()
    {
        var name = Parser.TryName(CommandText.Trim(), Dialect.MySqlServer) ?? throw Err.Syntax($"'{CommandText}' is not the name of a procedure.", 0);
        var text = new System.Text.StringBuilder("CALL ");
        var arguments = new List<string>();
        foreach (DnpDbParameter p in Parameters)
        {
            if (p.PlainName.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '$'))) throw new ArgumentException($"'{p.ParameterName}' cannot be the name of a parameter.");
            if (p.Direction == ParameterDirection.ReturnValue) text.Append($"@`{(p.PlainName.Length == 0 ? Returned : p.PlainName)}` := ");
            else if (p.PlainName.Length == 0) throw new InvalidOperationException("The parameters of a procedure need names.");
            else arguments.Add($"`{p.PlainName}` => @`{p.PlainName}`");
        }
        if (name.Schema != null) text.Append(MySqlText.Quoted(name.Schema)).Append('.');
        return text.Append(MySqlText.Quoted(name.Name)).Append('(').AppendJoin(", ", arguments).Append(')').ToString();
    }

    // BEGIN :r := pack.f(a => :a); END; and those without a name go by their order
    private string CallOra(Dialect dialect)
    {
        var name = CommandText.Trim();
        List<Token> parts;
        try { parts = Lexer.Read(name, dialect); }
        catch (DnpDbException) { parts = []; }
        parts.RemoveAll(t => t.Kind == TokenKind.End);
        if (parts.Count % 2 == 0 || parts.Where((t, i) => i % 2 == 0 ? t.Kind is not (TokenKind.Word or TokenKind.Quoted) : t.Text != ".").Any()) throw Err.Syntax($"'{CommandText}' is not the name of a procedure.", 0);
        var result = "";
        var arguments = new List<string>();
        for (var i = 0; i < Parameters.Count; i++)
        {
            var p = (DnpDbParameter)Parameters[i];
            if (p.PlainName.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '$' or '#'))) throw new ArgumentException($"'{p.ParameterName}' cannot be the name of a parameter.");
            if (p.Direction == ParameterDirection.ReturnValue) result = $":{(p.PlainName.Length == 0 ? Returned : p.PlainName)} := ";
            else if (p.PlainName.Length == 0) arguments.Add($":{Unnamed}{i}");
            else arguments.Add($"{p.PlainName} => :{p.PlainName}");
        }
        return $"BEGIN {result}{name}{(arguments.Count == 0 ? "" : $"({string.Join(", ", arguments)})")}; END;";
    }

    // EXECUTE PROCEDURE p(@a, ?): the parameters that go in count by their place. Those that go out get the values of the row.
    private string CallFb(Dialect dialect)
    {
        if (Parser.TryName(CommandText.Trim(), dialect) == null) throw Err.Syntax($"'{CommandText}' is not the name of a procedure.", 0);
        var arguments = Parameters.Cast<DnpDbParameter>().Where(p => p.Direction is ParameterDirection.Input or ParameterDirection.InputOutput).Select(p => p.PlainName.Length == 0 ? "?" : "@" + p.PlainName);
        return $"EXECUTE PROCEDURE {CommandText.Trim()}({string.Join(", ", arguments)})";
    }

    private const string Unnamed = "PARAMETER_NO_";

    // CALL p($1, "b" => @b, "c" => NULL), as Npgsql writes it. The name stands as it is written.
    private string CallPg()
    {
        if (Parser.TryName(CommandText.Trim(), Dialect.PostgreSql) == null) throw Err.Syntax($"'{CommandText}' is not the name of a procedure.", 0);
        var arguments = new List<string>();
        for (var i = 0; i < Parameters.Count; i++)
        {
            var p = (DnpDbParameter)Parameters[i];
            if (p.Direction == ParameterDirection.ReturnValue) continue;
            if (p.PlainName.Any(c => !char.IsLetterOrDigit(c) && c != '_')) throw new ArgumentException($"'{p.ParameterName}' cannot be the name of a parameter.");
            var value = p.Direction == ParameterDirection.Output ? "NULL" : p.PlainName.Length == 0 ? $"${i + 1}" : "@" + p.PlainName;
            arguments.Add(p.PlainName.Length == 0 ? value : $"\"{p.PlainName}\" => {value}");
        }
        return $"CALL {CommandText.Trim()}({string.Join(", ", arguments)})";
    }

    /// <summary>Gives output parameters the values of the first row: by the names of its columns, and for the others in their order.</summary>
    internal void Take(SqlValue[] row, Col[] cols)
    {
        if (!Parameters.HasOutput) return;
        var left = Enumerable.Range(0, cols.Length).Where(i => !cols[i].Hidden).ToList();
        var open = new List<DnpDbParameter>();
        foreach (DnpDbParameter p in Parameters)
        {
            if (p.Direction == ParameterDirection.Input) continue;
            var at = p.PlainName.Length == 0 ? -1 : left.FindIndex(i => cols[i].Name == p.PlainName);
            if (at < 0) { open.Add(p); continue; }
            p.Value = Clr.ToObject(row[left[at]], cols[left[at]].Type);
            left.RemoveAt(at);
        }
        foreach (var (p, i) in open.Zip(left)) p.Value = Clr.ToObject(row[i], cols[i].Type);
    }

    private int Find(string name) => Parameters.IndexOf(name) is >= 0 and var i ? i : name == Returned ? Parameters.IndexOfReturnValue()
        : name.StartsWith(Unnamed, StringComparison.Ordinal) && int.TryParse(name.AsSpan(Unnamed.Length), out var at) && at < Parameters.Count ? at : -1;

    /// <summary>Gives a parameter the value that a batch or procedure left in it.</summary>
    internal void Take(Script script, int slot, in SqlValue value, SqlType type)
    {
        if (script.IsVariable(slot) || script.Parameters[slot] is not { } name || Find(name) is not (>= 0 and var i)) return;
        var p = (DnpDbParameter)Parameters[i];
        if (p.Direction == ParameterDirection.Input) return;
        var result = Clr.ToObject(value, type);
        p.Value = p.Size > 0 && result is string s && s.Length > p.Size ? s[..p.Size] : result;
    }

    private DnpDbDataReader Start(CommandBehavior behavior, CancellationToken cancel)
    {
        var script = Script();
        var values = script.Parameters.Count == 0 ? [] : new SqlValue[script.Parameters.Count];
        var types = script.Parameters.Count == 0 ? [] : new SqlType[script.Parameters.Count];
        for (int i = 0, next = 0; i < values.Length; i++)
        {
            if (script.IsVariable(i)) { types[i] = SqlType.Null; continue; }
            var name = script.Parameters[i];
            // Those without a name go by their order
            var k = name == null ? next++ : Find(name);
            if (k < 0 && script.Dialect.MySql) { types[i] = SqlType.Null with { Variant = Variant.Variable }; continue; }
            if (k < 0 && script.Dialect.TSql) throw Err.Make("42P02", $"The variable @{name} is not declared, and there is no parameter with this name.");
            if (k < 0 || k >= Parameters.Count) throw Err.Make("07001", name == null ? $"Parameter {i + 1} has no value." : $"Parameter {name} has no value.") is var missing && script.Dialect.Oracle ? OracleErrors.Translated(missing) : missing;
            var p = Parameters.At(k);
            (values[i], types[i]) = Clr.From(p.Direction is ParameterDirection.Output or ParameterDirection.ReturnValue ? null : p.Value, p.Declared);
        }
        var source = _running = cancel.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(cancel) : new CancellationTokenSource();
        return new DnpDbDataReader(this, Connection!, script, values, types, behavior, CommandTimeout, source, cancel);
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteReader(behavior);

    public new DnpDbDataReader ExecuteReader(CommandBehavior behavior = CommandBehavior.Default)
    {
        var r = Start(behavior, CancellationToken.None);
        r.Advance();
        return r;
    }

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var r = Start(behavior, cancellationToken);
        await r.AdvanceAsync().ConfigureAwait(false);
        return r;
    }

    public override int ExecuteNonQuery()
    {
        using var r = ExecuteReader();
        while (r.NextResult()) { }
        return r.RecordsAffected;
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        await using var r = await ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.NextResultAsync(cancellationToken).ConfigureAwait(false)) { }
        return r.RecordsAffected;
    }

    /// <summary>The first column of the first row; null without rows.</summary>
    public override object? ExecuteScalar()
    {
        using var r = ExecuteReader();
        return r.Read() ? r.GetValue(0) : null;
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        await using var r = await ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? r.GetValue(0) : null;
    }
}
