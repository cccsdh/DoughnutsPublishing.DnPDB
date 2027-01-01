namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The triggers of a table or view, ready to run. NEW and OLD are the columns that a user sees.</summary>
internal sealed class TriggerSet
{
    public sealed record Item(TriggerDef Def, X? When);

    private readonly int[] _shown;
    private readonly int _caches;
    private readonly string _schema, _name;
    private readonly long _id;
    /// <summary>In the order in which they fire: by name.</summary>
    public Item[] Items { get; }
    public SqlType Row { get; }

    public TriggerSet(TableDef t, Root root) : this(t.Schema, t.Name, t.Triggers, [.. t.Columns.Select((c, i) => (c, i)).Where(p => !p.c.Hidden).Select(p => p.i)], [.. t.Shown.Select(c => new Col(c.Name, c.Type))], root) { }

    public TriggerSet(string schema, string name, TriggerDef[] triggers, int[] shown, Col[] cols, Root root)
    {
        (_schema, _name, _shown) = (schema, name, shown);
        _id = PostgreSqlCatalog.Of(root.Catalog).Relation(schema, name)?.Id ?? 0;
        Row = new SqlType(SqlTypeCode.Array) { Variant = Variant.Row, Fields = cols };
        var b = new Binder(root, schema, [], false);
        var (made, old) = (b.NewSlot(), b.NewSlot());
        Items = [.. triggers.OrderBy(g => g.Name, StringComparer.Ordinal).Select(g =>
        {
            if (g.When == null) return new Item(g, null);
            var sources = new List<Source>();
            if (g.Row && (g.Events & (TriggerEvent.Insert | TriggerEvent.Update)) != 0) sources.Add(new Source("new", null, made, cols));
            if (g.Row && (g.Events & (TriggerEvent.Delete | TriggerEvent.Update)) != 0) sources.Add(new Source("old", null, old, cols));
            foreach (var word in Lexer.Read(g.When, root.Catalog.Dialect))
                if (word is { Kind: TokenKind.Word, Text: "NEW" or "OLD" } && ((word.Text == "NEW" ? TriggerEvent.Delete : TriggerEvent.Insert) & g.Events) != 0 || word is { Kind: TokenKind.Word, Text: "NEW" or "OLD" } && !g.Row)
                    throw Err.Make("42P17", $"The WHEN of trigger {g.Name} cannot use {word.Text}, which does not exist for all that fires it.");
            var x = b.Condition(Parser.ParseExpression(g.When, root.Catalog.Dialect), new Scope(null, null) { Sources = sources, Place = "WHEN" }, "WHEN");
            return new Item(g, x.HasSubquery ? throw Err.Unsupported("A subquery in WHEN") : x);
        })];
        _caches = b.Caches;
    }

    public SqlValue[] Seen(SqlValue[] row) => Array.ConvertAll(_shown, i => row[i]);

    public bool Holds(Item item, Ctx c, SqlValue[]? old, SqlValue[]? made)
    {
        if (item.When == null) return true;
        var own = new Ctx { Root = c.Root, Session = c.Session, Params = [], Rows = [made == null ? null : Seen(made), old == null ? null : Seen(old)], Cache = new object?[_caches], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline };
        return item.When.Eval(own).IsTrue;
    }

