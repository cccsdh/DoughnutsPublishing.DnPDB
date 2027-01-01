using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What only queries and changes of DuckDB have: stars with changes, COLUMNS, GROUP BY ALL, names of values that are known at once, its joins, and PIVOT.</summary>
internal sealed partial class Binder
{
    // ---- Expressions in place of others

    /// <summary>The expression with parts of it replaced. What gives null stays, and its parts are looked at.</summary>
    private static Expr Replaced(Expr e, Func<Expr, Expr?> f)
    {
        if (f(e) is { } other) return other;
        return e switch
        {
            FieldExpr x => x with { E = One(x.E) },
            NegateExpr x => x with { E = One(x.E) },
            NotExpr x => x with { E = One(x.E) },
            BinaryExpr x => x with { L = One(x.L), R = One(x.R) },
            IsNullExpr x => x with { E = One(x.E) },
            IsTruthExpr x => x with { E = One(x.E) },
            IsDistinctExpr x => x with { L = One(x.L), R = One(x.R) },
            BetweenExpr x => x with { E = One(x.E), Low = One(x.Low), High = One(x.High) },
            InListExpr x => x with { E = One(x.E), Items = Many(x.Items) },
            InQueryExpr x => x with { E = One(x.E) },
            QuantifiedExpr x => x with { E = One(x.E) },
            AnyArrayExpr x => x with { E = One(x.E), Array = One(x.Array) },
            RowExpr x => x with { Items = Many(x.Items) },
            CaseExpr x => x with { Operand = x.Operand == null ? null : One(x.Operand), Branches = x.Branches.ConvertAll(b => (One(b.When), One(b.Then))), Else = x.Else == null ? null : One(x.Else) },
            CollateExpr x => x with { E = One(x.E) },
            CastExpr x => x with { E = One(x.E) },
            ConvertExpr x => x with { E = One(x.E) },
            AtZoneExpr x => x with { E = One(x.E), Zone = x.Zone == null ? null : One(x.Zone) },
            ArrayExpr x => x with { Items = Many(x.Items) },
            IndexExpr x => x with { E = One(x.E), From = x.From == null ? null : One(x.From), To = x.To == null ? null : One(x.To) },
            LambdaExpr x => x with { Body = One(x.Body) },
            FunctionExpr x => x with
            {
                Args = Many(x.Args), Filter = x.Filter == null ? null : One(x.Filter), WithinGroup = Sorts(x.WithinGroup),
                Over = x.Over == null ? null : x.Over with { Partition = x.Over.Partition == null ? null : Many(x.Over.Partition), Order = Sorts(x.Over.Order) }
            },
            _ => e
        };

        Expr One(Expr x) => Replaced(x, f) is var r && r is SpreadExpr ? throw Err.Make("42601", "Binder Error: *COLUMNS() can not be used in this place", x.Pos) : r;
        List<Expr> Many(List<Expr> list) => [.. list.Select(x => Replaced(x, f)).SelectMany(x => x is SpreadExpr s ? s.Items : [x])];
        List<SortItem>? Sorts(List<SortItem>? list) => list?.ConvertAll(o => o with { E = One(o.E) });
    }

    private static void Gather<T>(Expr e, List<T> found) where T : Expr
    {
        if (e is T t) found.Add(t);
        foreach (var k in e.Kids) Gather(k, found);
    }

    // ---- Stars and COLUMNS

    private sealed record Starred(string Name, Expr E);

    private bool IsMerged(Source s, string name) => s.Hidden.Count > 0 && s.Hidden.Any(h => Same(h, name));

    /// <summary>The columns that a star stands for, with what it changes.</summary>
    private List<Starred> StarDuck(SelectItem star, Scope scope)
    {
        if (scope.Sources.Count == 0) throw Err.Make("42601", "Binder Error: * expression without FROM clause!", star.Pos);
        var sources = star.Qualifier is { } q ? scope.Sources.FindAll(f => Same(f.Alias, q[^1]) && (q.Length == 1 || root.Catalog.SameSchema(f.Schema, q[^2]))) : scope.Sources;
        if (sources.Count == 0)
        {
            // The fields of a column
            if (new ColumnExpr(star.Qualifier!) { Pos = star.Pos } is var whole && Known(whole) is { Type: var t } && DuckDbText.IsStruct(t)) return star.Qualifier!.Length == 1 ? Chosen(t.Fields!, whole) : throw Err.Syntax("Parser Error: Did not expect more than one column in front of a star expression", star.Pos);
            throw Err.Make("42P01", $"Binder Error: Referenced table \"{star.Qualifier![^1]}\" not found!", star.Pos);
        }
        var result = new List<Starred>();
        var (left, seen) = (new HashSet<object>(), new HashSet<string>(_dialect.Names));
        foreach (var f in sources)
            for (var i = 0; i < f.Cols.Length; i++)
            {
                var c = f.Cols[i];
                if (c.Hidden) continue;
                X x = f.Column(i);
                // What USING merges stands once, where the first table has it
                if (star.Qualifier == null && IsMerged(f, c.Name))
                {
                    if (!seen.Add(c.Name)) continue;
                    x = scope.Merged.Find(m => Same(m.Name, c.Name)).Value;
                }
                if (star.Change is { } change)
                {
                    var out1 = change.Exclude.Find(e => Same(e[^1], c.Name) && (e.Length == 1 || Same(e[^2], f.Alias)));
                    if (out1 != null) { left.Add(out1); continue; }
                    var other = change.Replace.FindIndex(r => Same(r.Name, c.Name));
                    if (other >= 0) { left.Add(change.Replace[other].Name); result.Add(new(change.Replace[other].Name, change.Replace[other].E)); continue; }
                }
                var name = star.Change?.Rename.Find(r => Same(r.From, c.Name)).To ?? c.Name;
                result.Add(new(name, new BoundExpr(x) { Pos = star.Pos, Text = Full(f, c.Name) }));
            }
        foreach (var e in star.Change?.Exclude ?? []) if (!left.Contains(e)) throw Err.Make("42703", $"Binder Error: Column \"{string.Join('.', e)}\" in EXCLUDE list not found in FROM clause", star.Pos);
        foreach (var r in star.Change?.Replace ?? []) if (!left.Contains(r.Name)) throw Err.Make("42703", $"Binder Error: Column \"{r.Name}\" in REPLACE list not found in FROM clause", star.Pos);
        return result;

        X? Known(ColumnExpr e) { try { return ColumnOf(e, new Scope(null, null) { Sources = scope.Sources, Merged = scope.Merged }); } catch (DnpDbException) { return null; } }

        List<Starred> Chosen(Col[] fields, ColumnExpr of) => [.. fields.Where(c => star.Change?.Exclude.Exists(e => Same(e[^1], c.Name)) != true).Select(c =>
            new Starred(star.Change?.Rename.Find(r => Same(r.From, c.Name)).To ?? c.Name, star.Change?.Replace.Find(r => Same(r.Name, c.Name)) is { E: { } other } ? other : new FieldExpr(of, c.Name) { Pos = star.Pos }))];
    }

