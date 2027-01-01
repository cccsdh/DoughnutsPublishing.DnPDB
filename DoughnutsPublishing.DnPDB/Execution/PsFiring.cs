namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The triggers of Oracle that one statement fires. Those that are compound keep their variables until it ends.</summary>
internal sealed class PsFiring
{
    private readonly Ctx _c;
    private readonly TriggerEvent _event;
    private readonly HashSet<string>? _columns;
    private readonly int? _table;
    private readonly (PsUnitCode Unit, PsTriggerCode Code, PsFrame? Frame)[] _all;
    private readonly int[] _shown;
    /// <summary>Whether triggers for rows may look at the table, because the statement writes a single row.</summary>
    public bool IsSingle { get; init; }

    public static bool Has(Root root, string schema, string name) => root.Catalog.HasUnits && root.Catalog.Library.TriggersOn(schema, name).Length > 0;

    /// <param name="c">The statement.</param>
    /// <param name="t">Its table, or a view as one.</param>
    /// <param name="e">What it does.</param>
    /// <param name="set">The columns that an UPDATE sets.</param>
    /// <param name="isView">Whether it is a view, which has no rows of its own.</param>
    public PsFiring(Ctx c, TableDef t, TriggerEvent e, HashSet<string>? set, bool isView)
    {
        (_c, _event, _columns, _table) = (c, e, set, isView ? null : t.Id);
        _all = [.. c.Root.Catalog.Library.TriggersOn(t.Schema, t.Name).Where(u => Wants(u)).Select(u =>
        {
            u.Ready(c.Root);
            if (u.Error != null && t.Dialect.Firebird) throw u.Error;
            if (u.Error != null || u.Trigger is not { } code) throw Err.Make("42601", $"trigger '{u.Def.Schema}.{u.Def.Name}' is invalid and failed re-validation{(u.Error == null ? "" : ": " + u.Error.Message)}").As(4098);
            return (u, code, (PsFrame?)null);
        })];
        _shown = _all.Length == 0 ? [] : Array.ConvertAll(_all[0].Code.Row.Fields!, f => Array.FindIndex(t.Columns, k => k.Name == f.Name));

        bool Wants(PsUnitCode u)
        {
            try { return u.Def.Parsed.Trigger is { } g && (g.Events & e) != 0 && (e != TriggerEvent.Update || g.Columns.Count == 0 || set == null || g.Columns.Exists(set.Contains)); }
            // One that cannot even be read stands in the way of everything
            catch (DnpDbException) { return true; }
        }
    }

    /// <summary>Whether something fires at a time.</summary>
    public bool Any(TriggerTime time, bool row) => Array.Exists(_all, t => t.Code.Parts.Exists(p => p.Time == time && p.Row == row));

    /// <summary>Fires what belongs to a time. Triggers before the change can put other values into the new row.</summary>
    public void Fire(TriggerTime time, bool row, SqlValue[]? old = null, SqlValue[]? made = null)
    {
        for (var i = 0; i < _all.Length; i++)
        {
            var (unit, code, kept) = _all[i];
            foreach (var part in code.Parts)
            {
                if (part.Time != time || part.Row != row) continue;
                var at = i;
                _c.Session.Firing(row && !IsSingle && !_c.Session.Dialect.Firebird ? _table : null, () =>
                {
                    var frame = kept;
                    if (frame == null)
                    {
                        frame = new PsFrame(code.Level, null, new PsRun(_c));
                        if (unit.Def.IsFb && ++frame.Run.Depth > FbProc.Deepest) throw Err.Make("54001", "Too many concurrent executions of the same request").As(335544663);
                        frame.Values[PsTriggerCode.Inserting] = SqlValue.Bool(_event == TriggerEvent.Insert);
                        frame.Values[PsTriggerCode.Updating] = SqlValue.Bool(_event == TriggerEvent.Update);
                        frame.Values[PsTriggerCode.Deleting] = SqlValue.Bool(_event == TriggerEvent.Delete);
                        if (_columns != null) frame.Values[PsTriggerCode.Columns] = SqlValue.Object(_columns);
                        frame.Values[PsTriggerCode.New] = frame.Values[PsTriggerCode.Old] = Ps.Begin(code.Row, frame.Ctx);
                        if (code.Tree.Compound != null)
                        {
                            foreach (var act in code.Start) act(frame);
                            _all[at].Frame = kept = frame;
                        }
                    }
                    if (row)
                    {
                        frame.Values[PsTriggerCode.New] = Seen(made, frame, code);
                        frame.Values[PsTriggerCode.Old] = Seen(old, frame, code);
                    }
                    if (code.When != null && !frame.Eval(code.When).IsTrue) return 0;
                    try { _c.Session.Deeper(() => code.Autonomous ? _c.Session.Alone(frame.Run, r => { part.Run(new PsFrame(frame, r)); return SqlValue.Null; }) : Run()); }
                    catch (DnpDbException ex) when (!unit.Def.IsFb) { ex.IsSettled = true; throw; }
                    if (made == null || time == TriggerTime.After) return 0;
                    var values = frame.Values[PsTriggerCode.New].AsArray;
                    for (var k = 0; k < _shown.Length; k++) if (_shown[k] >= 0) made[_shown[k]] = values[k];
                    return 0;

                    SqlValue Run() { part.Run(frame); return SqlValue.Null; }
                });
            }
        }
    }

    private SqlValue Seen(SqlValue[]? row, PsFrame f, PsTriggerCode code) => row == null ? Ps.Begin(code.Row, f.Ctx) : SqlValue.Array(Array.ConvertAll(_shown, i => i < 0 ? SqlValue.Null : row[i]));
}
