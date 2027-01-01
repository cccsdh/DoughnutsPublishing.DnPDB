namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a session of SQL Server has besides: temporary tables, nested transactions, and what its last statement did.</summary>
internal sealed partial class Session
{
    // Temporary tables and table variables. Nobody else sees them, so they need no lock and are not in the file.
    private Root? _temporary;

    /// <summary>What @@ROWCOUNT, @@ERROR and @@TRANCOUNT give.</summary>
    public long RowCount;
    public int LastError;
    public int TransactionCount { get; private set; }
    /// <summary>Whether the transaction can only be rolled back.</summary>
    public bool Doomed;
    /// <summary>SET NOCOUNT and SET XACT_ABORT.</summary>
    public bool NoCount, AbortsAll;
    /// <summary>How many procedures call each other, and the one that runs.</summary>
    public int Level;
    public ProcedureDef? Procedure { get; private set; }
    /// <summary>The error that a CATCH block is about.</summary>
    public HandledError? Handled;

    /// <summary>Whether an error ends the batch and its transaction.</summary>
    public bool AbortsOn(DnpDbException ex) => SqlServerErrors.Aborts(ex) || AbortsAll && !ex.IsRaised;

    private StatementResult ExecuteTSql(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        if (s is BatchStatement batch) return Batch.Run(this, batch, values, types, deadline, cancel);
        try
        {
            var r = Execute(s, values, types, deadline, cancel);
            LastError = 0;
            if (r.Cols != null)
            {
                var watched = new Watched(this, r);
                return new StatementResult(NoCount ? -1 : r.Affected, r.Cols, watched, r.Extend, r.Watch);
            }
            RowCount = Math.Max(r.Affected, 0);
            if (NoCount) r.Affected = -1;
            return r;
        }
        catch (DnpDbException ex) when (ex.SqlState != "57014")
        {
            Failed(ex);
            throw;
        }
    }

    private void Failed(DnpDbException ex)
    {
        LastError = ex.Number;
        RowCount = 0;
        ex.EndsBatch = AbortsOn(ex) || !SqlServerErrors.Continues(ex);
        if (AbortsOn(ex)) Rollback();
    }

    /// <summary>Rows that are counted while they are read. What fails then counts for the session too.</summary>
    private sealed class Watched(Session session, StatementResult rows) : IEnumerator<SqlValue[]>
    {
        private long _count;
        public SqlValue[] Current { get; private set; } = [];
        object System.Collections.IEnumerator.Current => Current;
        public void Reset() => throw new NotSupportedException();
        public void Dispose() => rows.Dispose();

        public bool MoveNext()
        {
            try
            {
                if (rows.Next() is { } row) { Current = row; _count++; return true; }
                session.RowCount = _count;
                return false;
            }
            catch (DnpDbException ex) when (ex.SqlState != "57014") { session.Failed(ex); throw; }
        }
    }

    // ---- Transactions, which only count when they are nested

    private void Transact(TransactionStatement t)
    {
        switch (t.Action)
        {
            case TxAction.Begin:
                if (_tx == null) Begin(t.Isolation);
                else TransactionCount++;
                break;
            case TxAction.Commit:
                if (_tx == null) throw Err.Make("25P01", "COMMIT has no BEGIN TRANSACTION that belongs to it.");
                if (Doomed) throw Err.Make("25P02", "The transaction cannot be committed any more. Roll it back.");
                if (TransactionCount > 1) TransactionCount--;
                else Commit();
                break;
            case TxAction.Rollback:
                if (_tx == null) throw Err.Make("25P01", "ROLLBACK has no BEGIN TRANSACTION that belongs to it.").As(3903);
                if (t.Savepoint is { } name && _tx.Savepoints.Exists(s => s.Name == name))
                {
                    if (Doomed) throw Err.Make("25P02", "The transaction can only be rolled back as a whole.");
                    RollbackTo(name);
                }
                else Rollback();
                break;
            case TxAction.Savepoint: Save(t.Savepoint!); break;
            case TxAction.RollbackTo: RollbackTo(t.Savepoint!); break;
            case TxAction.Release: ReleaseSavepoint(t.Savepoint!); break;
        }
    }

    // ---- Temporary tables