    private string Full(Source f, string column) => (f.Table == null ? "" : DuckDbWriter.Name(root.Catalog.Called ?? "memory") + "." + DuckDbWriter.Name(f.Table.Schema) + ".") + (f.Alias == null ? "" : DuckDbWriter.Name(f.Alias) + ".") + DuckDbWriter.Name(column);

    /// <summary>The columns that COLUMNS(...) stands for, each with what a pattern found in its name.</summary>
    private List<(Starred Column, Match? Match)> Picked(ColumnsExpr c, Scope scope)
    {
        var calls = new List<FunctionExpr>();
        if (c.Pattern != null) Gather(c.Pattern, calls);
        if (calls.Exists(f => f.Name == "->")) throw Err.Make("42601", "Binder Error: Deprecated lambda arrow (->) detected. Please transition to the new lambda syntax, i.e.., lambda x, i: x + i, before DuckDB's next release.", c.Pos);
        var all = StarDuck(c.Star ?? new SelectItem(null, null, true, null, c.Pos), scope);
        if (c.Pattern == null) return all.ConvertAll(s => (s, (Match?)null));
        List<(Starred, Match?)> result;
        if (c.Like != null || c.Pattern is LambdaExpr)
        {
            var test = c.Pattern is LambdaExpr l ? l.Params.Count == 1 ? l : throw Err.Make("42601", "Binder Error: The function in COLUMNS takes one parameter", c.Pos) : null;
            result = all.FindAll(s =>
            {
                Expr name = new LiteralExpr(SqlValue.Str(s.Name), SqlType.VarChar) { Pos = c.Pos };
                var e = test != null ? Replaced(test.Body, x => x is ColumnExpr { Parts: [var p] } && Same(p, test.Params[0]) ? name : null) : new FunctionExpr(c.Like!, [name, c.Pattern]) { Pos = c.Pos };
                return Truth(e, new Scope(null, null)).Eval(null!).IsTrue != c.Not;
            }).ConvertAll(s => (s, (Match?)null));
            if (result.Count == 0) throw Err.Make("42703", $"Binder Error: Star expression \"COLUMNS(list_filter(\"system\".main.list_value({string.Join(", ", all.Select(s => DuckDbWriter.Text(s.Name)))}), (lambda {test?.Params[0] ?? "__lambda_col"}: {DuckDbWriter.Write(test?.Body ?? new FunctionExpr(c.Like!, [new ColumnExpr(["__lambda_col"]), c.Pattern]))})))\" resulted in an empty set of columns", c.Pos);
            return result;
        }
        if (Bind(c.Pattern, new Scope(null, null)) is not XConst { Value: var v }) throw Err.Make("42601", "Binder Error: Unsupported expression in COLUMNS", c.Pos);
        if (v.Kind == Kind.Array)
        {
            foreach (var name in v.AsArray)
                if (!all.Exists(s => Same(s.Name, name.AsString))) throw Err.Make("42703", $"Binder Error: Column \"{name.AsString}\" was selected but was not found in the FROM clause", c.Pos);
            // They come in the order of the table
            return all.FindAll(s => Array.Exists(v.AsArray, n => Same(s.Name, n.AsString))).ConvertAll(s => (s, (Match?)null));
        }
        if (v.Kind != Kind.String) throw Err.Make("42601", "Binder Error: COLUMNS expects either a * COLUMNS expression, a VARCHAR regex, a list of columns or a lambda", c.Pos);
        var regex = DuckDbText.Expression(v.AsString);
        result = [.. all.Select(s => (s, (Match?)regex.Match(s.Name))).Where(s => s.Item2!.Success)];
        return result.Count > 0 ? result : throw Err.Make("42703", $"Binder Error: No matching columns found that match regex \"{v.AsString}\"", c.Pos);
    }

    // One expression for each column that COLUMNS in it picks; null if there is none
    private List<(Expr E, Starred Column, Match? Match)>? Spelled(Expr e, Scope scope)
    {
        var found = new List<ColumnsExpr>();
        Gather(e, found);
        if (found.Count == 0) return null;
        // These only make a list of arguments longer
        if (found.Exists(c => c.Unpack))
        {
            e = Replaced(e, x => x is ColumnsExpr { Unpack: true } c ? new SpreadExpr(Picked(c, scope).ConvertAll(p => p.Column.E)) : null);
            if (e is SpreadExpr) throw Err.Make("42601", "Binder Error: *COLUMNS() can not be used in this place", e.Pos);
            return Spelled(e, scope) ?? [(e, null!, null)];
        }
        var texts = found.ConvertAll(c => DuckDbWriter.Write(c));
        if (texts.Exists(t => t != texts[0])) throw Err.Make("42601", "Binder Error: Multiple different STAR/COLUMNS in the same expression are not supported", e.Pos);
        return Picked(found[0], scope).ConvertAll(p => (Replaced(e, x => x is ColumnsExpr ? p.Column.E : null), p.Column, p.Match));
    }

