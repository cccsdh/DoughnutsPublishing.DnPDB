namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Aggregate functions of Oracle, and names that lead into JSON.</summary>
internal sealed partial class Binder
{
    private static readonly HashSet<string> OraAggregates =
    [
        .. AggregateNames.Except(["EVERY", "ANY", "SOME"]), "STDDEV", "VARIANCE", "MEDIAN", "STATS_MODE", "COLLECT", "APPROX_COUNT_DISTINCT", "APPROX_COUNT", "BIT_AND_AGG", "BIT_OR_AGG", "BIT_XOR_AGG",
        "REGR_SLOPE", "REGR_INTERCEPT", "REGR_COUNT", "REGR_R2", "REGR_AVGX", "REGR_AVGY", "REGR_SXX", "REGR_SYY", "REGR_SXY",
        "PLACE RANK", "PLACE DENSE_RANK", "PLACE PERCENT_RANK", "PLACE CUME_DIST"
    ];

    /// <summary>What is made of other functions, or asks about the groups.</summary>
    private X? SpecialOra(FunctionExpr f, Scope scope)
    {
        switch (f.Name)
        {
            case "RATIO_TO_REPORT" when f is { Over: not null, Args: [var x] }:
            {
                var sum = new FunctionExpr("NULLIF", [new FunctionExpr("SUM", f.Args) { Pos = f.Pos, Over = f.Over }, new LiteralExpr(SqlValue.Int(0), SqlType.Number)]) { Pos = f.Pos };
                return Bind(new BinaryExpr(BinOp.Div, x, sum) { Pos = f.Pos }, scope);
            }
            case "DEFAULT ON CONVERSION ERROR" or "VALIDATE_CONVERSION":
            {
                // A constant is converted here already
                X? value = null;
                try { value = Bind(f.Args[0], scope); }
                catch (DnpDbException ex) when (ex.SqlState.StartsWith("22")) { }
                if (f.Args.Count == 1)
                {
                    if (value == null) return new XConst(SqlValue.Int(0), SqlType.Number);
                    var valid = new XCall("VALID", SqlType.Number, [value], (_, _) => SqlValue.Int(1), strict: false);
                    return new XTry(valid, new XConst(SqlValue.Int(0), SqlType.Number));
                }
                var type = value?.Type ?? f.Args[0] switch
                {
                    CastExpr c => c.Type,
                    FunctionExpr { Name: "TO_DATE" } => SqlType.OracleDate, FunctionExpr { Name: "TO_TIMESTAMP" } => new SqlType(SqlTypeCode.Timestamp, -1, 9), FunctionExpr { Name: "TO_TIMESTAMP_TZ" } => new SqlType(SqlTypeCode.TimestampTz, -1, 9),
                    FunctionExpr { Name: "TO_DSINTERVAL" } => SqlType.DayToSecond with { Length = 9, Scale = 9 }, FunctionExpr { Name: "TO_YMINTERVAL" } => SqlType.YearToMonth with { Length = 9 }, _ => SqlType.Number
                };
                var otherwise = ToOra(Bind(f.Args[1], scope), type, false);
                return value == null ? otherwise : new XTry(value, otherwise);
            }
            case "GROUPING_ID": return GroupingOf(f, scope);
            case "GROUP_ID" when scope.Group is { Below: false } g: return new XCall(f.Name, SqlType.Number, [new XCol(g.Slot, 0, SqlType.BigInt, "sets")], (_, v) => SqlValue.Int(v[0].Bits >> 56));
            case "JSON_OBJECT" when f.Args.Exists(a => a is FunctionExpr { Name: "ALL COLUMNS" }):
            {
                var (args, seen) = (new List<Expr>(), true);
                foreach (var a in f.Args)
                {
                    if (a is not FunctionExpr { Name: "ALL COLUMNS" }) { args.Add(a); continue; }
                    // The second of the pair is there already
                    if (seen = !seen) continue;
                    foreach (var s in scope.Sources)
                        foreach (var c in s.Cols.Where(c => !c.Hidden))
                        {
                            args.Add(new LiteralExpr(SqlValue.Str(c.Name), SqlType.VarChar));
                            Expr column = new ColumnExpr(s.Alias == null ? [c.Name] : [s.Alias, c.Name]) { Pos = f.Pos };
                            args.Add(IsJsonText(s, c.Name) ? new FunctionExpr("FORMAT JSON", [column]) : column);
                        }
                }
                return Bind(f with { Args = args }, scope);
            }
        }
        return null;
    }

