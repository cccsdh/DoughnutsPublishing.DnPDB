namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Changes of views: those that show one table are written through, and for others there are triggers INSTEAD OF.</summary>
internal sealed partial class Binder
{
    /// <summary>A view through which a table is written. Origins are the columns of the table, or -1 for what is computed.</summary>
    private sealed record WrittenView(ViewDef Def, TableDef Table, Col[] Cols, int[] Origins, List<(int Slot, X[] Items)> Steps);

    // The view that a change names, if it names one
    private ViewDef? ViewOf(ObjectName name) => (_dialect.Postgres ? FindPg(name) : _dialect.Oracle ? FindOra(name) : _dialect.Firebird ? Find<ViewDef>(name) : null) as ViewDef;

    private bool IsInstead(ViewDef v, TriggerEvent e) => _dialect.Oracle ? IsInsteadOra(v, e) : _dialect.Firebird ? IsInsteadFb(v, e) : Array.Exists(v.Triggers, g => !g.Disabled && g.Time == TriggerTime.InsteadOf && (g.Events & e) != 0);

    // A view stands for a table without any rules while triggers do the work
    private TableDef Standing(ViewDef v) => new(int.MaxValue, v.Schema, v.Name, [.. RowType(v).Fields!.Select(c => new ColumnDef(c.Name, c.Type))]) { Dialect = _dialect };
    private TriggerSet? TriggersOf(ViewDef v, TableDef standing) => _dialect.Oracle || _dialect.Firebird ? null : new(v.Schema, v.Name, v.Triggers, [.. Enumerable.Range(0, standing.Columns.Length)], [.. standing.Columns.Select(c => new Col(c.Name, c.Type))], root);

    private WrittenView Written(ViewDef v, int position)
    {
        var q = v.Query(_dialect);
        if (q is not { With: null, Offset: null, Fetch: null, Body: SelectBody { Distinct: false, DistinctOn: null, GroupBy: null, Having: null, From: [NamedTable from] } s }) throw No();
        var b = new Binder(root, v.Path ?? v.Schema, [], false) { _slots = _slots, _caches = _caches };
        WrittenView? inner = null;
        TableDef table;
        if (b.ViewOf(from.Name) is { } below) table = (inner = b.Written(below, position)).Table;
        else table = b.Find<TableDef>(from.Name) is { Materialized: null } t ? t : throw No();
        var slot = b.NewSlot();
        var source = new Source(from.Alias ?? from.Name.Name, null, slot, Rename(inner?.Cols ?? ColsOf(table), from.Columns, from.Name.Name));
        List<X> items;
        Col[] cols;
        try { (items, cols) = b.Items(s.Items, new Scope(null, null) { Sources = [source], Place = "SELECT" }); }
        // Aggregates and functions that give rows
        catch (DnpDbException ex) when (ex.SqlState is "42803" or "0A000") { throw No(); }
        (_slots, _caches) = (b._slots, b._caches);
        cols = [.. cols.Select((c, i) => c with { Name = v.Columns != null && i < v.Columns.Length ? v.Columns[i] : c.Name, Hidden = false })];
        var origins = items.Select(x => x is XCol c && c.Slot == slot ? inner?.Origins[c.Ordinal] ?? c.Ordinal : -1).ToArray();
        return new WrittenView(v, table, cols, origins, [.. inner?.Steps ?? [], (slot, [.. items])]);

        DnpDbException No() => Err.Make("55000", $"The view {v.Name} cannot be written through. It would have to show the rows of one table, without DISTINCT, GROUP BY, LIMIT and the like, or have a trigger INSTEAD OF.", position) is var no && _dialect.Oracle ? no.As(1732) : no;
    }

    /// <summary>Whether rows can be put into a view.</summary>
    public static bool Takes(Root root, ViewDef v)
    {
        if (new Binder(root, v.Path ?? v.Schema, [], false).IsInstead(v, TriggerEvent.Insert)) return true;
        try { return Array.Exists(new Binder(root, v.Path ?? v.Schema, [], false).Written(v, -1).Origins, i => i >= 0); }
        catch (DnpDbException) { return false; }
    }

    private int OriginOf(WrittenView v, string name, int position)
    {
        var i = Array.FindIndex(v.Cols, c => c.Name == name);
        if (i < 0) throw Err.Make("42703", $"{v.Def.Name} has no column {name}.", position);
        return v.Origins[i] >= 0 ? v.Origins[i] : throw (_dialect.Firebird ? ReadOnlyFb(name, position) : Err.Make("0A000", $"Column {name} of the view {v.Def.Name} is computed, and cannot be set.", position));
    }

    // Columns of the table for those of the view. Without names, all of the view; -1 for what is computed.
    private int[] Targets(WrittenView v, List<string>? names, int position)
    {
        if (names == null) return v.Origins;
        var columns = names.Select(n => OriginOf(v, n, position)).ToArray();
        return columns.Distinct().Count() == columns.Length ? columns : throw Err.Make("42701", "A column is named twice.", position);
    }

    // UPDATE and DELETE on a view with triggers INSTEAD OF
    private (ChangePlan, TableDef) Instead(ChangeStatement s, ViewDef v, TriggerEvent e, string? alias, Expr? where, ObjectName name, Cte_? ctes)
    {
        var t = Standing(v);
        var bound = new List<From> { BindFrom(new NamedTable(name, alias, null) { Pos = s.Pos }, null, ctes, []) };
        var target = bound[0].Sources[0];
        foreach (var x in s.From ?? []) bound.Add(BindFrom(x, null, ctes, bound));
        var scope = new Scope(null, ctes) { Sources = [.. bound.SelectMany(f => f.Sources)], Merged = [.. bound.SelectMany(f => f.Merged)], Place = "WHERE" };
        CheckNames(scope.Sources);
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        var op = Plan(bound.Select(f => f.Rel).Aggregate((a, b) => new JoinRel(JoinKind.Inner, a, b, [])), conditions, SlotSet.Empty);
        scope.Place = "SET";
        // Its columns stand where those of the view do
        var set = s is UpdateStatement update ? Assignments(t, update.Set, scope, new Source(target.Alias, target.Schema, target.Slot, target.Cols) { Table = t }) : null;
        return (new InsteadPlan(t, TriggersOf(v, t), e, op, target.Slot, [], set) { Output = Returning(s, t, scope.Sources.FindAll(x => x != target)) }, t);
    }
}
