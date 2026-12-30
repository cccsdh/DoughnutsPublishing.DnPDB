namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Variables of functions as names in SQL, rows as values, and calls of functions that the database defines.</summary>
internal sealed partial class Binder
{
    /// <summary>The variables in view. In a function they are never null.</summary>
    public NameBlock? Names { get; init; }
    /// <summary>Whether it calls functions of the database, and whether these can change data.</summary>
    public bool Calls { get; private set; }
    public bool Writes { get; private set; }

    // ---- Variables

    private X? Variable(ColumnExpr e, Scope scope)
    {
        var p = e.Parts;
        int slot;
        if (p.Length == 1) return Names!.Find(p[0]) is >= 0 and var i ? new XParam(i, parameters[i]) : null;
        if (p.Length == 2)
        {
            slot = Names!.Find(p[0]);
            if (slot < 0 || parameters[slot].Variant != Variant.Row) return Names.Find(p[0], p[1]) is >= 0 and var k ? new XParam(k, parameters[k]) : null;
        }
        else if (p.Length == 3) slot = Names!.Find(p[0], p[1]);
        else return null;
        if (slot < 0 || parameters[slot].Variant != Variant.Row) return null;
        // A table of the same name goes first
        for (var s = scope; s != null; s = s.Parent) if (s.Sources.Exists(f => f.Alias == p[0])) return null;
        return Field(new XParam(slot, parameters[slot]), p[^1], string.Join('.', p[..^1]), e.Pos);
    }

    private X Column(ColumnExpr e, Scope scope)
    {
        if (Names == null || Variable(e, scope) is not { } variable) return ColumnOf(e, scope);
        var known = e.Parts.Length == 1 && WholeRow(e.Name, scope) != null;
        for (var s = scope; s != null && !known; s = s.Parent)
            known = e.Parts.Length == 1 && s.Merged.Exists(m => m.Name == e.Name) || s.Sources.Exists(t => (e.Parts.Length == 1 ? !t.Hidden.Contains(e.Name) : t.Alias == e.Parts[^2]) && Array.Exists(t.Cols, c => c.Name == e.Name));
        if (!known) return variable;
        return Names.ColumnsWin ? ColumnOf(e, scope) : throw Err.Make("42702", $"{e.Name} could be a variable of the function or a column. Put the table's name or that of the function in front.", e.Pos);
    }

    // ---- Rows as values

    private static X Field(X row, string name, string what, int position)
    {
        if (row.Type.Variant != Variant.Row) throw Err.Make("42809", $"A value of type {PostgreSqlText.NameOf(row.Type)} has no fields.", position);
        if (row.Type.Fields is not { } fields) throw Err.Make("55000", $"The row {what} has no value yet, so its columns are not known.", position);
        var i = Array.FindIndex(fields, c => c.Name == name);
        return i >= 0 ? Field(row, i) : throw Err.Make("42703", $"The row {what} has no field {name}.", position);
    }

    private static X Field(X row, int i) =>
        new XCall("." + row.Type.Fields![i].Name, row.Type.Fields[i].Type, [row], (_, v) => i < v[0].AsArray.Length ? v[0].AsArray[i] : SqlValue.Null);

    // t.* and (f(x)).* stand for several values; null for all others
    private List<(string Name, X Value)>? Several(Expr e, Scope scope)
    {
        X row;
        if (e is ColumnExpr { Star: true } c) row = Bind(c with { Star = false }, scope);
        else if (e is FieldExpr { Name: "*" } f) row = Bind(f.E, scope);
        else return null;
        if (row.Type is not { Variant: Variant.Row, Fields: { } fields }) throw Err.Make(row.Type.Variant == Variant.Row ? "55000" : "42809", "Only a row whose columns are known can stand with .* here.", e.Pos);
        return [.. fields.Select((k, i) => (k.Name, Field(row, i)))];
    }

    private List<Expr> Spread(List<Expr> list, Scope scope) =>
        !list.Exists(e => e is ColumnExpr { Star: true } or FieldExpr { Name: "*" }) ? list
        : [.. list.SelectMany(e => Several(e, scope)?.Select(f => (Expr)new BoundExpr(f.Value) { Pos = e.Pos }) ?? [e])];