    /// <summary>Replaces stars, COLUMNS and ALL by what they stand for.</summary>
    private (SelectBody, List<SortItem>) PreparedDuck(SelectBody s, List<SortItem> order, Scope scope)
    {
        if (s.Windows is { Count: > 0 })
        {
            // OVER w, with what w stands for
            s = s with { Items = s.Items.ConvertAll(i => i.E == null ? i : i with { E = Opened(i.E) }), Qualify = s.Qualify == null ? null : Opened(s.Qualify) };
            order = order.ConvertAll(o => o with { E = Opened(o.E) });
        }
        s = ExpandedDuck(s, ref order);
        var items = new List<SelectItem>();
        foreach (var item in s.Items)
        {
            if (item.Star)
            {
                foreach (var c in StarDuck(item, scope)) items.Add(new SelectItem(c.E, c.Name, false, null, item.Pos));
            }
            else if (Spelled(item.E!, scope) is { } several)
                foreach (var (e, column, match) in several)
                    items.Add(new SelectItem(e, column == null ? item.Alias : item.Alias == null ? column.Name : Regex.Replace(item.Alias, @"\\(\d)", m => m.Value == @"\0" ? column.Name : match?.Groups[m.Value[1] - '0'].Value ?? ""), false, null, item.Pos));
            else if (SpreadDuck(item, scope) is { } fields) items.AddRange(fields);
            else items.Add(item);
        }
        if (items.Count == 0) throw Err.Make("42601", "Binder Error: SELECT list is empty after resolving * expressions!", s.Items[0].Pos);
        scope.Aliases = items;
        scope.AliasLimit = items.Count;
        var group = s.GroupBy;
        if (group is [[AllExpr]])
        {
            if (s.Qualify != null) throw Err.Make("0A000", "Binder Error: Combining QUALIFY with GROUP BY ALL is not supported yet");
            var keys = new List<Expr>();
            foreach (var i in items)
            {
                if (!Aggregates(i.E!, scope)) { if (i.E is not (LiteralExpr or ParamExpr)) keys.Add(i.E!); }
                else if (Bare(i.E!)) throw Err.Make("42803", "Binder Error: Cannot mix aggregates with non-aggregated columns!", i.Pos);
            }
            group = keys.Count == 0 ? null : [keys];
        }
        else group = group?.ConvertAll(set => (List<Expr>)[.. set.SelectMany(e => Spelled(e, scope)?.Select(x => x.E) ?? [e])]);
        List<SortItem> sorts = order is [{ E: AllExpr } every] ? AllDuck(every, items.Count) : [.. order.SelectMany(o => Spelled(o.E, scope)?.Select(x => o with { E = x.E }) ?? [o])];
        return (s with { Items = items, GroupBy = group, Where = All(s.Where), Having = All(s.Having), Qualify = All(s.Qualify), DistinctOn = s.DistinctOn == null ? null : [.. s.DistinctOn.SelectMany(e => Spelled(e, scope)?.Select(x => x.E) ?? [e])] }, sorts);

        Expr Opened(Expr e) => Replaced(e, x => x is FunctionExpr { Over.Base: not null } f ? f with { Over = Resolve(f.Over, scope, f.Pos) } : null);

        // As a condition, each of them has to hold
        Expr? All(Expr? e) => e == null ? null : Spelled(e, scope) is { } several ? several.Select(x => x.E).Aggregate((a, b) => new BinaryExpr(BinOp.And, a, b) { Pos = a.Pos }) : e;
        bool Bare(Expr e) => e is ColumnExpr c && !Aggregates(c, scope) || e is BoundExpr || e is not ColumnExpr && !(e is FunctionExpr { Over: null } f && IsAggregate(f.Name)) && e.Kids.Any(Bare);
    }

    private static List<SortItem> AllDuck(SortItem every, int count) => [.. Enumerable.Range(1, count).Select(n => every with { E = new LiteralExpr(SqlValue.Int(n), SqlType.Integer) { Pos = every.E.Pos } })];

    // ---- Names

    /// <summary>Whether a name means a selected value, and something is so for it.</summary>
    private bool AliasOf(ColumnExpr e, Scope s, Func<Expr, bool> test)
    {
        if (e.Parts.Length != 1 || s.Sources.Exists(f => Array.Exists(f.Cols, c => Same(c.Name, e.Name)))) return false;
        var at = s.Aliases!.FindIndex(i => i.Alias != null && Same(i.Alias, e.Name));
        if (at < 0 || at >= s.AliasLimit) return false;
        var limit = s.AliasLimit;
        s.AliasLimit = at;
        try { return test(s.Aliases[at].E!); }
        finally { s.AliasLimit = limit; }
    }

    /// <summary>A selected value under its name, where no column is called so.</summary>
    private X? AliasDuck(ColumnExpr e, Scope s)
    {
        if (e.Parts.Length != 1 || s.Aliases is not { } items) return null;
        var at = items.FindIndex(i => i.Alias != null && Same(i.Alias, e.Name));
        if (at < 0 || at >= s.AliasLimit) return null;
        var limit = s.AliasLimit;
        s.AliasLimit = at;
        try
        {
            var x = Bind(items[at].E!, s);
            return x.Volatile ? throw Err.Make("0A000", $"Binder Error: Alias \"{e.Name}\" referenced - but the expression has side effects. This is not yet supported.", e.Pos) : x;
        }
        finally { s.AliasLimit = limit; }
    }

