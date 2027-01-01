namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Binder
{
    public (ChangePlan, TableDef) Change(Statement s, Cte_? ctes = null) => _dialect.TSql ? ChangeTSql((ChangeStatement)s, ctes) : _dialect.Oracle ? ChangeOra((ChangeStatement)s, ctes) : _dialect.Duck ? ChangeDuck((ChangeStatement)s, ctes) : _dialect.Firebird ? ChangeFb((ChangeStatement)s, ctes) : _dialect.Postgres ? ChangePg((ChangeStatement)s, ctes) : _dialect.MySql ? ChangeMy((ChangeStatement)s, ctes) : s switch
    {
        InsertStatement i => Insert(i, ctes),
        UpdateStatement u => Update(u, ctes),
        DeleteStatement d => Delete(d, ctes),
        MergeStatement m => Merge(m, ctes),
        _ => throw Err.Internal(s.GetType().Name)
    };

    private static int ColumnOf(TableDef t, string name, int position)
    {
        var i = t.Find(name);
        if (i >= 0) return i;
        if (t.Dialect.Duck) throw Err.Make("42703", $"Binder Error: Table \"{t.Name}\" does not have a column with name \"{name}\"", position);
        var similar = Array.Find(t.Columns, c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        throw Err.Make("42703", $"Table {t.Name} has no column {name}.{(similar == null ? "" : $" There is one named \"{similar.Name}\"; quote the name to keep its case.")}", position);
    }

    private static int[] Targets(TableDef t, List<string>? names, int position)
    {
        if (names == null) return [.. Enumerable.Range(0, t.Columns.Length).Where(i => !t.Columns[i].Hidden && !t.Columns[i].Invisible && !(t.Dialect.Duck && t.Columns[i].Generated != null))];
        var columns = names.Select(n => ColumnOf(t, n, position)).ToArray();
        if (columns.Distinct().Count() != columns.Length) throw t.Dialect.Duck ? Err.Make("42701", $"Binder Error: Duplicate column name \"{names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).First(g => g.Count() > 1).Last()}\" in INSERT", position) : t.Dialect.MySql ? Err.Make("42000", "A column is named twice.", position).As(1110) : Err.Make("42701", "A column is named twice.", position);
        return columns;
    }

    private X Assignable(X x, ColumnDef c, int position, TableDef? t = null)
    {
        if (_dialect.Oracle) return IntoOra(x, c, t);
        if (_dialect.Duck) return ToDuck(x, c.Type);
        if (_dialect.Firebird) return ToFb(x, c.Type);
        if (c.Type.Variant == Variant.RowVersion && x.Type.Code != SqlTypeCode.Null) throw Err.Make("428C9", $"Column {c.Name} is a ROWVERSION, which fills itself.", position);
        if (_dialect.Postgres) return AssignedPg(x, c.Type) ?? throw Err.Make("42804", $"Column {c.Name} is {PostgreSqlText.NameOf(c.Type)}, but the value is {PostgreSqlText.NameOf(x.Type)}. Add a cast.", position);
        x = Assigned(x, c.Type);
        if (_dialect.MySql) return x;
        if (!Convert.CanAssign(x.Type, c.Type))
        {
            // For its advice on how to write the value
            if (!SqlType.Comparable(x.Type, c.Type)) Match(new XCol(0, 0, c.Type, c.Name), x, position);
            throw Err.Make("42804", $"Column {c.Name} is {c.Type}, but the value is {x.Type}. Add a CAST.", position);
        }
        return x;
    }

    private XCall DefaultOf(TableDef t, int column) =>
        new($"DEFAULT OF {t.Columns[column].Name}", t.Columns[column].Type, [], (c, _) => TableRules.Default(t.Rules(c.Root).Begin(c), c.Root.Table(t.Id), column), true, true);

    /// <summary>Whether values may be given for identity and generated columns.</summary>
    private void CheckGiven(ColumnDef c, bool isDefault, bool? overridingSystem, int position, bool updates = false)
    {
        if (_dialect.Firebird && !isDefault && c.Generated != null) throw Err.Make("42000", $"attempted update of read-only column {c.Name}", position).As(335544359);
        if (_dialect.Firebird && !isDefault && c.Identity is { Always: true } && overridingSystem == null)
            throw Err.Make("42000", $"OVERRIDING clause should be used when an identity column defined as 'GENERATED ALWAYS' is present in the INSERT's field list: {c.Name}", position).As(335545137);
        if (isDefault && !(_dialect.Duck && c.Generated != null)) return;
        if (c.Generated != null && _dialect.Duck) throw Err.Make("428C9", updates ? $"Binder Error: Cant update column \"{c.Name}\" because it is a generated column!" : "Binder Error: Cannot insert into a generated column", position);
        if (c.Generated != null) throw Err.Make("428C9", $"Column {c.Name} is generated, and only takes DEFAULT.", position) is var no && _dialect.Oracle ? no.As(54013) : no;
        // SET IDENTITY_INSERT is looked at when the statement runs
        if (c.Identity is { Always: true } && overridingSystem == null && !_dialect.TSql) throw Err.Make("428C9", $"Column {c.Name} is GENERATED ALWAYS. Use OVERRIDING SYSTEM VALUE to give a value.", position);
    }

    private (ChangePlan, TableDef) Insert(InsertStatement s, Cte_? ctes)
    {
        var view = ViewOf(s.Table);
        var instead = view != null && IsInstead(view, TriggerEvent.Insert);
        var written = view == null || instead ? null : Written(view, s.Pos);
        var t = instead ? Standing(view!) : written?.Table ?? Table(s.Table, s.Pos);
        if (_dialect.Firebird && s.OverridingSystem != null && !(written != null ? Targets(written, s.Columns, s.Pos) : Targets(t, s.Columns, s.Pos)).Any(i => i >= 0 && t.Columns[i].Identity != null))
            throw Err.Make("42000", $"OVERRIDING clause can be used only when an identity column is present in the INSERT's field list for table/view {s.Table.Name}", s.Pos).As(335545134);
        if (s.Source == null)
        {
            var one = new OneRowInto(NewSlot());
            if (instead) return (new InsteadPlan(t, TriggersOf(view!, t), TriggerEvent.Insert, one, one.Out[0], [], null) { Output = Returning(s, t, []) }, t);
            if (s.Conflict != null) return (Upsert(s, t, one, one.Out[0], [], written), t);
            return (new InsertPlan(t, one, one.Out[0], [], false) { Output = _dialect.Postgres || _dialect.Oracle || _dialect.Duck || _dialect.Firebird ? Returning(s, t, [], written) : Output(s, t, null) }, t);
        }
        var columns = written != null ? Targets(written, s.Columns, s.Pos) : Targets(t, s.Columns, s.Pos);
        // All values are given, also those of columns that fill themselves, or only the others
        if (_dialect.TSql && s.Columns == null && !(s.Source.Body is ValuesBody { Rows: [{ Count: var given }, ..] } && given == columns.Length && !Array.Exists(t.Columns, c => c.Identity is { Always: true } || c.Generated != null)))
            columns = Array.FindAll(columns, i => !IsAutomatic(t.Columns[i]));
        Bound_ source;
        if (s.Source is { Body: ValuesBody v, With: null, OrderBy: null, Offset: null, Fetch: null })
        {
            var scope = new Scope(null, ctes) { Place = "VALUES" };
            var all = _dialect.Postgres ? v.Rows.ConvertAll(r => Spread(r, scope)) : v.Rows;
            var width = all[0].Count;
            Width(width);
            var rows = all.ConvertAll(r =>
            {
                if (r.Count != width) throw _dialect.MySql ? Miscounted(width, r.Count, s.Pos) : Err.Make("42826", "The rows of VALUES do not have the same length.", s.Pos);
                _taken = [];
                return r.Select((e, i) =>
                {
                    CheckGiven(t.Columns[columns[i]], e is DefaultExpr, s.OverridingSystem, e.Pos >= 0 ? e.Pos : s.Pos);
                    return e is DefaultExpr ? instead ? new XConst(SqlValue.Null, t.Columns[columns[i]].Type) : DefaultOf(t, columns[i]) : Assignable(Bind(e, scope), t.Columns[columns[i]], e.Pos, t);
                }).ToArray();
            });
            var slot = NewSlot();
            source = new Bound_(new ValuesOp(slot, [.. rows]), slot, []);
        }
        else
        {
            _keepsUnknown = _dialect.Postgres;
            source = Query(s.Source, null, ctes);
            Width(source.Cols.Length - _more);
            var values = new X[columns.Length];
            for (var i = 0; i < columns.Length; i++)
            {
                CheckGiven(t.Columns[columns[i]], false, s.OverridingSystem, s.Pos);
                values[i] = Assignable(new XCol(source.Slot, i, source.Cols[i].Type, source.Cols[i].Name), t.Columns[columns[i]], s.Pos, t);
            }
            if (!Array.TrueForAll(values, x => x is XCol))
            {
                var slot = NewSlot();
                source = new Bound_(new Project(source.Op, values, slot), slot, source.Cols);
            }
        }
        if (s.Top is { } top) source = source with { Op = new LimitOp(source.Op, Top(top, ctes)) };
        if (instead) return (new InsteadPlan(t, TriggersOf(view!, t), TriggerEvent.Insert, source.Op, source.Slot, columns, null) { Output = Returning(s, t, []) }, t);
        if (s.Conflict != null) return (Upsert(s, t, source.Op, source.Slot, columns, written), t);
        return (new InsertPlan(t, source.Op, source.Slot, columns, s.OverridingSystem == false) { Output = _dialect.Postgres || _dialect.Oracle || _dialect.Duck || _dialect.Firebird ? Returning(s, t, [], written) : Output(s, t, null), System = s.OverridingSystem == true }, t);

        void Width(int n)
        {
            // Without names, the columns that are left get their defaults
            if (_dialect.Postgres && s.Columns == null && n < columns.Length) columns = columns[..n];
            if (_dialect.Duck && n != columns.Length) throw Err.Make("42601", s.Columns == null ? $"Binder Error: table \"{t.Name}\" has {columns.Length} columns but {n} values were supplied" : $"Binder Error: Column name/value mismatch for insert on \"{t.Name}\": expected {columns.Length} columns but {n} values were supplied", s.Pos);
            if (n != columns.Length) throw _dialect.MySql ? Miscounted(columns.Length, n, s.Pos) : _dialect.Oracle ? Err.Make("42601", $"INSERT has {columns.Length} column(s) and {n} value(s).", s.Pos).As(n < columns.Length ? 947 : 913) : Err.Make("42601", $"INSERT has {columns.Length} column(s) and {n} value(s).", s.Pos);
            if (Array.IndexOf(columns, -1) is >= 0 and var computed) throw _dialect.Firebird ? ReadOnlyFb(written!.Cols[computed].Name, s.Pos) : Err.Make("0A000", $"Column {written!.Cols[computed].Name} of the view {view!.Name} is computed, and cannot be set.", s.Pos);
        }
    }

    private Assign[] Assignments(TableDef t, List<Assignment> list, Scope scope, Source? target = null)
    {
        var result = new List<Assign>();
        _taken = [];
        foreach (var a in list)
        {
            var columns = a.Columns.ConvertAll(n => target == null ? ColumnOf(t, n, a.Pos) : Behind(t, target, n, a.Pos));
            if (a.Op is { } op)
            {
                X old = new XCol(target!.Slot, Array.FindIndex(target.Cols, c => Same(c.Name, a.Columns[0])), t.Columns[columns[0]].Type, a.Columns[0]);
                Expr left = new BoundExpr(old) { Pos = a.Pos };
                Add(columns[0], Bind(op is "%" or "&" or "|" or "^" ? new FunctionExpr(op, [left, a.Value]) { Pos = a.Pos } : new BinaryExpr(op switch { "+" => BinOp.Add, "-" => BinOp.Sub, "*" => BinOp.Mul, _ => BinOp.Div }, left, a.Value) { Pos = a.Pos }, scope), a);
                continue;
            }
            if (a.At is { } at)
            {
                var type = t.Columns[columns[0]].Type;
                if (type.Element is not { } element) throw Err.Make("42804", $"Column {t.Columns[columns[0]].Name} is no array.", a.Pos);
                var array = new XCol(target!.Slot, Array.FindIndex(target.Cols, c => Same(c.Name, a.Columns[0])), type, a.Columns[0]);
                X place = ToPg(Bind(at, scope), SqlType.Integer), item = Bind(a.Value, scope);
                item = AssignedPg(item, element) ?? throw Err.Make("42804", $"The elements of {a.Columns[0]} are {PostgreSqlText.NameOf(element)}, but the value is {PostgreSqlText.NameOf(item.Type)}.", a.Pos);
                Add(columns[0], new XCall("[]=", type, [array, place, item], (_, v) => PostgreSqlRows.Put(v[0], v[1], v[2]), strict: false), a);
                continue;
            }
            if (columns.Count == 1 && a.Value is not RowExpr) { Add(columns[0], a.Value is DefaultExpr ? null : Bind(a.Value, scope), a); continue; }
            if (a.Value is RowExpr row)
            {
                if (row.Items.Count != columns.Count) throw Err.Make("42601", $"{columns.Count} column(s) get {row.Items.Count} value(s).", a.Pos);
                for (var i = 0; i < columns.Count; i++) Add(columns[i], row.Items[i] is DefaultExpr ? null : Bind(row.Items[i], scope), a);
            }
            // In DuckDB, each of them gets the one value
            else if (_dialect.Duck && a.Value is SubqueryExpr) foreach (var column in columns) Add(column, Bind(a.Value, scope), a);
            else if (a.Value is SubqueryExpr q)
            {
                for (var i = 0; i < columns.Count; i++)
                {
                    var b = Query(q.Query, scope, scope.Ctes);
                    if (b.Cols.Length != columns.Count) throw Err.Make("42601", $"{columns.Count} column(s) get {b.Cols.Length} value(s).", a.Pos);
                    var slot = NewSlot();
                    var column = new XCol(b.Slot, i, b.Cols[i].Type, b.Cols[i].Name);
                    Add(columns[i], new XSubquery(SubqueryUse.Scalar, new Project(b.Op, [column], slot), slot, NewCache(), [], default, column.Type), a);
                }
            }
            else throw Err.Make("42601", "Several columns take a row of values or a subquery.", a.Pos);
        }
        return [.. result];

        void Add(int column, X? x, Assignment a)
        {
            if (_dialect.Duck && result.Exists(r => r.Column == column)) throw Err.Make("42701", $"Binder Error: Multiple assignments to same column \"{t.Columns[column].Name}\"", a.Pos);
            if (result.Exists(r => r.Column == column)) throw Err.Make("42701", $"Column {t.Columns[column].Name} is set twice.", a.Pos);
            CheckGiven(t.Columns[column], x == null, null, a.Pos, true);
            if (_dialect.TSql && t.Columns[column].Identity is { Always: true }) throw Err.Make("428C9", $"Column {t.Columns[column].Name} is an identity column, and cannot be changed.", a.Pos);
            if (x != null) x = Assignable(x, t.Columns[column], a.Pos, t);
            result.Add(new Assign(column, x));
        }
    }

    private (TableDef, Source, Scope) Target(ObjectName name, string? alias, int position, Cte_? ctes)
    {
        var t = Table(name, position);
        var source = new Source(alias ?? t.Name, alias == null ? t.Schema : null, NewSlot(), ColsOf(t)) { Table = t };
        return (t, source, new Scope(null, ctes) { Sources = [source], Place = "SET" });
    }

    private Op Rows(TableDef t, Source source, Scope scope, Expr? where)
    {
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        scope.Place = "SET";
        return Access(source.Slot, t, conditions, SlotSet.Empty);
    }

    private (ChangePlan, TableDef) Update(UpdateStatement s, Cte_? ctes)
    {
        var (t, source, scope) = Target(s.Table, s.Alias, s.Pos, ctes);
        var rows = Rows(t, source, scope, s.Where);
        return (new UpdatePlan(t, rows, source.Slot, Assignments(t, s.Set, scope)), t);
    }

    private (ChangePlan, TableDef) Delete(DeleteStatement s, Cte_? ctes)
    {
        var (t, source, scope) = Target(s.Table, s.Alias, s.Pos, ctes);
        return (new DeletePlan(t, Rows(t, source, scope, s.Where), source.Slot), t);
    }

    private (ChangePlan, TableDef) Merge(MergeStatement s, Cte_? ctes)
    {
        if (_dialect.Firebird && ViewOf(s.Table) is { } fires && new[] { TriggerEvent.Insert, TriggerEvent.Update, TriggerEvent.Delete }.Any(e => IsInstead(fires, e))) throw Err.Unsupported("MERGE or UPDATE OR INSERT on a view with triggers");
        var written = _dialect.Firebird && ViewOf(s.Table) is { } view ? Written(view, s.Pos) : null;
        var (t, target) = written != null ? (written.Table, ThroughFb(written, s.Alias)) : Target(s.Table, s.Alias, s.Pos, ctes) is var own ? (own.Item1, own.Item2) : default;
        var from = BindFrom(s.Source, null, ctes, []);
        var both = new Scope(null, ctes) { Sources = [target, .. from.Sources], Merged = from.Merged };
        CheckNames(both.Sources);
        var on = new List<X>();
        Split(Condition(s.On, both, "ON"), on);
        if (written != null) LimitFb(written.Def, target.Slot, on);
        // Every source row, with the target rows that match it or none
        var op = new Loop(Plan(from.Rel, [], SlotSet.Empty), Access(target.Slot, t, on, from.Rel.Slots), true);
        both.Place = "MERGE";
        var only = new Scope(null, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "MERGE" };
        var missing = new Scope(null, ctes) { Sources = [target], Place = "MERGE" };
        if (s.Top != null) throw Err.Unsupported("MERGE with TOP", s.Pos);
        var actions = s.Clauses.Select(c =>
        {
            var scope = c.BySource ? missing : c.Matched ? both : only;
            var condition = c.Condition == null ? null : Condition(c.Condition, scope, "MERGE");
            if (c.Fails) return new MergeAction(c.Matched, condition, null, null, null) { BySource = c.BySource, Fails = true, Message = c.Message == null ? null : ToText(Bind(c.Message, scope)) };
            if (c.Nothing) return new MergeAction(c.Matched, condition, null, null, null) { BySource = c.BySource, Nothing = true };
            if (c.Values == null) return new MergeAction(c.Matched, condition, c.Set == null ? null : Assignments(t, c.Set, scope, target), null, null) { BySource = c.BySource, Gone = c.Gone == null ? null : Condition(c.Gone, scope, "MERGE") };
            var columns = written != null ? Targets(written, c.Columns, s.Pos) : Targets(t, c.Columns, s.Pos);
            if (_dialect.TSql && c.Columns == null) columns = Array.FindAll(columns, i => !IsAutomatic(t.Columns[i]));
            if (columns.Length != c.Values.Count) throw Err.Make("42601", $"INSERT has {columns.Length} column(s) and {c.Values.Count} value(s).", s.Pos);
            _taken = [];
            var values = c.Values.Select((e, i) =>
            {
                CheckGiven(t.Columns[columns[i]], e is DefaultExpr, null, s.Pos);
                return e is DefaultExpr ? DefaultOf(t, columns[i]) : Assignable(Bind(e, scope), t.Columns[columns[i]], e.Pos, t);
            }).ToArray();
            return new MergeAction(false, condition, null, columns, values);
        }).ToArray();
        if (_dialect.Oracle)
            foreach (var a in actions.Where(a => a.Set != null).SelectMany(a => a.Set!))
                if (on.Exists(x => Uses(x, target.Slot, t.Columns[a.Column].Name))) throw Err.Make("42809", $"Columns referenced in the ON Clause cannot be updated: {t.Columns[a.Column].Name}", s.Pos).As(38104);
        return (new MergePlan(t, op, target.Slot, actions, [.. from.Sources.Select(f => f.Slot)]) { Output = _dialect.Postgres || _dialect.Oracle || _dialect.Duck || _dialect.Firebird ? Returning(s, t, from.Sources, written) : Output(s, t, only) }, t);
    }
}

/// <summary>One row without columns, for INSERT ... DEFAULT VALUES.</summary>
internal sealed class OneRowInto : Op
{
    public OneRowInto(int slot) { Out = [slot]; Fills(slot); }
    public override IEnumerable<bool> Run(Ctx c)
    {
        c.Rows[Out[0]] = [];
        yield return true;
    }
    protected override string Label => "One row of defaults";
}
