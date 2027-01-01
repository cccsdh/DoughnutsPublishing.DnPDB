using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

internal delegate IEnumerable<SqlValue[]> RowsOf(Ctx c, SqlValue[] v);

/// <summary>Functions of PostgreSQL that give rows. They can stand in FROM and in SELECT.</summary>
internal static class PostgreSqlRows
{
    private static readonly HashSet<string> Names =
    [
        "UNNEST", "GENERATE_SERIES", "GENERATE_SUBSCRIPTS", "STRING_TO_TABLE", "REGEXP_MATCHES", "REGEXP_SPLIT_TO_TABLE", "JSON_ARRAY_ELEMENTS", "JSONB_ARRAY_ELEMENTS", "JSON_ARRAY_ELEMENTS_TEXT", "JSONB_ARRAY_ELEMENTS_TEXT",
        "JSON_OBJECT_KEYS", "JSONB_OBJECT_KEYS", "JSON_EACH", "JSONB_EACH", "JSON_EACH_TEXT", "JSONB_EACH_TEXT", "JSONB_PATH_QUERY", "JSON_TO_RECORDSET", "JSONB_TO_RECORDSET", "JSON_TO_RECORD", "JSONB_TO_RECORD"
    ];

    public static bool Is(string name) => Names.Contains(name);