    // A column that a star gave, which above GROUP BY has to be a key
    private X StandingDuck(BoundExpr b, Scope scope)
    {
        for (var s = scope; s != null; s = s.Parent)
        {
            if (s.Group is not { Below: false } g || !s.Sources.Exists(f => b.X.Slots.Overlaps(SlotSet.Of(f.Slot)))) continue;
            var text = b.X.ToString();
            var at = g.Keys.FindIndex(k => k.ToString() == text);
            if (at >= 0) return new XCol(g.KeySlot, at, g.Keys[at].Type, b.X is XCol k1 ? k1.Name : text);
            return b.X is XCol c ? Grouped(c, s, b.Pos) : throw Err.Make("42803", $"Binder Error: column \"{b.Text}\" must appear in the GROUP BY clause or must be part of an aggregate function.", b.Pos);
        }
        return b.X;
    }

    /// <summary>Gives columns other names. A table may leave some as they are, and two with one name get numbers.</summary>
    private Col[] RenameDuck(Col[] cols, IReadOnlyList<string>? names, string table)
    {
        if (names != null)
        {
            if (names.Count > cols.Length) throw Err.Make("42811", $"Binder Error: table \"{table}\" has {cols.Length} columns available but {names.Count} columns specified");
            cols = [.. cols.Select((c, i) => i < names.Count ? c with { Name = names[i] } : c)];
        }
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Col[]? result = null;
        for (var i = 0; i < cols.Length; i++)
        {
            var name = cols[i].Name;
            if (counts.TryGetValue(name, out var n))
            {
                string other;
                do other = $"{name}_{n++}"; while (counts.ContainsKey(other));
                counts[name] = n;
                result ??= [.. cols];
                result[i] = cols[i] with { Name = name = other };
            }
            counts[name] = 1;
        }
        return result ?? cols;
    }

    // ---- SELECT

    /// <summary>DISTINCT, whose ORDER BY may use anything, and DISTINCT ON, whose ORDER BY says which row is the first.</summary>
    private Op DistinctDuck(Op op, SelectBody s, List<X> items, Col[] cols, List<SortKey>? keys, Limit? limit, int slot, Scope scope)
    {
        if (s.DistinctOn == null)
        {
            var texts = items.ConvertAll(i => i.ToString());
            var places = keys?.ConvertAll(k => (Key: k, At: texts.IndexOf(k.E.ToString()))) ?? [];
            if (places.TrueForAll(p => p.At >= 0 || p.Key.E is XConst))
                return OrderAndLimit(new Distinct(new Project(op, [.. items], slot)), places.FindAll(p => p.At >= 0).ConvertAll(p => p.Key with { E = new XCol(slot, p.At, cols[p.At].Type, cols[p.At].Name) }), limit);
        }
        var on = s.DistinctOn == null ? items : s.DistinctOn.ConvertAll(e => Ordinal(e, items.Count) is { } n ? items[n] : PlainDuck(Bind(e, scope)));
        var order = on.ConvertAll(x => new SortKey(x, false, false));
        order.AddRange(keys ?? []);
        order.RemoveAll(k => k.E is XConst);
        op = new FirstOf(order.Count == 0 ? op : new Sort(op, [.. order], null), [.. on]);
        return new Project(OrderAndLimit(op, keys, limit), [.. items], slot);
    }

