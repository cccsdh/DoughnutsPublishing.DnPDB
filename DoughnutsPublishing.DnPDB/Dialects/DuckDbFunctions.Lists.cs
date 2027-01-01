using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions of DuckDB for lists, structs, maps and unions.</summary>
internal static partial class DuckDbFunctions
{
    private static readonly Comparer<SqlValue> Ascending = Comparer<SqlValue>.Create((a, b) => SqlValue.Compare(a, b));

    private static DnpDbException Invalid(string message) => Err.Make("22023", "Invalid Input Error: " + message);

    // ---- What the binder uses too

    /// <summary>Every so many elements; backwards for a negative step.</summary>
    public static SqlValue Slice(in SqlValue v, long? from, long? to, long step)
    {
        if (v.Kind != Kind.Array) throw Err.Make("0A000", "Not implemented Error: Slice with steps has not been implemented for string types, you can consider rewriting your query as follows:\n SELECT array_to_string((str_split(string, '')[begin:end:step], '');");
        if (step == 0) throw Invalid("Slice step cannot be zero");
        var items = v.AsArray;
        long low = from ?? (step > 0 ? 1 : items.Length), high = to ?? (step > 0 ? items.Length : 1);
        if (low < 0) low += items.Length + 1;
        if (high < 0) high += items.Length + 1;
        if (step > 0) (low, high) = (Math.Max(low, 1), Math.Min(high, items.Length));
        else (low, high) = (Math.Min(low, items.Length), Math.Max(high, 1));
        var result = new List<SqlValue>();
        for (var i = low; step > 0 ? i <= high : i >= high; i += step) result.Add(items[i - 1]);
        return SqlValue.Array([.. result]);
    }

    public static IEnumerable<long> Range(SqlValue[] v, bool inclusive)
    {
        if (Array.Exists(v, x => x.IsNull)) yield break;
        long start = v.Length == 1 ? 0 : v[0].Bits, stop = v.Length == 1 ? v[0].Bits : v[1].Bits, step = v.Length == 3 ? v[2].Bits : 1;
        if (step == 0) throw Invalid("interval cannot be 0!");
        for (Int128 i = start; step > 0 ? i < stop || inclusive && i == stop : i > stop || inclusive && i == stop; i += step) yield return (long)i;
    }

    public static IEnumerable<SqlValue> Times(SqlValue[] v, bool inclusive, TimeZoneInfo? zone)
    {
        if (Array.Exists(v, x => x.IsNull)) yield break;
        var step = v[2];
        var signs = new[] { Math.Sign(step.IntervalMonths), Math.Sign(step.IntervalDays), Math.Sign(step.Bits) };
        if (Array.TrueForAll(signs, s => s == 0)) throw Invalid("interval cannot be 0!");
        if (signs.Contains(1) && signs.Contains(-1)) throw Invalid("RANGE with composite interval that has mixed signs is not supported");
        var up = signs.Contains(1);
        for (var at = v[0]; (up ? at.Bits < v[1].Bits : at.Bits > v[1].Bits) || inclusive && at.Bits == v[1].Bits; at = PostgreSqlDates.Add(at, step, 1, zone)) yield return at;
    }

    /// <summary>The value below which a part of all values is, or what lies between the two next to it.</summary>
    public static SqlValue Quantile(SqlValue[] values, double part, bool between, SqlType type)
    {
        values = [.. values.Order(Ascending)];
        if (!between || !type.IsNumber && type.Code is not (SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.Time or SqlTypeCode.Interval)) return values[Math.Clamp((int)Math.Ceiling(values.Length * part) - 1, 0, values.Length - 1)];
        var at = (values.Length - 1) * part;
        int low = (int)Math.Floor(at), high = (int)Math.Ceiling(at);
        SqlValue a = values[low], b = values[high];
        var rest = at - low;
        if (type.IsFloat) return SqlValue.DblHigh(low == high ? a.AsDouble : a.AsDouble + (b.AsDouble - a.AsDouble) * rest);
        if (low == high || type.Code == SqlTypeCode.Interval) return a;
        if (type.IsNumber) return SqlValue.Dec(Convert.Rescale(a.AsDecimal + (b.AsDecimal - a.AsDecimal) * (decimal)rest, Math.Max(type.Scale, 0)));
        var ticks = (long)(a.Bits + (b.Bits - a.Bits) * rest);
        ticks -= ticks % 10;
        return type.Code switch { SqlTypeCode.Time => SqlValue.Time(ticks), SqlTypeCode.Timestamp => SqlValue.Timestamp(ticks), _ => SqlValue.TimestampTz(ticks, 0) };
    }

