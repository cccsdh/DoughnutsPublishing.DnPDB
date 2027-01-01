namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Fields, lambdas, UNNEST and the functions in FROM of DuckDB.</summary>
internal sealed partial class Binder
{
    // ---- Fields

    /// <summary>A name whose first parts are a column, and whose others are fields in it; or a table, which is a STRUCT of its columns.</summary>
    private X? FieldsDuck(ColumnExpr e, Scope s)
    {
        for (var n = e.Parts.Length - 1; n >= 1; n--)
        {
            var parts = e.Parts[..n];
            if (!HasColumn(parts)) continue;
            return Keyed(() =>
            {
                var x = ColumnOf(new ColumnExpr(parts) { Pos = e.Pos }, s);
                for (var i = n; i < e.Parts.Length; i++) x = FieldDuck(x, e.Parts[i], e.Pos);
                return x;
            });
        }
        for (var n = Math.Min(e.Parts.Length, 1); n >= 1; n--)
        {
            if (s.Sources.Find(f => Same(f.Alias, e.Parts[0])) is not { } table || e.Parts.Length > 1) continue;
            return Keyed(() =>
            {
                var cols = table.Cols.Select((c, i) => (Col: c, X: StandingDuck(new BoundExpr(table.Column(i)) { Pos = e.Pos, Text = c.Name }, s))).Where(c => !c.Col.Hidden).ToArray();
                return new XCall("ROW", DuckDbText.StructOf(cols.Select(c => c.Col)), [.. cols.Select(c => c.X)], (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false);
            });
        }
        return null;

        bool HasColumn(string[] parts)
        {
            if (parts.Length == 1 && s.Merged.Exists(m => Same(m.Name, parts[0]))) return true;
            return s.Sources.Exists(f => (parts.Length == 1 || Same(f.Alias, parts[^2])) && (parts.Length < 3 || root.Catalog.SameSchema(f.Schema, parts[^3])) && parts.Length < 4 && Array.Exists(f.Cols, c => Same(c.Name, parts[^1])));
        }

        // GROUP BY s.a makes a key of the field
        X Keyed(Func<X> bind)
        {
            if (s.Group is not { Below: false } g) return bind();
            g.Below = true;
            try
            {
                var text = bind().ToString();
                var at = g.Keys.FindIndex(k => k.ToString() == text);
                if (at >= 0) return new XCol(g.KeySlot, at, g.Keys[at].Type, text);
            }
            finally { g.Below = false; }
            return bind();
        }
    }

    /// <summary>A field of a STRUCT, a member of a UNION, a key of JSON, or the value that a MAP has for a key.</summary>
    public X FieldDuck(X x, string name, int position)
    {
        var type = x.Type;
        if (type.IsNull) return x;
        if (type.Variant == Variant.Struct)
        {
            var at = DuckDbText.FieldOf(type, name);
            if (at < 0) throw Err.Make("42703", $"Binder Error: Could not find key \"{name}\" in struct", position);
            return Place(x, at);
        }
        if (type.Variant == Variant.Tuple) throw Err.Make("42703", "Binder Error: struct_extract with a string key cannot be used on an unnamed struct, use a numeric key instead", position);
        if (DuckDbText.IsUnion(type))
        {
            var at = DuckDbText.FieldOf(type, name);
            if (at < 0) throw Err.Make("42703", $"Binder Error: Could not find member \"{name}\" in union", position);
            return FoldedDuck(new XCall($"UNION_EXTRACT {at}", type.Fields![at].Type, [x], (_, v) => v[0].AsArray[0].Bits == at ? v[0].AsArray[1] : SqlValue.Null));
        }
        if (type.Code == SqlTypeCode.Json) return FoldedDuck(new XCall("->", type, [x, new XConst(SqlValue.Str(name), SqlType.VarChar)], (_, v) => { using var d = DuckDbJson.Open(v[0].AsString); return DuckDbJson.Member(d.RootElement, v[1].AsString) is { } e ? DuckDbJson.AsJson(e) : SqlValue.Null; }));
        if (DuckDbText.IsMap(type)) return EntryDuck(x, new XConst(SqlValue.Str(name), SqlType.Unknown));
        throw Err.Make("42804", $"Binder Error: Cannot extract field \"{name}\" from expression \"{(x is XCol c ? c.Name : x.ToString())}\" because it is not a struct, union, map, or json", position);
    }

    public static X Place(X x, int at) => FoldedDuck(new XCall($"FIELD {at}", x.Type.Fields![at].Type, [x], (_, v) => v[0].AsArray[at]));

    /// <summary>What a map has for a key.</summary>
    public X EntryDuck(X map, X key)
    {
        key = ToDuck(key, map.Type.Fields![0].Type);
        return FoldedDuck(new XCall("MAP[]", map.Type.Fields[1].Type, [map, key], (_, v) =>
        {
            foreach (var e in v[0].AsArray) if (SqlValue.Same(e.AsArray[0], v[1])) return e.AsArray[1];
            return SqlValue.Null;
        }));
    }

    // x['a'] and x[1] for all but lists and strings
    private X? InsideDuck(X whole, IndexExpr e, Scope scope)
    {
        var type = whole.Type;
        if (e.Slice || e.From == null || !(type.Fields != null || type.Code == SqlTypeCode.Json)) return null;
        var key = Bind(e.From, scope);
        if (DuckDbText.IsMap(type)) return EntryDuck(whole, key);
        if (type.Code == SqlTypeCode.Json && type.Variant != Variant.Dynamic) return DuckDbJson.Read(this, "->", DuckDbJson.Reader("->")!.Value, [whole, key]);
        if (key is not XConst { Value: { IsNull: false } k }) throw Err.Make("42601", "Binder Error: Key name for struct_extract needs to be a constant string", e.Pos);
        if (k.Kind == Kind.String) return FieldDuck(whole, k.AsString, e.Pos);
        if (type.Variant == Variant.Struct) throw Err.Make("42703", "Binder Error: struct_extract with an integer key can only be used on unnamed structs, use a string key instead", e.Pos);
        if (type.Fields == null || k.Kind != Kind.Integer) throw Err.Make("42804", $"Binder Error: Cannot extract field or element from a value of type {DuckDbText.NameOf(type)}", e.Pos);
        if (k.Bits < 1 || k.Bits > type.Fields.Length) throw Err.Make("42703", $"Binder Error: Key index {k.Bits} for struct_extract out of range - expected an index between 1 and {type.Fields.Length}", e.Pos);
        return Place(whole, (int)k.Bits - 1);
    }

    private X TupleDuck(RowExpr r, Scope scope)
    {
        X[] items = [.. r.Items.Select(i => PlainDuck(Bind(i, scope)))];
        if (items.Length == 0) throw Err.Make("42883", "Binder Error: Can't pack nothing into a struct", r.Pos);
        return Pack("ROW", DuckDbText.TupleOf(items.Select(i => i.Type)), items);
    }

    public static X Pack(string name, SqlType type, X[] items) => FoldedDuck(new XCall(name, type, items, (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false));

    // ---- Functions that are bound in their own way

    private static readonly Dictionary<string, (EachUse Use, string Name)> DuckEach = new()
    {
        ["LIST_TRANSFORM"] = (EachUse.Transform, "list_transform"), ["LIST_APPLY"] = (EachUse.Transform, "list_apply"), ["APPLY"] = (EachUse.Transform, "apply"), ["ARRAY_TRANSFORM"] = (EachUse.Transform, "array_transform"), ["ARRAY_APPLY"] = (EachUse.Transform, "array_apply"),
        ["LIST_FILTER"] = (EachUse.Filter, "list_filter"), ["FILTER"] = (EachUse.Filter, "filter"), ["ARRAY_FILTER"] = (EachUse.Filter, "array_filter"),
        ["LIST_REDUCE"] = (EachUse.Reduce, "list_reduce"), ["REDUCE"] = (EachUse.Reduce, "reduce"), ["ARRAY_REDUCE"] = (EachUse.Reduce, "array_reduce")
    };

    // The aggregate functions that have a function for lists beside them
    private static readonly HashSet<string> OfLists = ["ANY_VALUE", "APPROX_COUNT_DISTINCT", "AVG", "BIT_AND", "BIT_OR", "BIT_XOR", "BOOL_AND", "BOOL_OR", "COUNT", "ENTROPY", "FIRST", "HISTOGRAM", "KURTOSIS", "KURTOSIS_POP", "LAST", "MAD", "MAX", "MEDIAN", "MIN", "MODE", "PRODUCT", "SEM", "SKEWNESS", "STDDEV_POP", "STDDEV_SAMP", "STRING_AGG", "SUM", "VAR_POP", "VAR_SAMP"];

    private const string Arrow = "Binder Error: Deprecated lambda arrow (->) detected. Please transition to the new lambda syntax, i.e.., lambda x, i: x + i, before DuckDB's next release.";

    private X? NestedDuck(FunctionExpr f, Scope scope)
    {
        // value.function(...)
        if (f.Called is { Schema: { } owner } && root.Catalog.Schema(owner) == null && !Same(owner, root.Catalog.Called) && !Same(owner, "pg_catalog") && !Same(owner, "system"))
        {
            var value = new ColumnExpr([owner]) { Pos = f.Pos };
            return FunctionOf(f with { Name = f.Called.Name.ToUpperInvariant(), Called = new ObjectName(null, f.Called.Name), Args = [value, .. f.Args], Names = f.Names == null ? null : [null, .. f.Names] }, scope);
        }
        if (f.Over != null) return null;
        if (MacroDuck(f, scope) is { } macro) return macro;
        if (f.Name is "NEXTVAL" or "CURRVAL" or "SETVAL") return SequenceDuck(f, scope);
        if (DuckEach.TryGetValue(f.Name, out var each)) return EachDuck(f, each.Use, each.Name, scope);
        switch (f.Name)
        {
            case "UNNEST" or "UNLIST": return SetDuck(f, scope);
            case "LIST_AGGREGATE" or "LIST_AGGR" or "ARRAY_AGGREGATE" or "ARRAY_AGGR" or "AGGREGATE" when f.Args.Count >= 2:
            {
                if (Bind(f.Args[1], scope) is not XConst { Value: { Kind: Kind.String } which }) throw Err.Make("42601", "Binder Error: Aggregate function name must be a constant", f.Pos);
                return OverListDuck(f, which.AsString, [.. f.Args.Skip(2)], scope);
            }
            case "GENERATE_SUBSCRIPTS" when f.Args.Count == 2:
                return SetDuck(new FunctionExpr("UNNEST", [new FunctionExpr("GENERATE_SERIES", [new LiteralExpr(SqlValue.Int(1), SqlType.BigInt), new FunctionExpr("ARRAY_LENGTH", f.Args)])]) { Pos = f.Pos }, scope);
            case "STRUCT_PACK": return PackDuck(f, scope);
            case "UNION_VALUE":
            {
                if (f.Args.Count != 1 || f.Names?[0] is not { } tag) throw Err.Make("42601", "Binder Error: Need named argument for union tag, e.g. UNION_VALUE(a := b)", f.Pos);
                var x = PlainDuck(Bind(f.Args[0], scope));
                return FoldedDuck(new XCall("UNION_VALUE", DuckDbText.UnionOf([new Col(tag, x.Type)]), [x], (_, v) => DuckDbText.Tagged(0, v[0]), strict: false));
            }
            case "STRUCT_INSERT" or "STRUCT_UPDATE" when f.Args.Count > 1:
            {
                var x = Bind(f.Args[0], scope);
                if (x.Type.IsNull) return x;
                if (x.Type.Variant != Variant.Struct) throw Err.Make("42804", $"Invalid Input Error: The first argument to {f.Name.ToLowerInvariant()} must be a STRUCT", f.Pos);
                var fields = x.Type.Fields!.Select((c, i) => (c.Name, X: Place(x, i))).ToList();
                for (var i = 1; i < f.Args.Count; i++)
                {
                    if (f.Names?[i] is not { } name) throw Err.Make("42601", "Binder Error: Need named argument for struct insert, e.g., a := b", f.Pos);
                    var given = PlainDuck(Bind(f.Args[i], scope));
                    var at = fields.FindIndex(c => Same(c.Name, name));
                    if (at < 0) fields.Add((name, given));
                    else fields[at] = f.Name == "STRUCT_UPDATE" ? (fields[at].Name, given) : throw Err.Make("42701", $"Binder Error: Duplicate struct entry name \"{name}\"", f.Pos);
                }
                return Pack(f.Name, DuckDbText.StructOf(fields.Select(c => new Col(c.Name, c.X.Type))), [.. fields.Select(c => c.X)]);
            }
        }
        if (f.Name is ['L', 'I', 'S', 'T', '_', .. var aggregate] && !DuckDbFunctions.Has(f.Name) && OfLists.Contains(aggregate) && f.Args.Count >= 1) return OverListDuck(f, aggregate, [.. f.Args.Skip(1)], scope);
        if (f.Args.Exists(a => a is LambdaExpr)) throw Err.Make("42601", $"Binder Error: This scalar function does not support lambdas!", f.Pos);
        return null;
    }

    private X PackDuck(FunctionExpr f, Scope scope)
    {
        X[] items = [.. f.Args.Select(a => PlainDuck(Bind(a, scope)))];
        if (items.Length > 0 && (f.Names == null || f.Names.Contains(null))) throw NoMatch("struct_pack", f.Args.Select(a => Bind(a, scope).Type), f.Pos);
        if (items.Length == 0) throw Err.Make("42883", "Binder Error: Can't pack nothing into a struct", f.Pos);
        if (f.Names!.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) throw Err.Make("42701", $"Binder Error: Duplicate named argument \"{twice.Key}\" in function call to \"struct_pack\"", f.Pos);
        return Pack("STRUCT_PACK", DuckDbText.StructOf(items.Select((x, i) => new Col(f.Names![i]!, x.Type))), items);
    }

    private Scope Around(Scope scope, int slot, IEnumerable<Col> cols) => new(scope, scope.Ctes) { Sources = [new Source(null, null, slot, [.. cols])], IsLambda = true };

    private X EachDuck(FunctionExpr f, EachUse use, string name, Scope scope)
    {
        if (f.Args.Count != 2 && !(use == EachUse.Reduce && f.Args.Count == 3)) throw NoMatch(name, f.Args.Select(a => a is LambdaExpr ? SqlType.Null : Bind(a, scope).Type), f.Pos);
        if (f.Args[1] is FunctionExpr { Name: "->" }) throw Err.Make("42601", Arrow, f.Args[1].Pos);
        var list = PlainDuck(Bind(f.Args[0], scope));
        if (f.Args[1] is not LambdaExpr lambda) throw Err.Make("42601", "Binder Error: Invalid lambda expression!", f.Pos);
        if (list.Type.IsNull) return list;
        if (!DuckDbText.IsList(list.Type)) throw Err.Make("42804", $"Binder Error: Invalid LIST argument during lambda function binding!", f.Pos);
        var element = list.Type.Element!;
        X? first = null;
        int min = use == EachUse.Reduce ? 2 : 1, max = min + 1;
        if (lambda.Params.Count > max) throw Err.Make("42601", $"Binder Error: This lambda function only supports up to {(max == 2 ? "two" : "three")} lambda parameters!", lambda.Pos);
        if (lambda.Params.Count < min || lambda.Params.Count > max) throw Err.Make("42601", $"Binder Error: Incorrect number of parameters in lambda function! {name} expects {min} or {max} parameter(s).", lambda.Pos);
        var slot = NewSlot();
        if (use != EachUse.Reduce)
        {
            var body = Body([element, SqlType.BigInt]);
            return use == EachUse.Filter ? new XEach(use, list, TruthDuck(body), null, slot, SqlType.ArrayOf(element), name) : new XEach(use, list, body, null, slot, SqlType.ArrayOf(body.Type), name);
        }
        first = f.Args.Count == 3 ? PlainDuck(Bind(f.Args[2], scope)) : null;
        var type = first == null ? element : DuckDbText.Common(element, first.Type) ?? throw Err.Make("42804", $"Binder Error: The initial value type must be the same as the list child type or a common super type", f.Pos);
        // What it has so far can need a wider type than it started with
        for (var i = 0; i < 4; i++)
        {
            var body = Body([type, element, SqlType.BigInt]);
            var wider = DuckDbText.Common(type, body.Type) ?? throw Err.Make("42804", $"Binder Error: Could not cast lambda expression to list child type", f.Pos);
            if (wider == type || i == 3) return new XEach(use, first == null ? ToDuck(list, SqlType.ArrayOf(type)) : list, ToDuck(body, type), first == null ? null : ToDuck(first, type), slot, type, name);
            type = wider;
        }
        throw Err.Internal(name);

        X Body(SqlType[] types)
        {
            // Without a first value, the whole list is converted, so its values have the type too
            if (use == EachUse.Reduce && first == null) types[1] = types[0];
            var x = PlainDuck(Bind(lambda.Body, Around(scope, slot, types.Take(lambda.Params.Count).Select((t, i) => new Col(lambda.Params[i], t)))));
            return x.HasSubquery ? throw Err.Make("0A000", "Binder Error: subqueries in lambda expressions are not supported", lambda.Pos) : x;
        }
    }

    // list_sum(l), list_aggregate(l, 'sum')
    private X OverListDuck(FunctionExpr f, string aggregate, List<Expr> others, Scope scope)
    {
        var name = aggregate.ToUpperInvariant();
        if (!DuckAggregates.Contains(name)) throw Err.Make("42883", $"Catalog Error: Aggregate Function with name {aggregate.ToLowerInvariant()} does not exist!", f.Pos);
        var list = PlainDuck(Bind(f.Args[0], scope));
        if (list.Type.IsNull) return new XConst(SqlValue.Null, SqlType.Null);
        if (!DuckDbText.IsList(list.Type)) throw NoMatch(f.Name.ToLowerInvariant(), [list.Type, .. f.Args.Skip(1).Select(a => Bind(a, scope).Type)], f.Pos);
        var slot = NewSlot();
        try
        {
            var element = list.Type.Element!;
            return new XListAggregate(list, AggregateDuck(new FunctionExpr(name, [new ColumnExpr(["element"]), .. others]) { Pos = f.Pos }, Around(scope, slot, [new Col("element", element.IsNull ? SqlType.Integer : element)])), slot);
        }
        catch (DnpDbException ex) when (ex.SqlState == "42883") { throw Err.Make("42883", "Binder Error: No matching aggregate function", f.Pos); }
    }

    // ---- UNNEST

    private (X List, bool Recursive) UnnestedDuck(FunctionExpr f, Scope scope)
    {
        var named = f.Names ?? [.. f.Args.Select(_ => (string?)null)];
        X? list = null;
        var (depth, all) = (1, false);
        for (var i = 0; i < f.Args.Count; i++)
        {
            if (named[i] == null) { list = list == null ? PlainDuck(Bind(f.Args[i], scope)) : throw NoMatch("unnest", f.Args.Select(a => PlainDuck(Bind(a, scope)).Type), f.Pos); continue; }
            if (Bind(f.Args[i], scope) is not XConst { Value: { IsNull: false } v }) throw Err.Make("42601", "Binder Error: UNNEST arguments need to be constant", f.Pos);
            if (Same(named[i], "recursive")) all = v.IsTrue;
            else if (Same(named[i], "max_depth")) depth = v.Kind == Kind.Integer && v.Bits > 0 ? (int)Math.Min(v.Bits, 1000) : throw Err.Make("22023", "Binder Error: UNNEST() max depth must be larger than 0", f.Pos);
            else throw Err.Make("42601", $"Binder Error: Unsupported parameter \"{named[i]}\" for unnest - expected \"recursive\" or \"max_depth\"", f.Pos);
        }
        if (list == null) throw Err.Make("42601", "Binder Error: UNNEST() requires at least one argument", f.Pos);
        if (!list.Type.IsNull && !DuckDbText.IsList(list.Type) && !DuckDbText.IsStruct(list.Type)) throw Err.Make("42804", $"Binder Error: UNNEST() can only be applied to lists, structs and NULL, not {DuckDbText.NameOf(list.Type)}", f.Pos);
        for (; (all || depth > 1) && list.Type.Element?.Element != null; depth--) list = Flat(list);
        return (list, all);
    }

    public static X Flat(X list) => FoldedDuck(new XCall("FLATTEN", SqlType.ArrayOf(list.Type.Element?.Element ?? SqlType.Null), [list], (_, v) => SqlValue.Array([.. v[0].AsArray.Where(x => !x.IsNull).SelectMany(x => x.AsArray)])));

    private static IEnumerable<SqlValue[]> Elements(SqlValue[] v) => v[0].IsNull ? [] : v[0].AsArray.Select(x => new[] { x });

    private X SetDuck(FunctionExpr f, Scope scope)
    {
        var (list, _) = UnnestedDuck(f, scope);
        var text = $"unnest({list})";
        var at = scope.Sets.FindIndex(s => s.Text == text);
        if (at < 0)
        {
            if (!scope.AllowsSets || scope.Group is { Below: true }) throw Err.Make("0A000", "Binder Error: UNNEST not supported here", f.Pos);
            if (DuckDbText.IsStruct(list.Type)) throw Err.Make("0A000", "Binder Error: UNNEST() on a struct column can only be applied as the root element of a SELECT expression", f.Pos);
            if (scope.Sets.Exists(s => list.Slots.Overlaps(SlotSet.Of(s.Slot)))) throw Err.Make("0A000", "Binder Error: Nested UNNEST calls are not supported - use UNNEST(x, recursive := true) to fully unnest a list", f.Pos);
            at = scope.Sets.Count;
            scope.Sets.Add((NewSlot(), [list], (_, v) => Elements(v), text));
        }
        return new XCol(scope.Sets[at].Slot, 0, list.Type.Element ?? SqlType.Null, "unnest");
    }

    /// <summary>UNNEST of a struct in SELECT gives a column for each field.</summary>
    private List<SelectItem>? SpreadDuck(SelectItem item, Scope scope)
    {
        if (item.E is not FunctionExpr { Name: "UNNEST", Over: null } f) return null;
        X list;
        bool all;
        var (allows, place, count) = (scope.AllowsSets, scope.Place, scope.Sets.Count);
        try { (list, all) = UnnestedDuck(f, new Scope(scope.Parent, scope.Ctes) { Sources = scope.Sources, Merged = scope.Merged }); }
        // Aggregates wait for the groups
        catch (DnpDbException ex) when (ex.SqlState == "42803") { return null; }
        if (DuckDbText.IsStruct(list.Type)) return Fields(new FieldsOf(f.Args[0], list.Type), all);
        if (all && list.Type.Element is { } e && DuckDbText.IsStruct(e)) return Fields(new FieldsOf(f, e), true);
        return null;

        List<SelectItem> Fields(FieldsOf of, bool deep)
        {
            var result = new List<SelectItem>();
            for (var i = 0; i < of.Type.Fields!.Length; i++)
            {
                var c = of.Type.Fields[i];
                Expr part = c.Name.Length == 0 ? new IndexExpr(of.E, new LiteralExpr(SqlValue.Int(i + 1), SqlType.Integer), null, false) { Pos = item.Pos } : new FieldExpr(of.E, c.Name) { Pos = item.Pos };
                if (deep && DuckDbText.IsStruct(c.Type)) result.AddRange(Fields(new FieldsOf(part, c.Type), true));
                else result.Add(new SelectItem(part, c.Name.Length == 0 ? $"element{i + 1}" : c.Name, false, null, item.Pos));
            }
            return result;
        }
    }

    private sealed record FieldsOf(Expr E, SqlType Type);

    // ---- FROM

    private From OfFunctionDuck(FunctionTable f, Scope? outer, Cte_? ctes, List<From> before)
    {
        var scope = new Scope(outer, ctes) { Sources = [.. before.SelectMany(b => b.Sources)], Merged = [.. before.SelectMany(b => b.Merged)], Place = "FROM" };
        if (f.Call is not FunctionExpr call) throw Err.Syntax("syntax error", f.Pos);
        if (CatalogDuck(f, call, outer, ctes, before) is { } catalog) return catalog;
        if (FilesDuck(f, call, scope) is { } files) return files;
        Col[] cols;
        X[] args;
        RowsOf rows;
        var single = false;
        switch (call.Name)
        {
            case "UNNEST":
            {
                var (list, all) = UnnestedDuck(call, scope);
                if (DuckDbText.IsStruct(list.Type)) throw Err.Make("42804", $"Binder Error: UNNEST() for structs is not supported in FROM", f.Pos);
                args = [list];
                var element = list.Type.Element ?? SqlType.Null;
                if (all && DuckDbText.IsStruct(element))
                {
                    var width = element.Fields!.Length;
                    (cols, rows) = ([.. element.Fields.Select((c, i) => c.Name.Length == 0 ? c with { Name = $"element{i + 1}" } : c)], (_, v) => Elements(v).Select(r => r[0].IsNull ? new SqlValue[width] : r[0].AsArray));
                    break;
                }
                (cols, rows, single) = ([new Col("unnest", element)], (_, v) => Elements(v), true);
                break;
            }
            case "RANGE" or "GENERATE_SERIES":
            {
                args = [.. call.Args.Select(a => PlainDuck(Bind(a, scope)))];
                var name = call.Name.ToLowerInvariant();
                if (args.Length is < 1 or > 3) throw NoMatch(name, args.Select(a => a.Type), f.Pos);
                if (args[0].Type.IsDateTime || args.Length == 3 && args[2].Type.Code == SqlTypeCode.Interval)
                {
                    if (args.Length != 3 || !args[1].Type.IsDateTime && !DuckDbText.IsText(args[1].Type)) throw NoMatch(name, args.Select(a => a.Type), f.Pos);
                    var type = args[0].Type.Code == SqlTypeCode.TimestampTz || args[1].Type.Code == SqlTypeCode.TimestampTz ? DuckDbText.TimestampTz : DuckDbText.Timestamp;
                    args = [ToDuck(args[0], type), ToDuck(args[1], type), ToDuck(args[2], SqlType.Interval)];
                    (cols, rows) = ([new Col(name, type)], (c, v) => DuckDbFunctions.Times(v, name == "generate_series", c.Zone).Select(x => new[] { x }));
                }
                else
                {
                    args = Array.ConvertAll(args, a => a.Type.IsNumber || a.Type.IsNull || DuckDbText.IsText(a.Type) ? ToDuck(a, SqlType.BigInt) : throw NoMatch(name, args.Select(x => x.Type), f.Pos));
                    (cols, rows) = ([new Col(name, SqlType.BigInt)], (_, v) => DuckDbFunctions.Range(v, name == "generate_series").Select(x => new[] { SqlValue.Int(x) }));
                }
                break;
            }
            case "REPEAT" when call.Args.Count == 2:
                args = [PlainDuck(Bind(call.Args[0], scope)), ToDuck(Bind(call.Args[1], scope), SqlType.BigInt)];
                (cols, rows) = ([new Col(DuckDbWriter.Write(call.Args[0]), args[0].Type)], (_, v) => Times(v[1].IsNull ? 0 : v[1].Bits, [v[0]]));
                break;
            case "REPEAT_ROW" when call.Args.Count > 1 && call.Names != null && Same(call.Names[^1], "num_rows"):
                args = [.. call.Args.Select(a => PlainDuck(Bind(a, scope)))];
                (cols, rows) = ([.. args[..^1].Select((a, i) => new Col($"column{i}", a.Type))], (_, v) => Times(v[^1].Bits, v[..^1]));
                break;
            case "JSON_EACH" or "JSON_TREE" when call.Args.Count is 1 or 2:
                args = [.. call.Args.Select(a => ToDuck(Bind(a, scope), SqlType.VarChar))];
                (cols, rows) = (DuckDbJson.Cols, (_, v) => v[0].IsNull || v.Length == 2 && v[1].IsNull ? [] : DuckDbJson.Rows(v[0].AsString, v.Length == 2 ? v[1].AsString : null, call.Name == "JSON_TREE"));
                break;
            default:
                throw Err.Make("42883", $"Catalog Error: Table Function with name {call.Called?.Name.ToLowerInvariant() ?? call.Name.ToLowerInvariant()} does not exist!", f.Pos);
        }
        // The alias of UNNEST names its column too
        if (single && f.Alias != null && f.Columns == null) cols = [cols[0] with { Name = f.Alias }];
        if (f.Ordinality)
        {
            cols = [.. cols, new Col("ordinality", SqlType.BigInt)];
            var plain = rows;
            rows = (c, v) => plain(c, v).Select((r, i) => (SqlValue[])[.. r, SqlValue.Int(i + 1)]);
        }
        var alias = f.Alias ?? call.Name.ToLowerInvariant();
        var slot = NewSlot();
        return new From(new LeafRel(slot, null, new Generator(slot, call.Name, args, rows, Array.Exists(args, a => a.Volatile))), [new Source(alias, null, slot, RenameDuck(cols, f.Columns, alias))], []);

        static IEnumerable<SqlValue[]> Times(long n, SqlValue[] row) { for (long i = 0; i < n; i++) yield return row; }
    }
}