    /// <summary>UNION BY NAME: the columns of both sides, those of the left one first.</summary>
    private Bound_ ByNameDuck(Bound_ b, Col[] other, bool left)
    {
        if (b.Cols.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw Err.Make("42701", $"Binder Error: UNION (ALL) BY NAME operation doesn't support duplicate names in the SELECT list - the name \"{twice.Key}\" occurs multiple times");
        var (first, second) = left ? (b.Cols, other) : (other, b.Cols);
        Col[] all = [.. first, .. second.Where(c => !Array.Exists(first, f => Same(f.Name, c.Name)))];
        if (all.Length == b.Cols.Length && left) return b;
        var source = new Source(null, null, b.Slot, b.Cols);
        var items = Array.ConvertAll(all, c => Array.FindIndex(b.Cols, x => Same(x.Name, c.Name)) is >= 0 and var at ? (X)source.Column(at) : new XConst(SqlValue.Null, SqlType.Null));
        var slot = NewSlot();
        return new Bound_(new Project(b.Op, items, slot), slot, [.. all.Select((c, i) => items[i] is XCol x ? b.Cols[x.Ordinal] with { Name = c.Name } : new Col(c.Name, SqlType.Null, true))]);
    }

    // ---- FROM

    private From SampledDuck(SampledTable t, Scope? outer, Cte_? ctes, List<From> before)
    {
        var source = BindFrom(t.Source, outer, ctes, before);
        if (source.Rel is not LeafRel leaf) throw Err.Unsupported("TABLESAMPLE of a join", t.Pos);
        return source with { Rel = new LeafRel(leaf.Slot, null, new Sample(Plan(leaf, [], outer?.Slots ?? SlotSet.Empty), t.Sample)) };
    }

    private void SidesDuck(Scope left, Scope right, string name, int position)
    {
        foreach (var (scope, side) in new[] { (left, "left"), (right, "right") })
            if (!scope.Merged.Exists(m => Same(m.Name, name)) && !scope.Sources.Exists(s => Array.Exists(s.Cols, c => Same(c.Name, name))))
                throw Err.Make("42703", $"Binder Error: Column \"{name}\" does not exist on {side} side of join!", position);
    }

    // SEMI, ANTI, ASOF and POSITIONAL JOIN
    private Op Matched(JoinRel join, List<X> conditions, SlotSet available)
    {
        // What looks at the left side only can go below, unless rows without a match are to appear
        var early = join.Kind is JoinKind.Semi or JoinKind.Anti or JoinKind.Left ? conditions.FindAll(x => x.Slots.IsSubsetOf(available | join.L.Slots)) : [];
        Op l = Plan(join.L, early, available), r = Plan(join.R, [], available);
        var (lk, rk, same, rest) = (new List<X>(), new List<X>(), new List<bool>(), new List<X>());
        (X L, X R, BinOp Op)? near = null;
        foreach (var x in join.On)
        {
            if (x is XCmp { Op: BinOp.Eq } eq && Sides(eq.L, eq.R, join.L.Slots, join.R.Slots) is var (a, b)) { lk.Add(a); rk.Add(b); same.Add(false); }
            else if (x is XSame s && Sides(s.L, s.R, join.L.Slots, join.R.Slots) is var (c, d)) { lk.Add(c); rk.Add(d); same.Add(true); }
            else if (join.Asof && x is XCmp { Op: BinOp.Lt or BinOp.Le or BinOp.Gt or BinOp.Ge } than && Sides(than.L, than.R, join.L.Slots, join.R.Slots) is var (e, f))
            {
                if (near != null) throw Err.Make("42601", "Binder Error: Multiple ASOF JOIN inequalities");
                near = (e, f, ReferenceEquals(e, than.L) ? than.Op : XCmp.Flip(than.Op));
            }
            else rest.Add(x);
        }
        if (join.Asof && near == null) throw Err.Make("42601", "Binder Error: Missing ASOF JOIN inequality");
        return Restrict(new MatchJoin(join.Kind, l, r, [.. lk], [.. rk], [.. same], [.. rest], near), conditions.FindAll(x => !early.Contains(x)), SlotSet.Empty);
    }

    // ---- PIVOT and UNPIVOT

    /// <summary>PIVOT as the query with GROUP BY that it is, with a column for each value.</summary>
    private From PivotedDuck(DuckPivot p, Scope? outer, Cte_? ctes, List<From> before)
    {
        var source = BindFrom(p.Source, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = source.Sources, Merged = source.Merged, Place = "PIVOT" };
        // The values of each key, with their names
        var choices = p.On.ConvertAll(k => k.In is { } given ? given.ConvertAll(v => (v.Values, v.Alias ?? string.Join('_', v.Values.Select(Said)))) : Found(k));
        List<(Expr? Test, string Name)> columns = [(null, "")];
        for (var i = 0; i < choices.Count; i++)
        {
            var key = p.On[i];
            columns = [.. columns.SelectMany(c => choices[i].Select(v =>
            {
                var test = key.Keys.Select((k, n) => (Expr)new BinaryExpr(BinOp.Eq, k, v.Item1[n]) { Pos = k.Pos }).Aggregate((a, b) => new BinaryExpr(BinOp.And, a, b));
                return ((Expr?)(c.Test == null ? test : new BinaryExpr(BinOp.And, c.Test, test)), c.Name.Length == 0 ? v.Item2 : c.Name + "_" + v.Item2);
            }))];
        }
        List<(Expr E, string? Alias)> calls = p.Using.Count > 0 ? p.Using : [(new FunctionExpr("COUNT", []) { Star = true, Pos = p.Pos }, null)];
        foreach (var (call, _) in calls) if (Loose(call)) throw Err.Make("42803", "Binder Error: Columns can only be referenced within the aggregate of a PIVOT expression", call.Pos);
        // All columns that are not mentioned make the groups
        var used = new List<ColumnExpr>();
        foreach (var e in p.On.SelectMany(k => k.Keys).Concat(calls.Select(c => c.E))) Gather(e, used);
        List<SelectItem> items = p.GroupBy is { } wanted ? wanted.ConvertAll(e => new SelectItem(e, null, false, null, p.Pos))
            : [.. StarDuck(new SelectItem(null, null, true, null, p.Pos), scope).Where(c => !used.Exists(u => Same(u.Name, c.Name))).Select(c => new SelectItem(new ColumnExpr([c.Name]) { Pos = p.Pos }, null, false, null, p.Pos))];
        var keys = items.ConvertAll(i => i.E!);
        foreach (var (test, name) in columns)
            foreach (var (call, alias) in calls)
                items.Add(new SelectItem(Replaced(call, x => x is FunctionExpr { Over: null } f && IsAggregate(f.Name) ? f with { Filter = f.Filter == null ? test : test == null ? f.Filter : new BinaryExpr(BinOp.And, f.Filter, test) } : null),
                    calls.Count == 1 && alias == null ? name : $"{name}_{alias ?? DuckDbWriter.Write(call)}", false, null, p.Pos));
        var body = new SelectBody { Items = items, From = [p.Source], GroupBy = keys.Count == 0 ? null : [keys] };
        return BindFrom(new DerivedTable(new Query(body), true, p.Alias, p.Columns) { Pos = p.Pos }, outer, ctes, before);

        bool Loose(Expr e) => e is ColumnExpr || !(e is FunctionExpr { Over: null } f && IsAggregate(f.Name)) && e.Kids.Any(Loose);

        string Said(Expr e) => Bind(e, new Scope(null, null)) is XConst k ? k.Value.IsNull ? "NULL" : DuckDbText.Write(k.Value, DuckDbText.Plain(k.Type), null) : throw Err.Make("42601", "Binder Error: PIVOT IN list must contain columns or lists of columns", e.Pos);

        // What the data has, in order
        List<(List<Expr>, string)> Found(PivotKey k)
        {
            if (Ask?.Run is not { } run) throw Err.Make("0A000", "Parser Error: PIVOT statements with pivot elements extracted from the data cannot be used in views.", p.Pos);
            Asked = true;
            var q = k.Query ?? new Query(new SelectBody
            {
                Distinct = true, Items = k.Keys.ConvertAll(e => new SelectItem(e, null, false, null, p.Pos)), From = [p.Source], Where = k.Keys.Select(e => (Expr)new IsNullExpr(e, true) { Pos = e.Pos }).Aggregate((a, b) => new BinaryExpr(BinOp.And, a, b))
            }) { OrderBy = [new SortItem(new AllExpr(), false, false)] };
            var b = Query(q, outer, ctes);
            return run(this, b).ConvertAll(row => (row.Select((v, i) => (Expr)new LiteralExpr(v, b.Cols[i].Type)).ToList(), k.Tuple ? $"({Listed(row, ", ")})" : Listed(row, "_")));

            string Listed(SqlValue[] row, string between) => string.Join(between, row.Select((v, i) => v.IsNull ? "NULL" : DuckDbText.Write(v, b.Cols[i].Type, null)));
        }
    }

    private From UnpivotedDuck(DuckUnpivot u, Scope? outer, Cte_? ctes, List<From> before)
    {
        var from = BindFrom(u.Source, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "UNPIVOT" };
        var (used, rows) = (new List<X>(), new List<X[]>());
        foreach (var (listed, alias) in u.On)
        {
            foreach (var name in listed.OfType<ColumnExpr>())
                if (!from.Sources.Exists(f => Array.Exists(f.Cols, c => Same(c.Name, name.Name)))) throw Err.Make("42703", $"Binder Error: Column \"{name.Name}\" referenced in UNPIVOT but no matching entry was found in the table", u.Pos);
            List<(List<Expr> Items, string Name)> each = listed is [var one] && Spelled(one, scope) is { } several ? several.ConvertAll(s => ((List<Expr>)[s.E], alias ?? s.Column.Name)) : [(listed, alias ?? string.Join('_', listed.Select(Titled)))];
            foreach (var (items, name) in each)
            {
                if (items.Count != u.Values.Count) throw Err.Make("42601", $"Binder Error: UNPIVOT name count mismatch - got {u.Values.Count} names but {items.Count} expressions", u.Pos);
                var values = items.ConvertAll(e => PlainDuck(Bind(e, scope)));
                foreach (var e in items) Columns(e);
                rows.Add([new XConst(SqlValue.Str(name), SqlType.VarChar), .. values]);
            }
        }
        List<string> names = [u.Name, .. u.Values];
        var made = new List<Col>();
        for (var i = 0; i < names.Count; i++)
        {
            var type = SqlType.Null;
            foreach (var r in rows)
            {
                var other = r[i].Type;
                if (!type.IsNull && !other.IsNull && DuckDbText.IsText(type) != DuckDbText.IsText(other) || DuckDbText.Common(type, other) is not { } both)
                    throw Err.Make("42804", $"Binder Error: Cannot unpivot columns of types {DuckDbText.NameOf(type)} and {DuckDbText.NameOf(other)} - an explicit cast is required", u.Pos);
                type = DuckDbText.Plain(both);
            }
            foreach (var r in rows) r[i] = ToDuck(r[i], type);
            made.Add(new Col(names[i], type));
        }
        var (rest, cols) = (new List<X>(), new List<Col>());
        foreach (var c in StarDuck(new SelectItem(null, null, true, null, u.Pos), scope))
        {
            var x = ((BoundExpr)c.E).X;
            if (used.Exists(y => y.ToString() == x.ToString())) continue;
            rest.Add(x);
            cols.Add(new Col(c.Name, x.Type));
        }
        var turned = NewSlot();
        Op op = new Loop(Plan(from.Rel, [], outer?.Slots ?? SlotSet.Empty), new ValuesOp(turned, [.. rows]), false);
        if (!u.Nulls) op = new Filter(op, [.. u.Values.Select((v, i) => (X)XUnary.IsNull(new XCol(turned, i + 1, made[i + 1].Type, v), true))]);
        var slot = NewSlot();
        op = new Project(op, [.. rest, .. made.Select((c, i) => (X)new XCol(turned, i, c.Type, c.Name))], slot);
        return new From(new LeafRel(slot, null, op), [new Source(u.Alias, null, slot, RenameDuck([.. cols, .. made], u.Columns, u.Alias ?? "unpivot"))], []);

        // The name of a column, also if something is done to it
        string Titled(Expr e)
        {
            var found = new List<ColumnExpr>();
            Gather(e, found);
            return found.Count > 0 ? found[0].Name : DuckDbWriter.Write(e);
        }

        void Columns(Expr e)
        {
            if (e is BoundExpr b) used.Add(b.X);
            var found = new List<ColumnExpr>();
            Gather(e, found);
            foreach (var c in found) used.Add(Bind(c, scope));
        }
    }

    // ---- Changes

    private (ChangePlan, TableDef) ChangeDuck(ChangeStatement s, Cte_? ctes)
    {
        _depth++;
        try { return ChangedDuck(s, ctes); }
        finally { _depth--; }
    }

    private (ChangePlan, TableDef) ChangedDuck(ChangeStatement s, Cte_? ctes)
    {
        var (table, error) = s switch
        {
            InsertStatement i => (i.Table, $"Catalog Error: {i.Table.Name} is not an table"), UpdateStatement u => (u.Table, "Binder Error: Can only update base table"),
            DeleteStatement d => (d.Table, "Binder Error: Can only delete from base table"), MergeStatement m => (m.Table, "Binder Error: Can only merge into base tables!"), _ => throw Err.Internal(s.GetType().Name)
        };
        if (Find<ViewDef>(table) != null) throw Err.Make("42809", error, s.Pos);
        if (s is UpdateStatement change && change.Set.Find(a => a.Columns.Exists(c => Table(table, s.Pos).Find(c) < 0)) is { } bad)
            throw Err.Make("42703", $"Binder Error: Referenced update column {bad.Columns.Find(c => Table(table, s.Pos).Find(c) < 0)} not found in table!", bad.Pos);
        if (s is not InsertStatement { ByName: true, Source: { } source } named) return Bound(s, ctes);
        if (source.Body is ValuesBody) throw Err.Make("42601", "Binder Error: INSERT BY NAME can only be used when inserting from a SELECT statement", s.Pos);
        foreach (var w in s.With ?? []) ctes = With(w, true, null, ctes);
        // Bound twice, since the first time only tells the names
        var cols = Query(source, null, ctes).Cols;
        return Bound(named with { With = null, Columns = [.. cols.Select(c => c.Name)] }, ctes);
    }

    /// <summary>What ON CONFLICT means for a table: which index, and for OR REPLACE which columns are set.</summary>
    private static (ConflictClause, int[]?) ConflictDuck(ConflictClause c, int[]? indexes, TableDef t, int[] columns)
    {
        if (indexes == null)
        {
            int[] unique = [.. Enumerable.Range(0, t.Indexes.Length).Where(i => t.Indexes[i].Unique)];
            if (unique.Length == 0) throw Err.Make("42P10", "Binder Error: There are no UNIQUE/PRIMARY KEY constraints that refer to this table, specify ON CONFLICT columns manually", c.Pos);
            if (c.Set != null || c.Replaces)
            {
                if (unique.Length > 1) throw Err.Make("42P10", "Binder Error: Conflict target has to be provided for a DO UPDATE operation when the table has multiple UNIQUE/PRIMARY KEY constraints", c.Pos);
                indexes = unique;
            }
        }
        if (!c.Replaces) return (c, indexes);
        var keys = t.Indexes[indexes![0]].Columns;
        var set = columns.Where(i => !keys.Contains(i)).Select(i => new Assignment([t.Columns[i].Name], new ColumnExpr(["excluded", t.Columns[i].Name]) { Pos = c.Pos }, c.Pos)).ToList();
        // A row that is only its key is replaced by itself, and counts
        if (set.Count == 0) set = [.. keys.Select(i => new Assignment([t.Columns[i].Name], new ColumnExpr(["excluded", t.Columns[i].Name]) { Pos = c.Pos }, c.Pos))];
        return (c with { Set = set }, indexes);
    }

    private (ChangePlan, TableDef) MergeDuck(MergeStatement s, Cte_? ctes)
    {
        var t = Table(s.Table, s.Pos);
        var target = s.Alias ?? t.Name;
        // The columns of the source, for USING, INSERT * and UPDATE SET *
        var source = BindFrom(s.Source, null, ctes, []);
        var scope = new Scope(null, ctes) { Sources = source.Sources, Merged = source.Merged };
        if (s.Using is { } names)
        {
            foreach (var n in names) SidesDuck(new Scope(null, null) { Sources = [new Source(target, null, 0, ColsOf(t))] }, scope, n, s.Pos);
            s = s with
            {
                On = names.Select(n => (Expr)new BinaryExpr(BinOp.Eq, new ColumnExpr([target, n]) { Pos = s.Pos }, Given(n)) { Pos = s.Pos }).Aggregate((a, b) => new BinaryExpr(BinOp.And, a, b))
            };
        }
        var clauses = s.Clauses;
        if (clauses.Exists(c => c.Whole != null))
        {
            var all = StarDuck(new SelectItem(null, null, true, null, s.Pos), scope).ConvertAll(c => c.Name);
            var own = Targets(t, null, s.Pos).Select(i => t.Columns[i].Name).ToList();
            clauses = clauses.ConvertAll(c =>
            {
                if (c.Whole == null) return c;
                if (c.Whole == "POSITION" && all.Count != own.Count)
                    throw Err.Make("42601", c.Set != null ? $"Binder Error: Data provided for UPDATE did not match column count in table - expected {own.Count} columns but got {all.Count}" : $"Binder Error: table \"{t.Name}\" has {own.Count} columns but {all.Count} values were supplied", s.Pos);
                var into = c.Whole == "NAME" ? all : own;
                return c.Set != null ? c with { Set = into.Select((n, i) => new Assignment([n], Given(all[i]), s.Pos)).ToList() } : c with { Columns = into, Values = all.ConvertAll(Given) };
            });
        }
        foreach (var c in clauses)
            if (c is { Values: { } v } && (c.Columns?.Count ?? Targets(t, null, s.Pos).Length) is var n && n != v.Count && !(c.Columns == null && v.Count == 0) && !(c.Columns is [] && v.Count == 0))
                throw Err.Make("42601", c.Columns == null ? $"Binder Error: table \"{t.Name}\" has {n} columns but {v.Count} values were supplied" : $"Binder Error: Column name/value mismatch for insert on \"{t.Name}\": expected {n} columns but {v.Count} values were supplied", s.Pos);
        return Merge(s with { Clauses = clauses, Using = null }, ctes);

        Expr Given(string n) => new ColumnExpr(source.Sources.Find(f => !f.Hidden.Contains(n) && Array.Exists(f.Cols, c => Same(c.Name, n))) is { Alias: { } alias } ? [alias, n] : [n]) { Pos = s.Pos };
    }
}

/// <summary>SEMI, ANTI, ASOF and POSITIONAL JOIN of DuckDB.</summary>
internal sealed class MatchJoin : Op
{
    private readonly JoinKind _kind;
    private readonly Op _left, _right;
    private readonly X[] _leftKeys, _rightKeys, _rest;
    private readonly bool[] _same;
    private readonly (X L, X R, BinOp Op)? _near;