    /// <summary>What stands for all values above the last bin of a histogram.</summary>
    public static SqlValue Beyond(SqlType t) => DuckDbText.IsWhole(t) ? DuckDbText.Largest(t) : t.IsFloat ? SqlValue.DblHigh(double.PositiveInfinity) : DuckDbText.IsDecimal(t) ? SqlValue.Dec(Convert.Power10(t.Length - t.Scale) - 1 / (decimal)Convert.Power10(t.Scale))
        : DuckDbText.IsText(t) ? SqlValue.Str("") : SqlValue.Null;

    // ---- Lists

    private static void Lists()
    {
        Add("len length array_length(T[]) bigint", v => SqlValue.Int(v[0].AsArray.Length));
        Add("array_length(T[],bigint) bigint", v => v[1].Bits == 1 ? SqlValue.Int(v[0].AsArray.Length) : throw Err.Make("0A000", "Not implemented Error: array_length for lists with dimensions other than 1 not implemented"));
        Add("list_contains list_has array_contains array_has contains(T[],T) boolean", v => SqlValue.Bool(At(v[0].AsArray, v[1]) >= 0));
        Add("list_position list_indexof array_position array_indexof(T[],T) integer", v => v[0].IsNull ? v[0] : At(v[0].AsArray, v[1]) is >= 0 and var at ? SqlValue.Int(at + 1) : SqlValue.Null, false);
        Add("list_append array_append array_push_back(T[],T) T[]", v => SqlValue.Array([.. Items(v[0]), v[1]]), false);
        Add("list_prepend array_prepend(T,T[]) T[]", v => SqlValue.Array([v[0], .. Items(v[1])]), false);
        Add("array_push_front(T[],T) T[]", v => SqlValue.Array([v[1], .. Items(v[0])]), false);
        Add("list_concat list_cat array_concat array_cat(...T[]) T[]", v => Array.TrueForAll(v, x => x.IsNull) ? SqlValue.Null : SqlValue.Array([.. v.SelectMany(Items)]), false);
        Add("list_distinct array_distinct(T[]) T[]", v => SqlValue.Array([.. Distinct(v[0].AsArray)]));
        Add("list_unique array_unique(T[]) ubigint", v => SqlValue.Int(Distinct(v[0].AsArray).Count));
        Add("list_sort array_sort(T[]|varchar,varchar) T[]", v => Sorted(v, false));
        Add("list_reverse_sort array_reverse_sort(T[]|varchar) T[]", v => Sorted(v, true));
        Add("list_grade_up array_grade_up grade_up(T[]|varchar,varchar) bigint[]", v =>
        {
            var items = v[0].AsArray;
            var places = Enumerable.Range(0, items.Length).ToArray();
            Array.Sort(places, (a, b) => Order(items[a], items[b], v, false) is var n && n != 0 ? n : a - b);
            return SqlValue.Array(Array.ConvertAll(places, p => SqlValue.Int(p + 1)));
        });
        Add("list_reverse array_reverse(T[]) T[]", v => SqlValue.Array([.. v[0].AsArray.Reverse()]));
        Add("list_slice array_slice(T[],bigint,bigint|bigint) T[]", v => v[0].IsNull ? v[0] : Slice(v[0], v[1].IsNull ? null : v[1].Bits, v[2].IsNull ? null : v[2].Bits, v.Length == 4 ? v[3].Bits : 1), false);
        Add("list_slice array_slice(varchar,bigint,bigint) varchar", v =>
        {
            var n = Count(v[0].AsString);
            long from = v[1].Bits < 0 ? v[1].Bits + n + 1 : Math.Max(v[1].Bits, 1), to = v[2].Bits < 0 ? v[2].Bits + n + 1 : v[2].Bits;
            return SqlValue.Str(to < from ? "" : Part(v[0].AsString, Math.Max(from, 1), to - Math.Max(from, 1) + 1));
        });
        Add("list_extract list_element array_extract(T[],bigint) T", v => Nth(v[0].AsArray, v[1].Bits));
        Add("list_extract list_element array_extract(varchar,bigint) varchar", v => SqlValue.Str(Part(v[0].AsString, v[1].Bits == 0 ? int.MaxValue : v[1].Bits, 1)));
        Add("list_resize array_resize(T[],bigint|T) T[]", v =>
        {
            if (v[0].IsNull) return v[0];
            var (items, size) = (v[0].AsArray, v[1].IsNull ? 0 : v[1].Bits);
            if (size is < 0 or > int.MaxValue) throw Invalid("List resize size is out of range");
            return SqlValue.Array([.. items.Take((int)size), .. Enumerable.Repeat(v.Length == 3 ? v[2] : SqlValue.Null, (int)Math.Max(0, size - items.Length))]);
        }, false);
        Add("list_intersect array_intersect(T[],T[]) T[]", v => { var other = Set(v[1].AsArray); return SqlValue.Array([.. Distinct(v[0].AsArray).Where(x => other.Contains([x]))]); });
        Add("list_has_any array_has_any &&(T[],T[]) boolean", v => { var other = Set(v[1].AsArray); return SqlValue.Bool(Array.Exists(v[0].AsArray, x => !x.IsNull && other.Contains([x]))); });
        Add("list_has_all array_has_all @>(T[],T[]) boolean", v => { var all = Set(v[0].AsArray); return SqlValue.Bool(Array.TrueForAll(v[1].AsArray, x => x.IsNull || all.Contains([x]))); });
        Add("<@(T[],T[]) boolean", v => { var all = Set(v[1].AsArray); return SqlValue.Bool(Array.TrueForAll(v[0].AsArray, x => x.IsNull || all.Contains([x]))); });
        Add("list_where array_where(T[],boolean[]) T[]", v =>
        {
            var chosen = v[1].AsArray;
            return SqlValue.Array([.. v[0].AsArray.Where((_, i) => i < chosen.Length && (chosen[i].IsNull ? throw Invalid("NULLs are not allowed as list elements in the second input parameter.") : chosen[i].IsTrue))]);
        });
        Add("list_select array_select(T[],bigint[]) T[]", v => SqlValue.Array(Array.ConvertAll(v[1].AsArray, i => i.IsNull ? throw Invalid("NULLs are not allowed as list elements in the second input parameter.") : Nth(v[0].AsArray, i.Bits))));
        Add("range(bigint|bigint,bigint) bigint[]", v => SqlValue.Array([.. Range(v, false).Select(SqlValue.Int)]));
        Add("generate_series(bigint|bigint,bigint) bigint[]", v => SqlValue.Array([.. Range(v, true).Select(SqlValue.Int)]));
        foreach (var t in new[] { "timestamp", "timestamptz" })
        {
            Add($"range({t},{t},interval) {t}[]", (c, v, _) => SqlValue.Array([.. Times(v, false, c.Zone)]));
            Add($"generate_series({t},{t},interval) {t}[]", (c, v, _) => SqlValue.Array([.. Times(v, true, c.Zone)]));
        }
        Add("array_to_string list_to_string(T[],varchar) varchar", (c, v, t) => SqlValue.Str(string.Join(v[1].AsString, v[0].AsArray.Where(x => !x.IsNull).Select(x => DuckDbText.Write(x, t[0].Element!, c.Zone)))));
        Add("array_to_string_comma_default(T[]|varchar) varchar", (c, v, t) => SqlValue.Str(string.Join(v.Length == 2 ? v[1].AsString : ",", v[0].AsArray.Where(x => !x.IsNull).Select(x => DuckDbText.Write(x, t[0].Element!, c.Zone)))));
        Add("repeat(T[],bigint) T[]", v => SqlValue.Array([.. Enumerable.Repeat(v[0].AsArray, (int)Math.Max(0, v[1].Bits)).SelectMany(x => x)]));
        Vector("inner_product dot_product", (a, b) => a.Zip(b, (x, y) => x * y).Sum());
        Vector("negative_inner_product negative_dot_product", (a, b) => -a.Zip(b, (x, y) => x * y).Sum());
        Vector("distance", (a, b) => Math.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Sum()));
        Vector("cosine_similarity", Cosine);
        Vector("cosine_distance", (a, b) => 1 - Cosine(a, b));
        Add("array_cross_product(double[],double[]) double[]", v =>
        {
            double[] a = [.. v[0].AsArray.Select(x => x.AsDouble)], b = [.. v[1].AsArray.Select(x => x.AsDouble)];
            if (a.Length != 3 || b.Length != 3) throw Invalid("array_cross_product needs arrays of 3 elements");
            return SqlValue.Array([SqlValue.DblHigh(a[1] * b[2] - a[2] * b[1]), SqlValue.DblHigh(a[2] * b[0] - a[0] * b[2]), SqlValue.DblHigh(a[0] * b[1] - a[1] * b[0])]);
        });

