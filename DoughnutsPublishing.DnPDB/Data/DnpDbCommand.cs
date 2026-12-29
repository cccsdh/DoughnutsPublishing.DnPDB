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

    public DnpDbCommand() { }
    public DnpDbCommand(string commandText, DnpDbConnection? connection = null) { CommandText = commandText; Connection = connection; }

    [AllowNull] public override string CommandText { get; set => field = value ?? ""; } = "";
    /// <summary>In seconds; 0 is no limit. Applies to getting the first row, and again to each further one.</summary>
    public override int CommandTimeout
    {
        get => _timeout ?? Connection?.DefaultTimeout ?? 30;
        set => _timeout = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public override CommandType CommandType
    {
        get => CommandType.Text;
        set { if (value != CommandType.Text) throw new NotSupportedException("Only CommandType.Text is supported."); }
    }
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
        try { return Database.ScriptFor(CommandText, session.Strict, session.Dialect); }
        catch (DnpDbException ex) { throw ex.Locate(CommandText); }
    }

    private DnpDbDataReader Start(CommandBehavior behavior, CancellationToken cancel)
    {
        var script = Script();
        var values = script.Parameters.Count == 0 ? [] : new SqlValue[script.Parameters.Count];
        var types = script.Parameters.Count == 0 ? [] : new SqlType[script.Parameters.Count];
        for (int i = 0, next = 0; i < values.Length; i++)
        {
            var name = script.Parameters[i];
            // Those without a name go by their order
            var k = name == null ? next++ : Parameters.IndexOf(name);
            if (k < 0 || k >= Parameters.Count) throw Err.Make("07001", name == null ? $"Parameter {i + 1} has no value." : $"Parameter {name} has no value.");
            var p = (DnpDbParameter)Parameters[k];
            (values[i], types[i]) = Clr.From(p.Value, p.Declared);
        }
        var source = _running = CancellationTokenSource.CreateLinkedTokenSource(cancel);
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