    /// <summary>The columns, whose name is null if it is that of the function or its alias; the arguments with their types; and what gives the rows.</summary>
    public static (Col[] Cols, X[] Args, RowsOf Rows) Of(Binder b, FunctionExpr f, X[] a, List<(string Name, SqlType Type, string? Path, bool Json)>? with)
    {
        var jsonb = f.Name.StartsWith("JSONB");
        var json = jsonb ? SqlType.Jsonb : SqlType.Json;
        switch (f.Name)
        {
            case "UNNEST":
            {
                if (a.Length == 0) throw PostgreSqlFunctions.Unknown(f, a);
                foreach (var x in a) if (x.Type.Element == null) throw x.Type.IsNull || PostgreSqlText.IsUnknown(x.Type) ? Err.Make("42725", "The type of the array is not known. Add a cast.", f.Pos) : PostgreSqlFunctions.Unknown(f, a);
                return ([.. a.Select(x => One(x.Type.Element!))], a, (_, v) => v.Length == 1 ? v[0].IsNull ? [] : v[0].AsArray.Select(i => new[] { i }) : Side(v));
            }
            case "GENERATE_SERIES":
            {
                if (a.Length is not (2 or 3)) throw PostgreSqlFunctions.Unknown(f, a);
                var dates = a[0].Type.IsDateTime || a[1].Type.IsDateTime;
                if (dates)
                {
                    if (a.Length != 3) throw PostgreSqlFunctions.Unknown(f, a);
                    var type = a[0].Type.Code == SqlTypeCode.Timestamp || a[1].Type.Code == SqlTypeCode.Timestamp && a[0].Type.Code != SqlTypeCode.TimestampTz ? SqlType.Timestamp with { Scale = 6 } : SqlType.TimestampTz with { Scale = 6 };
                    return ([One(type)], [To(a[0], type), To(a[1], type), To(a[2], SqlType.Interval)], Times);
                }
                var both = PostgreSqlText.Common(PostgreSqlText.Common(a[0].Type, a[1].Type) ?? throw PostgreSqlFunctions.Unknown(f, a), a.Length > 2 ? a[2].Type : a[0].Type);
                if (both is { } u && PostgreSqlText.IsUnknown(u)) throw Err.Make("42725", "generate_series needs values with types. Add casts.", f.Pos);
                if (both is not { IsNumber: true } || both.IsFloat) throw PostgreSqlFunctions.Unknown(f, a);
                if (both.Code == SqlTypeCode.SmallInt) both = SqlType.Integer;
                return ([One(both)], [.. a.Select(x => To(x, both))], both.IsInteger ? Whole : Decimals);
            }
            case "GENERATE_SUBSCRIPTS":
                if (a.Length is not (2 or 3) || a[0].Type.Element == null) throw PostgreSqlFunctions.Unknown(f, a);
                return ([One(SqlType.Integer)], [a[0], To(a[1], SqlType.Integer), .. a.Length > 2 ? [To(a[2], SqlType.Boolean)] : Array.Empty<X>()], (_, v) =>
                {
                    if (v[0].IsNull || v[1].IsNull || v[1].Bits != 1) return [];
                    var all = Enumerable.Range(1, v[0].AsArray.Length);
                    return (v.Length > 2 && v[2].IsTrue ? all.Reverse() : all).Select(i => new[] { SqlValue.Int(i) });
                });
            case "STRING_TO_TABLE": Text(2, 3); return ([One(SqlType.Clob)], a, (_, v) => v[0].IsNull ? [] : PostgreSqlFunctions.Pieces(v).Select(p => new[] { p }));
            case "REGEXP_SPLIT_TO_TABLE": Text(2, 3); return ([One(SqlType.Clob)], a, (_, v) => Nothing(v) ? [] : PostgreSqlRegex.Split(v[0].AsString, v[1].AsString, v.Length > 2 ? v[2].AsString : "").Select(p => new[] { SqlValue.Str(p) }));
            case "REGEXP_MATCHES":
                Text(2, 3);
                return ([One(SqlType.ArrayOf(SqlType.Clob))], a, (_, v) =>
                {
                    if (Nothing(v)) return [];
                    var flags = v.Length > 2 ? v[2].AsString : "";
                    var all = PostgreSqlRegex.Of(v[1].AsString, flags).Matches(v[0].AsString).Select(m => new[] { PostgreSqlRegex.Groups(m) });
                    return flags.Contains('g') ? all : all.Take(1);
                });
            case "JSON_ARRAY_ELEMENTS" or "JSONB_ARRAY_ELEMENTS" or "JSON_ARRAY_ELEMENTS_TEXT" or "JSONB_ARRAY_ELEMENTS_TEXT":
            {
                Document();
                var text = f.Name.EndsWith("_TEXT");
                return ([new Col("value", text ? SqlType.Clob : json)], a, (_, v) => Nothing(v) ? [] : Parts(v[0], JsonValueKind.Array, "Elements can only be taken out of an array.", r => r.EnumerateArray().Select(e => new[] { PostgreSqlJson.Element(e, text) })));
            }
            case "JSON_OBJECT_KEYS" or "JSONB_OBJECT_KEYS":
                Document();
                return ([One(SqlType.Clob)], a, (_, v) => Nothing(v) ? [] : Parts(v[0], JsonValueKind.Object, "Keys can only be taken out of an object.", r => r.EnumerateObject().Select(p => new[] { SqlValue.Str(p.Name) })));
            case "JSON_EACH" or "JSONB_EACH" or "JSON_EACH_TEXT" or "JSONB_EACH_TEXT":
            {
                Document();
                var text = f.Name.EndsWith("_TEXT");
                return ([new Col("key", SqlType.Clob), new Col("value", text ? SqlType.Clob : json)], a, (_, v) => Nothing(v) ? [] : Parts(v[0], JsonValueKind.Object, "Only an object has keys and values.", r => r.EnumerateObject().Select(p => new[] { SqlValue.Str(p.Name), PostgreSqlJson.Element(p.Value, text) })));
            }
            case "JSONB_PATH_QUERY":
                if (a.Length is < 2 or > 4) throw PostgreSqlFunctions.Unknown(f, a);
                a = [To(a[0], SqlType.Jsonb), To(a[1], SqlType.Clob), .. a.Skip(2)];
                return ([One(SqlType.Jsonb)], a, (_, v) => Nothing(v) ? [] : PostgreSqlFunctions.Path(v).Select(e => new[] { PostgreSqlJson.Element(e, false) }));
            default:
            {
                Document();
                if (with == null) throw Err.Make("42601", $"{f.Name.ToLowerInvariant()} needs its columns, as in AS t(id integer, name text).", f.Pos);
                var many = f.Name.EndsWith("SET");
                return ([.. with.Select(w => new Col(w.Name, w.Type))], a, (c, v) =>
                {
                    if (Nothing(v)) return [];
                    using var d = PostgreSqlJson.Open(v[0]);
                    if (many && d.RootElement.ValueKind != JsonValueKind.Array) throw Err.Make("22023", "It takes an array of objects.");
                    return [.. (many ? d.RootElement.EnumerateArray() : Enumerable.Repeat(d.RootElement, 1)).Select(e => with.Select(w => e.ValueKind != JsonValueKind.Object ? throw Err.Make("22023", "It takes objects.") : e.TryGetProperty(w.Name, out var p) ? Field(p, w.Type, c.Zone) : SqlValue.Null).ToArray())];
                });
            }
        }

        Col One(SqlType t) => new(null!, t);
        X To(X x, SqlType t) => PostgreSqlText.Conversion(x.Type, t) == 0 ? b.ToPg(x, t) : throw PostgreSqlFunctions.Unknown(f, a);
        void Text(int min, int max) { if (a.Length < min || a.Length > max) throw PostgreSqlFunctions.Unknown(f, a); a = [.. a.Select(x => To(x, SqlType.Clob))]; }
        void Document() { if (a.Length != 1) throw PostgreSqlFunctions.Unknown(f, a); a = [To(a[0], json)]; }
    }

    /// <summary>An array with another value at one place, which makes it longer if need be.</summary>
    public static SqlValue Put(in SqlValue array, in SqlValue place, in SqlValue item)
    {
        if (place.IsNull) throw Err.Make("22004", "The place in an array cannot be NULL.");
        SqlValue[] old = array.IsNull ? [] : array.AsArray;
        if (place.Bits < 1) throw Err.Unsupported("An array that begins below 1");
        if (place.Bits > 10_000_000) throw Err.Make("54000", "The array is too long.");
        var items = new SqlValue[Math.Max(old.Length, place.Bits)];
        old.CopyTo(items, 0);
        items[place.Bits - 1] = item;
        return SqlValue.Array(items);
    }