    public MatchJoin(JoinKind kind, Op left, Op right, X[] leftKeys, X[] rightKeys, bool[] same, X[] rest, (X L, X R, BinOp Op)? near)
    {
        (_kind, _left, _right, _leftKeys, _rightKeys, _same, _rest, _near) = (kind, left, right, leftKeys, rightKeys, same, rest, near);
        Out = kind is JoinKind.Semi or JoinKind.Anti ? left.Out : [.. left.Out, .. right.Out];
        Has(left, right);
        Reads(leftKeys);
        Reads(rightKeys);
        Reads(rest);
        Reads(near?.L, near?.R);
        Estimate = kind is JoinKind.Right or JoinKind.Full or JoinKind.Positional ? left.Estimate + right.Estimate : left.Estimate;
    }

    private sealed record Row(object? Saved, int Number, SqlValue At);

    public override IEnumerable<bool> Run(Ctx c)
    {
        var rows = new List<Row>();
        if (_kind == JoinKind.Positional)
        {
            foreach (var _ in _right.Run(c)) rows.Add(new Row(Save(c, _right.Out), rows.Count, default));
            var n = 0;
            foreach (var _ in _left.Run(c))
            {
                if (n < rows.Count) Restore(c, _right.Out, rows[n].Saved);
                else Clear(_right);
                n++;
                yield return true;
            }
            for (Clear(_left); n < rows.Count; n++) { Restore(c, _right.Out, rows[n].Saved); yield return true; }
            yield break;
        }
        var table = new Dictionary<SqlValue[], List<Row>>(RowComparer.Whole);
        foreach (var _ in _right.Run(c))
        {
            var row = new Row(Save(c, _right.Out), rows.Count, _near?.R.Eval(c) ?? default);
            rows.Add(row);
            var key = Values(c, _rightKeys);
            if (!Usable(key) || _near != null && row.At.IsNull) continue;
            if (!table.TryGetValue(key, out var list)) table[key] = list = [];
            list.Add(row);
        }
        if (_near != null) foreach (var list in table.Values) list.Sort((a, b) => SqlValue.Compare(a.At, b.At) is not 0 and var d ? d : a.Number.CompareTo(b.Number));
        var matched = _kind is JoinKind.Right or JoinKind.Full ? new bool[rows.Count] : null;
        foreach (var _ in _left.Run(c))
        {
            var key = Values(c, _leftKeys);
            var row = Usable(key) && table.TryGetValue(key, out var list) ? _near is { } near ? Nearest(c, list, near.L.Eval(c), near.Op) : list.Find(r => Fits(c, r)) : null;
            if (_kind is JoinKind.Semi or JoinKind.Anti) { if (row != null == (_kind == JoinKind.Semi)) yield return true; continue; }
            if (row != null) { Restore(c, _right.Out, row.Saved); if (matched != null) matched[row.Number] = true; }
            else if (_kind is JoinKind.Left or JoinKind.Full) Clear(_right);
            else continue;
            yield return true;
        }
        if (matched == null) yield break;
        Clear(_left);
        foreach (var row in rows.Where(r => !matched[r.Number])) { Restore(c, _right.Out, row.Saved); yield return true; }

        void Clear(Op side) { foreach (var s in side.Out) c.Rows[s] = null; }
    }

