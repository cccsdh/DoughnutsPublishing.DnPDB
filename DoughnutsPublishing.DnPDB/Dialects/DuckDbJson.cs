using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The JSON functions of DuckDB.</summary>
internal static partial class DuckDbJson
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static JsonDocument Open(string s)
    {
        try { return JsonDocument.Parse(Numbered(s), Loose); }
        catch (JsonException ex) { throw Err.Make("22032", "Invalid Input Error: " + (Fault(s) ?? ex.Message)); }
    }

    public static bool IsValid(string s)
    {
        try { using (JsonDocument.Parse(Numbered(s), Loose)) return true; }
        catch (JsonException) { return false; }
    }

    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, MaxDepth = 1000 };

    // NaN and Infinity, in any case, are numbers to DuckDB and nothing to .NET. So they are read as numbers that nobody writes, whose digits say which word it was.
    private static readonly string[] Words = ["nan", "inf", "infinity"];

    [GeneratedRegex("\"(?:\\\\.|[^\"\\\\])*\"?|(?<![A-Za-z0-9_.])(?:nan|infinity|inf)(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Unusual();

    [GeneratedRegex("8\\.80713([0-9]{4})e99999")]
    private static partial Regex Marks();

    private static string Numbered(string s) => s.AsSpan().IndexOfAny("nNiI") < 0 || !s.Contains("nan", StringComparison.OrdinalIgnoreCase) && !s.Contains("inf", StringComparison.OrdinalIgnoreCase) ? s
        : Unusual().Replace(s, m => m.Value[0] == '"' ? m.Value : $"8.80713{Array.IndexOf(Words, m.Value.ToLowerInvariant()) * 256 + m.Value.Select((c, i) => char.IsAsciiLetterUpper(c) ? 1 << i : 0).Sum():0000}e99999");

    /// <summary>The text of a part of a document, as it was written.</summary>
    public static string Raw(JsonElement e) => e.GetRawText() is var s && !s.Contains("e99999") ? s : Marks().Replace(s, m =>
        int.Parse(m.Groups[1].ValueSpan, Inv) is var n && n / 256 < Words.Length ? string.Concat(Words[n / 256].Select((c, i) => (n % 256 >> i & 1) == 1 ? char.ToUpperInvariant(c) : c)) : m.Value);

    /// <summary>What is wrong with a text, and where, in the words of DuckDB; NULL if it is a document.</summary>
    public static string? Fault(string s)
    {
        if (IsValid(s)) return null;
        var i = 0;
        var why = Value() ?? (Blank() < s.Length ? "unexpected content after document" : "unexpected character");
        return $"Malformed JSON at byte {Encoding.UTF8.GetByteCount(s.AsSpan(0, Math.Min(i, s.Length)))} of input: {why}.  Input: \"{s}\"";

        int Blank() { while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\r') i++; return i; }

        string? Value()
        {
            if (Blank() == s.Length) return s.Trim().Length == 0 ? "input length is 0" : "unexpected end of data";
            switch (s[i])
            {
                case '{' or '[':
                {
                    var (named, close) = s[i] == '{' ? (true, '}') : (false, ']');
                    i++;
                    while (true)
                    {
                        if (Blank() == s.Length) return "unexpected end of data";
                        if (s[i] == close) { i++; return null; }
                        if (named)
                        {
                            if (s[i] != '"') return "unexpected character";
                            if (Quoted() is { } bad) return bad;
                            if (Blank() == s.Length) return "unexpected end of data";
                            if (s[i++] != ':') { i--; return "unexpected character"; }
                        }
                        if (Value() is { } inner) return inner;
                        if (Blank() == s.Length) return "unexpected end of data";
                        if (s[i] == ',') i++;
                        else if (s[i] != close) return "unexpected character";
                    }
                }
                case '"': return Quoted();
                case '-' or >= '0' and <= '9':
                {
                    var from = i;
                    while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] is '-' or '+' or '.' or 'e' or 'E')) i++;
                    if (IsValid(s[from..i])) return null;
                    i = from + 1;
                    return "invalid number";
                }
                default:
                    foreach (var word in new[] { "true", "false", "null" }) if (string.CompareOrdinal(s, i, word, 0, word.Length) == 0) { i += word.Length; return null; }
                    foreach (var word in new[] { "infinity", "inf", "nan" }) if (string.Compare(s, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0) { i += word.Length; return null; }
                    if (new[] { "true", "false", "null" }.Any(w => w.StartsWith(s[i..], StringComparison.Ordinal)) || new[] { "infinity", "nan" }.Any(w => w.StartsWith(s[i..], StringComparison.OrdinalIgnoreCase))) { i = s.Length; return "unexpected end of data"; }
                    return s[i] is 't' or 'f' or 'n' ? "invalid literal" : "unexpected character";
            }
        }

        string? Quoted()
        {
            for (i++; i < s.Length; i++)
                if (s[i] == '"') { i++; return null; }
                else if (s[i] < ' ') return "unexpected control character in string";
                else if (s[i] == '\\' && (++i == s.Length || !"\"\\/bfnrtu".Contains(s[i]))) return i == s.Length ? "unexpected end of data" : "invalid escaped sequence in string";
            return "unexpected end of data";
        }
    }

    /// <summary>The text without blanks.</summary>
    public static string Compact(JsonElement e)
    {
        var sb = new StringBuilder();
        Write(e);
        return sb.ToString();

        void Write(JsonElement x)
        {
            var first = true;
            switch (x.ValueKind)
            {
                case JsonValueKind.Object:
                    sb.Append('{');
                    foreach (var p in x.EnumerateObject()) { if (!first) sb.Append(','); first = false; sb.Append(DuckDbText.Quote(p.Name)).Append(':'); Write(p.Value); }
                    sb.Append('}');
                    break;
                case JsonValueKind.Array:
                    sb.Append('[');
                    foreach (var i in x.EnumerateArray()) { if (!first) sb.Append(','); first = false; Write(i); }
                    sb.Append(']');
                    break;
                case JsonValueKind.String: sb.Append(DuckDbText.Quote(x.GetString()!)); break;
                default: sb.Append(Raw(x)); break;
            }
        }
    }

    public static string TypeOf(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => "OBJECT", JsonValueKind.Array => "ARRAY", JsonValueKind.String => "VARCHAR", JsonValueKind.True or JsonValueKind.False => "BOOLEAN", JsonValueKind.Null or JsonValueKind.Undefined => "NULL",
        _ => e.GetRawText() is var n && n.AsSpan().IndexOfAny('.', 'e', 'E') >= 0 ? "DOUBLE" : n[0] == '-' ? e.TryGetInt64(out _) ? "BIGINT" : "DOUBLE" : e.TryGetUInt64(out _) ? "UBIGINT" : "DOUBLE"
    };

    /// <summary>The value of a key, of which the first counts.</summary>
    public static JsonElement? Member(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out _)) return null;
        foreach (var p in e.EnumerateObject()) if (p.NameEquals(name)) return p.Value;
        return null;
    }

    // ---- Paths

    /// <summary>A key, a place, or with neither all of them; Deep looks at every depth.</summary>
    private readonly record struct Step(string? Key, int? Index, bool Any, bool Deep, bool FromEnd = false);

    private static List<Step> PathOf(string path)
    {
        var steps = new List<Step>();
        if (path.StartsWith('/'))
        {
            foreach (var part in path[1..].Split('/'))
            {
                var key = part.Replace("~1", "/").Replace("~0", "~");
                steps.Add(new Step(key, int.TryParse(key, NumberStyles.None, Inv, out var n) ? n : null, false, false));
            }
            return path.Length == 1 ? [] : steps;
        }
        if (!path.StartsWith('$')) return [new Step(path, null, false, false)];
        for (var i = 1; i < path.Length;)
        {
            var deep = false;
            if (path[i] == '.')
            {
                i++;
                if (i < path.Length && path[i] == '.') { deep = true; i++; }
                if (i == path.Length) throw Bad(i - 1);
                if (path[i] == '*') { steps.Add(new Step(null, null, true, deep)); i++; continue; }
                if (path[i] == '"')
                {
                    var end = path.IndexOf('"', i + 1);
                    if (end < 0) throw Bad(i);
                    steps.Add(new Step(path[(i + 1)..end], null, false, deep));
                    i = end + 1;
                    continue;
                }
                if (!deep || path[i] != '[')
                {
                    var from = i;
                    while (i < path.Length && path[i] is not ('.' or '[')) i++;
                    if (i == from) throw Bad(i - 1);
                    steps.Add(new Step(path[from..i], null, false, deep));
                    continue;
                }
            }
            if (path[i] != '[') throw Bad(i);
            var close = path.IndexOf(']', i);
            if (close < 0) throw Bad(i);
            var inside = path[(i + 1)..close];
            if (inside == "*") steps.Add(new Step(null, -1, true, deep));
            else if (inside.StartsWith("#-") && int.TryParse(inside[2..], NumberStyles.None, Inv, out var back)) steps.Add(new Step(null, back, false, deep, true));
            else if (inside.StartsWith('-') && int.TryParse(inside[1..], NumberStyles.None, Inv, out back)) steps.Add(new Step(null, back, false, deep, true));
            else if (inside == "#") steps.Add(new Step(null, 0, false, deep, true));
            else if (int.TryParse(inside, NumberStyles.None, Inv, out var n)) steps.Add(new Step(null, n, false, deep));
            else throw Bad(i);
            i = close + 1;
        }
        return steps;

        DnpDbException Bad(int at) => Err.Make("2203F", $"Binder Error: JSON path error near '{path[at..]}'");
    }

    /// <summary>Whether a path can find several values.</summary>
    public static bool IsMany(string path) => path.StartsWith('$') && PathOf(path).Exists(s => s.Any || s.Deep);

    public static IEnumerable<JsonElement> Find(JsonElement e, SqlValue path)
    {
        if (path.Kind == Kind.String) return Walk(e, PathOf(path.AsString), 0);
        var n = path.Bits;
        return Walk(e, [new Step(null, (int)Math.Abs(n), false, false, n < 0)], 0);
    }

    private static IEnumerable<JsonElement> Walk(JsonElement e, List<Step> steps, int at)
    {
        if (at == steps.Count) { yield return e; yield break; }
        var s = steps[at];
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (s.Any) { if (s.Index == null) foreach (var p in e.EnumerateObject()) foreach (var x in Walk(p.Value, steps, at + 1)) yield return x; }
            else if (s.Key != null && Member(e, s.Key) is { } found) foreach (var x in Walk(found, steps, at + 1)) yield return x;
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            if (s.Any) { if (s.Index != null) foreach (var i in e.EnumerateArray()) foreach (var x in Walk(i, steps, at + 1)) yield return x; }
            else if (s.Index is { } n)
            {
                if (s.FromEnd) n = e.GetArrayLength() - n;
                if (n >= 0 && n < e.GetArrayLength()) foreach (var x in Walk(e[n], steps, at + 1)) yield return x;
            }
        }
        if (!s.Deep) yield break;
        var inner = e.ValueKind == JsonValueKind.Object ? e.EnumerateObject().Select(p => p.Value) : e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();
        foreach (var k in inner) foreach (var x in Walk(k, steps, at)) yield return x;
    }

    // ---- What a function makes of a value

    public static SqlValue AsJson(JsonElement e) => SqlValue.Json(Compact(e));
    /// <summary>A string without its quotes, and NULL for null.</summary>
    public static SqlValue AsText(JsonElement e) => e.ValueKind switch { JsonValueKind.Null => SqlValue.Null, JsonValueKind.String => SqlValue.Str(e.GetString()!), _ => SqlValue.Str(Compact(e)) };

    /// <summary>The functions that look at a document or at what a path finds in it, with the type of what they give.</summary>
    public static (SqlType Type, Func<JsonElement, SqlValue> Of, bool NeedsPath)? Reader(string name) => name switch
    {
        "->" or "JSON_EXTRACT" or "JSON_EXTRACT_PATH" => (SqlType.Json, AsJson, true),
        "->>" or "JSON_EXTRACT_STRING" or "JSON_EXTRACT_PATH_TEXT" => (SqlType.VarChar, AsText, true),
        "JSON_VALUE" => (SqlType.VarChar, e => e.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? SqlValue.Null : AsText(e), true),
        "JSON_EXISTS" => (SqlType.Boolean, _ => SqlValue.True, true),
        "JSON_TYPE" => (SqlType.VarChar, e => SqlValue.Str(TypeOf(e)), false),
        "JSON_ARRAY_LENGTH" => (DuckDbText.Ubigint, e => SqlValue.Int(e.ValueKind == JsonValueKind.Array ? e.GetArrayLength() : 0), false),
        "JSON_KEYS" => (SqlType.ArrayOf(SqlType.VarChar), e => SqlValue.Array(e.ValueKind == JsonValueKind.Object ? [.. e.EnumerateObject().Select(p => SqlValue.Str(p.Name))] : []), false),
        _ => null
    };

    public static X Read(Binder b, string name, (SqlType Type, Func<JsonElement, SqlValue> Of, bool NeedsPath) reader, X[] a)
    {
        var (type, of, _) = reader;
        a[0] = b.ToDuck(a[0], SqlType.VarChar);
        if (a.Length == 1) return Binder.FoldedDuck(new XCall(name, type, a, (_, v) => { using var d = Open(v[0].AsString); return of(d.RootElement); }));
        var none = name == "JSON_EXISTS" ? SqlValue.False : SqlValue.Null;
        if (a[1].Type.Code == SqlTypeCode.Array)
        {
            a[1] = b.ToDuck(a[1], SqlType.ArrayOf(SqlType.VarChar));
            return Binder.FoldedDuck(new XCall(name, SqlType.ArrayOf(type), a, (_, v) =>
            {
                using var d = Open(v[0].AsString);
                return SqlValue.Array(Array.ConvertAll(v[1].AsArray, p => p.IsNull ? SqlValue.Null : First(d.RootElement, p)));
            }));
        }
        a[1] = b.ToDuck(a[1], a[1].Type.IsInteger ? SqlType.BigInt : SqlType.VarChar);
        if (a[1] is XConst { Value: { Kind: Kind.String } path } && IsMany(path.AsString))
            return Binder.FoldedDuck(new XCall(name, SqlType.ArrayOf(type), a, (_, v) => { using var d = Open(v[0].AsString); return SqlValue.Array([.. Find(d.RootElement, path).Select(of)]); }));
        return Binder.FoldedDuck(new XCall(name, type, a, (_, v) => { using var d = Open(v[0].AsString); return First(d.RootElement, v[1]); }));

        SqlValue First(JsonElement e, in SqlValue path)
        {
            foreach (var x in Find(e, path)) return of(x);
            return none;
        }
    }

    // ---- Others

    /// <summary>The types of a document: {"a":"UBIGINT"}.</summary>
    public static string Structure(JsonElement e) => Text(Shape(e));

    private static object Shape(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().GroupBy(p => p.Name).Select(g => (g.Key, Shape(g.First().Value))).ToList(),
        JsonValueKind.Array => new[] { e.EnumerateArray().Select(Shape).Aggregate((object)"NULL", Merge) },
        _ => TypeOf(e)
    };

    private static object Merge(object a, object b)
    {
        if (a is "NULL") return b;
        if (b is "NULL") return a;
        if (a is string x && b is string y) return x == y ? x : IsNumber(x) && IsNumber(y) ? x == "DOUBLE" || y == "DOUBLE" ? "DOUBLE" : "HUGEINT" : "JSON";
        if (a is object[] l && b is object[] r) return new[] { Merge(l[0], r[0]) };
        if (a is not List<(string, object)> f || b is not List<(string, object)> g) return "JSON";
        var all = new List<(string Key, object Value)>(f);
        foreach (var (key, value) in g)
        {
            var at = all.FindIndex(i => i.Key == key);
            if (at < 0) all.Add((key, value));
            else all[at] = (key, Merge(all[at].Value, value));
        }
        return all;

        static bool IsNumber(string s) => s is "UBIGINT" or "BIGINT" or "HUGEINT" or "DOUBLE";
    }

    private static string Text(object shape) => shape switch
    {
        string s => $"\"{s}\"", object[] l => $"[{Text(l[0])}]",
        List<(string, object)> { Count: 0 } => "\"JSON\"",
        _ => "{" + string.Join(",", ((List<(string Key, object Value)>)shape).Select(p => DuckDbText.Quote(p.Key) + ":" + Text(p.Value))) + "}"
    };

    public static string StructureOf(IEnumerable<string> documents)
    {
        object all = "NULL";
        foreach (var s in documents) { using var d = Open(s); all = Merge(all, Shape(d.RootElement)); }
        return Text(all);
    }

    /// <summary>The type that a structure such as {"a":"INTEGER","b":["VARCHAR"]} describes.</summary>
    public static SqlType TypeFrom(JsonElement e, Func<string, SqlType> read) => e.ValueKind switch
    {
        JsonValueKind.Object => DuckDbText.StructOf(e.EnumerateObject().Select(p => new Col(p.Name, TypeFrom(p.Value, read)))),
        JsonValueKind.Array when e.GetArrayLength() == 1 => SqlType.ArrayOf(TypeFrom(e[0], read)),
        JsonValueKind.String => read(e.GetString()!),
        _ => throw Err.Make("22023", "Binder Error: invalid JSON structure")
    };

    public static bool Contains(JsonElement a, JsonElement b)
    {
        if (Within(a, b)) return true;
        return a.ValueKind switch
        {
            JsonValueKind.Object => a.EnumerateObject().Any(p => Contains(p.Value, b)), JsonValueKind.Array => a.EnumerateArray().Any(x => Contains(x, b)), _ => false
        };
    }

    private static bool Within(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        switch (a.ValueKind)
        {
            case JsonValueKind.Object: return b.EnumerateObject().All(p => Member(a, p.Name) is { } x && Within(x, p.Value));
            case JsonValueKind.Array: return b.EnumerateArray().All(x => a.EnumerateArray().Any(y => Within(y, x)));
            case JsonValueKind.String: return a.GetString() == b.GetString();
            case JsonValueKind.Number: return Raw(a) == Raw(b) || a.GetDouble() == b.GetDouble() && TypeOf(a) == TypeOf(b);
            default: return true;
        }
    }

    public static string Pretty(JsonElement e)
    {
        var sb = new StringBuilder();
        Write(e, 0);
        return sb.ToString();

        void Write(JsonElement x, int depth)
        {
            var items = x.ValueKind == JsonValueKind.Object ? x.EnumerateObject().Select(p => (DuckDbText.Quote(p.Name) + ": ", p.Value)).ToList() : x.ValueKind == JsonValueKind.Array ? x.EnumerateArray().Select(i => ("", i)).ToList() : null;
            if (items == null) { sb.Append(Compact(x)); return; }
            var (open, close) = x.ValueKind == JsonValueKind.Object ? ('{', '}') : ('[', ']');
            sb.Append(open);
            for (var i = 0; i < items.Count; i++)
            {
                sb.Append(i == 0 ? "\n" : ",\n").Append(' ', (depth + 1) * 4).Append(items[i].Item1);
                Write(items[i].Item2, depth + 1);
            }
            if (items.Count > 0) sb.Append('\n').Append(' ', depth * 4);
            sb.Append(close);
        }
    }

    /// <summary>The second document put over the first; null takes away.</summary>
    public static string Merged(string a, string b)
    {
        return Text(Over(JsonNode.Parse(a), JsonNode.Parse(b)));

        static JsonNode? Over(JsonNode? x, JsonNode? y)
        {
            if (y is not JsonObject patch) return y?.DeepClone();
            var result = x is JsonObject o ? (JsonObject)o.DeepClone() : [];
            foreach (var (key, value) in patch)
            {
                if (value == null) { result.Remove(key); continue; }
                result[key] = Over(result[key], value);
            }
            return result;
        }

        static string Text(JsonNode? n) { using var d = JsonDocument.Parse(n?.ToJsonString() ?? "null"); return Compact(d.RootElement); }
    }

    // ---- Rows

    public static readonly Col[] Cols =
    [
        new("key", SqlType.VarChar), new("value", SqlType.Json), new("type", SqlType.VarChar), new("atom", SqlType.Json), new("id", DuckDbText.Ubigint), new("parent", DuckDbText.Ubigint), new("fullkey", SqlType.VarChar), new("path", SqlType.VarChar)
    ];

    /// <summary>json_each and json_tree. The numbers are those of the values in the document, where keys count too.</summary>
    public static IEnumerable<SqlValue[]> Rows(string json, string? path, bool tree)
    {
        using var d = Open(json);
        var root = d.RootElement;
        var start = 0;
        if (path != null)
        {
            var found = Find(root, SqlValue.Str(path)).ToList();
            if (found.Count == 0) return [];
            start = Before(root, found[0]);
            root = found[0];
        }
        var rows = new List<SqlValue[]>();
        var top = path is { } p && p.StartsWith('$') ? p : path == null ? "$" : "$." + path;
        if (tree || root.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) Add(null, root, start, null, top, top);
        else Inside(root, start, top, false);
        return rows;

        // How many values and keys come before one
        static int Before(JsonElement all, JsonElement one)
        {
            var n = 0;
            return Find(all) ? n : 0;

            bool Find(JsonElement e)
            {
                if (System.Runtime.CompilerServices.Unsafe.AreSame(ref Start(e), ref Start(one))) return true;
                n++;
                if (e.ValueKind == JsonValueKind.Object) { foreach (var p in e.EnumerateObject()) { n++; if (Find(p.Value)) return true; } }
                else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) if (Find(x)) return true;
                return false;
            }

            static ref byte Start(JsonElement e) => ref System.Runtime.InteropServices.MemoryMarshal.GetReference(System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(e));
        }

        void Add(string? key, JsonElement e, int id, int? parent, string full, string where)
        {
            var nested = e.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
            rows.Add([key == null ? SqlValue.Null : SqlValue.Str(key), AsJson(e), SqlValue.Str(TypeOf(e)), nested ? SqlValue.Null : AsJson(e), SqlValue.Int(id), parent == null ? SqlValue.Null : SqlValue.Int(parent.Value), SqlValue.Str(full), SqlValue.Str(where)]);
            if (tree && nested) Inside(e, id, full, true);
        }

        void Inside(JsonElement e, int id, string at, bool known)
        {
            var next = id + 1;
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var x in e.EnumerateObject())
                {
                    next++;
                    Add(x.Name, x.Value, next, known ? id : null, at + (x.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? "." + x.Name : $".\"{x.Name}\""), at);
                    next += Size(x.Value);
                }
            else
            {
                var n = 0;
                foreach (var x in e.EnumerateArray())
                {
                    Add(n.ToString(Inv), x, next, known ? id : null, $"{at}[{n}]", at);
                    next += Size(x);
                    n++;
                }
            }
        }

        static int Size(JsonElement e) => e.ValueKind switch { JsonValueKind.Object => 1 + e.EnumerateObject().Sum(p => 1 + Size(p.Value)), JsonValueKind.Array => 1 + e.EnumerateArray().Sum(Size), _ => 1 };
    }
}