    private XCall RowOf(RowExpr r, Scope scope)
    {
        var items = Spread(r.Items, scope).Select(e => Settled(Bind(e, scope))).ToArray();
        return new XCall("ROW", new SqlType(SqlTypeCode.Array) { Variant = Variant.Row, Fields = [.. items.Select((x, i) => new Col($"f{i + 1}", x.Type))] }, items, (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false);
    }

    // The rows that a statement changed, which a trigger's function reads under a name
    private From? Transition(NamedTable n)
    {
        if (Names == null || n.Name.Schema != null) return null;
        var at = Array.FindIndex(parameters, t => t.Element is { Variant: Variant.Row, Domain: { } name } && name == "\0" + n.Name.Name);
        if (at < 0) return null;
        var (slot, alias) = (NewSlot(), n.Alias ?? n.Name.Name);
        return new From(new LeafRel(slot, null, new Computed(slot, n.Name.Name, c => c.Params[at].AsArray.Select(r => r.AsArray))), [new Source(alias, null, slot, Rename(parameters[at].Element!.Fields!, n.Columns, alias))], []);
    }

    // ---- Calls

    private List<Routine> Candidates(ObjectName name)
    {
        var all = new List<Routine>();
        foreach (var s in name.Schema != null ? [name.Schema] : Path)
            foreach (var d in root.Catalog.Routines(s, name.Name))
                if (d.In(root) is var r && !all.Exists(o => o.Takes(r.InputTypes))) all.Add(r);
        return all;
    }

    /// <summary>The function that a call means; null if there is none with these arguments.</summary>
    public Routine.Match? Choose(FunctionExpr f, SqlType[] types)
    {
        var name = f.Called ?? new ObjectName(null, f.Name.ToLowerInvariant());
        if (name.Schema != null && name.Schema != "pg_catalog" && root.Catalog.Schema(name.Schema) == null) throw Err.Make("3F000", $"There is no schema {name.Schema}.", f.Pos);
        if (!root.Catalog.HasRoutines) return null;
        return Routine.Choose([.. Candidates(name).Select(r => r.Meets(types, f.Names, f.Variadic)).OfType<Routine.Match>()], types, name.Name, f.Pos);
    }

    /// <summary>The arguments in the order of the parameters, with their types.</summary>
    public X[] Arguments(Routine.Match m, X[] args)
    {
        var all = new X[m.From.Length];
        for (var i = 0; i < all.Length; i++)
        {
            var p = m.Routine.Called[i];
            if (p.Mode == ParameterMode.Out) all[i] = new XConst(SqlValue.Null, m.Types[i]);
            else if (m.From[i] < 0)
            {
                var b = new Binder(root, m.Routine.Def!.Path, [], false);
                all[i] = b.AssignedPg(b.Bind(p.Default!.E, new Scope(null, null) { Place = "DEFAULT" }), m.Types[i]) ?? throw Err.Make("42804", $"The default of parameter {p.Name} has another type.");
            }
            else if (m.Spread && i == all.Length - 1)
            {
                var items = args[m.From[i]..].Select(a => ToPg(a, m.Types[i].Element!)).ToArray();
                all[i] = new XCall("ARRAY", m.Types[i], items, (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false);
            }
            else all[i] = m.Types[i].Variant == Variant.Row && args[m.From[i]].Type.Variant == Variant.Row ? args[m.From[i]] : ToPg(args[m.From[i]], m.Types[i]);
        }
        return all;
    }

    /// <summary>The procedure that CALL means, and its arguments.</summary>
    public Routine.Match Procedure(FunctionExpr f, out X[] args)
    {
        args = [.. f.Args.Select(a => Trimmed(Bind(a, new Scope(null, null) { Place = "CALL" })))];
        var m = Choose(f, Array.ConvertAll(args, a => a.Type)) ?? throw PostgreSqlFunctions.Unknown(f, args);
        return m.Routine.Head.IsProcedure ? m : throw Err.Make("42809", $"{m.Routine.Name} is no procedure. Use SELECT.", f.Pos);
    }

    private sealed record UserCall(Routine Routine, X[] Args, SqlType Element)
    {
        public SqlType Result { get; } = Routine.Result(Element);
    }

    private UserCall? User(FunctionExpr f, X[] args)
    {
        if (Choose(f, Array.ConvertAll(args, a => a.Type)) is not { } m) return null;
        var r = m.Routine;
        if (r.Head.IsProcedure) throw Err.Make("42809", $"{r.Name} is a procedure. Use CALL.", f.Pos);
        if (r.Head.IsTrigger) throw Err.Make("0A000", $"{r.Name} can only be called by a trigger.", f.Pos);
        if (f.Star || f.Distinct || f.Filter != null || f.WithinGroup != null) throw Err.Make("42809", $"{r.Name} is not an aggregate function.", f.Pos);
        Calls = true;
        Writes |= r.Writes(root);
        return new UserCall(r, Arguments(m, args), m.Element);
    }

    // Whether PostgreSQL has a function of this name itself
    private bool IsBuiltIn(FunctionExpr f) => (f.Called?.Schema is null or "pg_catalog") && (PostgreSqlFunctions.Has(f.Name) || PostgreSqlRows.Is(f.Name) || IsAggregate(f.Name) || WindowNames.Contains(f.Name) || f.Name == "GROUPING");

    private X Function(FunctionExpr f, Scope scope)
    {
        if (!_dialect.Postgres || IsBuiltIn(f) || f.Over != null) return FunctionOf(f, scope);
        var args = Array.ConvertAll([.. f.Args.Select(a => Bind(a, scope))], Trimmed);
        if (User(f, args) is not { } call) throw PostgreSqlFunctions.Unknown(f, args);
        if (call.Routine.Head.IsSet) return SetOf(f, call, scope);
        return Value(call);
    }

    private static XCall Value(UserCall call)
    {
        var (r, element) = (call.Routine, call.Element);
        return new XCall(r.Def!.Schema + "." + r.Name, call.Result, call.Args, (c, v) => Invocation.Value(r.Now(c.Root), c, v, element), r.Head.Strict, r.Head.Volatility == 'v');
    }

    private static RowsOf Rows(UserCall call)
    {
        var (r, element) = (call.Routine, call.Element);
        return (c, v) => r.Head.Strict && Array.Exists(v, x => x.IsNull) ? [] : Invocation.Rows(r.Now(c.Root), c, v, element);
    }

    private X SetOf(FunctionExpr f, UserCall call, Scope scope)
    {
        if (!scope.AllowsSets || scope.Group is { Below: true }) throw Err.Make("0A000", $"{call.Routine.Name} gives rows, and can only stand in FROM or SELECT.", f.Pos);
        if (Array.Exists(call.Args, a => scope.Sets.Exists(s => a.Slots.Overlaps(SlotSet.Of(s.Slot))))) throw Err.Unsupported("A function that gives rows within another one", f.Pos);
        var rows = Rows(call);
        if (call.Result.Variant == Variant.Row) { var plain = rows; rows = (c, v) => plain(c, v).Select(r => new[] { SqlValue.Array(r) }); }
        scope.Sets.Add((NewSlot(), call.Args, (c, v) => rows(c, v).Select(_dialect.Own), $"{call.Routine.Name}({string.Join(", ", call.Args.Select(a => a.ToString()))})#{scope.Sets.Count}"));
        return new XCol(scope.Sets[^1].Slot, 0, call.Result, call.Routine.Name);
    }

    // The columns of a function in FROM. A single one without a name gets that of the function or the alias.
    private (Col[] Cols, X[] Args, RowsOf Rows, bool Volatile)? UserTable(FunctionTable f, Scope scope)
    {
        if (f.Call is not FunctionExpr e || IsBuiltIn(e)) return null;
        var args = Array.ConvertAll([.. e.Args.Select(a => Bind(a, scope))], Trimmed);
        if (User(e, args) is not { } call) throw PostgreSqlFunctions.Unknown(e, args);
        var r = call.Routine;
        Col[] cols;
        var rows = Rows(call);
        if (r.IsRecord)
        {
            if (f.With == null) throw Err.Make("42601", $"{r.Name} gives records, and needs its columns, as in AS t(id integer, name text).", f.Pos);
            cols = [.. f.With.Select(w => new Col(w.Name, Known(w.Type)))];
            var types = Array.ConvertAll(cols, c => c.Type);
            rows = (c, v) => Invocation.Records(r.Now(c.Root), c, v, call.Element, types);
        }
        else if (f.With != null) throw Err.Make("42601", $"The columns of {r.Name} are known, and cannot be given.", f.Pos);
        else cols = call.Result.Variant == Variant.Row ? call.Result.Fields! : [new Col(r.ColumnName!, call.Result)];
        if (!r.Head.IsSet)
        {
            var (width, value, whole) = (cols.Length, Value(call), call.Result.Variant == Variant.Row && !r.IsRecord);
            if (!r.IsRecord) return (cols, [value], (_, v) => [!whole ? [v[0]] : v[0].IsNull ? new SqlValue[width] : v[0].AsArray], value.Volatile);
        }
        return (cols, call.Args, rows, r.Head.Volatility == 'v');
    }
}