        static SqlValue[] Items(SqlValue v) => v.IsNull ? [] : v.AsArray;
        static int At(SqlValue[] items, SqlValue x) => Array.FindIndex(items, i => x.IsNull ? i.IsNull : SqlValue.Same(i, x));
        static SqlValue Nth(SqlValue[] items, long n) { if (n < 0) n += items.Length + 1; return n < 1 || n > items.Length ? SqlValue.Null : items[n - 1]; }
        static HashSet<SqlValue[]> Set(SqlValue[] items) => new(items.Where(x => !x.IsNull).Select(x => new[] { x }), RowComparer.Whole);
        static List<SqlValue> Distinct(SqlValue[] items)
        {
            var (seen, list) = (new HashSet<SqlValue[]>(RowComparer.Whole), new List<SqlValue>());
            foreach (var x in items) if (!x.IsNull && seen.Add([x])) list.Add(x);
            return list;
        }
        static double Cosine(double[] a, double[] b) => a.Zip(b, (x, y) => x * y).Sum() / Math.Sqrt(a.Sum(x => x * x) * b.Sum(x => x * x));
        static void Vector(string names, Func<double[], double[], double> f) => Add(string.Join(' ', names.Split(' ').SelectMany(n => new[] { "list_" + n, "array_" + n })) + "(double[],double[]) double", v =>
        {
            double[] a = [.. v[0].AsArray.Select(x => x.AsDouble)], b = [.. v[1].AsArray.Select(x => x.AsDouble)];
            return a.Length == b.Length ? SqlValue.DblHigh(f(a, b)) : throw Invalid($"list dimensions must be equal, got left length '{a.Length}' and right length '{b.Length}'");
        });
        static SqlValue Sorted(SqlValue[] v, bool reverse)
        {
            // Words that are wrong are errors, whatever there is to sort
            Order(SqlValue.Null, SqlValue.Null, v, reverse);
            SqlValue[] items = [.. v[0].AsArray.Order(Comparer<SqlValue>.Create((a, b) => Order(a, b, v, reverse)))];
            return SqlValue.Array(items);
        }
        // 'DESC' and 'NULLS FIRST'; list_reverse_sort takes only the second
        static int Order(SqlValue a, SqlValue b, SqlValue[] v, bool reverse)
        {
            var down = reverse || v.Length > 1 && Named(v[1].AsString, "OrderType") is "DESC" or "DESCENDING";
            var nulls = (reverse ? v.Length > 1 ? v[1].AsString : null : v.Length > 2 ? v[2].AsString : null) is { } s ? Named(s, "OrderByNullType").EndsWith("FIRST") : false;
            if (a.IsNull || b.IsNull) return a.IsNull && b.IsNull ? 0 : a.IsNull == nulls ? -1 : 1;
            return down ? SqlValue.Compare(b, a) : SqlValue.Compare(a, b);
        }
        static string Named(string s, string what)
        {
            s = s.ToUpperInvariant();
            return (what == "OrderType" ? s is "ASC" or "DESC" or "ASCENDING" or "DESCENDING" or "DEFAULT" : s is "NULLS FIRST" or "NULLS LAST" or "DEFAULT") ? s : throw Err.Make("0A000", $"Not implemented Error: Enum value: unrecognized value \"{s}\" for enum \"{what}\"");
        }
    }

    // ---- Lists, structs, maps and unions whose type depends on those of the arguments

    private static readonly SqlType Text = SqlType.VarChar;

    private static X? Nested(Binder b, FunctionExpr f, string name, X[] a)
    {
        DnpDbException No() => NoMatch(name, Array.ConvertAll(a, x => x.Type), f.Pos);
        X Call(SqlType type, Func<SqlValue[], SqlValue> run, bool strict = true) => Binder.FoldedDuck(new XCall(f.Name, type, a, (_, v) => run(v), strict));
        switch (f.Name)
        {
            case "LIST_VALUE" or "LIST_PACK" or "ARRAY_VALUE":
            {
                a = b.UnifyDuck(a, f.Pos, "list", out var type);
                return Call(SqlType.ArrayOf(type) with { Length = f.Name == "ARRAY_VALUE" ? a.Length : -1 }, v => SqlValue.Array((SqlValue[])v.Clone()), false);
            }
            case "FLATTEN" when a.Length == 1:
                if (a[0].Type.IsNull) return a[0];
                return a[0].Type.Element is { Element: not null } or { IsNull: true } ? Binder.Flat(a[0]) : throw No();
            case "LIST_ZIP" or "ARRAY_ZIP" when a.Length > 0:
            {
                var cut = a[^1].Type.Code == SqlTypeCode.Boolean;
                if (Array.Exists(cut ? a[..^1] : a, x => !DuckDbText.IsList(x.Type) && !x.Type.IsNull)) throw No();
                var n = cut ? a.Length - 1 : a.Length;
                return Call(SqlType.ArrayOf(DuckDbText.TupleOf(a.Take(n).Select(x => x.Type.Element ?? SqlType.Null))), v =>
                {
                    var lists = v.Take(n).Select(x => x.IsNull ? [] : x.AsArray).ToArray();
                    var length = cut && v[n].IsTrue ? lists.Min(l => l.Length) : lists.Max(l => l.Length);
                    return SqlValue.Array([.. Enumerable.Range(0, length).Select(i => SqlValue.Array(Array.ConvertAll(lists, l => i < l.Length ? l[i] : SqlValue.Null)))]);
                }, false);
            }
            case "STRUCT_EXTRACT" or "ARRAY_EXTRACT" or "UNION_EXTRACT" or "VARIANT_EXTRACT" or "STRUCT_EXTRACT_AT" when a.Length == 2 && (a[0].Type.Fields != null || a[0].Type.Variant == Variant.Dynamic):
            {
                if (DuckDbText.IsMap(a[0].Type)) return b.EntryDuck(a[0], a[1]);
                if (a[1] is not XConst { Value: { IsNull: false } key }) throw Err.Make("42601", "Binder Error: Key name for struct_extract needs to be a constant string", f.Pos);
                if (key.Kind == Kind.String)
                {
                    if (DuckDbText.IsUnion(a[0].Type) && DuckDbText.FieldOf(a[0].Type, key.AsString) < 0) throw Err.Make("42703", $"Binder Error: Could not find key \"{key.AsString}\" in union", f.Pos);
                    return b.FieldDuck(a[0], key.AsString, f.Pos);
                }
                if (a[0].Type.Variant == Variant.Struct && f.Name != "STRUCT_EXTRACT_AT") throw Err.Make("42703", "Binder Error: struct_extract with an integer key can only be used on unnamed structs, use a string key instead", f.Pos);
                var fields = a[0].Type.Fields ?? throw No();
                if (key.Bits < 1 || key.Bits > fields.Length) throw Err.Make("42703", $"Binder Error: Key index {key.Bits} for struct_extract out of range - expected an index between 1 and {fields.Length}", f.Pos);
                return Binder.Place(a[0], (int)key.Bits - 1);
            }
            case "STRUCT_KEYS" when a.Length == 1:
                if (a[0].Type.Variant != Variant.Struct) throw Invalid("struct_keys() expects a STRUCT argument");
                return Call(SqlType.ArrayOf(Text), _ => SqlValue.Array(Array.ConvertAll(a[0].Type.Fields!, c => SqlValue.Str(c.Name))));
            case "STRUCT_VALUES" when a.Length == 1 && DuckDbText.IsStruct(a[0].Type):
                return Call(DuckDbText.TupleOf(a[0].Type.Fields!.Select(c => c.Type)), v => v[0]);
            case "STRUCT_CONCAT" when a.Length > 0:
            {
                if (Array.Exists(a, x => !DuckDbText.IsStruct(x.Type))) throw No();
                var fields = a.SelectMany(x => x.Type.Fields!).ToList();
                if (fields.Exists(c => c.Name.Length == 0) && fields.Exists(c => c.Name.Length > 0)) throw Invalid("struct_concat: Cannot mix named and unnamed STRUCTs");
                if (fields.Where(c => c.Name.Length > 0).GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) throw Invalid($"struct_concat: Arguments contain duplicate STRUCT entry \"{twice.Key}\"");
                var types = Array.ConvertAll(a, x => x.Type.Fields!.Length);
                return Call(fields[0].Name.Length == 0 ? DuckDbText.TupleOf(fields.Select(c => c.Type)) : DuckDbText.StructOf(fields), v => SqlValue.Array([.. v.SelectMany((x, i) => x.IsNull ? new SqlValue[types[i]] : x.AsArray)]), false);
            }
            case "STRUCT_CONTAINS" or "STRUCT_HAS" or "STRUCT_POSITION" or "STRUCT_INDEXOF" when a.Length == 2 && DuckDbText.IsStruct(a[0].Type):
            {
                if (a[0].Type.Variant != Variant.Tuple) throw Err.Make("42804", $"Binder Error: \"{name}\" can only be used on unnamed structs", f.Pos);
                var type = a[0].Type.Fields!.Aggregate(a[1].Type, (t, c) => DuckDbText.Common(t, c.Type) ?? throw No());
                a = [b.ToDuck(a[0], DuckDbText.TupleOf(a[0].Type.Fields!.Select(_ => DuckDbText.Plain(type)))), b.ToDuck(a[1], DuckDbText.Plain(type))];
                var place = f.Name is "STRUCT_POSITION" or "STRUCT_INDEXOF";
                return Call(place ? SqlType.Integer : SqlType.Boolean, v => Array.FindIndex(v[0].AsArray, x => SqlValue.Same(x, v[1])) is var at && place ? at < 0 ? SqlValue.Null : SqlValue.Int(at + 1) : SqlValue.Bool(at >= 0));
            }
            case "MAP" when a.Length == 0: return new XConst(SqlValue.Array([]), DuckDbText.MapOf(SqlType.Null, SqlType.Null));
            case "MAP" when a.Length == 2:
            {
                if (Array.Exists(a, x => x.Type.IsNull)) return new XConst(SqlValue.Null, DuckDbText.MapOf(SqlType.Null, SqlType.Null));
                if (Array.Exists(a, x => !DuckDbText.IsList(x.Type))) throw No();
                return Call(DuckDbText.MapOf(a[0].Type.Element!, a[1].Type.Element!), v =>
                {
                    if (v[0].AsArray.Length != v[1].AsArray.Length) throw Invalid("The map key list does not align with the map value list.");
                    return DuckDbText.MapFrom([.. v[0].AsArray.Zip(v[1].AsArray)]);
                });
            }
            case "MAP_FROM_ENTRIES" when a.Length == 1 && a[0].Type.Element is { Fields: { Length: 2 } pair } entry && DuckDbText.IsStruct(entry):
                return Call(DuckDbText.MapOf(pair[0].Type, pair[1].Type), v => DuckDbText.MapFrom([.. v[0].AsArray.Select(x => (x.AsArray[0], x.AsArray[1]))]));
            case "MAP_CONCAT" when a.Length > 0:
            {
                a = Together(b, a, f.Pos, "map_concat", out var type);
                if (type.IsNull) return a[0];
                if (!DuckDbText.IsMap(type)) throw No();
                return Call(type, v =>
                {
                    var (places, list) = (new Dictionary<SqlValue[], int>(RowComparer.Whole), new List<SqlValue>());
                    foreach (var e in v.Where(m => !m.IsNull).SelectMany(m => m.AsArray))
                        if (places.TryGetValue([e.AsArray[0]], out var at)) list[at] = e;
                        else { places[[e.AsArray[0]]] = list.Count; list.Add(e); }
                    return SqlValue.Array([.. list]);
                }, false);
            }
            case "MAP_KEYS" or "MAP_VALUES" or "MAP_ENTRIES" or "CARDINALITY" or "MAP_CONTAINS" or "MAP_CONTAINS_VALUE" or "MAP_CONTAINS_ENTRY" or "MAP_EXTRACT" or "ELEMENT_AT" or "MAP_EXTRACT_VALUE":
            {
                if (a.Length == 0 || !DuckDbText.IsMap(a[0].Type)) { if (a.Length > 0 && a[0].Type.IsNull) return a[0]; throw No(); }
                SqlType key = a[0].Type.Fields![0].Type, value = a[0].Type.Fields![1].Type;
                switch (f.Name)
                {
                    case "MAP_KEYS" when a.Length == 1: return Call(SqlType.ArrayOf(key), v => SqlValue.Array(Array.ConvertAll(v[0].AsArray, e => e.AsArray[0])));
                    case "MAP_VALUES" when a.Length == 1: return Call(SqlType.ArrayOf(value), v => SqlValue.Array(Array.ConvertAll(v[0].AsArray, e => e.AsArray[1])));
                    case "MAP_ENTRIES" when a.Length == 1: return Call(SqlType.ArrayOf(DuckDbText.StructOf(a[0].Type.Fields!)), v => v[0]);
                    case "CARDINALITY" when a.Length == 1: return Call(DuckDbText.Ubigint, v => SqlValue.Int(v[0].AsArray.Length));
                    case "MAP_CONTAINS" when a.Length == 2: a[1] = b.ToDuck(a[1], key); return Call(SqlType.Boolean, v => SqlValue.Bool(Array.Exists(v[0].AsArray, e => SqlValue.Same(e.AsArray[0], v[1]))));
                    case "MAP_CONTAINS_VALUE" when a.Length == 2: a[1] = b.ToDuck(a[1], value); return Call(SqlType.Boolean, v => SqlValue.Bool(Array.Exists(v[0].AsArray, e => SqlValue.Same(e.AsArray[1], v[1]))));
                    case "MAP_CONTAINS_ENTRY" when a.Length == 3:
                        a = [a[0], b.ToDuck(a[1], key), b.ToDuck(a[2], value)];
                        return Call(SqlType.Boolean, v => SqlValue.Bool(Array.Exists(v[0].AsArray, e => SqlValue.Same(e.AsArray[0], v[1]) && SqlValue.Same(e.AsArray[1], v[2]))));
                    case "MAP_EXTRACT" or "ELEMENT_AT" when a.Length == 2: a[1] = b.ToDuck(a[1], key); return Call(SqlType.ArrayOf(value), v => SqlValue.Array([.. v[0].AsArray.Where(e => SqlValue.Same(e.AsArray[0], v[1])).Select(e => e.AsArray[1])]));
                    case "MAP_EXTRACT_VALUE" when a.Length == 2: return b.EntryDuck(a[0], a[1]);
                }
                throw No();
            }
            case "UNION_TAG" when a.Length == 1 && DuckDbText.IsUnion(a[0].Type):
            {
                var type = DuckDbText.EnumOf([.. a[0].Type.Fields!.Select(c => c.Name)]);
                return Call(type, v => type.Enum![(int)v[0].AsArray[0].Bits]);
            }
            case "ENUM_FIRST" or "ENUM_LAST" or "ENUM_RANGE" or "ENUM_CODE" or "ENUM_RANGE_BOUNDARY" when a.Length > 0:
            {
                if (Array.Find(a, x => x.Type.Enum != null)?.Type is not { Enum: { } e } type) throw Err.Make("42804", "Binder Error: This function needs an ENUM as an argument", f.Pos);
                switch (f.Name)
                {
                    case "ENUM_FIRST": return new XConst(SqlValue.Str(e.Values[0].Label), Text);
                    case "ENUM_LAST": return new XConst(SqlValue.Str(e.Values[^1].Label), Text);
                    case "ENUM_RANGE": return new XConst(SqlValue.Array(Array.ConvertAll(e.Values, x => SqlValue.Str(x.Label))), SqlType.ArrayOf(Text));
                    case "ENUM_CODE": return Call(DuckDbText.Utinyint, v => SqlValue.Int(Array.FindIndex(e.Values, x => x.Order == v[0].Bits)));
                }
                if (a.Length != 2) throw No();
                a = Array.ConvertAll(a, x => b.ToDuck(x, type));
                return Call(SqlType.ArrayOf(Text), v => SqlValue.Array([.. e.Values.Where(x => (v[0].IsNull || x.Order >= v[0].Bits) && (v[1].IsNull || x.Order <= v[1].Bits)).Select(x => SqlValue.Str(x.Label))]), false);
            }
        }
        return null;
    }
}
