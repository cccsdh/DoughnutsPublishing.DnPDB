namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The aggregate functions of DuckDB.</summary>
internal sealed partial class Binder
{
    public static IEnumerable<string> AggregatesOfDuck => DuckAggregates;
    private static readonly HashSet<string> DuckAggregates =
    [
        "COUNT", "COUNT_STAR", "SUM", "AVG", "MEAN", "MIN", "MAX", "BOOL_AND", "BOOL_OR", "ANY_VALUE", "STDDEV", "STDDEV_POP", "STDDEV_SAMP", "VARIANCE", "VAR_POP", "VAR_SAMP", "COVAR_POP", "COVAR_SAMP", "CORR",
        "STRING_AGG", "LISTAGG", "GROUP_CONCAT", "EVERY", "FIRST", "LAST", "ARBITRARY", "LIST", "ARRAY_AGG", "ARG_MAX", "ARGMAX", "MAX_BY", "ARG_MIN", "ARGMIN", "MIN_BY", "ARG_MAX_NULL", "ARG_MIN_NULL",
        "MEDIAN", "QUANTILE", "QUANTILE_CONT", "QUANTILE_DISC", "PERCENTILE_CONT", "PERCENTILE_DISC", "APPROX_QUANTILE", "RESERVOIR_QUANTILE", "MODE", "MAD", "COUNT_IF", "COUNTIF", "SUM_NO_OVERFLOW", "SUMKAHAN", "FSUM", "KAHAN_SUM", "FAVG",
        "PRODUCT", "GEOMEAN", "GEOMETRIC_MEAN", "BIT_AND", "BIT_OR", "BIT_XOR", "BITSTRING_AGG", "HISTOGRAM", "HISTOGRAM_EXACT", "ENTROPY", "SKEWNESS", "KURTOSIS", "KURTOSIS_POP", "SEM", "WEIGHTED_AVG", "WAVG", "APPROX_COUNT_DISTINCT", "APPROX_TOP_K",
        "REGR_SLOPE", "REGR_INTERCEPT", "REGR_R2", "REGR_COUNT", "REGR_AVGX", "REGR_AVGY", "REGR_SXX", "REGR_SYY", "REGR_SXY", "JSON_GROUP_ARRAY", "JSON_GROUP_OBJECT", "JSON_GROUP_STRUCTURE"
    ];

