namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The triggers of Firebird that belong to no table: for connections, transactions and definitions.</summary>
internal sealed partial class Session
{
    // What these triggers do does not fire them again
    private bool _fires;
    private bool HasOn(string what) => Dialect.Firebird && !_fires && _alone == null && Seen.Catalog is { HasUnits: true } known && known.Library.TriggersFor(what).Length > 0;
    private bool HasOnTransaction => Dialect.Firebird && Seen.Catalog.HasUnits && (HasOn("TRANSACTION START") || HasOn("TRANSACTION COMMIT") || HasOn("TRANSACTION ROLLBACK"));

    private void FireOn(string what)
    {
        if (!HasOn(what)) return;
        _fires = true;
        try { Execute(new FbFireStatement(what), [], [], 0, default); }
        catch (DnpDbException ex) { throw FirebirdErrors.Shown(FirebirdErrors.Translated(ex)); }
        finally { _fires = false; }
    }

    private StatementResult FireAll(FbFireStatement s, Ctx c)
    {
        foreach (var u in c.Root.Catalog.Library.TriggersFor(s.What)) Fire(u, c);
        return new StatementResult(0);
    }

    /// <summary>Runs a trigger that has no row.</summary>
    public void Fire(PsUnitCode u, Ctx c)
    {
        u.Ready(c.Root);
        if (u.Error != null || u.Trigger is not { } code) throw u.Error ?? Err.Internal(u.Name);
        Firing(null, () =>
        {
            var f = new PsFrame(code.Level, null, new PsRun(c));
            f.Values[PsTriggerCode.Inserting] = f.Values[PsTriggerCode.Updating] = f.Values[PsTriggerCode.Deleting] = SqlValue.Bool(false);
            return Deeper(() => code.Parts[0].Run(f));
        });
    }

    /// <summary>ON CONNECT. If such a trigger fails, there is no connection.</summary>
    public void Connected()
    {
        if (!HasOn("CONNECT")) return;
        Within("CONNECT");
    }

    private void Disconnected()
    {
        if (!HasOn("DISCONNECT")) return;
        try { Within("DISCONNECT"); }
        // Nobody is there any more who could hear of it
        catch (DnpDbException) { }
    }

    private void Within(string what)
    {
        Begin(null);
        try
        {
            FireOn(what);
            Commit();
        }
        catch { Rollback(); throw; }
    }

    // A statement of its own is a transaction too, which the triggers for transactions see
    private StatementResult Enclosed(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        Begin(null);
        try
        {
            StatementResult made;
            using (var r = Execute(s, values, types, deadline, cancel))
            {
                if (r.Cols == null) made = new StatementResult(Math.Max(r.Affected, 0)) { Messages = r.Messages };
                else
                {
                    var rows = new List<SqlValue[]>();
                    while (r.Next() is { } row) rows.Add(row);
                    made = new StatementResult(r.Affected, r.Cols, rows.GetEnumerator()) { Messages = r.Messages };
                }
            }
            Commit();
            return made;
        }
        catch { Rollback(); throw; }
    }

    private Dictionary<string, string>? _defining;

    /// <summary>Runs a trigger for a definition, which finds in DDL_TRIGGER what is going on.</summary>
    public void Fire(PsUnitCode u, Ctx c, Dictionary<string, string> about)
    {
        var before = _defining;
        _defining = about;
        try { Fire(u, c); }
        catch (DnpDbException ex)
        {
            var was = FirebirdErrors.Translated(ex);
            var made = was.Restated("42000", was.Number);
            (made.Thrown, made.IsSettled) = (was.Thrown, true);
            made.Traces.AddRange(was.Traces);
            throw made;
        }
        finally { _defining = before; }
    }
}