    private static bool Nothing(SqlValue[] v) => Array.Exists(v, x => x.IsNull);

    /// <summary>The value of a key in JSON as a column.</summary>
    public static SqlValue Field(JsonElement e, SqlType type, TimeZoneInfo zone) => e.ValueKind == JsonValueKind.Null ? SqlValue.Null
        : type.Code == SqlTypeCode.Json ? PostgreSqlJson.Read(e.GetRawText(), type.Variant == Variant.Jsonb)
        : type.Element is { } item && e.ValueKind == JsonValueKind.Array ? SqlValue.Array([.. e.EnumerateArray().Select(x => Field(x, item, zone))])
        : PostgreSqlText.Cast(PostgreSqlJson.Element(e, true), SqlType.Clob, type, zone);

    private static List<SqlValue[]> Parts(SqlValue json, JsonValueKind kind, string wrong, Func<JsonElement, IEnumerable<SqlValue[]>> rows)
    {
        using var d = PostgreSqlJson.Open(json);
        return d.RootElement.ValueKind == kind ? [.. rows(d.RootElement)] : throw Err.Make("22023", wrong);
    }

    // Arrays next to each other, the shorter ones filled up with NULL
    private static IEnumerable<SqlValue[]> Side(SqlValue[] v)
    {
        var n = v.Max(x => x.IsNull ? 0 : x.AsArray.Length);
        for (var i = 0; i < n; i++) yield return Array.ConvertAll(v, x => !x.IsNull && i < x.AsArray.Length ? x.AsArray[i] : SqlValue.Null);
    }

    private static IEnumerable<SqlValue[]> Whole(Ctx c, SqlValue[] v)
    {
        if (Nothing(v)) yield break;
        long n = v[0].Bits, to = v[1].Bits, step = v.Length > 2 ? v[2].Bits : 1;
        if (step == 0) throw Err.Make("22023", "The step cannot be zero.");
        while (step > 0 ? n <= to : n >= to)
        {
            yield return [SqlValue.Int(n)];
            if (step > 0 ? n > long.MaxValue - step : n < long.MinValue - step) yield break;
            n += step;
        }
    }

    private static IEnumerable<SqlValue[]> Decimals(Ctx c, SqlValue[] v)
    {
        if (Nothing(v)) yield break;
        decimal n = v[0].AsDecimal, to = v[1].AsDecimal, step = v.Length > 2 ? v[2].AsDecimal : 1;
        if (step == 0) throw Err.Make("22023", "The step cannot be zero.");
        for (; step > 0 ? n <= to : n >= to; n += step) yield return [SqlValue.Dec(n)];
    }

    private static IEnumerable<SqlValue[]> Times(Ctx c, SqlValue[] v)
    {
        if (Nothing(v)) yield break;
        var sign = SqlValue.Compare(v[2], SqlValue.Interval(0, 0, 0));
        if (sign == 0) throw Err.Make("22023", "The step cannot be zero.");
        for (var at = v[0]; sign > 0 ? at.Bits <= v[1].Bits : at.Bits >= v[1].Bits; at = PostgreSqlDates.Add(at, v[2], 1, c.Zone)) yield return [at];
    }
}

/// <summary>Repeats each row for the rows that functions in SELECT give. The shorter ones are filled up with NULL.</summary>
internal sealed class Repeat : Op
{
    private readonly Op _child;
    private readonly (int Slot, X[] Args, RowsOf Rows)[] _sets;

    public Repeat(Op child, (int Slot, X[] Args, RowsOf Rows)[] sets)
    {
        (_child, _sets) = (child, sets);
        Out = [.. child.Out, .. sets.Select(s => s.Slot)];
        Has(child);
        foreach (var s in sets) { Fills(s.Slot); Reads(s.Args); }
        Estimate = child.Estimate * 10;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var _ in _child.Run(c))
        {
            var rows = Array.ConvertAll(_sets, s => s.Rows(c, Values(c, s.Args)).GetEnumerator());
            try
            {
                while (true)
                {
                    c.Tick();
                    var any = false;
                    for (var i = 0; i < rows.Length; i++)
                    {
                        var more = rows[i].MoveNext();
                        any |= more;
                        c.Rows[_sets[i].Slot] = more ? c.Session.Dialect.Own((SqlValue[])rows[i].Current.Clone()) : [SqlValue.Null];
                    }
                    if (!any) break;
                    yield return true;
                }
            }
            finally { foreach (var r in rows) r.Dispose(); }
        }
    }

    protected override string Label => "Rows of functions";
}