    private AggCall AggregateDuck(FunctionExpr f, Scope scope)
    {
        var unknown = f.Args.Select(a => Bind(a, scope).Type).ToArray();
        var args = f.Args.Select(a => PlainDuck(Bind(a, scope))).ToArray();
        var order = (f.WithinGroup ?? []).Select(o => Key(o, PlainDuck(Bind(o.E, scope)))).ToArray();
        SqlType type;
        Func<Accumulator>? own = null;
        var name = f.Name switch
        {
            "BOOL_AND" => "EVERY", "BOOL_OR" => "ANY", "STDDEV" => "STDDEV_SAMP", "VARIANCE" => "VAR_SAMP", "MEAN" => "AVG", "LISTAGG" or "GROUP_CONCAT" => "STRING_AGG", "ARBITRARY" => "FIRST", "ARRAY_AGG" => "LIST", "COUNT_STAR" => "COUNT",
            "ARGMAX" or "MAX_BY" => "ARG_MAX", "ARGMIN" or "MIN_BY" => "ARG_MIN", "QUANTILE" => "QUANTILE_DISC", "COUNTIF" => "COUNT_IF", "SUMKAHAN" or "KAHAN_SUM" => "FSUM", "GEOMETRIC_MEAN" => "GEOMEAN", "WAVG" => "WEIGHTED_AVG", _ => f.Name
        };
        var called = f.Name is "PERCENTILE_CONT" or "PERCENTILE_DISC" ? name.ToLowerInvariant().Replace("percentile", "quantile") : (f.Called?.Name ?? f.Name).ToLowerInvariant();
        if (name is "PERCENTILE_CONT" or "PERCENTILE_DISC")
        {
            // percentile_cont(0.5) WITHIN GROUP (ORDER BY x) is quantile_cont(x, 0.5)
            if (args.Length != 1 || order.Length != 1) throw Err.Syntax("Parser Error: Wrong number of arguments for PERCENTILE", f.Pos);
            args = [order[0].E, order[0].Descending ? ArithmeticDuck("-", new XConst(SqlValue.Int(1), SqlType.Integer), args[0], f.Pos, () => "") : args[0]];
            unknown = [args[0].Type, args[1].Type];
            (order, name) = ([], name.Replace("PERCENTILE", "QUANTILE"));
        }
        var one = args.Length > 0 ? args[0].Type : SqlType.Null;
        if (name.StartsWith("JSON_GROUP_") && (f.Distinct || f.Filter != null || f.WithinGroup != null))
            throw Err.Make("42809", $"Invalid Input Error: Function \"{called}\" is a Macro Function. \"DISTINCT\", \"FILTER\", and \"ORDER BY\" are only applicable to window and aggregate functions.", f.Pos);
        switch (name)
        {
            case "COUNT":
                if (!f.Star && args.Length != 1) { if (args.Length > 1) throw No(); return new AggCall("COUNT", [new XConst(SqlValue.Int(1), SqlType.Integer)], SqlType.BigInt) { Filter = Filter() }; }
                type = SqlType.BigInt;
                break;
            case "SUM" or "SUM_NO_OVERFLOW":
                Need(1);
                if (one.Code == SqlTypeCode.Boolean) args[0] = ToDuck(args[0], one = SqlType.Integer);
                if (!one.IsNumber && !one.IsNull) throw No();
                type = one.IsFloat ? SqlType.Double : DuckDbText.IsDecimal(one) ? DuckDbText.Decimal(38, one.Scale) : one.Variant == Variant.Uhugeint ? SqlType.Double : DuckDbText.Hugeint;
                if (type.IsDecimal) own = () => new DuckSum(type);
                name = "SUM";
                break;
            case "FSUM":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckAll(r => SqlValue.DblHigh(Kahan(r)));
                break;
            case "FAVG":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckAll(r => SqlValue.DblHigh(Kahan(r) / r.Count));
                break;
            case "AVG":
                Need(1);
                if (one.Code == SqlTypeCode.Interval) { type = SqlType.Interval; own = () => new PgIntervals(true); break; }
                if (one.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.Time)
                {
                    if (one.Code == SqlTypeCode.Date) args[0] = ToDuck(args[0], one = DuckDbText.Timestamp);
                    type = one;
                    own = () => new DuckMeanTime(one);
                    break;
                }
                if (one.Code == SqlTypeCode.Boolean) args[0] = ToDuck(args[0], one = SqlType.Integer);
                if (!one.IsNumber && !one.IsNull) throw No();
                type = SqlType.Double;
                own = () => new DuckAverage();
                break;
            case "MIN" or "MAX" when args.Length == 2:
            {
                args[1] = Whole(args[1]);
                type = SqlType.ArrayOf(one);
                var sign = name == "MAX" ? -1 : 1;
                own = () => new DuckAll(r => SqlValue.Array([.. r.OrderBy(v => v[0], Comparer<SqlValue>.Create((a, b) => sign * SqlValue.Compare(a, b))).Take(Most(r[0][1])).Select(v => v[0])]));
                break;
            }
            case "MIN" or "MAX":
                Need(1);
                type = one;
                break;
            case "ANY_VALUE":
                Need(1);
                type = one;
                break;
            case "FIRST" or "LAST":
                Need(1);
                type = one;
                own = () => new DuckFirst(name == "LAST", true);
                break;
            case "LIST":
                Need(1);
                type = SqlType.ArrayOf(one);
                own = () => new DuckAll(r => SqlValue.Array([.. r.Select(v => v[0])]), true);
                break;
            case "ARG_MAX" or "ARG_MIN" or "ARG_MAX_NULL" or "ARG_MIN_NULL" when args.Length == 2:
                type = one;
                own = () => new DuckBest(name.StartsWith("ARG_MAX") ? 1 : -1, name.EndsWith("NULL"));
                break;
            case "ARG_MAX" or "ARG_MIN" when args.Length == 3:
            {
                args[2] = Whole(args[2]);
                type = SqlType.ArrayOf(one);
                var sign = name == "ARG_MAX" ? -1 : 1;
                own = () => new DuckAll(r => r.FindAll(v => !v[1].IsNull) is { Count: > 0 } some
                    ? SqlValue.Array([.. some.OrderBy(v => v[1], Comparer<SqlValue>.Create((a, b) => sign * SqlValue.Compare(a, b))).Take(Most(some[0][2])).Select(v => v[0])]) : SqlValue.Null);
                break;
            }
            case "EVERY" or "ANY":
                Need(1);
                if (one.Code is not (SqlTypeCode.Boolean or SqlTypeCode.Null)) throw No();
                type = SqlType.Boolean;
                break;
            case "COUNT_IF":
                Need(1);
                args[0] = TruthDuck(args[0]);
                type = DuckDbText.Hugeint;
                own = () => new DuckAll(r => SqlValue.Dec(r.Count(v => v[0].IsTrue)));
                break;
            case "STDDEV_POP" or "STDDEV_SAMP" or "VAR_POP" or "VAR_SAMP":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckMoments(name);
                break;
            case "SEM":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckAll(r => { var m = new DuckMoments("STDDEV_POP"); foreach (var v in r) m.Add(v); return SqlValue.DblHigh(m.Result().AsDouble / Math.Sqrt(r.Count)); });
                break;
            case "SKEWNESS" or "KURTOSIS" or "KURTOSIS_POP":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckShape(name);
                break;
            case "COVAR_POP" or "COVAR_SAMP" or "CORR":
                Numbers(2);
                type = SqlType.Double;
                own = () => new PgMoments(name);
                break;
            case ['R', 'E', 'G', 'R', '_', ..]:
                Numbers(2);
                type = name == "REGR_COUNT" ? DuckDbText.Uinteger : SqlType.Double;
                own = () => new DuckRegression(name);
                break;
            case "PRODUCT":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckAll(r => SqlValue.DblHigh(r.Aggregate(1.0, (p, v) => p * v[0].AsDouble)));
                break;
            case "GEOMEAN":
                Numbers(1);
                type = SqlType.Double;
                own = () => new DuckAll(r => SqlValue.DblHigh(Math.Exp(r.Average(v => Math.Log(v[0].AsDouble)))));
                break;
            case "WEIGHTED_AVG":
                Numbers(2);
                type = SqlType.Double;
                own = () => new DuckAll(r => r.FindAll(v => !v[1].IsNull) is { Count: > 0 } some ? SqlValue.DblHigh(some.Sum(v => v[0].AsDouble * v[1].AsDouble) / some.Sum(v => v[1].AsDouble)) : SqlValue.Null);
                break;
            case "BIT_AND" or "BIT_OR" or "BIT_XOR":
                Need(1);
                if (!DuckDbText.IsWhole(one) && one.Variant != Variant.BitString && !one.IsNull) throw No();
                type = one;
                own = () => new DuckBits(name);
                break;
            case "BITSTRING_AGG":
                if (args.Length is not (1 or 3) || !DuckDbText.IsWhole(one)) throw No();
                type = DuckDbText.Bit;
                own = () => new DuckAll(r =>
                {
                    var values = r.ConvertAll(v => v[0].Bits);
                    long low = r[0].Length >= 3 ? r[0][1].Bits : values.Min(), high = r[0].Length >= 3 ? r[0][2].Bits : values.Max();
                    var bits = new char[high - low + 1];
                    Array.Fill(bits, '0');
                    foreach (var v in values) bits[v >= low && v <= high ? v - low : throw Err.Make("22003", $"Out of Range Error: Value {v} is outside of provided min and max range ({low} <-> {high})")] = '1';
                    return SqlValue.Str(new string(bits));
                });
                break;
            case "MEDIAN" or "MAD":
                Need(1);
                (args[0], type) = Between(args[0]);
                if (name == "MAD")
                {
                    if (!type.IsNumber) throw No();
                    own = () => new DuckAll(r =>
                    {
                        var middle = DuckDbFunctions.Quantile([.. r.Select(v => v[0])], 0.5, true, type).AsDecimal;
                        return DuckDbFunctions.Quantile([.. r.Select(v => type.IsFloat ? SqlValue.DblHigh((double)Math.Abs(v[0].AsDecimal - middle)) : SqlValue.Dec(Math.Abs(v[0].AsDecimal - middle)))], 0.5, true, type);
                    });
                }
                else own = () => new DuckAll(r => DuckDbFunctions.Quantile([.. r.Select(v => v[0])], 0.5, true, type));
                break;
            case "QUANTILE_CONT" or "QUANTILE_DISC" or "APPROX_QUANTILE" or "RESERVOIR_QUANTILE":
            {
                if (args.Length < 2) throw No();
                if (args[1] is not XConst { Value: var q }) throw Err.Make("42601", "Binder Error: QUANTILE can only take constant parameters", f.Pos);
                if (q.IsNull) throw Err.Make("22004", "Binder Error: QUANTILE parameter cannot be NULL", f.Pos);
                var parts = Array.ConvertAll(q.Kind == Kind.Array ? q.AsArray : [q], x => x.IsNull ? throw Err.Make("22004", "Binder Error: QUANTILE parameter cannot be NULL", f.Pos) : x.Kind is Kind.Integer or Kind.Decimal or Kind.Double ? x.AsDouble : DuckDbText.Cast(x, SqlType.VarChar, SqlType.Double, null).AsDouble);
                if (Array.Exists(parts, p => p is < -1 or > 1)) throw Err.Make("22003", "Binder Error: QUANTILE can only take parameters in the range [-1, 1]", f.Pos);
                var smooth = name is "QUANTILE_CONT" or "APPROX_QUANTILE";
                var was = one;
                type = one;
                if (smooth) (args[0], type) = Between(args[0]);
                args = [args[0]];
                var inner = type;
                var near = name == "APPROX_QUANTILE";
                if (near) type = was;
                // There, each value stands in the middle of its place
                static double Centred(double p, int n) => n < 2 ? 0 : Math.Clamp(p * n - 0.5, 0, n - 1) / (n - 1);
                var result = type;
                own = () => new DuckAll(r =>
                {
                    SqlValue[] values = [.. r.Select(v => v[0])];
                    var found = Array.ConvertAll(parts, p => DuckDbFunctions.Quantile(values, near ? Centred(p, values.Length) : p < 0 ? 1 + p : p, smooth, inner) is var x && inner != result ? DuckDbText.Cast(x, inner, result, null) : x);
                    return q.Kind == Kind.Array ? SqlValue.Array(found) : found[0];
                });
                if (q.Kind == Kind.Array) type = SqlType.ArrayOf(type);
                name += " " + string.Join(' ', parts) + (q.Kind == Kind.Array ? " LIST" : "");
                break;
            }
            case "MODE":
                Need(1);
                type = one;
                own = () => new DuckAll(r => Counts(r).MaxBy(c => c.Count).Value);
                break;
            case "ENTROPY":
                Need(1);
                type = SqlType.Double;
                own = () => new DuckAll(r => SqlValue.DblHigh(Math.Abs(Counts(r).Sum(c => (double)c.Count / r.Count * Math.Log2((double)r.Count / c.Count)))));
                break;
            case "APPROX_COUNT_DISTINCT":
                Need(1);
                type = SqlType.BigInt;
                own = () => new DuckDistinct();
                break;
            case "APPROX_TOP_K":
                if (args.Length != 2) throw No();
                args[1] = Whole(args[1]);
                type = SqlType.ArrayOf(one);
                own = () => new DuckAll(r => SqlValue.Array([.. Counts(r).OrderByDescending(c => c.Count).Take(Most(r[0][1])).Select(c => c.Value)]));
                break;
            case "HISTOGRAM" when args.Length == 1:
                type = DuckDbText.MapOf(one, DuckDbText.Ubigint);
                own = () => new DuckAll(r => SqlValue.Array([.. Counts(r).OrderBy(c => c.Value, Comparer<SqlValue>.Create((a, b) => SqlValue.Compare(a, b))).Select(c => SqlValue.Array([c.Value, SqlValue.Int(c.Count)]))]));
                break;
            case "HISTOGRAM" or "HISTOGRAM_EXACT" when args.Length == 2 && args[1].Type.Element is { } bin:
            {
                var to = DuckDbText.Plain(DuckDbText.Common(one, bin) ?? throw No());
                args = [ToDuck(args[0], to), ToDuck(args[1], SqlType.ArrayOf(to))];
                type = DuckDbText.MapOf(to, DuckDbText.Ubigint);
                var exact = name == "HISTOGRAM_EXACT";
                own = () => new DuckAll(r =>
                {
                    SqlValue[] bins = [.. r[0][1].AsArray.Where(x => !x.IsNull).Order(Comparer<SqlValue>.Create((a, b) => SqlValue.Compare(a, b)))];
                    var counts = new long[bins.Length + 1];
                    foreach (var v in r) counts[Array.FindIndex(bins, x => exact ? SqlValue.Same(v[0], x) : SqlValue.Compare(v[0], x) <= 0) is >= 0 and var at ? at : bins.Length]++;
                    var rows = bins.Select((x, i) => SqlValue.Array([x, SqlValue.Int(counts[i])])).ToList();
                    if (counts[^1] > 0) rows.Add(SqlValue.Array([DuckDbFunctions.Beyond(to), SqlValue.Int(counts[^1])]));
                    return SqlValue.Array([.. rows]);
                });
                break;
            }
            case "STRING_AGG":
                if (args.Length is not (1 or 2)) throw No();
                args[0] = ToDuck(args[0], SqlType.VarChar);
                args = [args[0], args.Length == 2 ? ToDuck(args[1], SqlType.VarChar) : new XConst(SqlValue.Str(","), SqlType.VarChar)];
                type = SqlType.VarChar;
                own = () => new DuckJoined();
                break;
            case "JSON_GROUP_ARRAY":
                Need(1);
                type = SqlType.Json;
                args[0] = Json(args[0]);
                own = () => new DuckAll(r => SqlValue.Json("[" + string.Join(",", r.Select(v => v[0].IsNull ? "null" : v[0].AsString)) + "]"), true);
                break;
            case "JSON_GROUP_OBJECT":
                if (args.Length != 2) throw No();
                type = SqlType.Json;
                args = [ToDuck(args[0], SqlType.VarChar), Json(args[1])];
                own = () => new DuckAll(r => SqlValue.Json("{" + string.Join(",", r.Select(v => DuckDbText.Quote(v[0].AsString) + ":" + (v[1].IsNull ? "null" : v[1].AsString))) + "}"));
                break;
            case "JSON_GROUP_STRUCTURE":
                Need(1);
                type = SqlType.Json;
                args[0] = ToDuck(args[0], SqlType.VarChar);
                own = () => new DuckAll(r => SqlValue.Json(DuckDbJson.StructureOf(r.Select(v => v[0].AsString))));
                break;
            default: throw No();
        }
        return new AggCall(name, args, type) { Distinct = f.Distinct && name is not ("MIN" or "MAX"), Filter = Filter(), Order = order, Own = own };

        X? Filter() => f.Filter == null ? null : Truth(f.Filter, scope);
        void Need(int n) { if (args.Length != n || f.Star) throw No(); if (Array.Exists(unknown, DuckDbText.IsUnknown) && name is not ("MIN" or "MAX" or "ANY_VALUE" or "FIRST" or "LAST" or "LIST" or "MODE" or "MEDIAN" or "HISTOGRAM" or "ENTROPY" or "APPROX_COUNT_DISTINCT" or "JSON_GROUP_ARRAY" or "JSON_GROUP_STRUCTURE")) throw NoBest(called, unknown, f.Pos); }
        void Numbers(int n) { Need(n); if (Array.Exists(args, a => !a.Type.IsNumber && !a.Type.IsNull)) throw No(); }
        X Whole(X x) => x.Type.IsInteger || x.Type.IsNull ? ToDuck(x, SqlType.BigInt) : throw No();
        X Json(X x) => x.Type.Code == SqlTypeCode.Json ? x : ToDuck(x, SqlType.Json, false) is var j && DuckDbText.IsText(x.Type) ? new XCall("TO_JSON", SqlType.Json, [x], (_, v) => SqlValue.Json(DuckDbText.Quote(v[0].AsString))) : j;
        DnpDbException No() => NoMatch(called, unknown, f.Pos);

        // What lies between two values: whole numbers give DOUBLE, and days a time
        (X, SqlType) Between(X x)
        {
            var t = x.Type;
            if (t.IsNull) return (x, SqlType.Double);
            if (t.Code == SqlTypeCode.Date) return (ToDuck(x, DuckDbText.Timestamp), DuckDbText.Timestamp);
            return (x, DuckDbText.IsWhole(t) ? SqlType.Double : t);
        }

        static int Most(SqlValue n) => n.IsNull || n.Bits is <= 0 or >= 1_000_000 ? throw Err.Make("22023", "Invalid Input Error: Invalid input for arg_min/arg_max: n value must be > 0 and < 1000000") : (int)n.Bits;

        static double Kahan(List<SqlValue[]> rows)
        {
            double sum = 0, lost = 0;
            foreach (var v in rows)
            {
                var y = v[0].AsDouble - lost;
                var t = sum + y;
                lost = t - sum - y;
                sum = t;
            }
            return sum;
        }

        static List<(SqlValue Value, long Count)> Counts(List<SqlValue[]> rows)
        {
            var (places, list) = (new Dictionary<SqlValue[], int>(new RowComparer(1)), new List<(SqlValue Value, long Count)>());
            foreach (var v in rows)
                if (places.TryGetValue(v, out var at)) list[at] = (list[at].Value, list[at].Count + 1);
                else { places[v] = list.Count; list.Add((v[0], 1)); }
            return list;
        }
    }
}