    private AggCall? AggregateOra(FunctionExpr f, Scope scope, X[] args, SortKey[] order)
    {
        SqlType type;
        Func<Accumulator> own;
        var distinct = f.Distinct;
        var name = f.Name;
        switch (f.Name)
        {
            case "LISTAGG":
            {
                Need(1, 2);
                args = Array.ConvertAll(args, ToText);
                type = OracleJson.Text;
                var (filler, counts) = (f.Options?.GetValueOrDefault("FILLER") as string, f.Options?.GetValueOrDefault("COUNT") is true);
                name = $"LISTAGG {filler} {counts}";
                own = () => new OracleList(filler, counts);
                break;
            }
            case "STDDEV" or "STDDEV_POP" or "STDDEV_SAMP" or "VARIANCE" or "VAR_POP" or "VAR_SAMP" or "COVAR_POP" or "COVAR_SAMP" or "CORR" or ['R', 'E', 'G', 'R', '_', ..]:
            {
                if (name[0] is 'S' or 'V') Need(1, 1); else Need(2, 2);
                var isDouble = Array.Exists(args, a => a.Type.IsFloat);
                args = Array.ConvertAll(args, NumberOra);
                type = isDouble && name != "REGR_COUNT" ? SqlType.Double : SqlType.Number;
                own = () => new OracleStatistics(f.Name, type.IsFloat);
                break;
            }
            case "MEDIAN" or "PERCENTILE_CONT":
            {
                Need(1, 1);
                if (name == "MEDIAN")
                {
                    if (args[0].Type.IsString) throw Err.Make("42804", "The argument should be of numeric or date/datetime type.", f.Pos).As(30495);
                    order = [new SortKey(args[0], false, false)];
                    args = [new XConst(SqlValue.Dec(0.5m), SqlType.Number)];
                }
                if (order.Length != 1) throw Err.Make("42601", $"{name} needs WITHIN GROUP (ORDER BY value).", f.Pos).As(30491);
                type = order[0].E.Type is { IsNumber: true, IsFloat: false } ? SqlType.Number : order[0].E.Type;
                args = [args[0], order[0].E];
                own = () => new OraclePercentile(type);
                break;
            }
            case "PLACE RANK" or "PLACE DENSE_RANK" or "PLACE PERCENT_RANK" or "PLACE CUME_DIST":
            {
                if (args.Length != order.Length) throw Err.Make("42601", "invalid number of arguments", f.Pos).As(909);
                args = [.. args.Select((a, i) => ToOra(a, order[i].E.Type, false))];
                type = SqlType.Number;
                own = () => new OraclePlace(f.Name[6..], order);
                break;
            }
            case "COLLECT":
            {
                Need(1, 1);
                var shape = new PsShape("SYS.COLLECT", PsKind.Table) { Element = args[0].Type };
                type = new SqlType(SqlTypeCode.Array) { Variant = Variant.Collection, Element = args[0].Type, Shape = shape };
                own = () => new OracleCollected(shape, false);
                break;
            }
            case "STATS_MODE": Need(1, 1); type = args[0].Type; own = () => new OracleMode(); break;
            case "BIT_AND_AGG" or "BIT_OR_AGG" or "BIT_XOR_AGG": Need(1, 1); args = [NumberOra(args[0])]; type = SqlType.Number; own = () => new OracleBits(f.Name); break;
            case "APPROX_COUNT_DISTINCT" or "APPROX_COUNT":
                type = SqlType.Number;
                own = () => new Count();
                distinct = f.Name != "APPROX_COUNT";
                break;
            case "JSON_ARRAYAGG" or "JSON_OBJECTAGG":
            {
                var isObject = f.Name == "JSON_OBJECTAGG";
                if (isObject) Need(2, 2); else Need(1, 1);
                type = f.Options?.GetValueOrDefault("RETURNING") as SqlType ?? OracleJson.Text;
                var absent = f.Options?.GetValueOrDefault("NULLS") is var nulls && (nulls is "ABSENT" || !isObject && nulls is not "NULL");
                args = [.. args.Select((a, i) => isObject && i == 0 ? OracleJson.Embedded(f.Args[0], ToText(a)) : OracleJson.Embedded(f.Args[i], a))];
                name = $"{name} {absent} {type}";
                own = () => new OracleJsonOf(isObject, absent, type);
                break;
            }
            default: return null;
        }
        return new AggCall(name, args, type) { Distinct = distinct, Filter = f.Filter == null ? null : Truth(f.Filter, scope), Order = order, KeepsLast = f.Keep?.Last, Own = own };

        void Need(int least, int most)
        {
            if (args.Length < least || args.Length > most || f.Star) throw Err.Make("42883", "invalid number of arguments", f.Pos).As(909);
        }
    }

    // ---- alias.column.name

    private X? DottedOra(ColumnExpr e, Scope scope)
    {
        // schema.table.column looks the same
        if (e.Parts.Length == 3)
            for (var s = scope; s != null; s = s.Parent)
                if (s.Sources.Exists(t => Same(t.Alias, e.Parts[1]) && root.Catalog.SameSchema(t.Schema, e.Parts[0]) && Array.Exists(t.Cols, c => Same(c.Name, e.Parts[2])))) return null;
        for (var s = scope; s != null; s = s.Parent)
            foreach (var source in s.Sources)
            {
                if (!Same(source.Alias, e.Parts[0]) || Array.Find(source.Cols, c => Same(c.Name, e.Parts[1])) is not { } column) continue;
                if (column.Type.Code != SqlTypeCode.Json && !IsJsonText(source, column.Name)) break;
                if (source.Table != null && Same(source.Table.Name, source.Alias!)) throw Unknown(" A path into JSON needs an alias of the table.");
                return OracleJson.Dotted(Column(new ColumnExpr(e.Parts[..2]) { Pos = e.Pos }, scope), e.Json!);
            }
        throw Unknown("");

        DnpDbException Unknown(string why) => Err.Make("42703", $"{string.Join('.', e.Parts[..2])}{e.Json}: invalid identifier.{why}", e.Pos).As(904);
    }

    // A text is JSON if a check says so
    private static bool IsJsonText(Source s, string column) => s.Table is { } t && Array.Exists(t.Checks, c =>
        System.Text.RegularExpressions.Regex.IsMatch(c.Sql, $"(?<![\\w$#]){System.Text.RegularExpressions.Regex.Escape(column)}\"?\\s+IS\\s+JSON", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
}
