using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Writes expressions and queries the way DuckDB does. This is the name of a column that has none, and what its catalog shows.</summary>
internal static class DuckDbWriter
{
    private static readonly HashSet<string> Keywords = new(
        ("all analyse analyze and any array as asc asymmetric both case cast check collate column constraint create default deferrable desc describe distinct do else end except false fetch for foreign from group having in " +
         "initially intersect into lambda lateral leading limit not null offset on only or order pivot pivot_longer pivot_wider placing primary qualify references returning select show some summarize symmetric table then to " +
         "trailing true union unique unpivot using variadic when where window with abort absolute access action add admin after aggregate also alter always approx assertion assignment attach attribute backward before begin " +
         "cache call called cascade cascaded catalog centuries century chain characteristics checkpoint class close cluster comment comments commit committed compression configuration conflict connect connection constraints " +
         "content continue conversion copy cost csv cube current cursor cycle data database day days deallocate decade decades declare defaults deferred definer delete delimiter delimiters depends destroy detach dictionary " +
         "disable discard disconnect distance document domain double drop each enable encoding encrypted enum error escape event exact exclude excluding exclusive execute explain export export_state extension extensions " +
         "external family filter first following force forward function functions global grant granted groups handler header hold hour hours identity if ignore immediate immutable implicit import include including increment " +
         "index indexes inherit inherits inline input insensitive insert install instead invoker isolation json key label language large last leakproof level listen load local location lock locked logged macro mapping match " +
         "matched materialized maxvalue merge method microsecond microseconds millennia millennium millisecond milliseconds minute minutes minvalue mode month months move name names nearest new next no nothing notify nowait " +
         "nulls object of off oids old operator old option options ordinality others over overriding owned owner parallel parser partial partition partitioned passing password percent persistent plans policy pragma preceding " +
         "prepare prepared preserve prior privileges procedural procedure program publication quarter quarters quote range read reassign recheck recursive ref referencing refresh register reindex relative release rename " +
         "repeatable replace replica reset resource resources respect restart restrict returns revoke role rollback rollup rows rule sample savepoint schema schemas scope scroll search second seconds secret secure security " +
         "sequence sequences serializable server session set sets share similarity simple skip snapshot sorted source sql stable standalone start statement statistics stdin stdout storage stored strict strip subscription " +
         "sysid system tables tablespace target temp template temporary text ties transaction transform trigger truncate trusted type types unbounded uncommitted unencrypted unknown unlisten unlogged until update use user " +
         "vacuum valid validate validator value variable varying version view views virtual volatile week weeks whitespace within without work wrapper write xml year years yes zone anti asof at authorization between bigint " +
         "binary bit boolean by char character coalesce collation columns concurrently cross dec decimal exists extract float freeze full generated glob grouping grouping_id ilike inner inout int integer interval is isnull " +
         "join left like map national natural nchar none notnull nullif numeric out outer overlaps overlay position positional precision real right row semi setof similar smallint struct substring tablesample time timestamp " +
         "treat trim try_cast tuple unpack values varchar verbose xmlattributes xmlconcat xmlelement xmlexists xmlforest xmlnamespaces xmlparse xmlpi xmlroot xmlserialize xmltable").Split(' '));

    // The words above stand in this order
    public static IEnumerable<(string Name, string Category)> AllKeywords
    {
        get
        {
            var category = "reserved";
            foreach (var k in Keywords)
            {
                if (k == "anti") category = "column_name";
                yield return (k, category);
                if (k == "with") category = "unreserved";
            }
        }
    }

    public static bool IsKeyword(string name) => Keywords.Contains(name);