    private bool Usable(SqlValue[] key)
    {
        for (var i = 0; i < key.Length; i++) if (key[i].IsNull && !_same[i]) return false;
        return true;
    }

    private bool Fits(Ctx c, Row r)
    {
        if (_rest.Length == 0) return true;
        Restore(c, _right.Out, r.Saved);
        return Array.TrueForAll(_rest, x => x.Eval(c).IsTrue);
    }

    // The rows are in order. Of those that fit, the nearest counts, and the first of several that are equally near.
    private Row? Nearest(Ctx c, List<Row> list, SqlValue at, BinOp op)
    {
        if (at.IsNull) return null;
        // How many rows are before the value
        int low = 0, high = list.Count;
        var inclusive = op is BinOp.Ge or BinOp.Lt;
        while (low < high)
        {
            var middle = (low + high) / 2;
            var d = SqlValue.Compare(list[middle].At, at);
            if (d < 0 || inclusive && d == 0) low = middle + 1;
            else high = middle;
        }
        if (op is BinOp.Lt or BinOp.Le)
        {
            for (var i = low; i < list.Count; i++) if (Fits(c, list[i])) return list[i];
            return null;
        }
        Row? best = null;
        for (var i = low - 1; i >= 0; i--)
        {
            if (best != null && SqlValue.Compare(list[i].At, best.At) != 0) break;
            if (Fits(c, list[i])) best = list[i];
        }
        return best;
    }

