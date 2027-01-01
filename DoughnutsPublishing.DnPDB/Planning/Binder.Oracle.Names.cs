namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Where names of Oracle lead: to tables of the session, through synonyms, and to views whose changes are looked at.</summary>
internal sealed partial class Binder
{
    private object? FindOra(ObjectName name)
    {
        for (var steps = 0; ; steps++)
        {
            var own = name.Schema ?? schema;
            if (root.Temporary != null)
            {
                UsesTemporary = true;
                if (root.Temporary.Catalog.Find(own, name.Name) is { } mine) return mine;
            }
            var found = root.Catalog.Find(own, name.Name) ?? (name.Schema == null ? root.Catalog.Find("PUBLIC", name.Name) : null);
            if (found is not SynonymDef synonym)
                return found == null && steps > 0 && _dialect.Views!(name.Schema!, name.Name) == null ? throw Err.Make("42P01", $"The synonym for {name} is no longer valid.").As(980) : found;
            if (steps > 20) throw Err.Make("42P19", $"The synonym {synonym.Name} refers to itself.").As(1775);
            name = new ObjectName(synonym.Target, synonym.TargetName);
        }
    }

    /// <summary>The name that synonyms lead to, for views of the system.</summary>
    private ObjectName Meant(ObjectName name)
    {
        for (var steps = 0; steps < 20 && (root.Catalog.Find(name.Schema ?? schema, name.Name) ?? (name.Schema == null ? root.Catalog.Find("PUBLIC", name.Name) : null)) is SynonymDef s; steps++) name = new ObjectName(s.Target, s.TargetName);
        return name;
    }

    private TableDef ChangeableOra(TableDef t, int position)
    {
        if (t.Materialized != null) throw Err.Make("42809", $"The materialized view {t.Name} cannot be changed.", position).As(1732);
        return t.ReadOnly ? throw Err.Make("25006", $"Table \"{t.Schema}\".\"{t.Name}\" is read only.", position).As(12081) : t;
    }

    /// <summary>Lets no change through a view that is only read, and with WITH CHECK OPTION none that the view would not show.</summary>
    private (ChangePlan, TableDef) GuardedOra(ObjectName name, bool deletes, int position, Func<(ChangePlan, TableDef)> change)
    {
        var views = new List<ViewDef>();
        for (var v = ViewOf(name); v != null && !views.Contains(v);)
        {
            views.Add(v);
            v = v.Query(_dialect).Body is SelectBody { From: [NamedTable { Name: var below }] } ? new Binder(root, v.Schema, [], false).ViewOf(below) : null;
        }
        if (views.Exists(v => v.Check == "READ")) throw Err.Make("42809", $"The view {name} is read only.", position).As(42399);
        var (plan, table) = change();
        if (deletes || !views.Exists(v => v.Check == "CHECK")) return (plan, table);
        var guards = new List<Bound_>();
        foreach (var v in views.Where(v => v.Check == "CHECK"))
        {
            var b = new Binder(root, v.Schema, [], false) { _slots = _slots, _caches = _caches };
            guards.Add(b.Identified(() => b.Inline(this, v.Query(_dialect))));
        }
        return (new GuardedPlan(plan, [.. guards.Select(g => (g.Op, g.Slot))]) { Output = plan.Output }, table);
    }
}