    private StatementResult WriteTemporary(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var own = _temporary ?? Root.Empty(Dialect);
        try
        {
            StatementResult result;
            if (s is ChangeStatement)
            {
                var root = Current.With(own.Fork(null));
                result = Changed(s, root, values, types, deadline, cancel);
                own = root.Temporary!;
            }
            else
            {
                var (changed, count) = new Ddl(Context(Current.With(own), null, values, deadline, cancel, types), own).Run(s);
                own = changed;
                result = new StatementResult(s is CreateTableStatement { As: not null } ? count : -1);
            }
            _temporary = own;
            return result;
        }
        catch (InsufficientExecutionStackException) { throw Err.Make("54001", "The statement is nested too deeply."); }
    }

    public TableDef? FindTable(ObjectName name) => (Parser.IsTemporary(name.Name) ? _temporary?.Catalog.Find(Dialect.DefaultSchema, name.Name) : Find(name)) as TableDef;
    public ProcedureDef? FindProcedure(ObjectName name) => Find(name) as ProcedureDef;
    private object? Find(ObjectName name) => Current.Catalog.Find(name.Schema ?? Schema, name.Name) ?? (name.Schema == null ? Current.Catalog.Find(Dialect.DefaultSchema, name.Name) : null);
    public List<TableDef> Tables() => [.. Current.Catalog.Tables];

    public void DropTemporary(Func<string, bool> which)
    {
        foreach (var t in _temporary?.Catalog.Tables.Where(t => which(t.Name)).ToList() ?? [])
            _temporary = _temporary!.WithTable(_temporary.Catalog.Without(t.Schema, t.Name), t, _ => null);
        if (_temporary?.Catalog.IsEmpty == true && _tx == null) _temporary = null;
    }

    // A rollback does not reach table variables
    private Root? Restored(Root? before)
    {
        if (_temporary == null) return before;
        var now = _temporary;
        foreach (var t in now.Catalog.Tables.Where(t => t.Name[0] == '@'))
        {
            before ??= Root.Empty(Dialect);
            before = before.WithTable(before.Catalog.With(t.Schema, t.Name, t), t, token => now.Table(t.Id).Redefine(t, token, now.Table(t.Id).Identity));
        }
        return before;
    }

    // ---- Procedures

    public sealed record Saved(ProcedureDef? Procedure, long? Identity, bool NoCount, bool AbortsAll, HashSet<string> Tables, HandledError? Handled);
    private const char Hidden = '\u0001';

    /// <summary>Begins a procedure, or statements in a string. Table variables of the caller are out of sight, and its settings come back later.</summary>
    public Saved Enter(ProcedureDef? p)
    {
        Rename(n => n[0] == '@' ? n + Hidden : n);
        var saved = new Saved(Procedure, ScopeIdentity, NoCount, AbortsAll, [.. _temporary?.Catalog.Tables.Select(t => t.Name) ?? []], Handled);
        Level++;
        if (p != null) Procedure = p;
        ScopeIdentity = null;
        return saved;
    }

    public void Leave(Saved s)
    {
        DropTemporary(n => !s.Tables.Contains(n));
        Rename(n => n[0] == '@' && n[^1] == Hidden ? n[..^1] : n);
        Level--;
        (Procedure, ScopeIdentity, NoCount, AbortsAll, Handled) = (s.Procedure, s.Identity, s.NoCount, s.AbortsAll, s.Handled);
    }

    private void Rename(Func<string, string> name)
    {
        foreach (var t in _temporary?.Catalog.Tables.ToList() ?? [])
            if (name(t.Name) is var next && next != t.Name) _temporary = _temporary!.WithCatalog(_temporary.Catalog.Without(t.Schema, t.Name).With(t.Schema, next, t with { Name = next }));
    }

    // ---- sp_rename

    /// <summary>The statement that sp_rename stands for.</summary>
    public Statement Renaming(ObjectName from, string text, string to, string? kind)
    {
        if (kind is "COLUMN" or "INDEX")
        {
            // table.column or schema.table.column
            var at = text.LastIndexOf('.');
            var last = from.Name;
            if (at < 0 || Parser.TryName(text[..at], Dialect) is not { } table) throw Err.Make("22023", $"'{text}' names no {kind.ToLowerInvariant()}.");
            return kind == "COLUMN" ? new AlterTableStatement(table, [new RenameColumn(last, to)]) { Writes = true } : new RenameStatement("INDEX", new ObjectName(table.Schema, table.Name + "\0" + last), to) { Writes = true };
        }
        return Find(from) switch
        {
            TableDef => new RenameStatement("TABLE", from, to) { Writes = true },
            SequenceDef => new RenameStatement("SEQUENCE", from, to) { Writes = true },
            ViewDef or ProcedureDef => throw Err.Unsupported("Renaming a view or procedure"),
            _ => throw Err.Make("42704", $"There is no {from}.")
        };
    }
}