    /// <summary>Calls the function. Gives the row that it returns, or null.</summary>
    public SqlValue[]? Call(Item item, Ctx c, TriggerEvent e, SqlValue[]? old, SqlValue[]? made, List<(SqlValue[]? Old, SqlValue[]? New)>? all)
    {
        var g = item.Def;
        var function = Array.Find(c.Root.Catalog.Routines(g.Schema, g.Function), f => f.Head.IsTrigger) ?? throw Err.Make("42883", $"The function {g.Function} of trigger {g.Name} is gone.");
        var tables = new List<(string Name, SqlValue Rows)>();
        if (g.OldTable != null) tables.Add((g.OldTable, Together(all!.Select(x => x.Old))));
        if (g.NewTable != null) tables.Add((g.NewTable, Together(all!.Select(x => x.New))));
        var (row, type) = Invocation.Trigger(function.In(c.Root), c, [.. tables.Select(t => SqlType.ArrayOf(Row with { Domain = "\0" + t.Name }))], (values, types) =>
        {
            for (var i = 0; i < tables.Count; i++) values[values.Length - tables.Count + i] = tables[i].Rows;
            if (g.Row) types[0] = types[1] = Row;
            else types[0] = types[1] = Row with { Fields = null };
            if (made != null) values[0] = SqlValue.Array(Seen(made));
            if (old != null) values[1] = SqlValue.Array(Seen(old));
            var d = c.Session.Dialect;
            SqlValue[] more =
            [
                d.String(g.Name), d.String(g.Time switch { TriggerTime.Before => "BEFORE", TriggerTime.After => "AFTER", _ => "INSTEAD OF" }), d.String(g.Row ? "ROW" : "STATEMENT"), d.String(e.ToString().ToUpperInvariant()), SqlValue.Int(_id),
                d.String(_name), d.String(_name), d.String(_schema), SqlValue.Int(g.Arguments.Length), SqlValue.Array(Array.ConvertAll(g.Arguments, d.String))
            ];
            more.CopyTo(values, 2);
        });
        if (row.IsNull) return null;
        if (type.Variant != Variant.Row) throw Err.Make("42804", $"The function {g.Function} of trigger {g.Name} has to return a row.");
        // What comes after the change goes nowhere
        if (g.Time == TriggerTime.After || !g.Row || ReferenceEquals(type.Fields, Row.Fields)) return row.AsArray;
        if (type.Fields is not { } fields || fields.Length != Row.Fields!.Length) throw Err.Make("42804", $"The row that {g.Function} returns has other columns than {_name}.");
        return [.. row.AsArray.Select((v, i) => Convert.Store(PostgreSqlText.Cast(v, fields[i].Type, Row.Fields[i].Type with { Length = -1 }, c.Zone), Row.Fields[i].Type, fields[i].Name, c.Zone))];

        SqlValue Together(IEnumerable<SqlValue[]?> rows) => SqlValue.Array([.. rows.Where(r => r != null).Select(r => SqlValue.Array(Seen(r!)))]);
    }

    /// <summary>Puts what a trigger returned into a row as it is stored.</summary>
    public SqlValue[] Into(SqlValue[] row, SqlValue[] seen)
    {
        var next = (SqlValue[])row.Clone();
        for (var i = 0; i < _shown.Length; i++) next[_shown[i]] = seen[i];
        return next;
    }
}

/// <summary>Fires the triggers of a table while one statement changes it. Rows are then written one by one, because each trigger sees what came before.</summary>
internal sealed class Firing
{
    private readonly Ctx _c;
    private readonly Writer _w;
    private readonly TableDef _t;
    private readonly TriggerSet _set;
    private readonly TriggerEvent _event;
    private readonly HashSet<string>? _columns;
    // Those of MySQL, which run for each row, as soon as it is their turn
    private readonly TriggerDef[]? _programs;
    private readonly PsFiring? _oracle;
    private readonly TriggerDef[]? _duck;
    private readonly List<(SqlValue[]? Old, SqlValue[]? New)> _all = [];

    /// <summary>Whether a table has triggers that fire.</summary>
    public static bool Has(Ctx c, TableDef t) => t.Triggers.Length > 0 && !c.Session.IsReplica || (t.Dialect.Oracle || t.Dialect.Firebird) && PsFiring.Has(c.Root, t.Schema, t.Name);