    protected override string Label => $"{_kind} {(_near == null ? "" : "asof ")}join {List(_leftKeys.Zip(_rightKeys, (l, r) => $"{l} = {r}"))}";
}

/// <summary>USING SAMPLE: some of the rows by chance.</summary>
internal sealed class Sample : Op
{
    private readonly Op _child;
    private readonly SampleClause _sample;

    public Sample(Op child, SampleClause sample)
    {
        (_child, _sample) = (child, sample);
        Out = child.Out;
        Has(child);
        if (sample.Seed == null) ChangesData();
        Estimate = sample.Percent ? child.Estimate * sample.Size / 100 : Math.Min(child.Estimate, sample.Size);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var random = _sample.Seed is { } seed ? new Random(seed) : Random.Shared;
        if (_sample.Percent && _sample.Method != "RESERVOIR")
        {
            foreach (var _ in _child.Run(c)) if (random.NextDouble() * 100 < _sample.Size) yield return true;
            yield break;
        }
        var rows = new List<object?>();
        foreach (var _ in _child.Run(c)) rows.Add(Save(c, Out));
        var left = (int)Math.Min(rows.Count, _sample.Percent ? Math.Round(rows.Count * _sample.Size / 100) : _sample.Size);
        for (var i = 0; i < rows.Count && left > 0; i++)
        {
            if (random.Next(rows.Count - i) >= left) continue;
            left--;
            Restore(c, Out, rows[i]);
            yield return true;
        }
    }

    protected override string Label => $"Sample of {_sample.Size}{(_sample.Percent ? "%" : " rows")}";
}