    public static string Quoted(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>A name with quotes if it needs them. In expressions, upper case alone is no reason for them.</summary>
    public static string Name(string name, bool caps = true) =>
        name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_' || caps && char.IsAsciiLetterUpper(c)) && !Keywords.Contains(name.ToLowerInvariant()) ? name : Quoted(name);

    public static string Text(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>A type behind AS in CAST, which has a blank after the comma.</summary>
    public static string Type(SqlType t) => t.Wanted is { } w ? (w.Name.Database == null ? "" : Name(w.Name.Database) + ".") + (w.Name.Schema == null ? "" : Name(w.Name.Schema) + ".") + Name(w.Name.Name) : t.Element is { } e && t.Code == SqlTypeCode.Array && t.Variant == Variant.None ? Type(e) + "[" + (t.Length < 0 ? "" : t.Length) + "]"
        : t.Code == SqlTypeCode.Json ? t.Variant == Variant.Dynamic ? "VARIANT" : "\"JSON\"" : t.Code == SqlTypeCode.TimestampTz ? "TIMESTAMPTZ" : DuckDbText.IsDecimal(t) && t.Length >= 0 ? $"DECIMAL({t.Length}, {t.Scale})" : DuckDbText.NameOf(t);

    private static string List(IEnumerable<Expr> items) => string.Join(", ", items.Select(Write));

    public static string Write(Expr e)
    {
        switch (e)
        {
            case LiteralExpr l: return Literal(l);
            case ParamExpr p: return p.Name != null ? "$" + p.Name : $"${p.Index + 1}";
            case ColumnExpr { Star: true } c: return string.Join('.', c.Parts.Select(p => Name(p))) + ".*";
            case ColumnExpr c: return string.Join('.', c.Parts.Select(p => Name(p)));
            case FieldExpr f: return f.E is ColumnExpr ? $"{Write(f.E)}.{Name(f.Name)}" : $"({Write(f.E)}).{Name(f.Name)}";
            case NegateExpr n: return $"(-({Write(n.E)}))";
            case NotExpr n: return $"(NOT {Write(n.E)})";
            case BinaryExpr { Op: BinOp.And or BinOp.Or } b: return $"({string.Join(b.Op == BinOp.And ? " AND " : " OR ", Flat(b, b.Op).Select(Write))})";
            case BinaryExpr b: return $"({Write(b.L)} {Symbol(b.Op)} {Write(b.R)})";
            case IsNullExpr n: return $"({Write(n.E)} IS {(n.Not ? "NOT " : "")}NULL)";
            case IsTruthExpr { Truth: null } t: return $"({Write(t.E)} IS {(t.Not ? "NOT " : "")}NULL)";
            case IsTruthExpr t: return $"(CAST({Write(t.E)} AS BOOLEAN) IS {(t.Not ? "" : "NOT ")}DISTINCT FROM {(t.Truth == true ? "true" : "false")})";
            case IsDistinctExpr d: return $"({Write(d.L)} IS {(d.Not ? "NOT " : "")}DISTINCT FROM {Write(d.R)})";
            case BetweenExpr b: return Not(b.Not, $"({Write(b.E)} BETWEEN {Write(b.Low)} AND {Write(b.High)})");
            case InListExpr i: return Not(i.Not, $"({Write(i.E)} IN ({List(i.Items)}))");
            case InQueryExpr i: return Not(i.Not, $"({Write(i.E)} = ANY({Write(i.Query)}))");
            case QuantifiedExpr { All: true } q: return $"(NOT ({Write(q.E)} {Symbol(Opposite(q.Op))} ANY({Write(q.Query)})))";
            case QuantifiedExpr q: return $"({Write(q.E)} {Symbol(q.Op)} ANY({Write(q.Query)}))";
            case AnyArrayExpr { In: true } a: return Not(a.All, $"contains({Write(a.Array)}, {Write(a.E)})");
            case AnyArrayExpr { All: true } a: return $"(NOT ({Write(a.E)} {a.Op switch { "=" => "!=", "<>" => "=", "<" => ">=", "<=" => ">", ">" => "<=", _ => "<" }} ANY(SELECT unnest({Write(a.Array)}))))";
            case AnyArrayExpr a: return $"({Write(a.E)} {(a.Op == "<>" ? "!=" : a.Op)} ANY(SELECT unnest({Write(a.Array)})))";
            case ExistsExpr x: return $"EXISTS({Write(x.Query)})";
            case SubqueryExpr s: return $"({Write(s.Query)})";
            case RowExpr r: return $"\"row\"({List(r.Items)})";
            case CaseExpr c:
                return "CASE " + string.Concat(c.Branches.Select(b => $" WHEN ({(c.Operand == null ? Write(b.When) : $"({Write(c.Operand)} = {Write(b.When)})")}) THEN ({Write(b.Then)})")) + $" ELSE {(c.Else == null ? "NULL" : Write(c.Else))} END";
            case CollateExpr c: return $"{Write(c.E)} COLLATE {c.Called}";
            case CastExpr c: return $"CAST({Write(c.E)} AS {Type(c.Type)})";
            case ConvertExpr c: return $"TRY_CAST({Write(c.E)} AS {Type(c.Type)})";
            case AtZoneExpr z: return z.Zone == null ? $"timezone({Write(z.E)})" : $"timezone({Write(z.Zone)}, {Write(z.E)})";
            case ArrayExpr a: return a.Spelled ? $"(ARRAY[{List(a.Items)}])" : $"list_value({List(a.Items)})";
            case ArrayQueryExpr a: return $"(SELECT CASE  WHEN ((array_agg(#1) IS NULL)) THEN (list_value()) ELSE array_agg(#1) END FROM ({Write(a.Query)}))";
            case IndexExpr i: return $"{Write(i.E)}[{(i.From == null ? "" : Write(i.From))}{(i.Slice ? ":" : "")}{(i.To != null ? Write(i.To) : i.Step != null ? "-" : "")}{(i.Step == null ? "" : ":" + Write(i.Step))}]";
            case NextValueExpr n: return $"nextval({Text(n.Sequence.ToString())})";
            case DefaultExpr: return "DEFAULT";
            case FunctionExpr f: return Function(f);
            case BoundExpr { Text: { } text }: return text;
            case AllExpr: return "ALL";
            case LambdaExpr l: return $"(lambda {string.Join(", ", l.Params.Select(p => Name(p)))}: {Write(l.Body)})";
            case ColumnsExpr { Star: { } star } c when c.Like == null: return $"{(c.Unpack ? "*" : "")}COLUMNS({Star(star)})";
            case ColumnsExpr { Like: { } like } c: return $"COLUMNS(list_filter({Star(c.Star!)}, (lambda __lambda_col: {Not(c.Not, Write(new FunctionExpr(like, [new ColumnExpr(["__lambda_col"]), c.Pattern!])))})))";
            case ColumnsExpr c: return $"{(c.Unpack ? "*" : "")}COLUMNS({Write(c.Pattern!)})";
            default: return e.GetType().Name;
        }

        static string Not(bool not, string text) => not ? $"(NOT {text})" : text;
    }

    private static IEnumerable<Expr> Flat(Expr e, BinOp op) => e is BinaryExpr b && b.Op == op ? Flat(b.L, op).Concat(Flat(b.R, op)) : [e];

    private static BinOp Opposite(BinOp op) => op switch { BinOp.Eq => BinOp.Ne, BinOp.Ne => BinOp.Eq, BinOp.Lt => BinOp.Ge, BinOp.Le => BinOp.Gt, BinOp.Gt => BinOp.Le, _ => BinOp.Lt };
    private static string Symbol(BinOp op) => op == BinOp.Ne ? "!=" : op == BinOp.Concat ? "||" : XArith.Symbol(op);

    private static string Literal(LiteralExpr l)
    {
        if (l.Text != null) return l.Text;
        var v = l.Value;
        return v.Kind switch
        {
            Kind.Null => "NULL",
            Kind.Boolean => v.IsTrue ? "true" : "false",
            Kind.String => Text(v.AsString),
            Kind.Binary => $"'{DuckDbText.Write(v, l.Type, null)}'::BLOB",
            Kind.Integer or Kind.Decimal => v.AsDecimal.ToString(CultureInfo.InvariantCulture),
            _ => DuckDbText.Write(v, l.Type, null)
        };
    }

    private static string Function(FunctionExpr f)
    {
        var name = f.Name.ToLowerInvariant();
        if (f.Unit)
        {
            var n = Write(f.Args[0]);
            return name switch
            {
                "to_seconds" or "to_milliseconds" => $"{name}(CAST({n} AS DOUBLE))",
                "to_hours" or "to_minutes" or "to_microseconds" => $"{name}(CAST(trunc(CAST({n} AS DOUBLE)) AS BIGINT))",
                _ => $"{name}(CAST(trunc(CAST({n} AS DOUBLE)) AS INTEGER))"
            };
        }
        if (name.Length > 0 && !char.IsLetter(name[0]) && name[0] != '_')
        {
            if (name is "~" or "!~" && f.Args.Count == 2) return name == "~" ? $"regexp_matches({List(f.Args)})" : $"(NOT regexp_matches({List(f.Args)}))";
            return f.Args.Count == 1 ? $"({name}({Write(f.Args[0])}))" : $"({Write(f.Args[0])} {name} {Write(f.Args[1])})";
        }
        switch (name)
        {
            case "not_like_escape" or "not_ilike_escape": return $"(NOT {name[4..]}({List(f.Args)}))";
            case "coalesce" or "ifnull": return $"COALESCE({List(f.Args)})";
            case "extract": return $"date_part({Write(f.Args[0])}, {Write(f.Args[1])})";
            case "count" when f.Star || f.Args.Count == 0: name = "count_star"; break;
            case "percentile_cont" or "percentile_disc" when f.WithinGroup != null: return Function(f with { Name = name.Replace("percentile", "quantile").ToUpperInvariant(), Called = null });
            case "try": return $"TRY({List(f.Args)})";
            case "grouping": return $"GROUPING({List(f.Args)})";
        }
        var shown = f.Called is { } called ? (called.Schema == null ? "" : Name(called.Schema) + ".") + Name(name == "count_star" ? name : called.Name.ToLowerInvariant()) : Name(name);
        var inside = (f.Distinct ? "DISTINCT " : "") + string.Join(", ", f.Args.Select((a, i) => (f.Names?[i] is { } given ? Name(given) + " := " : "") + Write(a)));
        if (f.WithinGroup is { Count: > 0 } order) inside += (inside.Length > 0 ? " " : "") + "ORDER BY " + Order(order);
        if (f.IgnoreNulls) inside += " IGNORE NULLS";
        return $"{shown}({inside}){(f.Filter == null ? "" : $" FILTER (WHERE {Write(f.Filter)})")}{(f.Over == null ? "" : $" OVER ({Window(f.Over)})")}";
    }

    public static string Order(IEnumerable<SortItem> items) => string.Join(", ", items.Select(o => Write(o.E) + (o.Descending ? " DESC" : "") + (o.NullsFirst == null ? "" : o.NullsFirst == true ? " NULLS FIRST" : " NULLS LAST")));

    private static string Window(WindowSpec w)
    {
        var parts = new List<string>();
        if (w.Partition is { Count: > 0 } p) parts.Add("PARTITION BY " + List(p));
        if (w.Order is { Count: > 0 } o) parts.Add("ORDER BY " + Order(o));
        if (w.Start is { } start)
        {
            var end = w.End ?? new FrameBound(BoundKind.CurrentRow, null);
            var whole = start.Kind == BoundKind.UnboundedPreceding && end.Kind == BoundKind.UnboundedFollowing;
            parts.Add($"{(whole ? "ROWS" : w.Unit.ToString().ToUpperInvariant())} BETWEEN {Bound(start)} AND {Bound(end)}");
        }
        if (w.Exclusion != FrameExclusion.NoOthers) parts.Add("EXCLUDE " + w.Exclusion switch { FrameExclusion.CurrentRow => "CURRENT ROW", FrameExclusion.Group => "GROUP", _ => "TIES" });
        return string.Join(' ', parts);

        static string Bound(FrameBound b) => b.Kind switch
        {
            BoundKind.UnboundedPreceding => "UNBOUNDED PRECEDING", BoundKind.UnboundedFollowing => "UNBOUNDED FOLLOWING", BoundKind.CurrentRow => "CURRENT ROW",
            BoundKind.Preceding => Write(b.Offset!) + " PRECEDING", _ => Write(b.Offset!) + " FOLLOWING"
        };
    }

    // ---- Queries

    public static string Write(Query q)
    {
        var text = q.With is { Count: > 0 } with ? $"WITH {(q.Recursive ? "RECURSIVE " : "")}{string.Join(", ", with.Select(w => $"{Name(w.Name)}{(w.Columns == null ? "" : $" ({string.Join(", ", w.Columns.Select(c => Name(c)))})")} AS ({Write(w.Query)})"))}" : "";
        text += Body(q.Body);
        if (q.OrderBy is { Count: > 0 } order) text += " ORDER BY " + Order(order);
        if (q.Fetch != null) text += $" LIMIT {Write(q.Fetch)}{(q.FetchPercent ? " %" : "")}";
        if (q.Offset != null) text += " OFFSET " + Write(q.Offset);
        return text;
    }

    private static string Body(QueryBody b) => b switch
    {
        NestedBody n => Write(n.Query),
        SetBody s => $"({Body(s.L)}) {s.Kind.ToString().ToUpperInvariant()}{(s.All ? " ALL" : "")}{(s.ByName ? " BY NAME" : "")} ({Body(s.R)})",
        ValuesBody v => $"VALUES {string.Join(", ", v.Rows.Select(r => $"({List(r)})"))}",
        SelectBody s => Select(s),
        _ => b.GetType().Name
    };

    private static string Select(SelectBody s)
    {
        var text = "SELECT " + (s.DistinctOn is { } on ? $"DISTINCT ON ({List(on)}) " : s.Distinct ? "DISTINCT " : "")
            + string.Join(", ", s.Items.Select(i => i.Star ? Star(i) : Write(i.E!) + (i.Alias == null ? "" : " AS " + Name(i.Alias))));
        if (s.From.Count > 0) text += " FROM " + string.Join(" , ", s.From.Select(Table));
        if (s.Where != null) text += " WHERE " + Write(s.Where);
        if (s.GroupBy is [[AllExpr]]) text += " GROUP BY ALL";
        else if (s.GroupBy is { } sets) text += " GROUP BY " + (sets.Count == 1 ? List(sets[0]) : $"GROUPING SETS ({string.Join(", ", sets.Select(x => x.Count == 1 ? Write(x[0]) : $"({List(x)})"))})");
        if (s.Having != null) text += " HAVING " + Write(s.Having);
        if (s.Qualify != null) text += " QUALIFY " + Write(s.Qualify);
        if (s.Sample != null) text += " USING SAMPLE " + Sample(s.Sample);
        return text;
    }

    private static string Star(SelectItem i)
    {
        var text = i.Qualifier == null ? "*" : string.Join('.', i.Qualifier.Select(q => Name(q))) + ".*";
        if (i.Change is not { } c) return text;
        if (c.Exclude.Count > 0) text += $" EXCLUDE ({string.Join(", ", c.Exclude.Select(e => string.Join('.', e.Select(p => Name(p)))))})";
        if (c.Replace.Count > 0) text += $" REPLACE ({string.Join(", ", c.Replace.Select(r => $"{Write(r.E)} AS {Name(r.Name)}"))})";
        if (c.Rename.Count > 0) text += $" RENAME ({string.Join(", ", c.Rename.Select(r => $"{Name(r.From)} AS {Name(r.To)}"))})";
        return text;
    }

    private static string Sample(SampleClause s) => $"{(s.Method ?? (s.Percent ? "system" : "reservoir")).ToLowerInvariant()}({s.Size.ToString(CultureInfo.InvariantCulture)}{(s.Percent ? "%" : " ROWS")}){(s.Seed == null ? "" : $" REPEATABLE ({s.Seed})")}";

    // FOR yr IN (2000, 2010)
    private static string Keys(PivotKey k)
    {
        var keys = k.Keys.Count == 1 ? Write(k.Keys[0]) : $"({List(k.Keys)})";
        return k.In == null ? keys : $"{keys} IN ({string.Join(", ", k.In.Select(v => (v.Values.Count == 1 ? Write(v.Values[0]) : $"({List(v.Values)})") + (v.Alias == null ? "" : " AS " + Name(v.Alias))))})";
    }

    private static string Table(TableRef t)
    {
        switch (t)
        {
            case NamedTable n: return (n.Name.Database == null ? "" : Name(n.Name.Database) + ".") + (n.Name.Schema == null ? "" : Name(n.Name.Schema) + ".") + Name(n.Name.Name) + As(n.Alias, n.Columns);
            case DerivedTable d: return $"({Write(d.Query)}){As(d.Alias, d.Columns)}";
            case FunctionTable { Call: { } call } f: return Write(call) + As(f.Alias, f.Columns);
            case JoinTable j:
                var how = j.Kind switch { JoinKind.Left => "LEFT JOIN", JoinKind.Right => "RIGHT JOIN", JoinKind.Full => "FULL JOIN", JoinKind.Semi => "SEMI JOIN", JoinKind.Anti => "ANTI JOIN", JoinKind.Positional => "POSITIONAL JOIN", _ when j.Asof => "INNER JOIN", _ => j.On == null && j.Using == null && !j.Natural ? "CROSS JOIN" : "INNER JOIN" };
                return $"({Table(j.L)} {(j.Natural ? "NATURAL " : "")}{(j.Asof ? "ASOF " : "")}{how} {Table(j.R)}{(j.On != null ? $" ON ({Write(j.On)})" : j.Using != null ? $" USING ({string.Join(", ", j.Using.Select(c => Name(c)))})" : "")})";
            case SampledTable s: return $"{Table(s.Source)} TABLESAMPLE {Sample(s.Sample)}";
            case DuckPivot p:
                return $"{Table(p.Source)} PIVOT ({string.Join(", ", (p.Using.Count > 0 ? p.Using : [(new FunctionExpr("COUNT", []) { Star = true }, null)]).Select(c => Write(c.E) + (c.Alias == null ? "" : " AS " + Name(c.Alias))))} FOR {string.Join(' ', p.On.Select(Keys))}{(p.GroupBy == null ? "" : " GROUP BY " + List(p.GroupBy))}){As(p.Alias, p.Columns)}";
            case DuckUnpivot u:
                var values = string.Join(", ", u.Values.Select(v => Name(v)));
                return $"{Table(u.Source)} UNPIVOT {(u.Nulls ? "INCLUDE NULLS " : "")}({(u.Values.Count == 1 ? values : $"({values})")} FOR {Name(u.Name)} IN ({string.Join(", ", u.On.Select(o => (o.Items.Count == 1 ? Write(o.Items[0]) : $"({List(o.Items)})") + (o.Alias == null ? "" : " AS " + Text(o.Alias))))})){As(u.Alias, u.Columns)}";
            default: return t.GetType().Name;
        }

        static string As(string? alias, List<string>? columns) => alias == null ? "" : $" AS {Name(alias)}{(columns == null ? "" : $"({string.Join(", ", columns.Select(c => Name(c)))})")}";
    }
}