    /// <summary>Begins with the triggers BEFORE ... FOR EACH STATEMENT. An UPDATE has the columns that it sets.</summary>
    public Firing(Ctx c, Writer w, TableDef t, TriggerEvent e, IEnumerable<int>? set = null, bool single = false)
    {
        (_c, _w, _t, _event) = (c, w, t, e);
        if (t.Dialect.Oracle || t.Dialect.Firebird)
        {
            _set = null!;
            _oracle = new PsFiring(c, t, e, set?.Select(i => t.Columns[i].Name).ToHashSet(), false) { IsSingle = single };
            _oracle.Fire(TriggerTime.Before, false);
            return;
        }
        if (t.Dialect.MySql) { _programs = Array.FindAll(t.Triggers, g => g.Events == e); _set = null!; return; }
        if (t.Dialect.Duck)
        {
            _set = null!;
            var names = set?.Select(i => t.Columns[i].Name).ToHashSet(t.Names);
            _duck = [.. t.Triggers.Where(g => g.Events == e && (g.Columns.Length == 0 || names == null || Array.Exists(g.Columns, names.Contains))).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
            foreach (var g in _duck) if (g.Time == TriggerTime.Before) DuckTriggers.Fire(c, t, g, []);
            return;
        }
        _set = t.Fires(c.Root);
        _columns = set?.Select(i => t.Columns[i].Name).ToHashSet();
        w.Waits = true;
        foreach (var g in Of(TriggerTime.Before, false)) if (_set.Holds(g, c, null, null)) _set.Call(g, c, e, null, null, null);
    }

    private IEnumerable<TriggerSet.Item> Of(TriggerTime time, bool row) => _set.Items.Where(i => i.Def is var g && !g.Disabled && g.Time == time && g.Row == row && (g.Events & _event) != 0
        && (_event != TriggerEvent.Update || g.Columns.Length == 0 || _columns == null || Array.Exists(g.Columns, _columns.Contains)));

    // The row to write, or null if a trigger does not want it
    private SqlValue[]? Before(SqlValue[]? old, SqlValue[]? made, RowMaker? maker = null)
    {
        if (_oracle != null) { _oracle.Fire(TriggerTime.Before, true, old, made); return made ?? old; }
        if (_duck != null) return made ?? old;
        if (_programs != null)
        {
            foreach (var g in _programs) if (g.Time == TriggerTime.Before && ProgramRun.Fire(g.Program!, _t, _c, old, made, maker?.Last != null)) maker!.Renumbered(made!);
            return made ?? old;
        }
        foreach (var g in Of(TriggerTime.Before, true))
        {
            if (!_set.Holds(g, _c, old, made)) continue;
            if (_set.Call(g, _c, _event, old, made, null) is not { } next) return null;
            if (made != null) made = _set.Into(made, next);
        }
        return made ?? old;
    }

    private void After(SqlValue[]? old, SqlValue[]? made)
    {
        if (_oracle != null) { _oracle.Fire(TriggerTime.After, true, old, made); return; }
        if (_programs != null)
        {
            // Foreign keys are looked at before
            _w.Finish();
            foreach (var g in _programs) if (g.Time == TriggerTime.After) ProgramRun.Fire(g.Program!, _t, _c, old, made, false);
            return;
        }
        _all.Add((old, made));
        if (_duck != null) return;
        foreach (var g in Of(TriggerTime.After, true))
        {
            if (!_set.Holds(g, _c, old, made)) continue;
            if (g.Def.Deferrable && _c.Session.IsDeferred(g.Def.Name, g.Def.Deferred)) _c.Session.Defer(g.Def.Name, w => _set.Call(g, w.Context, _event, old, made, _all));
            else _w.Queue(() => _set.Call(g, _c, _event, old, made, _all));
        }
    }

    /// <summary>Has the triggers AFTER ... FOR EACH STATEMENT fire once the rest is done.</summary>
    public void End()
    {
        if (_programs != null) return;
        if (_duck != null) { foreach (var g in _duck) if (g.Time == TriggerTime.After) _w.Queue(() => DuckTriggers.Fire(_c, _t, g, _all)); return; }
        if (_oracle != null) { _w.Queue(() => _oracle.Fire(TriggerTime.After, false)); return; }
        foreach (var g in Of(TriggerTime.After, false)) if (_set.Holds(g, _c, null, null)) _w.Queue(() => _set.Call(g, _c, _event, null, null, _all));
    }

    // Whether the row is still as the statement found it
    private bool Still(SqlValue[] old)
    {
        if (_c.Root.Table(_t.Id).Rows.TryGet(old[^1].Bits, out var now) && ReferenceEquals(now, old)) return true;
        // Another change of the same statement was first
        if (_c.Late != null) return false;
        throw Err.Make("27000", $"A row of \"{_t.Name}\" was changed by a trigger or function of the statement that wants to change it.");
    }

    public SqlValue[]? Insert(RowMaker maker, int[] columns, SqlValue[] values, bool overrideUser)
    {
        if (Prepared(maker, columns, values, overrideUser) is not { } row) return null;
        Insert(row);
        return row;
    }

    /// <summary>A row that can still turn out to be in conflict with another.</summary>
    public SqlValue[]? Prepared(RowMaker maker, int[] columns, SqlValue[] values, bool overrideUser)
    {
        if (Before(null, maker.Draft(columns, values, overrideUser), maker) is not { } row) return null;
        maker.Complete(row);
        maker.Finish(row);
        return row;
    }

    public void Insert(SqlValue[] row)
    {
        _w.Insert(_t, [row]);
        After(null, row);
    }

    public SqlValue[]? Update(RowMaker maker, SqlValue[] old, Assign[] set, Ctx c) => Still(old) ? Update(old, maker.Revised(old, set, c), maker.Finish) : null;

    public SqlValue[]? Update(SqlValue[] old, SqlValue[] made, Action<SqlValue[]> finish)
    {
        if (!Still(old) || Before(old, made) is not { } row || !Still(old)) return null;
        finish(row);
        _w.Update(_t, [(old, row)]);
        After(old, row);
        return row;
    }

    public bool Delete(SqlValue[] old)
    {
        if (!Still(old) || Before(old, null) == null || !Still(old)) return false;
        _w.Delete(_t, [old]);
        After(old, null);
        return true;
    }

    /// <summary>For TRUNCATE, which has no rows.</summary>
    public static void Truncate(Ctx c, TableDef t, TriggerTime time)
    {
        if (!Has(c, t)) return;
        var set = t.Fires(c.Root);
        foreach (var g in set.Items) if (!g.Def.Disabled && g.Def.Time == time && (g.Def.Events & TriggerEvent.Truncate) != 0) set.Call(g, c, TriggerEvent.Truncate, null, null, []);
    }
}

/// <summary>INSERT, UPDATE and DELETE on a view whose triggers INSTEAD OF do the work.</summary>
internal sealed class InsteadPlan(TableDef view, TriggerSet? triggers, TriggerEvent what, Op source, int slot, int[] columns, Assign[]? set) : ChangePlan(view)
{
    public override Op Source => source;
    public override string Label => $"{what} instead of {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        c.Before ??= c.Root.Freeze();
        var (old, made) = (new List<SqlValue[]>(), new List<SqlValue[]>());
        var output = Output?.Begin(c);
        var n = 0;
        var oracle = triggers == null ? new PsFiring(c, Table, what, set?.Select(a => Table.Columns[a.Column].Name).ToHashSet(), true) : null;
        foreach (var _ in source.Run(c))
        {
            var width = Table.Columns.Length;
            var from = c.Rows[slot]!;
            // One more, since rows have their number at the end
            SqlValue[]? before = what == TriggerEvent.Insert ? null : [.. from[..width], SqlValue.Null], after = what == TriggerEvent.Delete ? null : before == null ? new SqlValue[width + 1] : (SqlValue[])before.Clone();
            if (what == TriggerEvent.Insert) for (var i = 0; i < columns.Length; i++) after![columns[i]] = Stored(from[i], columns[i]);
            foreach (var (k, value) in set ?? []) after![k] = value == null ? SqlValue.Null : Stored(value.Eval(c), k);
            var goes = true;
            // In Firebird, those before and after do the work
            oracle?.Fire(Table.Dialect.Firebird ? TriggerTime.Before : TriggerTime.InsteadOf, true, before, after);
            if (Table.Dialect.Firebird) oracle!.Fire(TriggerTime.After, true, before, after);
            foreach (var g in triggers?.Items ?? [])
            {
                if (g.Def.Disabled || g.Def.Time != TriggerTime.InsteadOf || (g.Def.Events & what) == 0) continue;
                if (triggers!.Call(g, c, what, before, after, null) is not { } next) { goes = false; break; }
                if (after != null) after = triggers.Into(after, next);
            }
            if (!goes) continue;
            if (before != null) old.Add(before);
            if (after != null) made.Add(after);
            output?.Add(n, before, after, what.ToString().ToUpperInvariant());
            n++;
        }
        return new ChangeResult(n, old, made) { Shown = output?.Finish() ?? None };

        SqlValue Stored(in SqlValue v, int k) => c.Session.Dialect.Own(Convert.Store(v, Table.Columns[k].Type, Table.Columns[k].Name, c.Zone));
    }
}
