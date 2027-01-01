namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Binder
{
    private static readonly HashSet<string> AggregateNames =
    [
        "COUNT", "SUM", "AVG", "MIN", "MAX", "EVERY", "ANY", "SOME", "ANY_VALUE", "STDDEV_POP", "STDDEV_SAMP", "VAR_POP", "VAR_SAMP", "COVAR_POP", "COVAR_SAMP", "CORR",
        "LISTAGG", "PERCENTILE_CONT", "PERCENTILE_DISC", "JSON_ARRAYAGG", "JSON_OBJECTAGG"
    ];

    private static readonly HashSet<string> WindowNames =
        ["ROW_NUMBER", "RANK", "DENSE_RANK", "PERCENT_RANK", "CUME_DIST", "NTILE", "LAG", "LEAD", "FIRST_VALUE", "LAST_VALUE", "NTH_VALUE"];

    private bool HasAggregate(Expr e) => e is FunctionExpr { Over: null } f && (IsAggregate(f.Name) || f.Name == "GROUPING") || e.Kids.Any(HasAggregate);

    private bool Aggregates(Expr e, Scope scope) =>
        e is FunctionExpr { Over: null } f && (f.Name == "GROUPING" || IsAggregate(f.Name) && Owner(f, scope) == scope) || _dialect.Duck && scope.Aliases != null && e is ColumnExpr c && AliasOf(c, scope, x => Aggregates(x, scope)) || e.Kids.Any(k => Aggregates(k, scope));

    /// <summary>The query an aggregate belongs to: the innermost one that has a column in its arguments, or else the one it stands in.</summary>
    private Scope Owner(FunctionExpr f, Scope scope)
    {
        var columns = new List<ColumnExpr>();
        Collect(f);
        for (var s = scope; s != null && columns.Count > 0; s = s.Parent) if (columns.Exists(c => Has(s, c))) return s;
        return scope;

        void Collect(Expr e)
        {
            if (e is ColumnExpr c) columns.Add(c);
            foreach (var k in e.Kids) Collect(k);
        }

        bool Has(Scope s, ColumnExpr e) => e.Parts.Length == 1 && s.Merged.Exists(m => Same(m.Name, e.Name))
            || s.Sources.Exists(t => (e.Parts.Length == 1 || Same(t.Alias, e.Parts[^2])) && (e.Parts.Length < 3 || Same(t.Schema, e.Parts[^3])) && Array.Exists(t.Cols, c => Same(c.Name, e.Name)));
    }

    public X Bind(Expr e, Scope scope)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (e is ColumnExpr column) return Column(column, scope);
        // GROUP BY a + b: the whole expression stands for the key
        if (e is not (LiteralExpr or ParamExpr))
        {
            for (var s = scope; s != null; s = s.Parent)
            {
                if (s.Group is not { Below: false, HasComplexKeys: true } g) continue;
                for (var i = 0; i < g.Keys.Count; i++)
                {
                    if (g.KeyExprs[i]?.GetType() != e.GetType() || HasAggregate(e)) continue;
                    g.Below = true;
                    try { if (BindCore(e, scope).ToString() == g.Keys[i].ToString()) return new XCol(g.KeySlot, i, g.Keys[i].Type, g.Keys[i].ToString()); }
                    catch (DnpDbException) { }
                    finally { g.Below = false; }
                }
            }
        }
        try
        {
            var x = BindCore(e, scope);
            return _dialect.MySql ? ValueMy(x) : _dialect.Oracle ? ValueOra(x) : _dialect.MarksStrings ? Marked(x, e is FunctionExpr { Name: "LISTAGG" }) : x;
        }
        catch (DnpDbException ex) when (ex.Position < 0 && e.Pos >= 0) { throw (_dialect.MySql || _dialect.Oracle || _dialect.Firebird) && ex.IsNumbered ? Err.Make(ex.SqlState, ex.Message, e.Pos).As(ex.Number) : Err.Make(ex.SqlState, ex.Message, e.Pos); }
    }

    /// <summary>
    /// Every string of such a dialect has to say that it compares with blanks. Columns do, because all that is written, loaded or computed does;
    /// parameters are marked when a statement starts.
    /// </summary>
    private X Marked(X x, bool always = false) => !x.Type.IsString && !(_dialect.TSql && x.Type.Code == SqlTypeCode.Uuid) || !always && x is XCol or XParam or XMarked or XCoalesce ? x
        : x is XConst c ? new XConst(c.Value.Marked(_dialect.Strings), c.Type) : new XMarked(x, _dialect.Firebird ? FirebirdText.MarkOf(x.Type.Variant) : _dialect.Strings);

    private X ColumnOf(ColumnExpr e, Scope scope)
    {
        if (_dialect.MySql && AliasMy(e, scope) is { } named) return named;
        if (e.Json != null && !(e.Parts.Length == 3 && IsVariable(e.Parts[0])) && DottedOra(e, scope) is { } inside) return inside;
        if (_dialect.Firebird && (scope.IsProgram || e.Parts[0].StartsWith(':'))) return OfProgramFb(e) ?? throw Err.Make("42703", $"Column unknown {string.Join('.', e.Parts).TrimStart(':')}", e.Pos);
        if (_dialect.Firebird && e.Name == "RDB$DB_KEY") return DbKeyFb(e, scope) ?? throw Err.Make("42703", "Column unknown RDB$DB_KEY", e.Pos);
        if (_dialect.Oracle && e.Name == "ROWID" && RowIdOra(e, scope) is { } id) return id;
        for (var s = scope; s != null; s = s.Parent)
        {
            X? found = null;
            if (e.Parts.Length == 1 && s.Merged.FindAll(m => Same(m.Name, e.Name)) is { Count: > 0 } merged)
            {
                if (merged.Count > 1) throw Ambiguous();
                found = merged[0].Value;
            }
            foreach (var source in s.Sources)
            {
                if (e.Parts.Length > 1 && !Same(source.Alias, e.Parts[^2]) || (_dialect.Duck && source.Schema != null && DuckNames.Split(source.Schema) is ({ } database, var within)
                    ? e.Parts.Length > 2 && !Same(within, e.Parts[^3]) && !(e.Parts.Length == 3 && within == "main" && Same(database, e.Parts[0])) || e.Parts.Length > 3 && !Same(database, e.Parts[^4])
                    : e.Parts.Length > 2 && !root.Catalog.SameSchema(source.Schema, e.Parts[^3]) || e.Parts.Length > 3 && !Same(root.Catalog.Called, e.Parts[^4]))) continue;
                if (e.Parts.Length == 1 && (_dialect.Duck ? IsMerged(source, e.Name) : source.Hidden.Contains(e.Name))) continue;
                for (var i = 0; i < source.Cols.Length; i++)
                {
                    if (!Same(source.Cols[i].Name, e.Name)) continue;
                    if (found != null) throw _dialect.Duck ? AmbiguousDuck(e, s) : Ambiguous();
                    found = source.Column(i);
                }
            }
            if (found == null)
            {
                if (_dialect.Duck && (AliasDuck(e, s) ?? FieldsDuck(e, s)) is { } value) return value;
                continue;
            }
            if (_dialect.MySql) return LocalMy(s.Group is not { Below: false } ? found : (found is XLocal local ? local.Raw : found) is XCol k ? GroupedMy(k, s, e.Pos) : throw Err.Unsupported("A merged column with GROUP BY", e.Pos));
            if (s.Group is not { Below: false }) return found;
            // In HAVING, the name of a value counts before a column that is no key
            if (s.AliasesFirst && found is XCol plain && !s.Group.Keys.Exists(k => k.ToString() == plain.ToString()) && AliasDuck(e, s) is { } first) return first;
            if (_dialect.Duck && found is not XCol) return StandingDuck(new BoundExpr(found) { Text = e.Name, Pos = e.Pos }, s);
            return found is XCol c ? Grouped(c, s, e.Pos, e.Name) : throw Err.Unsupported("A merged column with GROUP BY", e.Pos);
        }
        if (_dialect.Duck) return WordDuck(e, scope) ?? throw NoColumnDuck(e, scope);
        if (_dialect.Postgres && e.Parts.Length == 1 && WholeRow(e.Name, scope) is { } row) return row;
        // i.f is also f(i)
        if (_dialect.Postgres && e.Parts.Length == 2 && root.Catalog.HasRoutines && WholeRow(e.Parts[0], scope) is { } whole && User(new FunctionExpr(e.Name.ToUpperInvariant(), []) { Called = new ObjectName(null, e.Name), Pos = e.Pos }, [whole]) is { Routine.Head.IsSet: false } call) return Value(call);
        if (_dialect.Postgres && e.Parts.Length > 1 && !InView(e.Parts[^2])) throw Err.Make("42P01", $"There is no {e.Parts[^2]} in FROM.", e.Pos);
        if (_dialect.Firebird && e.Parts.Length == 2 && OfProgramFb(e) is { } field) return field;
        if (_dialect.Oracle && NameOra(e, scope) is { } own) return own;
        if (_dialect.Oracle && scope.IsProgram) throw Pls(201, $"identifier '{string.Join('.', e.Parts)}' must be declared", e.Pos);
        var known = new List<string>();
        for (var s = scope; s != null; s = s.Parent) known.AddRange(s.Sources.SelectMany(f => f.Cols.Select(c => c.Name)));
        var name = string.Join('.', e.Parts);
        var similar = known.Find(k => string.Equals(k, e.Name, StringComparison.OrdinalIgnoreCase) && k != e.Name);
        var hint = similar != null ? $" There is one named \"{similar}\"; quote the name to keep its case." : "";
        throw Err.Make("42703", $"There is no column {name}.{hint}", e.Pos);

        bool InView(string alias) { for (var s = scope; s != null; s = s.Parent) if (s.Sources.Exists(f => Same(f.Alias, alias))) return true; return false; }
        DnpDbException Ambiguous() => Err.Make("42702", $"More than one table has a column {e.Name}. Put the table's name in front.", e.Pos);
    }

    /// <summary>A column above GROUP BY: it must be a key, or depend on the primary key among the keys.</summary>
    private XCol Grouped(XCol c, Scope s, int position, string? written = null)
    {
        var g = s.Group!;
        if (g.Below) return c;
        // Oracle asks for every column
        if (s.Oracle != null || _dialect.Duck) g.Simple = false;
        var at = g.Keys.FindIndex(k => k is XCol x && x.Slot == c.Slot && x.Ordinal == c.Ordinal);
        if (at < 0)
        {
            var key = s.Sources.Find(f => f.Slot == c.Slot)?.Table?.PrimaryKey;
            if (key == null || !g.Simple || !Array.TrueForAll(key.Columns, p => g.Keys.Exists(k => k is XCol x && x.Slot == c.Slot && x.Ordinal == p)))
                throw Err.Make("42803", _dialect.Duck ? $"Binder Error: column \"{written ?? c.Name}\" must appear in the GROUP BY clause or must be part of an aggregate function." : $"Column {c.Name} must be in GROUP BY or inside an aggregate function.", position);
            at = g.Keys.Count;
            g.Keys.Add(c);
            g.KeyExprs.Add(null);
        }
        return new XCol(g.KeySlot, at, c.Type, c.Name);
    }

    private DnpDbException NoSequence(ObjectName name, int position) => Err.Make("42704", $"There is no sequence {name}.", position) is var ex && _dialect.Oracle ? ex.As(2289) : ex;

    private X BindCore(Expr e, Scope scope)
    {
        switch (e)
        {
            case LiteralExpr l when _dialect.Duck: return LiteralDuck(l);
            case LiteralExpr l: return new XConst(l.Value, l.Type);
            case BoundExpr b: return _dialect.Duck ? StandingDuck(b, scope) : b.X;
            case ParameterExpr p: return ParameterDuck(p, scope);
            case AssignExpr a:
            {
                var x = Bind(a.E, scope);
                var slot = a.Slot;
                return new XCall("SET", x.Type, [x], (c, v) =>
                {
                    if (c.Params != null) c.Params[slot] = v[0].Marked(_dialect.Strings);
                    return v[0];
                }, false, true);
            }
            case ParamExpr p when p.Index < parameters.Length && parameters[p.Index].Domain == "@": return VariableMy(p, parameters[p.Index]);
            case ParamExpr p: return new XParam(p.Index, p.Index < parameters.Length ? parameters[p.Index] : throw Err.Make("07001", $"Parameter {p.Index + 1} has no value.", p.Pos));
            case DefaultExpr: throw Err.Syntax("DEFAULT can only stand alone, as a value of INSERT or UPDATE.", e.Pos);
            case ArrayExpr a when _dialect.Duck: return ListDuck(a, scope);
            case AnyArrayExpr a when _dialect.Duck: return AnyListDuck(a, scope);
            case IndexExpr i when _dialect.Duck: return PartDuck(i, scope);
            case ArrayExpr a: return ArrayOf(a, scope);
            case ArrayQueryExpr a: return ArrayOfQuery(a, scope);
            case AnyArrayExpr a: return AnyArray(a, scope);
            case IndexExpr i: return Part(i, scope);
            case NegateExpr n:
            {
                var x = Bind(n.E, scope);
                if (_dialect.Duck) return NegatedDuck(x, n.Pos);
                if (_dialect.Postgres) return NegatedPg(x, n.Pos);
                if (_dialect.Firebird) return NegatedFb(x, n.Pos);
                if (_dialect.MySql) return NegatedMy(x);
                if (_dialect.Oracle && !x.Type.IsInterval) x = NumberOra(x);
                if (x.Type.IsInterval) return Arithmetic(BinOp.Mul, x, new XConst(SqlValue.Int(-1), SqlType.Integer), n.Pos);
                return Arithmetic(BinOp.Sub, new XConst(SqlValue.Int(0), SqlType.Integer), x, n.Pos);
            }
            case NotExpr n: return XUnary.Not(Truth(n.E, scope));
            case BinaryExpr { Op: BinOp.And or BinOp.Or } b: return new XLogic(b.Op == BinOp.And, Truth(b.L, scope), Truth(b.R, scope));
            case BinaryExpr { Op: <= BinOp.Concat } b when _dialect.Duck: return ArithmeticDuck(b.Op == BinOp.Concat ? "||" : XArith.Symbol(b.Op), Bind(b.L, scope), Bind(b.R, scope), b.Pos, () => DuckDbWriter.Write(b));
            case BinaryExpr { Op: <= BinOp.Concat } b: return Arithmetic(b.Op, Bind(b.L, scope), Bind(b.R, scope), b.Pos);
            case BinaryExpr b: return Comparison(b.Op, b.L, b.R, scope, b.Pos);
            case IsNullExpr { E: RowExpr row } n:
                return row.Items.Select(i => (X)XUnary.IsNull(Bind(i, scope), n.Not)).Aggregate((a, b) => new XLogic(true, a, b));
            case IsNullExpr n: return XUnary.IsNull(Bind(n.E, scope), n.Not);
            case IsTruthExpr t:
            {
                var (truth, not) = (t.Truth, t.Not);
                return new XUnary($"IS {(not ? "NOT " : "")}{truth?.ToString() ?? "UNKNOWN"}", SqlType.Boolean, Truth(t.E, scope), v => SqlValue.Bool((truth == null ? v.IsNull : !v.IsNull && v.IsTrue == truth) != not));
            }
            case IsDistinctExpr { L: RowExpr a, R: RowExpr b } d when (_dialect.Postgres || _dialect.MySql || _dialect.Duck) && a.Items.Count == b.Items.Count:
            {
                var differs = a.Items.Zip(b.Items, (x, y) => Bind(new IsDistinctExpr(x, y, false) { Pos = d.Pos }, scope)).Aggregate((x, y) => new XLogic(false, x, y));
                return d.Not ? XUnary.Not(differs) : differs;
            }
            case IsDistinctExpr d:
            {
                var (l, r) = Match(Bind(d.L, scope), Bind(d.R, scope), d.Pos);
                var not = d.Not;
                return not ? new XSame(l, r) : new XCall("DISTINCT", SqlType.Boolean, [l, r], (_, v) => SqlValue.Bool(!SqlValue.Same(v[0], v[1])), strict: false);
            }
            case BetweenExpr b:
            {
                if (_dialect.Duck) BetweenDuck(Bind(b.E, scope).Type, Bind(b.Low, scope).Type, Bind(b.High, scope).Type, b.Pos);
                X low = Comparison(BinOp.Ge, b.E, b.Low, scope, b.Pos), high = Comparison(BinOp.Le, b.E, b.High, scope, b.Pos);
                X x = new XLogic(true, low, high);
                if (b.Symmetric) x = new XLogic(false, x, new XLogic(true, Comparison(BinOp.Ge, b.E, b.High, scope, b.Pos), Comparison(BinOp.Le, b.E, b.Low, scope, b.Pos)));
                return b.Not ? XUnary.Not(x) : x;
            }
            case LikeExpr l when _dialect.MySql: return LikeMy(l, scope);
            case LikeExpr l:
            {
                X s = Assigned(Bind(l.E, scope), SqlType.VarChar), p = Assigned(Bind(l.Pattern, scope), SqlType.VarChar);
                var escape = l.Escape == null ? null : Bind(l.Escape, scope);
                foreach (var x in new[] { s, p, escape })
                    if (x is { Type: { IsString: false, IsNull: false } }) throw Err.Make("42804", $"LIKE compares strings, not {x.Type}.", l.Pos);
                // With a collation that disregards case or accents, both sides are folded first
                if (_dialect.Firebird && (MarkFb(s) != SqlValue.Padded ? MarkFb(s) : MarkFb(p)) is var mark && mark != SqlValue.Padded && (mark & SqlValue.Case) == 0) (s, p) = (FoldedFb(s, mark), FoldedFb(p, mark));
                X like = new XLike(s, p, escape, l.Regex, _dialect);
                return l.Not ? XUnary.Not(like) : like;
            }
            case InListExpr i:
            {
                var x = InList(i, scope);
                return i.Not ? XUnary.Not(x) : x;
            }
            case InQueryExpr i:
            {
                var left = i.E is RowExpr row ? row.Items.ConvertAll(r => Bind(r, scope)) : [Bind(i.E, scope)];
                var q = Query(i.Query, scope, scope.Ctes);
                if (q.Cols.Length != left.Count) throw Err.Make("42826", $"IN compares {left.Count} value(s) with {q.Cols.Length} column(s).", i.Pos);
                var cols = new Col[left.Count];
                for (var k = 0; k < cols.Length; k++)
                {
                    if (_dialect.Duck) AlikeDuck(left[k].Type, q.Cols[k].Type, i.Pos);
                    var column = new XCol(q.Slot, k, q.Cols[k].Type, q.Cols[k].Name);
                    var (l, r) = Match(left[k], column, i.Pos);
                    left[k] = l;
                    cols[k] = q.Cols[k] with { Type = r.Type };
                }
                q = Shape(q, cols);
                X x = new XSubquery(SubqueryUse.In, q.Op, q.Slot, NewCache(), [.. left], default, SqlType.Boolean);
                return i.Not ? XUnary.Not(x) : x;
            }
            case QuantifiedExpr a:
            {
                var x = Bind(a.E, scope);
                var q = Single(a.Query, scope, a.Pos);
                if (_dialect.Duck) AlikeDuck(x.Type, q.Cols[0].Type, a.Pos);
                var (l, r) = Match(x, new XCol(q.Slot, 0, q.Cols[0].Type, q.Cols[0].Name), a.Pos);
                q = Shape(q, [q.Cols[0] with { Type = r.Type }]);
                return new XSubquery(a.All ? SubqueryUse.All : SubqueryUse.Any, q.Op, q.Slot, NewCache(), [l], a.Op, SqlType.Boolean);
            }
            case ExistsExpr x:
            {
                var q = Query(x.Query, scope, scope.Ctes);
                return new XSubquery(SubqueryUse.Exists, q.Op, q.Slot, NewCache(), [], default, SqlType.Boolean);
            }
            case SubqueryExpr s:
            {
                var q = Single(s.Query, scope, s.Pos);
                return new XSubquery(SubqueryUse.Scalar, q.Op, q.Slot, NewCache(), [], default, q.Cols[0].Type) { Called = q.Cols[0].Name };
            }
            case FieldExpr f when _dialect.Duck: return FieldDuck(Bind(f.E, scope), f.Name, f.Pos);
            case RowExpr r when _dialect.Duck: return TupleDuck(r, scope);
            case FieldExpr f when !_dialect.Oracle: return Field(Bind(f.E, scope), f.Name, "in parentheses", f.Pos);
            case RowExpr r when _dialect.Postgres: return RowOf(r, scope);
            case RowExpr r: throw Err.Make("42601", "A row can only be compared with another row.", r.Pos);
            case CaseExpr c: return Perhaps(() => Case(c, scope));
            case CollateExpr c when _dialect.MySql:
            {
                var x = TextMy(Bind(c.E, scope));
                return new XMarked(x, MySqlText.MarkOf(SqlType.VarChar with { Variant = c.Collation }), (x.Type.IsNull ? SqlType.VarChar : x.Type) with { Variant = c.Collation }) { Explicit = true };
            }
            case CollateExpr c when _dialect.Duck:
            {
                var x = Bind(c.E, scope);
                if (!DuckDbText.IsText(x.Type) && !x.Type.IsNull) throw Err.Make("42804", "Binder Error: collations are only supported for type varchar", c.Pos);
                return c.Exact ? x : new XMarked(x, SqlValue.NoCase);
            }
            case CollateExpr c when _dialect.Firebird: return CollatedFb(ToFb(Bind(c.E, scope), SqlType.VarChar), c.Called!);
            case CollateExpr c:
            {
                var x = _dialect.Postgres ? Settled(Bind(c.E, scope)) : Assigned(Bind(c.E, scope), SqlType.VarChar);
                if (!x.Type.IsString && !x.Type.IsNull) throw Err.Make("42804", $"COLLATE takes a string, not {x.Type}.", c.Pos);
                return c.Exact ? Exactly(x) : new XMarked(x, _dialect.Strings);
            }
            case CastExpr c when _dialect.Duck: return ToDuck(Bind(c.E, scope), c.Type);
            case ConvertExpr c when _dialect.Duck: return ToDuck(Bind(c.E, scope), c.Type, true);
            // The type of the elements goes into the array
            case CastExpr { E: ArrayExpr a, Type.Element: { } element } c:
                return Cast(a.Items.Count == 0 ? new XConst(SqlValue.Array([]), c.Type) : ArrayOf(a with { Items = [.. a.Items.Select(i => new CastExpr(i, element) { Pos = i.Pos })] }, scope), c.Type, c.Pos);
            case CastExpr c when _dialect.Firebird: return CastFb(Bind(c.E, scope), c.Type);
            case CastExpr c: return Cast(Bind(c.E, scope), c.Type, c.Pos);
            case ConvertExpr c: return CastTSql(Bind(c.E, scope), c.Type, c.Style == null ? null : Bind(c.Style, scope), c.Try, c.Pos);
            case ExtractExpr x when _dialect.Firebird: return ExtractFb(x, scope);
            case ExtractExpr x:
            {
                var v = Bind(x.E, scope);
                if (strict && x.Field is "DAY_OF_YEAR" or "ISO_DAY_OF_WEEK" && strict) throw Err.Make("0A000", $"EXTRACT({x.Field} ...) is not ISO SQL, and Strict=true allows nothing else.", x.Pos);
                if (!v.Type.IsNull && !DateMath.CanExtract(x.Field, OracleText.IsDate(v.Type) ? SqlType.Date : v.Type)) throw Err.Make("42804", $"There is no {x.Field} in a value of type {v.Type}.", x.Pos);
                var field = x.Field;
                return new XUnary($"EXTRACT {field}", DateMath.ExtractType(field), v, d => DateMath.Extract(field, d, v.Type));
            }
            case AtZoneExpr z when _dialect.Firebird: return AtZoneFb(z, scope);
            case AtZoneExpr z when _dialect.Duck: return AtZoneDuck(z, scope);
            case AtZoneExpr z: return AtZone(z, scope);
            case IntervalOfExpr i: return IntervalOf(i, scope);
            case NextValueExpr n when _dialect.Firebird: return NextFb(n, scope);
            case NextValueExpr n:
            {
                var s = Find<SequenceDef>(n.Sequence) ?? throw NoSequence(n.Sequence, n.Pos);
                var (schemaName, name) = (s.Schema, s.Name);
                var remember = _dialect.RemembersNumbers;
                // A row gets one number, however often it asks
                if (remember && !_taken.Add((schemaName, name))) return new XCall($"NEXT VALUE FOR {name}", s.Type, [], (c, _) => SqlValue.Int(c.Session.LastNumbers[(schemaName, name)]), true, true);
                return new XCall($"NEXT VALUE FOR {name}", s.Type, [], (c, _) =>
                {
                    var n = (c.Root.Catalog.Find(schemaName, name) as SequenceDef ?? throw Err.Make("42704", $"There is no sequence {name}.")).Take();
                    if (remember) c.Session.LastNumbers[(schemaName, name)] = n;
                    return SqlValue.Int(n);
                }, true, true);
            }
            case PreviousValueExpr p:
            {
                var s = Find<SequenceDef>(p.Sequence) ?? throw NoSequence(p.Sequence, p.Pos);
                var key = (s.Schema, s.Name);
                return new XCall($"PREVIOUS VALUE FOR {s.Name}", s.Type, [], (c, _) =>
                    c.Session.LastNumbers.TryGetValue(key, out var n) ? SqlValue.Int(n) : throw Err.Make("51035", $"This session has not taken a value of sequence {key.Name} yet, so there is no previous one."), true, true);
            }
            case IsJsonExpr j:
            {
                var x = Bind(j.E, scope);
                if (!x.Type.IsString && !x.Type.IsNull && x.Type.Code != SqlTypeCode.Json) throw Err.Make("42804", $"IS JSON tests strings, not {x.Type}.", j.Pos);
                var (item, not) = (j.Item, j.Not);
                if (_dialect.Oracle)
                {
                    var words = item.Split(' ');
                    if (words[0] is "OBJECT" or "ARRAY" or "SCALAR" && x.Type.Code != SqlTypeCode.Json) throw Err.Make("42804", "JSON modifier check on IS JSON is only supported on JSON type.", j.Pos).As(61763);
                    return new XUnary($"IS {(not ? "NOT " : "")}JSON {item}", SqlType.Boolean, x, v => v.IsNull ? v : SqlValue.Bool(OracleJson.Is(v.AsString, words[0], words.Contains("STRICT"), words.Contains("UNIQUE")) != not));
                }
                return new XUnary($"IS {(not ? "NOT " : "")}JSON {item}", SqlType.Boolean, x, v => v.IsNull ? v : SqlValue.Bool(IsJson(v.AsString, item) != not));
            }
            case OverlapsExpr o:
            {
                var values = new List<X>();
                foreach (var row in new[] { o.L, o.R })
                {
                    X a = Bind(row.Items[0], scope), b = Bind(row.Items[1], scope);
                    values.Add(a);
                    values.Add(b.Type.IsInterval || b.Type.Code == SqlTypeCode.Interval ? Arithmetic(BinOp.Add, a, b, o.Pos) : b);
                }
                return new XCall("OVERLAPS", SqlType.Boolean, Unify([.. values], o.Pos, out _), (_, v) =>
                {
                    if (SqlValue.Compare(v[0], v[1]) > 0) (v[0], v[1]) = (v[1], v[0]);
                    if (SqlValue.Compare(v[2], v[3]) > 0) (v[2], v[3]) = (v[3], v[2]);
                    return SqlValue.Bool(SqlValue.Compare(v[0], v[2]) == 0 || SqlValue.Compare(v[0], v[3]) < 0 && SqlValue.Compare(v[2], v[1]) < 0);
                });
            }
            case FunctionExpr f: return Function(f, scope);
            default: return _dialect.Oracle && OtherOra(e, scope) is { } other ? other : throw Err.Internal(e.GetType().Name);
        }
    }

    private static bool IsJson(string text, string item)
    {
        try
        {
            using var d = System.Text.Json.JsonDocument.Parse(text);
            var kind = d.RootElement.ValueKind;
            return item switch
            {
                "OBJECT" => kind == System.Text.Json.JsonValueKind.Object,
                "ARRAY" => kind == System.Text.Json.JsonValueKind.Array,
                "SCALAR" => kind is not (System.Text.Json.JsonValueKind.Object or System.Text.Json.JsonValueKind.Array),
                _ => true
            };
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private X Truth(Expr e, Scope scope)
    {
        var x = Bind(e, scope);
        if (_dialect.MySql) return TruthMy(x);
        if (_dialect.Duck) return TruthDuck(x);
        if (_dialect.Postgres && PostgreSqlText.IsUnknown(x.Type)) x = ToPg(x, SqlType.Boolean);
        return x.Type.Code is SqlTypeCode.Boolean or SqlTypeCode.Null ? x : throw Err.Make("42804", $"Expected a BOOLEAN, not {x.Type}.", e.Pos);
    }

    private Bound_ Single(Query query, Scope scope, int position)
    {
        var q = Query(query, scope, scope.Ctes);
        return q.Cols.Length == 1 ? q : throw Err.Make(_dialect.MySql ? "42P10" : "42826", _dialect.Duck ? $"Binder Error: Subquery returns {q.Cols.Length} columns - expected 1" : $"The subquery must have one column, not {q.Cols.Length}.", position);
    }

    // ---- Types

    /// <summary>The type that holds values of both; strings give way to other types where they convert by themselves.</summary>
    private SqlType? Common(SqlType a, SqlType b) => _dialect.MySql ? MySqlText.Common(a, b) : _dialect.Postgres ? PostgreSqlText.Common(a, b) : _dialect.TSql ? SqlServerTypes.Common(a, b) : _dialect.Oracle ? OracleText.Common(a, b) : _dialect.Firebird ? FirebirdText.Common(a, b) : _dialect.Duck ? DuckDbText.Common(a, b) : SqlType.Common(a, b) ?? (!_dialect.ConvertsImplicitly ? null : a.IsString ? Other(b) : b.IsString ? Other(a) : null);

    // What a string becomes when it meets a value of another type
    private static SqlType? Other(SqlType t) => t.IsNumber ? SqlType.DecFloat : t.IsDateTime || t.Code is SqlTypeCode.Boolean or SqlTypeCode.Uuid || t.IsBinary ? t : null;

    /// <summary>A value on its way into a column or argument of a type, where the dialect converts it without being asked. Otherwise, it stays as it is.</summary>
    public X Assigned(X x, SqlType to)
    {
        var from = x.Type;
        if (from.IsNull || to.IsNull) return x;
        if (_dialect.Duck) return ToDuck(x, to);
        if (_dialect.Firebird) return ToFb(x, to);
        if (_dialect.TSql) return AssignedTSql(x, to);
        if (_dialect.MySql) return AssignedMy(x, to);
        if (_dialect.Postgres) return AssignedPg(x, to) ?? x;
        if (_dialect.Oracle) return AssignedOra(x, to);
        if (_dialect.ConvertsImplicitly)
        {
            if (from.IsString && Other(to) != null) return FromText(x, to);
            if (to.IsString && (from.IsNumber || from.IsDateTime || from.Code == SqlTypeCode.Boolean)) return ToText(x);
        }
        return CutDecimals(x, to);
    }

    // DECFLOAT is the exception that is rounded
    private X CutDecimals(X x, SqlType to)
    {
        if (!_dialect.TruncatesDecimals || to is not { Code: SqlTypeCode.Numeric, Length: >= 0 } || !x.Type.IsNumber || x.Type.IsInteger || x.Type.Code == SqlTypeCode.DecFloat || x.Type is { Code: SqlTypeCode.Numeric, Length: >= 0 } && x.Type.Scale <= to.Scale) return x;
        var scale = to.Scale;
        return Constant(new XCall("CUT", SqlType.Numeric, [x], (_, v) => SqlValue.Dec(decimal.Round(v[0].AsDecimal, scale, MidpointRounding.ToZero))));
    }

    /// <summary>What does not depend on anything is computed once, which also lets an index use it.</summary>
    private static X Constant(X x) => x is XCall { Args: [XConst c] } ? new XConst(c.Value.IsNull ? c.Value : x.Eval(null!), x.Type) : x;

    private X FromText(X x, SqlType to)
    {
        if (to.IsDateTime && _dialect.ReadsText is { } read)
            return Constant(new XCall($"{to}", to, [x], (_, v) => read(v[0].AsString, to) is { } value ? Convert.Cast(value, to) : throw Err.Make("22007", $"'{v[0].AsString}' is not a valid {to}.")));
        if (to.IsBinary) return Constant(new XCall($"{to}", to, [x], (_, v) => Convert.Cast(SqlValue.Bytes(System.Text.Encoding.UTF8.GetBytes(v[0].AsString)), to)));
        if (to is { Code: SqlTypeCode.Numeric, Length: >= 0 } && _dialect.TruncatesDecimals)
            return new XCast(Constant(new XCall("CUT", SqlType.Numeric, [x], (_, v) => SqlValue.Dec(decimal.Round(Convert.Cast(v[0], SqlType.DecFloat).AsDecimal, to.Scale, MidpointRounding.ToZero)))), to);
        return Constant(new XCall($"{to}", to, [x], (_, v) => Convert.Cast(v[0], to)));
    }

    /// <summary>The text of a value as the dialect writes it.</summary>
    public X ToText(X x)
    {
        if (x.Type.IsString || x.Type.IsNull) return x;
        if (_dialect.TSql) return To(x, SqlType.VarChar);
        if (_dialect.Oracle) return ToOra(x, SqlType.VarChar, false);
        if (_dialect.Duck) return ToDuck(x, SqlType.VarChar);
        if (_dialect.Firebird) return ToFb(x, SqlType.VarChar);
        if (_dialect.WritesText is not { } write) return new XCast(x, SqlType.VarChar);
        var from = x.Type;
        return Marked(Constant(new XCall("TEXT", SqlType.VarChar, [x], (_, v) => SqlValue.Str(write(v[0], from)))));
    }

    /// <summary>Gives an expression another type. Values that are stored alike need no conversion.</summary>
    public X Coerce(X x, SqlType type)
    {
        if (_dialect.Postgres) return ToPg(x, type);
        if (_dialect.MySql) return ToMy(x, type);
        if (_dialect.Oracle) return CoerceOra(x, type);
        if (_dialect.Firebird) return ToFb(x, type);
        if (_dialect.Duck) return ToDuck(x, type);
        if (_dialect.TSql && !x.Type.IsNull && !type.IsNull && type.Code != SqlTypeCode.Json) return To(x, type.IsBinary || type.IsString && x.Type.IsString ? type with { Length = -1, Code = type.IsBinary ? SqlTypeCode.VarBinary : SqlTypeCode.VarChar } : type);
        if (_dialect.ConvertsImplicitly && x.Type.IsString != type.IsString && x is not XConst { Value.IsNull: true } && !x.Type.IsNull && !type.IsNull) return Assigned(x, type);
        if (x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, type);
        if (x.Type.IsNull || type.IsNull || x.Type.Kind == type.Kind && x.Type.Code != SqlTypeCode.Char == (type.Code != SqlTypeCode.Char)) return x;
        return _dialect.MarksStrings ? Marked(new XCast(x, type)) : new XCast(x, type);
    }

    public X[] Unify(X[] xs, int position, out SqlType type)
    {
        type = SqlType.Null;
        foreach (var x in xs) type = Common(type, x.Type) ?? throw (_dialect.Firebird ? FirebirdErrors.Wrong("Datatypes are not comparable in expression", position).As(335544436) : Err.Make("42804", $"{type} and {x.Type} do not go together. Add a CAST.", position));
        if (_dialect.Postgres && PostgreSqlText.IsUnknown(type)) type = SqlType.Clob;
        if (_dialect.Duck) type = DuckDbText.Plain(type);
        var t = type;
        return Array.ConvertAll(xs, x => Coerce(x, t));
    }

    public X Cast(X x, SqlType type, int position)
    {
        if (_dialect.Postgres) return CastPg(x, type, position);
        if (_dialect.MySql) return CastMy(x, type);
        if (_dialect.Oracle) return ToOra(x, type, true);
        if (_dialect.Firebird) return ToFb(x, type);
        if (_dialect.Duck) return ToDuck(x, type);
        if (_dialect.TSql) return CastTSql(x, type, null, false, position);
        if (_dialect.ConvertsImplicitly && !x.Type.IsNull)
        {
            if (x.Type.IsString && type.IsDateTime) return FromText(x, type);
            if (x.Type.IsString && type.IsNumber || x.Type.IsNumber) x = Assigned(x, type.IsNumber ? type : x.Type);
            if (type.IsString && !x.Type.IsString && Convert.CanCast(x.Type, type))
            {
                // What does not fit is cut off, as with strings
                return new XCast(ToText(x), type);
            }
        }
        if (!Convert.CanCast(x.Type, type)) throw Err.Make("42846", $"{x.Type} cannot be converted to {type}.", position);
        if (x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, type);
        if (x.Type.IsInterval && type.IsNumber)
        {
            // The number of the interval's only field
            decimal unit = x.Type.Code == SqlTypeCode.IntervalYM ? x.Type.From == IntervalField.Year ? 12 : 1 : Convert.Unit(x.Type.From);
            x = new XUnary($"{x.Type.From}s of", SqlType.Numeric, x, v => v.IsNull ? v : SqlValue.Dec(v.Bits / unit));
        }
        if (x is XConst c && (x.Type.IsNumber || x.Type.IsString) && (type.IsNumber || type.IsString)) return new XConst(Convert.Cast(c.Value, type, x.Type), type);
        return new XCast(x, type);
    }

    /// <summary>Makes two sides comparable. The side that is a column stays as it is when possible, so that an index can serve it.</summary>
    private (X, X) Match(X l, X r, int position)
    {
        if (_dialect.Postgres) return MatchPg(l, r, position);
        if (_dialect.MySql) return MatchMy(l, r, position);
        if (_dialect.Oracle) return MatchOra(l, r, position);
        if (_dialect.Firebird) return MatchFb(l, r);
        if (_dialect.Duck) return MatchDuck(l, r, position);
        if (_dialect.TSql) (l, r) = MatchTSql(l, r, position);
        if (_dialect is { ConvertsImplicitly: true, TSql: false } && !SqlType.Comparable(l.Type, r.Type))
        {
            // The string becomes what the other side is, so that an index on that side still serves
            if (l.Type.IsString && Other(r.Type) is { } a) l = FromText(l, a);
            else if (r.Type.IsString && Other(l.Type) is { } b) r = FromText(r, b);
        }
        if (!SqlType.Comparable(l.Type, r.Type)) throw Err.Make("42804", $"{l.Type} cannot be compared with {r.Type}.{Hint(l, r)}", position);
        if (l.Type.IsNull || r.Type.IsNull) return (l, r);
        if (l.Type.Code == SqlTypeCode.Json) throw Err.Make("42883", "JSON values cannot be compared. Use JSON_VALUE.", position);
        if (l.Type.IsDateTime && l.Type.Code != r.Type.Code)
        {
            var type = SqlType.Common(l.Type, r.Type)!;
            return (Coerce(l, type), Coerce(r, type));
        }
        if (_dialect.PadsStrings)
        {
            // COLLATE on one side counts for both
            if (l is XMarked { Exact: true } != r is XMarked { Exact: true } && l.Type.IsString) return (Exactly(l), Exactly(r));
            return (l, r);
        }
        if (l.Type.Code == SqlTypeCode.Char && l.Type.Length > (r.Type.Code == SqlTypeCode.Char ? r.Type.Length : -1)) r = Padded(r, l.Type.Length);
        else if (r.Type.Code == SqlTypeCode.Char && r.Type.Length > (l.Type.Code == SqlTypeCode.Char ? l.Type.Length : -1)) l = Padded(l, r.Type.Length);
        return (l, r);

        // CHAR(n) compares as if both sides had n characters
        static X Padded(X x, int length) => x is XConst { Value.Kind: Kind.String } c
            ? new XConst(SqlValue.Str(c.Value.AsString.PadRight(length)), x.Type)
            : new XCall("PAD", x.Type, [x], (_, v) => SqlValue.Str(v[0].AsString.PadRight(length)));

        static string Hint(X l, X r)
        {
            var other = l.Type.IsString ? r.Type : r.Type.IsString ? l.Type : null;
            return other?.Code switch
            {
                SqlTypeCode.Date => " Write a date as DATE '2024-12-31'.",
                SqlTypeCode.Time => " Write a time as TIME '23:59:59'.",
                SqlTypeCode.Timestamp => " Write a timestamp as TIMESTAMP '2024-12-31 23:59:59'.",
                SqlTypeCode.TimestampTz => " Write a timestamp as TIMESTAMP '2024-12-31 23:59:59+00:00'.",
                SqlTypeCode.Uuid => " Write a UUID as UUID '...'.",
                SqlTypeCode.IntervalDT or SqlTypeCode.IntervalYM => " Write an interval as INTERVAL '1' DAY.",
                SqlTypeCode.Boolean => " Write TRUE or FALSE.",
                null => l.Type.Code == SqlTypeCode.Boolean || r.Type.Code == SqlTypeCode.Boolean ? " Write TRUE or FALSE." : "",
                _ => " Add a CAST."
            };
        }
    }

    /// <summary>Compares with regard to case, whatever the dialect does.</summary>
    public X Exactly(X x) => x is XMarked { Exact: true } ? x : new XMarked(x, _dialect.Postgres ? SqlValue.Exact : (short)(SqlValue.Padded | SqlValue.Exact));

    /// <summary>Equal, or both NULL.</summary>
    public X Same(X l, X r, int position)
    {
        (l, r) = Match(l, r, position);
        return new XSame(l, r);
    }

    public X Compare(BinOp op, X l, X r, int position)
    {
        if (_dialect.Oracle && SameSets(op, l, r) is { } sets) return sets;
        if (_dialect.Duck && op is not (BinOp.Eq or BinOp.Ne)) OrderedDuck(l.Type, r.Type, position);
        (l, r) = Match(l, r, position);
        return new XCmp(op, l, r);
    }

    private X Comparison(BinOp op, Expr l, Expr r, Scope scope, int position)
    {
        if (l is not RowExpr && r is not RowExpr || _dialect.Duck && !(l is RowExpr && r is RowExpr)) return Compare(op, Bind(l, scope), Bind(r, scope), position);
        if (l is not RowExpr a || r is not RowExpr b || a.Items.Count != b.Items.Count) throw Err.Make("42601", "Rows can only be compared with rows of the same length.", position);
        var pairs = a.Items.Zip(b.Items, (x, y) => (L: Bind(x, scope), R: Bind(y, scope))).ToList();
        if (op == BinOp.Eq) return pairs.Select(p => Compare(BinOp.Eq, p.L, p.R, position)).Aggregate((x, y) => new XLogic(true, x, y));
        if (op == BinOp.Ne) return pairs.Select(p => Compare(BinOp.Ne, p.L, p.R, position)).Aggregate((x, y) => new XLogic(false, x, y));
        // (a, b) < (c, d) is a < c OR a = c AND b < d
        var strictly = op is BinOp.Lt or BinOp.Le ? BinOp.Lt : BinOp.Gt;
        var result = Compare(op, pairs[^1].L, pairs[^1].R, position);
        for (var i = pairs.Count - 2; i >= 0; i--)
            result = new XLogic(false, Compare(strictly, pairs[i].L, pairs[i].R, position), new XLogic(true, Compare(BinOp.Eq, pairs[i].L, pairs[i].R, position), result));
        return result;
    }

    private X InList(InListExpr i, Scope scope)
    {
        if (i.E is not RowExpr)
        {
            var e = Bind(i.E, scope);
            var items = i.Items.Select(x => Bind(x, scope)).ToArray();
            var plain = e.Type.Code != SqlTypeCode.Char || _dialect.PadsStrings || _dialect.Postgres || _dialect.MySql || _dialect.Oracle || _dialect.Duck;
            for (var k = 0; k < items.Length; k++)
            {
                var (l, r) = Match(e, items[k], i.Pos);
                if (!ReferenceEquals(l, e)) plain = false;
                else if (plain) items[k] = r;
            }
            if (plain) return new XInList(e, items, NewCache());
            return items.Select(x => Compare(BinOp.Eq, e, x, i.Pos)).Aggregate((a, b) => new XLogic(false, a, b));
        }
        return i.Items.Select(x => Comparison(BinOp.Eq, i.E, x, scope, i.Pos)).Aggregate((a, b) => new XLogic(false, a, b));
    }

    private XCase Case(CaseExpr c, Scope scope)
    {
        if (_dialect.Duck) return CaseDuck(c, scope);
        var whens = c.Branches.ConvertAll(b => c.Operand == null ? Truth(b.When, scope) : Comparison(BinOp.Eq, c.Operand, b.When, scope, b.When.Pos));
        List<X> values = [.. c.Branches.Select(b => Bind(b.Then, scope)), .. c.Else == null ? [] : new[] { Bind(c.Else, scope) }];
        var unified = Unify([.. values], c.Pos, out var type);
        return new XCase([.. whens.Select((w, i) => (w, unified[i]))], c.Else == null ? null : unified[^1], type);
    }

    // ---- Arithmetic

    // What only one branch takes from a sequence is not there for the rest of the row
    private X Perhaps(Func<X> bind)
    {
        var before = _taken;
        _taken = [.. before];
        try { return bind(); }
        finally { _taken = before; }
    }

    private X Arithmetic(BinOp op, X l, X r, int position)
    {
        if (_dialect.Duck) return ArithmeticDuck(op == BinOp.Concat ? "||" : XArith.Symbol(op), l, r, position, () => "");
        if (_dialect.Postgres) return ArithmeticPg(op, l, r, position);
        if (_dialect.Firebird) return ArithmeticFb(op, l, r, position);
        if (_dialect.MySql) return ArithmeticMy(XArith.Symbol(op), l, r);
        if (_dialect.TSql && op != BinOp.Concat && ArithmeticTSql(XArith.Symbol(op), l, r, position) is { } own) return own;
        if (_dialect.Oracle && ArithmeticOra(op, ref l, ref r, position) is { } mine) return mine;
        if (_dialect.ConvertsImplicitly) (l, r) = Operands(op, l, r);
        SqlType a = l.Type, b = r.Type;
        if (op == BinOp.Concat)
        {
            if ((a.IsBinary || a.IsNull) && (b.IsBinary || b.IsNull) && !(a.IsNull && b.IsNull))
                return new XCall("||", new SqlType(a.Code == SqlTypeCode.Blob || b.Code == SqlTypeCode.Blob ? SqlTypeCode.Blob : SqlTypeCode.VarBinary, Sum(a.Length, b.Length)), [l, r], (_, v) => SqlValue.Bytes([.. v[0].AsBytes, .. v[1].AsBytes]));
            if (!(a.IsString || a.IsNull) || !(b.IsString || b.IsNull)) throw Err.Make("42804", $"|| joins strings, not {a} and {b}. Add CAST(value AS VARCHAR).", position);
            return new XCall("||", new SqlType(a.Code == SqlTypeCode.Clob || b.Code == SqlTypeCode.Clob ? SqlTypeCode.Clob : SqlTypeCode.VarChar, Sum(a.Length, b.Length)), [l, r], (_, v) => SqlValue.Str(v[0].AsString + v[1].AsString));
        }
        if ((a.IsNumber || a.IsNull) && (b.IsNumber || b.IsNull)) return new XArith(op, l, r, Result(a, b));

        // Intervals
        if (a.IsInterval && b.IsInterval && op is BinOp.Add or BinOp.Sub && a.Code == b.Code) return Shift(SqlType.Common(a, b)!, l, r);
        if (a.IsInterval && b.IsNumber && op is BinOp.Mul or BinOp.Div && a.IsInterval && b.IsNumber) return Scale(l, r, op == BinOp.Div);
        if (a.IsNumber && b.IsInterval && op == BinOp.Mul) return Scale(r, l, false);
        if (_dialect.DecimalDurations && a.Code == SqlTypeCode.Date && b.Code == SqlTypeCode.IntervalDT && b.From != IntervalField.Day) throw Err.Make("42816", "A DATE has no hours, minutes or seconds. Use TIMESTAMP.", position);
        // Whole numbers are days, and seconds for TIME
        if (_dialect.DecimalDurations && a.IsDateTime && b.IsInteger && op is BinOp.Add or BinOp.Sub && a.IsDateTime && b.IsInteger) return Arithmetic(op, l, Unit(a, r), position);
        if (_dialect.DecimalDurations && a.IsInteger && b.IsDateTime && op == BinOp.Add) return Arithmetic(op, r, Unit(b, l), position);
        if (a.IsDateTime && b.IsInterval && op is BinOp.Add or BinOp.Sub && Fits(a, b)) return Shift(Finer(a, b), l, r);
        if (a.IsInterval && b.IsDateTime && op == BinOp.Add && Fits(b, a)) return Shift(Finer(b, a), r, l);
        if (a.IsDateTime && b.IsDateTime && op == BinOp.Sub && SqlType.Comparable(a, b)) return _dialect.DecimalDurations ? DateMath.Duration(Match(l, r, position)) : Difference(l, r, position);
        if (_dialect.DecimalDurations && a.IsDateTime && b.Code == SqlTypeCode.Numeric && op is BinOp.Add or BinOp.Sub && DateMath.IsDuration(a, b))
        {
            var minus = op == BinOp.Sub;
            return new XCall(minus ? "-" : "+", a, [l, r], (_, v) => DateMath.ShiftBy(v[0], v[1].AsDecimal, minus));
        }
        if (a.IsNull && b.IsInterval || a.IsInterval && b.IsNull || a.IsNull && b.IsDateTime || a.IsDateTime && b.IsNull) return new XConst(SqlValue.Null, a.IsNull ? b : a);

        var hint = a.IsString && b.IsString && op == BinOp.Add ? " ISO SQL joins strings with ||."
            : a.IsDateTime && b.IsNumber && _dialect.Db2Syntax ? " Say what to add, as in + 1 DAY."
            : a.IsDateTime && b.IsNumber ? " Add an interval, such as INTERVAL '1' DAY or n * INTERVAL '1' DAY." : "";
        throw Err.Make("42804", $"{XArith.Symbol(op)} does not work with {a} and {b}.{hint}", position);

        X Unit(SqlType date, X n) => date.Code == SqlTypeCode.Time
            ? Arithmetic(BinOp.Mul, n, new XConst(SqlValue.Span(TimeSpan.TicksPerSecond), new SqlType(SqlTypeCode.IntervalDT, 18, 0, IntervalField.Second, IntervalField.Second)), position)
            : Arithmetic(BinOp.Mul, n, new XConst(SqlValue.Span(TimeSpan.TicksPerDay), new SqlType(SqlTypeCode.IntervalDT, 18, 0, IntervalField.Day, IntervalField.Day)), position);

        static int Sum(int x, int y) => x < 0 || y < 0 ? -1 : x + y;
        static bool Fits(SqlType date, SqlType interval) => date.Code != SqlTypeCode.Time || interval.Code == SqlTypeCode.IntervalDT;

        // A fraction in the interval needs its digits in the result
        static SqlType Finer(SqlType date, SqlType interval) =>
            date.Code != SqlTypeCode.Date && interval.To == IntervalField.Second ? date with { Scale = Math.Max(date.Scale, interval.Scale) } : date;

        X Shift(SqlType type, X x, X by)
        {
            var minus = op == BinOp.Sub;
            return new XCall(minus ? "-" : "+", type, [x, by], (_, v) => DateMath.Shift(v[0], v[1], minus));
        }

        X Scale(X interval, X number, bool divide)
        {
            var months = interval.Type.Code == SqlTypeCode.IntervalYM;
            return new XCall(divide ? "/" : "*", interval.Type with { Length = 18 }, [interval, number], (_, v) =>
            {
                try
                {
                    if (divide && v[1].AsDouble == 0) throw Err.Make("22012", "Division by zero.");
                    long n;
                    if (!divide && v[1].Kind == Kind.Integer) n = checked(v[0].Bits * v[1].Bits);
                    else if (v[1].Kind == Kind.Double) n = checked((long)Math.Round(divide ? v[0].Bits / v[1].AsDouble : v[0].Bits * v[1].AsDouble));
                    else n = (long)(divide ? v[0].Bits / v[1].AsDecimal : v[0].Bits * v[1].AsDecimal);
                    return months ? SqlValue.Months(n) : SqlValue.Span(n);
                }
                catch (OverflowException) { throw Err.Make("22015", "The interval is out of range."); }
            });
        }
    }

    private (X, X) Operands(BinOp op, X l, X r)
    {
        if (op == BinOp.Concat) return l.Type.IsBinary || r.Type.IsBinary ? (l, r) : (Assigned(l, SqlType.VarChar), Assigned(r, SqlType.VarChar));
        if (l.Type.IsString && r.Type.IsNumber || l.Type.IsNumber && r.Type.IsString || l.Type.IsString && r.Type.IsString) return (Assigned(l, SqlType.DecFloat), Assigned(r, SqlType.DecFloat));
        if (op == BinOp.Sub && l.Type.IsDateTime && r.Type.IsString) return (l, FromText(r, l.Type));
        if (op == BinOp.Sub && r.Type.IsDateTime && l.Type.IsString) return (FromText(l, r.Type), r);
        return (l, r);
    }

    private static SqlType Result(SqlType a, SqlType b)
    {
        if (a.IsNull && b.IsNull) return SqlType.Integer;
        if (a.IsNull) a = b;
        if (b.IsNull) b = a;
        if (a.IsFloat || b.IsFloat) return a.Code == SqlTypeCode.Real && b.Code == SqlTypeCode.Real ? SqlType.Real : SqlType.Double;
        if (a.IsDecimal || b.IsDecimal) return a.Code == SqlTypeCode.DecFloat || b.Code == SqlTypeCode.DecFloat ? SqlType.DecFloat : SqlType.Numeric;
        return a.Code == SqlTypeCode.BigInt || b.Code == SqlTypeCode.BigInt ? SqlType.BigInt : SqlType.Integer;
    }

    private XCall Difference(X l, X r, int position, bool months = false)
    {
        (l, r) = Match(l, r, position);
        var type = l.Type.Code switch
        {
            SqlTypeCode.Date => new SqlType(SqlTypeCode.IntervalDT, 18, 0, IntervalField.Day, IntervalField.Day),
            SqlTypeCode.Time => new SqlType(SqlTypeCode.IntervalDT, 18, 7, IntervalField.Hour, IntervalField.Second),
            _ => SqlType.DayToSecond
        };
        return months
            ? new XCall("MONTHS BETWEEN", SqlType.YearToMonth, [l, r], (_, v) => DateMath.MonthsBetween(v[0], v[1]))
            : new XCall("-", type, [l, r], (_, v) => DateMath.Between(v[0], v[1]));
    }

    // (a - b) DAY and the like. The number of digits is not limited, because nobody expects (a - b) DAY to fail after 99 days.
    private X IntervalOf(IntervalOfExpr i, Scope scope)
    {
        var type = i.Type with { Length = 18 };
        if (i.E is BinaryExpr { Op: BinOp.Sub } b && (type.Code == SqlTypeCode.IntervalYM || _dialect.DecimalDurations))
        {
            X l = Bind(b.L, scope), r = Bind(b.R, scope);
            if (l.Type.IsDateTime && r.Type.IsDateTime) return new XCast(Difference(l, r, i.Pos, months: type.Code == SqlTypeCode.IntervalYM), type);
        }
        var x = Bind(i.E, scope);
        // (n + 1) DAY
        if (_dialect.DecimalDurations && x.Type.IsNumber && type.From == type.To)
            return Arithmetic(BinOp.Mul, x, new XConst(type.Code == SqlTypeCode.IntervalYM ? SqlValue.Months(type.From == IntervalField.Year ? 12 : 1) : SqlValue.Span(Convert.Unit(type.From)), type), i.Pos);
        if (x.Type.Code != type.Code && !x.Type.IsNull) throw Err.Make("42804", $"{type} can only follow the difference of two dates or times, not {x.Type}.", i.Pos);
        return new XCast(x, type);
    }

    private X AtZone(AtZoneExpr z, Scope scope)
    {
        if (_dialect.Postgres) return AtZonePg(z, scope);
        var x = Bind(z.E, scope);
        if (x.Type.Code is not (SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.Null)) throw Err.Make("42804", $"AT TIME ZONE takes a timestamp, not {x.Type}.", z.Pos);
        var type = new SqlType(SqlTypeCode.TimestampTz, -1, x.Type.Scale);
        // In SQL Server, a value without an offset is in that zone already, and only gets its offset
        var local = _dialect.TSql && x.Type.Code == SqlTypeCode.Timestamp;
        if (!local) x = Coerce(x, type);
        if (z.Zone == null) return new XCall("AT LOCAL", type, [x], (c, v) => Convert.ToZone(v[0], c.Zone));
        var zone = Bind(z.Zone, scope);
        if (zone.Type.Code != SqlTypeCode.IntervalDT && !zone.Type.IsString && !zone.Type.IsNull) throw Err.Make("42804", "A time zone is an interval such as INTERVAL '2' HOUR, or a name such as 'UTC'.", z.Pos);
        return new XCall("AT TIME ZONE", type, [x, zone], (_, v) => local && v[1].Kind == Kind.String ? Convert.FromLocal(v[0].Bits, Zone(v[1].AsString)) : v[1].Kind == Kind.IntervalDT ? SqlValue.TimestampTz(v[0].Bits, (int)(v[1].Bits / TimeSpan.TicksPerMinute)) : Convert.ToZone(v[0], Zone(v[1].AsString)));
    }

    public static TimeZoneInfo Zone(string name)
    {
        if (name.Length > 1 && name[0] is '+' or '-' && Convert.TryOffset(name, out var minutes)) return TimeZoneInfo.CreateCustomTimeZone(name, TimeSpan.FromMinutes(minutes), name, name);
        return TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone : throw Err.Make("22009", $"There is no time zone '{name}'.");
    }

    // ---- Functions of rows

    private X FunctionOf(FunctionExpr f, Scope scope)
    {
        if (f.Name == "GROUPING") return GroupingOf(f, scope);
        if (_dialect.Oracle && CallOra(f, scope) is { } routine) return routine;
        if (_dialect.Firebird && CallFb(f, scope) is { } called) return called;
        if (_dialect.Oracle && (PseudoOra(f, scope) ?? SpecialOra(f, scope)) is { } pseudo) return pseudo;
        if (f.Over != null) return Window(f, scope);
        if (WindowNames.Contains(f.Name)) throw Err.Make("42P20", $"{f.Name} needs OVER (...).", f.Pos);
        if (_dialect.Postgres && PostgreSqlRows.Is(f.Name)) return SetOf(f, scope);
        if (_dialect.Duck && NestedDuck(f, scope) is { } nested) return nested;
        if (!IsAggregate(f.Name))
        {
            if (_dialect.Postgres) return FunctionPg(f, [.. f.Args.Select(a => f.Name is "COALESCE" ? Perhaps(() => Bind(a, scope)) : Bind(a, scope))]);
            if (_dialect.MySql && f is { Name: "DEFAULT OF" or "VALUES", Args: [ColumnExpr column] }) return SpecialMy(f, column, scope);
            var args = f.Name is "COALESCE" or "VALUE" or "NVL" or "IFNULL" or "NVL2" or "DECODE" ? f.Args.Select(a => Perhaps(() => Bind(a, scope))) : f.Args.Select(a => Bind(a, scope));
            return Functions.Bind(this, f, [.. args]);
        }
        if (Owner(f, scope) is var owner && owner != scope)
        {
            if (owner.Group == null) throw Err.Make("42803", $"{f.Name} belongs to an outer query, which has no grouping{(owner.Place == null ? "" : $" in {owner.Place}")}.", f.Pos);
            scope = owner;
        }
        if (scope.Group is not { } g) throw Err.Make("42803", _dialect.Duck ? $"Binder Error: {(scope.Place ?? "SELECT")} clause cannot contain aggregates!" : $"{f.Name} is an aggregate function, and cannot be used in {scope.Place ?? "this place"}.", f.Pos);
        if (g.Below) throw Err.Make("42803", "Aggregate functions cannot be nested.", f.Pos);
        g.Below = true;
        AggCall call;
        try { call = Aggregate(f, scope); }
        finally { g.Below = false; }
        var text = call.ToString();
        var at = g.Calls.FindIndex(c => c.ToString() == text);
        if (at < 0 || Array.Exists(call.Args, a => a.Volatile)) { at = g.Calls.Count; g.Calls.Add(call); }
        return Shown(f.Name, new XCol(g.Slot, at + 1, call.Type, text));
    }

    private XCall GroupingOf(FunctionExpr f, Scope scope)
    {
        if (scope.Group is not { Below: false } g) throw Err.Make("42803", "GROUPING needs GROUP BY.", f.Pos);
        var bits = f.Args.Select(a => Bind(a, scope) is XCol c && c.Slot == g.KeySlot ? c.Ordinal : throw Err.Make("42803", "GROUPING takes columns of GROUP BY.", f.Pos)).ToArray();
        return new XCall($"GROUPING {string.Join(' ', bits)}", _dialect.Duck ? SqlType.BigInt : SqlType.Integer, [new XCol(g.Slot, 0, SqlType.BigInt, "sets")], (_, v) =>
        {
            long n = 0;
            foreach (var b in bits) n = n << 1 | (v[0].Bits >> b & 1);
            return SqlValue.Int(n);
        });
    }

    private AggCall Aggregate(FunctionExpr f, Scope scope)
    {
        if (_dialect.Duck) return AggregateDuck(f, scope);
        if (_dialect.Postgres) return AggregatePg(f, scope);
        if (_dialect.MySql) return AggregateMy(f, scope);
        var args = f.Args.Select(a => Bind(a, scope)).ToArray();
        var order = (f.WithinGroup ?? f.Keep?.Order ?? []).Select(o => Key(o, Bind(o.E, scope))).ToArray();
        if (_dialect.Firebird && AggregateFb(this, f, args, order, f.Filter == null ? null : Truth(f.Filter, scope)) is { } fire) return fire;
        if (_dialect.Oracle && AggregateOra(f, scope, args, order) is { } ora) return ora;
        var type = SqlType.Null;
        switch (f.Name)
        {
            case "COUNT":
                if (!f.Star) Need(1);
                type = _dialect.WholeAggregates ? SqlType.Integer : SqlType.BigInt;
                break;
            case "SUM" or "AVG":
                Need(1);
                if (_dialect.TSql) { type = Total(f.Name, args[0].Type, f.Pos); break; }
                if (_dialect.Firebird) { type = TotalFb(args[0].Type, f.Pos); break; }
                args[0] = Assigned(args[0], args[0].Type.IsString ? SqlType.DecFloat : args[0].Type);
                if (!args[0].Type.IsNumber && !args[0].Type.IsInterval && !args[0].Type.IsNull) throw Wrong("a number");
                type = _dialect.WholeAggregates && args[0].Type.IsInteger ? args[0].Type.Code == SqlTypeCode.BigInt ? SqlType.BigInt : SqlType.Integer : args[0].Type.IsInterval ? args[0].Type with { Length = 18 } : args[0].Type.IsFloat ? SqlType.Double : args[0].Type.Code == SqlTypeCode.DecFloat ? SqlType.DecFloat
                    : args[0].Type.IsDecimal || f.Name == "AVG" ? SqlType.Numeric : SqlType.BigInt;
                break;
            case "MIN" or "MAX" or "ANY_VALUE":
                Need(1);
                type = args[0].Type;
                if (type.Code == SqlTypeCode.Json && f.Name != "ANY_VALUE") throw Wrong("a type that can be compared");
                break;
            case "EVERY" or "ANY" or "SOME":
                Need(1);
                if (args[0].Type.Code is not (SqlTypeCode.Boolean or SqlTypeCode.Null)) throw Wrong("a condition");
                type = SqlType.Boolean;
                break;
            case "LISTAGG":
                if (args.Length is not (1 or 2)) Need(2);
                args = Array.ConvertAll(args, a => Assigned(a, SqlType.VarChar));
                if (Array.Exists(args, a => !a.Type.IsString && !a.Type.IsNull)) throw Wrong("a string");
                type = SqlType.VarChar;
                break;
            case "PERCENTILE_CONT" or "PERCENTILE_DISC":
                Need(1);
                if (order.Length != 1) throw Err.Make("42601", $"{f.Name} needs WITHIN GROUP (ORDER BY value).", f.Pos);
                type = order[0].E.Type;
                if (f.Name == "PERCENTILE_CONT")
                {
                    if (!type.IsNumber) throw Wrong("ordered by a number");
                    type = type.IsFloat ? SqlType.Double : SqlType.Numeric;
                }
                args = [args[0], order[0].E];
                break;
            case "JSON_ARRAYAGG": Need(1); type = SqlType.Json; break;
            case "JSON_OBJECTAGG": Need(2); args[0] = Coerce(args[0], SqlType.VarChar); type = SqlType.Json; break;
            default:
                Need(f.Name.StartsWith("CO") ? 2 : 1);
                if (Array.Exists(args, a => !a.Type.IsNumber && !a.Type.IsNull)) throw Wrong("a number");
                type = SqlType.Double;
                break;
        }
        if (f.WithinGroup != null && f.Name is not ("LISTAGG" or "PERCENTILE_CONT" or "PERCENTILE_DISC" or "JSON_ARRAYAGG")) throw Err.Make("42601", $"{f.Name} does not take WITHIN GROUP.", f.Pos);
        return new AggCall(f.Name, args, type)
        {
            // MIN and MAX of a set are those of the list
            Distinct = f.Distinct && f.Name is not ("MIN" or "MAX"), Filter = f.Filter == null ? null : Truth(f.Filter, scope), Order = order,
            AbsentNulls = f.Options?.GetValueOrDefault("NULLS") is "ABSENT", KeepsLast = f.Keep?.Last
        };

        void Need(int n) { if (args.Length != n || f.Star && f.Name != "COUNT") throw Err.Make("42883", $"{f.Name} takes {n} argument(s).", f.Pos); }
        DnpDbException Wrong(string wanted) => Err.Make("42804", $"{f.Name} takes {wanted}, not {args[0].Type}.", f.Pos);
    }

    private X Window(FunctionExpr f, Scope scope)
    {
        if (_dialect.Duck && scope.Place != null) throw Err.Make("42P20", $"Binder Error: {scope.Place} clause cannot contain window functions!", f.Pos);
        if (scope.Windows == null || scope.Place != null) throw Err.Make("42P20", $"Window functions can only be used in SELECT and ORDER BY, not in {scope.Place ?? "this place"}.", f.Pos);
        var spec = Resolve(f.Over!, scope, f.Pos);
        // Arguments are bound above the grouping, but cannot contain window functions
        var windows = scope.Windows;
        scope.Windows = null;
        try
        {
            var partition = (spec.Partition ?? []).Select(p => Bind(p, scope)).ToArray();
            var order = (spec.Order ?? []).Select(o => Key(o, Bind(o.E, scope))).ToArray();
            var frame = new Frame(spec.Unit, spec.Start?.Kind ?? BoundKind.UnboundedPreceding, Offset(spec.Start), spec.End?.Kind ?? BoundKind.CurrentRow, Offset(spec.End), spec.Exclusion);
            if (frame.Start > frame.End || frame.Start == BoundKind.UnboundedFollowing || frame.End == BoundKind.UnboundedPreceding) throw Err.Make("42P20", "The window frame ends before it starts.", f.Pos);
            if (spec.Unit == FrameUnit.Range && (frame.StartOffset ?? frame.EndOffset) != null && order.Length != 1) throw Err.Make("42P20", "RANGE with a distance needs exactly one ORDER BY value.", f.Pos);
            if (spec.Unit == FrameUnit.Groups && order.Length == 0) throw Err.Make("42P20", "GROUPS needs ORDER BY.", f.Pos);
            WinCall call;
            if (IsAggregate(f.Name))
            {
                var agg = Aggregate(f, scope);
                call = new WinCall(f.Name, agg.Args, agg.Type, partition, order, frame) { Agg = agg };
            }
            else
            {
                if (!WindowNames.Contains(f.Name)) throw Err.Make("42809", $"{f.Name} is not a window function.", f.Pos);
                if (f.Distinct || f.Filter != null || f.Star) throw Err.Make("42809", $"{f.Name} does not take DISTINCT, FILTER or *.", f.Pos);
                var args = f.Args.Select(a => Bind(a, scope)).ToArray();
                if (_dialect.Duck) args = Array.ConvertAll(args, PlainDuck);
                var (min, max) = f.Name switch { "NTILE" or "FIRST_VALUE" or "LAST_VALUE" => (1, 1), "LAG" or "LEAD" => (1, 3), "NTH_VALUE" => (2, 2), _ => (0, 0) };
                if (args.Length < min || args.Length > max) throw Err.Make("42883", $"{f.Name} takes {(min == max ? $"{min}" : $"{min} to {max}")} argument(s).", f.Pos);
                var type = f.Name switch { "PERCENT_RANK" or "CUME_DIST" => _dialect.Oracle ? SqlType.Number : SqlType.Double, "NTILE" when _dialect.Postgres => SqlType.Integer, _ when min == 0 || f.Name == "NTILE" => SqlType.BigInt, _ => args[0].Type };
                if (args.Length == 3)
                {
                    var both = Unify([args[0], args[2]], f.Pos, out type);
                    (args[0], args[2]) = (both[0], both[1]);
                }
                call = new WinCall(f.Name, args, type, partition, order, frame) { IgnoreNulls = f.IgnoreNulls };
            }
            var text = call.ToString();
            var at = windows.FindIndex(w => w.ToString() == text);
            if (at < 0) { at = windows.Count; windows.Add(call); }
            return Shown(f.Name, new XCol(scope.WindowSlot, at, call.Type, text));
        }
        finally { scope.Windows = windows; }

        X? Offset(FrameBound? b) => b?.Offset == null ? null : Bind(b.Offset, scope);
    }

    private static WindowSpec Resolve(WindowSpec w, Scope scope, int position)
    {
        if (w.Base == null) return w;
        if (scope.NamedWindows?.GetValueOrDefault(w.Base) is not { } named) throw Err.Make("42704", $"There is no window {w.Base}.", position);
        named = Resolve(named, scope, position);
        return w with { Base = null, Partition = named.Partition, Order = w.Order ?? named.Order, Unit = w.Start == null ? named.Unit : w.Unit, Start = w.Start ?? named.Start, End = w.Start == null ? named.End : w.End, Exclusion = w.Start == null ? named.Exclusion : w.Exclusion };
    }
}
