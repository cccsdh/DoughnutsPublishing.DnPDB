using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>JSON of MySQL: kept with its keys in order, and read with paths such as $.a[0].</summary>
internal static class MySqlJson
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly JsonDocumentOptions Deep = new() { MaxDepth = 101 };

    public static string Quoted(string s) => PostgreSqlJson.Quoted(s);

    // ---- Text and values

    private static JsonDocument? Try(string s)
    {
        try { return JsonDocument.Parse(s, Deep); }
        catch (JsonException) { return null; }
    }

    private static JsonDocument Parse(string s, int number = 3140) => Try(s) ?? throw Err.Make("22032", $"'{MySqlText.Short(s)}' is not valid JSON.").As(number);

    /// <summary>A JSON value of a text that this class wrote, or that a client gave. Then its decimals are floating point numbers.</summary>
    public static SqlValue Read(string s, bool given = false, int number = 3140)
    {
        using var d = Parse(s, number);
        return SqlValue.Json(Normal(d.RootElement, given));
    }

    private static string Normal(JsonElement e, bool given = false)
    {
        var sb = new StringBuilder();
        Write(e, sb, given);
        return sb.ToString();
    }

    private static void Write(JsonElement e, StringBuilder sb, bool given)
    {
        var first = true;
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var members = new Dictionary<string, JsonElement>();
                foreach (var p in e.EnumerateObject()) members[p.Name] = p.Value;
                sb.Append('{');
                foreach (var name in members.Keys.OrderBy(Encoding.UTF8.GetByteCount).ThenBy(k => k, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    PostgreSqlJson.Quote(name, sb);
                    sb.Append(": ");
                    Write(members[name], sb, given);
                }
                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                foreach (var x in e.EnumerateArray())
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    Write(x, sb, given);
                }
                sb.Append(']');
                break;
            case JsonValueKind.String: PostgreSqlJson.Quote(e.GetString()!, sb); break;
            case JsonValueKind.Number:
                var raw = e.GetRawText();
                sb.Append(!given || e.TryGetInt64(out _) && raw != "-0" || e.TryGetUInt64(out _) && raw != "-0" ? raw : Number(e.GetDouble()));
                break;
            default: sb.Append(e.GetRawText()); break;
        }
    }

    // 1 as a floating point number is 1.0
    private static string Number(double d) => MySqlText.Text(d) is var s && s.AsSpan().IndexOfAny('.', 'e') < 0 ? s + ".0" : s;

    /// <summary>A value of another type as JSON. A text is one of JSON.</summary>
    public static SqlValue From(in SqlValue v, SqlType type, bool store)
    {
        if (v.IsNull || v.Kind == Kind.Json) return v;
        if (v.Kind == Kind.String) return Read(v.AsString, true, store ? 3140 : 3141);
        return SqlValue.Json(Text(v, type));
    }

    private static string Text(in SqlValue v, SqlType type) => v.Kind switch
    {
        Kind.Null => "null",
        Kind.Json => v.AsString,
        Kind.Boolean => v.IsTrue ? "true" : "false",
        Kind.Integer when type.Code == SqlTypeCode.BigInt && type.Length == 1 => v.Bits != 0 ? "true" : "false",
        Kind.Integer => v.Bits.ToString(Inv),
        Kind.Decimal => v.AsDecimal.ToString(Inv),
        Kind.Double => Number(v.AsDouble),
        Kind.Timestamp => Quoted(MySqlText.Text(v, type with { Scale = 6 })),
        Kind.IntervalDT => Quoted(MySqlText.Clock(v.Bits, 6)),
        Kind.Binary => Quoted("base64:type253:" + System.Convert.ToBase64String(v.AsBytes)),
        _ => Quoted(MySqlText.Text(v, type))
    };

    /// <summary>A value as part of a JSON value. A text is a string there.</summary>
    public static X Value(X x)
    {
        if (x.Type.Code == SqlTypeCode.Json) return x;
        var type = x.Type;
        return new XCall("JSON", SqlType.Jsonb, [x], (_, v) => SqlValue.Json(Text(v[0], type)), strict: false);
    }

    /// <summary>Something that compares as JSON does: first by the kind of value.</summary>
    public static X Comparable(Binder b, X x)
    {
        x = Value(x);
        return new XCall("COMPARED", SqlType.ArrayOf(SqlType.Null), [x], (_, v) =>
        {
            if (v[0].IsNull) return v[0];
            using var d = Parse(v[0].AsString);
            return Ranked(d.RootElement);
        });
    }

    private static SqlValue Ranked(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => SqlValue.Array([SqlValue.Int(0)]),
        JsonValueKind.Number => SqlValue.Array([SqlValue.Int(1), e.TryGetDecimal(out var m) ? SqlValue.Dec(m) : SqlValue.Dbl(e.GetDouble())]),
        JsonValueKind.String => SqlValue.Array([SqlValue.Int(2), SqlValue.Str(e.GetString()!)]),
        JsonValueKind.Object => SqlValue.Array([SqlValue.Int(3), SqlValue.Str(Normal(e))]),
        JsonValueKind.Array => SqlValue.Array([SqlValue.Int(4), .. e.EnumerateArray().Select(Ranked)]),
        _ => SqlValue.Array([SqlValue.Int(5), SqlValue.Int(e.ValueKind == JsonValueKind.True ? 1 : 0)])
    };

    private static bool Equal(JsonElement a, JsonElement b) => SqlValue.Compare(Ranked(a), Ranked(b)) == 0;

    // ---- Paths

    private enum Leg : byte { Key, AnyKey, Item, AnyItem, Range, Deep }

    private readonly record struct Step(Leg Kind, string Key = "", int From = 0, bool FromEnd = false, int To = 0, bool ToEnd = false);

    private sealed record Path(Step[] Steps)
    {
        /// <summary>Whether it can find more than one value.</summary>
        public bool Many => Array.Exists(Steps, s => s.Kind is Leg.AnyKey or Leg.AnyItem or Leg.Range or Leg.Deep);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Path> Known = new();

    private static Path PathOf(in SqlValue v)
    {
        var s = v.AsString;
        if (Known.TryGetValue(s, out var known)) return known;
        if (Known.Count > 1000) Known.Clear();
        return Known[s] = Steps(s);
    }

    private static Path Steps(string s)
    {
        var i = 0;
        var steps = new List<Step>();
        Blank();
        if (i >= s.Length || s[i++] != '$') throw Bad();
        while (true)
        {
            Blank();
            if (i >= s.Length) break;
            var c = s[i++];
            if (c == '*' && i < s.Length && s[i] == '*') { i++; steps.Add(new(Leg.Deep)); continue; }
            if (c == '.')
            {
                Blank();
                if (i >= s.Length) throw Bad();
                if (s[i] == '*') { i++; steps.Add(new(Leg.AnyKey)); continue; }
                if (s[i] == '"')
                {
                    var from = i++;
                    while (i < s.Length && s[i] != '"') i += s[i] == '\\' ? 2 : 1;
                    if (i >= s.Length) throw Bad();
                    i++;
                    using var d = Try(s[from..i]) ?? throw Bad();
                    steps.Add(new(Leg.Key, d.RootElement.GetString()!));
                    continue;
                }
                var start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$' || s[i] > '\x7F')) i++;
                if (i == start || char.IsAsciiDigit(s[start])) throw Bad();
                steps.Add(new(Leg.Key, s[start..i]));
                continue;
            }
            if (c != '[') throw Bad();
            Blank();
            if (i < s.Length && s[i] == '*') { i++; steps.Add(new(Leg.AnyItem)); }
            else
            {
                var (from, fromEnd) = Place();
                Blank();
                if (i + 1 < s.Length && s.AsSpan(i).StartsWith("to", StringComparison.Ordinal))
                {
                    i += 2;
                    Blank();
                    var (to, toEnd) = Place();
                    steps.Add(new(Leg.Range, "", from, fromEnd, to, toEnd));
                }
                else steps.Add(new(Leg.Item, "", from, fromEnd));
            }
            Blank();
            if (i >= s.Length || s[i++] != ']') throw Bad();
        }
        if (steps.Count > 0 && steps[^1].Kind == Leg.Deep) throw Bad();
        return new Path([.. steps]);

        void Blank() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        (int, bool) Place()
        {
            if (!s.AsSpan(i).StartsWith("last", StringComparison.Ordinal)) return (Whole(), false);
            i += 4;
            Blank();
            if (i >= s.Length || s[i] != '-') return (0, true);
            i++;
            Blank();
            return (Whole(), true);
        }

        int Whole()
        {
            var start = i;
            while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            return int.TryParse(s.AsSpan(start, i - start), NumberStyles.None, Inv, out var n) ? n : throw Bad();
        }

        DnpDbException Bad() => Err.Make("42000", $"'{MySqlText.Short(s)}' is not a valid path. Something is wrong near position {i}.").As(3143);
    }

    private static int Index(int n, bool fromEnd, int count) => fromEnd ? count - 1 - n : n;

    private static IEnumerable<JsonElement> Find(JsonElement e, Step[] steps, int at = 0)
    {
        if (at == steps.Length) { yield return e; yield break; }
        var s = steps[at];
        switch (s.Kind)
        {
            case Leg.Key:
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(s.Key, out var member)) foreach (var x in Find(member, steps, at + 1)) yield return x;
                break;
            case Leg.AnyKey:
                if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) foreach (var x in Find(p.Value, steps, at + 1)) yield return x;
                break;
            case Leg.Deep:
                foreach (var x in Find(e, steps, at + 1)) yield return x;
                if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) foreach (var x in Find(p.Value, steps, at)) yield return x;
                else if (e.ValueKind == JsonValueKind.Array) foreach (var i in e.EnumerateArray()) foreach (var x in Find(i, steps, at)) yield return x;
                break;
            default:
                if (e.ValueKind != JsonValueKind.Array)
                {
                    // What is no array is like one with a single item
                    if (s.Kind == Leg.Item && s.From == 0 || s.Kind == Leg.Range && Index(s.From, s.FromEnd, 1) <= 0 && Index(s.To, s.ToEnd, 1) >= 0) foreach (var x in Find(e, steps, at + 1)) yield return x;
                    break;
                }
                var n = e.GetArrayLength();
                var (first, last) = s.Kind switch { Leg.AnyItem => (0, n - 1), Leg.Item => (Index(s.From, s.FromEnd, n), Index(s.From, s.FromEnd, n)), _ => (Math.Max(0, Index(s.From, s.FromEnd, n)), Index(s.To, s.ToEnd, n)) };
                for (var i = first; i <= last && i < n; i++) if (i >= 0) foreach (var x in Find(e[i], steps, at + 1)) yield return x;
                break;
        }
    }

    // ---- JSON_TABLE

    public static X Given(Binder b, X x) => x.Type.Code == SqlTypeCode.Json ? x : new XCall("JSON", SqlType.Jsonb, [b.TextMy(x)], (_, v) => Read(v[0].AsString, true, 3141));

    public static Col[] Columns(List<JsonColumn> list) => [.. list.SelectMany(c => c.Nested != null ? Columns(c.Nested) : [new Col(c.Name, c.Type ?? new SqlType(SqlTypeCode.Integer) { Variant = Variant.Unsigned })])];

    public static IEnumerable<SqlValue[]> Rows(Ctx c, SqlValue v, string path, List<JsonColumn> columns)
    {
        if (v.IsNull) yield break;
        using var d = Parse(v.AsString, 3141);
        foreach (var row in Of(d.RootElement, path, columns, Columns(columns).Length)) yield return row;

        List<SqlValue[]> Of(JsonElement e, string at, List<JsonColumn> list, int width)
        {
            var rows = new List<SqlValue[]>();
            var number = 0;
            foreach (var one in Find(e, PathOf(SqlValue.Str(at)).Steps))
            {
                number++;
                var row = new SqlValue[width];
                // The rows of nested columns follow one another, with NULL in the others
                var below = new List<(int At, SqlValue[] Values)>();
                var i = 0;
                foreach (var x in list)
                {
                    if (x.Nested == null) { row[i++] = x.Type == null ? SqlValue.Int(number) : Cell(one, x, x.Type); continue; }
                    var n = Columns(x.Nested).Length;
                    foreach (var r in Of(one, x.Path, x.Nested, n)) below.Add((i, r));
                    i += n;
                }
                if (below.Count == 0) { rows.Add(row); continue; }
                foreach (var (from, values) in below)
                {
                    var full = (SqlValue[])row.Clone();
                    values.CopyTo(full, from);
                    rows.Add(full);
                }
            }
            return rows;
        }

        SqlValue Cell(JsonElement e, JsonColumn x, SqlType type)
        {
            var found = Find(e, PathOf(SqlValue.Str(x.Path)).Steps).Take(2).ToList();
            var text = x.Exists ? found.Count > 0 ? "1" : "0" : "";
            if (!x.Exists)
            {
                if (found.Count == 0) return Otherwise(x.Empty, "22035", 3665, $"Missing value for JSON_TABLE column '{x.Name}'.");
                if (type.Code == SqlTypeCode.Json) return SqlValue.Json(found.Count == 1 ? found[0].GetRawText() : $"[{string.Join(", ", Find(e, PathOf(SqlValue.Str(x.Path)).Steps).Select(f => f.GetRawText()))}]");
                if (found.Count > 1 || found[0].ValueKind is JsonValueKind.Array or JsonValueKind.Object) return Otherwise(x.Error, "22034", 3666, $"The value for JSON_TABLE column '{x.Name}' is no scalar.");
                if (found[0].ValueKind == JsonValueKind.Null) return SqlValue.Null;
                text = found[0].ValueKind is JsonValueKind.True or JsonValueKind.False && type.IsNumber ? found[0].ValueKind == JsonValueKind.True ? "1" : "0" : Unquoted(found[0].GetRawText());
            }
            try { return Converted(text); }
            catch (DnpDbException) { return Otherwise(x.Error, "22018", 3156, $"The value for JSON_TABLE column '{x.Name}' cannot be converted."); }

            SqlValue Converted(string s) => MySqlText.To(SqlValue.Str(s), SqlType.VarChar, type, Fit.Strict, c.Zone).Marked(MySqlText.MarkOf(type));
            SqlValue Otherwise((bool Fails, string? Text) choice, string state, int number, string message) => choice.Fails ? throw Err.Make(state, message).As(number) : choice.Text == null ? SqlValue.Null : Converted(choice.Text);
        }
    }

    // ---- Functions

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            case "JSON_EXTRACT":
                Need(2, 999);
                return new XCall(f.Name, SqlType.Jsonb, [J(0), .. a.Skip(1).Select(b.TextMy)], (_, v) =>
                {
                    using var d = Parse(v[0].AsString);
                    var paths = v.Skip(1).Select(p => PathOf(p)).ToList();
                    var found = paths.SelectMany(p => Find(d.RootElement, p.Steps)).Select(e => e.GetRawText()).ToList();
                    if (found.Count == 0) return SqlValue.Null;
                    return SqlValue.Json(paths.Count == 1 && !paths[0].Many ? found[0] : $"[{string.Join(", ", found)}]");
                });
            case "JSON_UNQUOTE":
                Need(1);
                if (a[0].Type.Code == SqlTypeCode.Json) return Call(SqlType.Clob with { Variant = Variant.Bin }, [a[0]], v => SqlValue.Str(Unquoted(v[0].AsString)));
                return Call(SqlType.Clob, [b.TextMy(a[0])], v => v[0].AsString is ['"', _, ..] and [.., '"'] ? SqlValue.Str(Unquoted(v[0].AsString)) : v[0]);
            case "JSON_QUOTE": Need(1); return Call(SqlType.Clob, [b.TextMy(a[0])], v => SqlValue.Str(Quoted(v[0].AsString)));
            case "JSON_ARRAY": return new XCall(f.Name, SqlType.Jsonb, Array.ConvertAll(a, Value), (_, v) => SqlValue.Json($"[{string.Join(", ", v.Select(x => x.AsString))}]"), strict: false);
            case "JSON_OBJECT":
                if (a.Length % 2 != 0) throw Err.Make("42000", "JSON_OBJECT takes pairs of a key and a value.", f.Pos).As(1582);
                return new XCall(f.Name, SqlType.Jsonb, [.. a.Select((x, i) => i % 2 == 0 ? b.TextMy(x) : Value(x))], (_, v) =>
                {
                    var sb = new StringBuilder("{");
                    for (var i = 0; i < v.Length; i += 2)
                    {
                        if (v[i].IsNull) throw Err.Make("22032", "A JSON object cannot have NULL as a key.").As(3158);
                        if (i > 0) sb.Append(", ");
                        PostgreSqlJson.Quote(v[i].AsString, sb);
                        sb.Append(": ").Append(v[i + 1].AsString);
                    }
                    return Read(sb.Append('}').ToString());
                }, strict: false);
            case "JSON_VALID":
                Need(1);
                if (a[0].Type.Code == SqlTypeCode.Json) return Call(SqlType.BigInt, [a[0]], _ => SqlValue.Int(1));
                if (!a[0].Type.IsString && !a[0].Type.IsNull) return Call(SqlType.BigInt, [a[0]], _ => SqlValue.Int(0));
                return Call(SqlType.BigInt, [a[0]], v => { using var d = Try(v[0].AsString); return SqlValue.Int(d == null ? 0 : 1); });
            case "JSON_TYPE": Need(1); return Call(SqlType.VarChar, [J(0)], v => { using var d = Parse(v[0].AsString); return SqlValue.Str(TypeOf(d.RootElement)); });
            case "JSON_LENGTH":
                Need(1, 2);
                return At(SqlType.BigInt, e => SqlValue.Int(e.ValueKind switch { JsonValueKind.Array => e.GetArrayLength(), JsonValueKind.Object => e.EnumerateObject().Count(), _ => 1 }));
            case "JSON_KEYS": Need(1, 2); return At(SqlType.Jsonb, e => e.ValueKind == JsonValueKind.Object ? SqlValue.Json($"[{string.Join(", ", e.EnumerateObject().Select(p => Quoted(p.Name)))}]") : SqlValue.Null);
            case "JSON_DEPTH": Need(1); return At(SqlType.BigInt, e => SqlValue.Int(Depth(e)));
            case "JSON_PRETTY": Need(1); return At(SqlType.Clob, e => SqlValue.Str(Pretty(e)));
            case "JSON_CONTAINS":
                Need(2, 3);
                return Call(SqlType.BigInt, [J(0), J(1), .. a.Length > 2 ? new[] { b.TextMy(a[2]) } : []], v =>
                {
                    using JsonDocument x = Parse(v[0].AsString), y = Parse(v[1].AsString);
                    var at = x.RootElement;
                    if (v.Length > 2) { var found = Find(at, One(v[2]).Steps).Take(1).ToList(); if (found.Count == 0) return SqlValue.Null; at = found[0]; }
                    return SqlValue.Int(Contains(at, y.RootElement) ? 1 : 0);
                });
            case "JSON_CONTAINS_PATH":
                Need(3, 999);
                return Call(SqlType.BigInt, [J(0), .. a.Skip(1).Select(b.TextMy)], v =>
                {
                    using var d = Parse(v[0].AsString);
                    var all = All(v[1]);
                    var has = v.Skip(2).Select(p => Find(d.RootElement, PathOf(p).Steps).Any());
                    return SqlValue.Int((all ? has.All(x => x) : has.Any(x => x)) ? 1 : 0);
                });
            case "JSON_OVERLAPS":
                Need(2);
                return Call(SqlType.BigInt, [J(0), J(1)], v =>
                {
                    using JsonDocument x = Parse(v[0].AsString), y = Parse(v[1].AsString);
                    return SqlValue.Int(Overlaps(x.RootElement, y.RootElement) ? 1 : 0);
                });
            case "MEMBER OF":
                return Call(SqlType.BigInt, [Value(a[0]), J(1)], v =>
                {
                    using JsonDocument x = Parse(v[0].AsString), y = Parse(v[1].AsString);
                    var one = x.RootElement;
                    return SqlValue.Int(y.RootElement.ValueKind == JsonValueKind.Array ? y.RootElement.EnumerateArray().Any(e => Equal(e, one)) ? 1 : 0 : Equal(one, y.RootElement) ? 1 : 0);
                });
            case "JSON_SEARCH":
                Need(3, 999);
                return new XCall(f.Name, SqlType.Jsonb, [J(0), .. a.Skip(1).Select(b.TextMy)], (_, v) =>
                {
                    if (v[0].IsNull || v[1].IsNull || v[2].IsNull) return SqlValue.Null;
                    using var d = Parse(v[0].AsString);
                    var all = All(v[1]);
                    var like = MySqlText.Like(v[2].AsString, v.Length > 3 && !v[3].IsNull ? v[3].AsString : null, SqlValue.MySql | SqlValue.ByCharacter);
                    var found = new List<string>();
                    if (v.Length < 5) Search(d.RootElement, "$");
                    else
                    {
                        foreach (var p in v.Skip(4)) if (p.IsNull) return SqlValue.Null;
                        foreach (var p in v.Skip(4)) Places(d.RootElement, PathOf(p).Steps, 0, "$", Search);
                    }
                    var shown = found.Distinct().Select(Quoted).ToList();
                    return shown.Count == 0 ? SqlValue.Null : SqlValue.Json(!all || shown.Count == 1 ? shown[0] : $"[{string.Join(", ", shown)}]");

                    void Search(JsonElement e, string path)
                    {
                        if (!all && found.Count > 0) return;
                        if (e.ValueKind == JsonValueKind.String) { if (like(e.GetString()!)) found.Add(path); }
                        else if (e.ValueKind == JsonValueKind.Array) { var i = 0; foreach (var x in e.EnumerateArray()) Search(x, $"{path}[{i++}]"); }
                        else if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Search(p.Value, $"{path}.{KeyOf(p.Name)}");
                    }
                }, strict: false);
            case "JSON_VALUE":
            {
                var type = f.Options?.GetValueOrDefault("RETURNING") as SqlType ?? new SqlType(SqlTypeCode.VarChar, 512);
                string? empty = f.Options?.GetValueOrDefault("EMPTY") as string, error = f.Options?.GetValueOrDefault("ERROR") as string;
                return new XCall(f.Name, type, [J(0), b.TextMy(a[1]), .. a.Skip(2).Select(x => b.ToMy(x, type))], (c, v) =>
                {
                    if (v[0].IsNull) return SqlValue.Null;
                    using var d = Parse(v[0].AsString);
                    var found = Find(d.RootElement, PathOf(v[1]).Steps).Take(2).ToList();
                    if (found.Count == 0) return Otherwise(empty, v, "22035", 3966, "The path finds nothing.");
                    if (found.Count > 1 || found[0].ValueKind is JsonValueKind.Array or JsonValueKind.Object && type.Code != SqlTypeCode.Json) return Otherwise(error, v, "22034", 3967, "The path finds more than one value, or one that is none for JSON_VALUE.");
                    if (found[0].ValueKind == JsonValueKind.Null) return SqlValue.Null;
                    if (type.Code == SqlTypeCode.Json) return SqlValue.Json(found[0].GetRawText());
                    try { return MySqlText.To(SqlValue.Str(Unquoted(found[0].GetRawText())), SqlType.VarChar, type, type.IsNumber || type.IsDateTime ? Fit.Strict : Fit.Loose, c.Zone); }
                    catch (DnpDbException) { return Otherwise(error, v, "22018", 3156, "The value cannot be converted."); }
                }, strict: false);

                static SqlValue Otherwise(string? choice, SqlValue[] v, string state, int number, string message) =>
                    choice is null or "NULL" ? SqlValue.Null : choice == "ERROR" ? throw Err.Make(state, message).As(number) : v[int.Parse(choice, Inv)];
            }

            // ---- Changing
            case "JSON_SET" or "JSON_INSERT" or "JSON_REPLACE" or "JSON_ARRAY_APPEND" or "JSON_ARRAY_INSERT":
            {
                if (a.Length < 3 || a.Length % 2 == 0) throw Err.Make("42000", $"{f.Name} takes a value and pairs of a path and a value.", f.Pos).As(1582);
                var how = f.Name[5..];
                return new XCall(f.Name, SqlType.Jsonb, [J(0), .. a.Skip(1).Select((x, i) => i % 2 == 0 ? b.TextMy(x) : Value(x))], (_, v) =>
                {
                    if (v[0].IsNull) return v[0];
                    for (var i = 1; i < v.Length; i += 2) if (v[i].IsNull) return SqlValue.Null;
                    var root = JsonNode.Parse(v[0].AsString, null, Deep);
                    for (var i = 1; i < v.Length; i += 2) root = Changed(root, One(v[i]).Steps, JsonNode.Parse(v[i + 1].AsString, null, Deep), how);
                    return Written(root);
                }, strict: false);
            }
            case "JSON_REMOVE":
                Need(2, 999);
                return Call(SqlType.Jsonb, [J(0), .. a.Skip(1).Select(b.TextMy)], v =>
                {
                    var root = JsonNode.Parse(v[0].AsString, null, Deep);
                    foreach (var p in v.Skip(1))
                    {
                        var steps = One(p).Steps;
                        if (steps.Length == 0) throw Err.Make("42000", "The path $ cannot be removed.").As(3153);
                        var at = Reach(root, steps[..^1]);
                        if (steps[^1].Kind == Leg.Key) { if (at is JsonObject o) o.Remove(steps[^1].Key); }
                        else if (at is JsonArray list && Index(steps[^1].From, steps[^1].FromEnd, list.Count) is var n && n >= 0 && n < list.Count) list.RemoveAt(n);
                    }
                    return Written(root);
                });
            case "JSON_MERGE_PATCH":
                Need(2, 999);
                return Call(SqlType.Jsonb, [.. a.Select((_, i) => J(i))], v => Written(v.Skip(1).Aggregate(JsonNode.Parse(v[0].AsString, null, Deep), (x, y) => Patched(x, JsonNode.Parse(y.AsString, null, Deep)))));
            case "JSON_MERGE" or "JSON_MERGE_PRESERVE":
                Need(2, 999);
                return Call(SqlType.Jsonb, [.. a.Select((_, i) => J(i))], v => Written(v.Skip(1).Aggregate(JsonNode.Parse(v[0].AsString, null, Deep), (x, y) => Merged(x, JsonNode.Parse(y.AsString, null, Deep)))));
            case "JSON_STORAGE_SIZE" or "JSON_STORAGE_FREE" or "JSON_SCHEMA_VALID" or "JSON_SCHEMA_VALIDATION_REPORT": throw Err.Unsupported(f.Name, f.Pos);
        }
        return null;

        void Need(int least, int most = -1)
        {
            if (most < 0) most = least;
            if (a.Length < least || a.Length > most) throw Err.Make("42000", $"{f.Name} takes {(least == most ? $"{least}" : most == 999 ? $"at least {least}" : $"{least} to {most}")} argument(s), not {a.Length}.", f.Pos).As(1582);
        }

        // An argument that has to be JSON already, or a text of it
        X J(int i)
        {
            if (a[i].Type.Code == SqlTypeCode.Json || a[i].Type.IsNull) return a[i];
            if (!a[i].Type.IsString) throw Err.Make("22032", $"Argument {i + 1} of {f.Name} must be JSON or a text of it.", f.Pos).As(3146);
            return new XCall("JSON TEXT", SqlType.Jsonb, [a[i]], (_, v) => Read(v[0].AsString, true, 3141));
        }

        X Call(SqlType type, X[] args, Func<SqlValue[], SqlValue> g) => new XCall(f.Name, type, args, (_, v) => g(v));

        X At(SqlType type, Func<JsonElement, SqlValue> g) => Call(type, a.Length == 1 ? [J(0)] : [J(0), b.TextMy(a[1])], v =>
        {
            using var d = Parse(v[0].AsString);
            if (v.Length == 1) return g(d.RootElement);
            var found = Find(d.RootElement, One(v[1]).Steps).Take(1).ToList();
            return found.Count == 0 ? SqlValue.Null : g(found[0]);
        });
    }

    private static Path One(in SqlValue path) => PathOf(path) is { Many: false } p ? p : throw Err.Make("42000", "Here, a path may not have * or ** or a range.").As(3149);
    private static bool All(in SqlValue v) => v.AsString.ToLowerInvariant() switch { "all" => true, "one" => false, _ => throw Err.Make("42000", "The argument must be 'one' or 'all'.").As(3154) };
    private static string KeyOf(string name) => name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$') ? name : Quoted(name);

    /// <summary>A string without its quotes; other values as they are.</summary>
    public static string Unquoted(string json)
    {
        if (json is not ['"', ..]) return json;
        using var d = Try(json);
        return d == null ? throw Err.Make("22032", $"'{MySqlText.Short(json)}' is not a valid JSON string.").As(3141) : d.RootElement.ValueKind == JsonValueKind.String ? d.RootElement.GetString()! : json;
    }

    private static string TypeOf(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => "OBJECT", JsonValueKind.Array => "ARRAY", JsonValueKind.String => "STRING", JsonValueKind.True or JsonValueKind.False => "BOOLEAN", JsonValueKind.Null => "NULL",
        _ => e.TryGetInt64(out _) ? "INTEGER" : e.TryGetUInt64(out _) ? "UNSIGNED INTEGER" : "DOUBLE"
    };

    private static int Depth(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => 1 + e.EnumerateArray().Select(Depth).DefaultIfEmpty(0).Max(),
        JsonValueKind.Object => 1 + e.EnumerateObject().Select(p => Depth(p.Value)).DefaultIfEmpty(0).Max(),
        _ => 1
    };

    private static string Pretty(JsonElement e)
    {
        var sb = new StringBuilder();
        Show(e, 0);
        return sb.ToString();

        void Show(JsonElement x, int depth)
        {
            var first = true;
            if (x.ValueKind == JsonValueKind.Object && x.EnumerateObject().Any())
            {
                sb.Append('{');
                foreach (var p in x.EnumerateObject()) { Line(ref first, depth); sb.Append(Quoted(p.Name)).Append(": "); Show(p.Value, depth + 1); }
                sb.Append('\n').Append(' ', depth * 2).Append('}');
            }
            else if (x.ValueKind == JsonValueKind.Array && x.GetArrayLength() > 0)
            {
                sb.Append('[');
                foreach (var i in x.EnumerateArray()) { Line(ref first, depth); Show(i, depth + 1); }
                sb.Append('\n').Append(' ', depth * 2).Append(']');
            }
            else sb.Append(x.GetRawText());
        }

        void Line(ref bool first, int depth)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('\n').Append(' ', depth * 2 + 2);
        }
    }

    private static bool Contains(JsonElement a, JsonElement b)
    {
        if (a.ValueKind == JsonValueKind.Array)
            return b.ValueKind == JsonValueKind.Array ? b.EnumerateArray().All(x => a.EnumerateArray().Any(y => Contains(y, x))) : a.EnumerateArray().Any(y => Contains(y, b));
        if (a.ValueKind == JsonValueKind.Object) return b.ValueKind == JsonValueKind.Object && b.EnumerateObject().All(p => a.TryGetProperty(p.Name, out var v) && Contains(v, p.Value));
        return Equal(a, b);
    }

    private static bool Overlaps(JsonElement a, JsonElement b)
    {
        if (a.ValueKind == JsonValueKind.Array && b.ValueKind == JsonValueKind.Array) return a.EnumerateArray().Any(x => b.EnumerateArray().Any(y => Equal(x, y)));
        if (a.ValueKind == JsonValueKind.Array) return a.EnumerateArray().Any(x => Equal(x, b));
        if (b.ValueKind == JsonValueKind.Array) return b.EnumerateArray().Any(x => Equal(x, a));
        if (a.ValueKind == JsonValueKind.Object && b.ValueKind == JsonValueKind.Object) return a.EnumerateObject().Any(p => b.TryGetProperty(p.Name, out var v) && Equal(v, p.Value));
        return Equal(a, b);
    }

    // The values that a path finds, with where they are
    private static void Places(JsonElement e, Step[] steps, int at, string path, Action<JsonElement, string> found)
    {
        if (at == steps.Length) { found(e, path); return; }
        var s = steps[at];
        if (s.Kind is Leg.Key or Leg.AnyKey or Leg.Deep && e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject()) if (s.Kind != Leg.Key || p.Name == s.Key) Places(p.Value, steps, s.Kind == Leg.Deep ? at : at + 1, $"{path}.{KeyOf(p.Name)}", found);
        if (s.Kind == Leg.Deep) Places(e, steps, at + 1, path, found);
        if (s.Kind is Leg.Key or Leg.AnyKey || e.ValueKind != JsonValueKind.Array) return;
        var n = e.GetArrayLength();
        for (var i = 0; i < n; i++)
            if (s.Kind is Leg.AnyItem or Leg.Deep || s.Kind == Leg.Item && i == Index(s.From, s.FromEnd, n) || s.Kind == Leg.Range && i >= Index(s.From, s.FromEnd, n) && i <= Index(s.To, s.ToEnd, n))
                Places(e[i], steps, s.Kind == Leg.Deep ? at : at + 1, $"{path}[{i}]", found);
    }

    private static SqlValue Written(JsonNode? n) => n == null ? SqlValue.Json("null") : Read(n.ToJsonString());

    // Whether a step into something that is no array finds the value itself
    private static bool IsItself(Step s) => s.Kind == Leg.Item && s.From == 0;

    private static readonly object Nowhere = new();

    private static JsonNode? Reach(JsonNode? n, Step[] steps) => Lead(n, steps) as JsonNode;

    // The value at a path: null for JSON's null, and Nowhere if there is none
    private static object? Lead(JsonNode? n, Step[] steps)
    {
        foreach (var s in steps)
        {
            if (s.Kind == Leg.Key)
            {
                if (n is not JsonObject o || !o.ContainsKey(s.Key)) return Nowhere;
                n = o[s.Key];
            }
            else if (n is JsonArray list)
            {
                var i = Index(s.From, s.FromEnd, list.Count);
                if (i < 0 || i >= list.Count) return Nowhere;
                n = list[i];
            }
            else if (!IsItself(s)) return Nowhere;
        }
        return n;
    }

    private static JsonNode? Changed(JsonNode? root, Step[] steps, JsonNode? value, string how)
    {
        // Steps into what is no array lead nowhere else
        while (steps.Length > 0 && IsItself(steps[^1]) && how != "ARRAY_INSERT" && Lead(root, steps[..^1]) is var up && up != Nowhere && up is not JsonArray) steps = steps[..^1];
        var there = Lead(root, steps);
        if (how == "ARRAY_APPEND")
        {
            if (there == Nowhere) return root;
            if (there is JsonArray all) { all.Add(value); return root; }
            return Put(new JsonArray((there as JsonNode)?.DeepClone(), value));
        }
        if (how == "ARRAY_INSERT")
        {
            if (steps.Length == 0 || steps[^1].Kind != Leg.Item) throw Err.Make("42000", "The path of JSON_ARRAY_INSERT must end with a place in an array.").As(3165);
            if (Lead(root, steps[..^1]) is JsonArray list) list.Insert(Math.Clamp(steps[^1].FromEnd ? list.Count - 1 - steps[^1].From : steps[^1].From, 0, list.Count), value);
            return root;
        }
        if (there != Nowhere) return how == "INSERT" ? root : Put(value);
        if (how == "REPLACE") return root;
        // A new member, or an item behind the last
        var parent = Lead(root, steps[..^1]);
        if (parent == Nowhere) return root;
        if (steps[^1].Kind == Leg.Key) { if (parent is JsonObject o) o[steps[^1].Key] = value; return root; }
        if (parent is JsonArray items) { if (steps[^1].FromEnd) items.Insert(0, value); else items.Add(value); return root; }
        steps = steps[..^1];
        return Put(steps.Length >= 0 && parent is JsonNode or null ? new JsonArray((parent as JsonNode)?.DeepClone(), value) : value);

        JsonNode? Put(JsonNode? made)
        {
            if (steps.Length == 0) return made;
            switch (Lead(root, steps[..^1]))
            {
                case JsonObject o: o[steps[^1].Key] = made; break;
                case JsonArray items: items[Index(steps[^1].From, steps[^1].FromEnd, items.Count)] = made; break;
            }
            return root;
        }
    }

    internal static JsonNode? Patched(JsonNode? a, JsonNode? b)
    {
        if (b is not JsonObject changes) return b;
        var result = a is JsonObject o ? (JsonObject)o.DeepClone() : [];
        foreach (var (k, v) in changes)
        {
            if (v == null) result.Remove(k);
            else result[k] = Patched(result[k], v)?.DeepClone();
        }
        return result;
    }

    private static JsonNode? Merged(JsonNode? a, JsonNode? b)
    {
        if (a is JsonObject x && b is JsonObject y)
        {
            var result = (JsonObject)x.DeepClone();
            foreach (var (k, v) in y) result[k] = result.ContainsKey(k) ? Merged(result[k], v)?.DeepClone() : v?.DeepClone();
            return result;
        }
        var all = new JsonArray();
        foreach (var n in new[] { a, b })
            if (n is JsonArray items) foreach (var i in items) all.Add(i?.DeepClone());
            else all.Add(n?.DeepClone());
        return all;
    }
}
