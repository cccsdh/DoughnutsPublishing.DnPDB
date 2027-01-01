using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>JSON as Oracle reads, writes and changes it.</summary>
internal static class OracleJson
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static readonly SqlType Text = new(SqlTypeCode.VarChar, 4000);

    // ---- Reading and writing

    private static DnpDbException NotJson() => Err.Make("22032", "JSON syntax error").As(40441);

    public static JsonDocument Parse(string s)
    {
        try { return JsonDocument.Parse(s); }
        catch (JsonException) { }
        try { return JsonDocument.Parse(Tidied(s), new JsonDocumentOptions { AllowTrailingCommas = true }); }
        catch (JsonException) { throw NotJson(); }
    }

    // Oracle also reads {name:'value'} and TRUE
    private static string Tidied(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        for (var i = 0; i < s.Length;)
        {
            var c = s[i];
            if (c is '"' or '\'')
            {
                var end = i + 1;
                while (end < s.Length && s[end] != c) end += s[end] == '\\' ? 2 : 1;
                if (end >= s.Length) throw NotJson();
                sb.Append('"').Append(c == '"' ? s[(i + 1)..end] : s[(i + 1)..end].Replace("\\'", "'").Replace("\"", "\\\"")).Append('"');
                i = end + 1;
            }
            else if (char.IsLetter(c) || c is '_' or '$')
            {
                var start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                var word = s[start..i];
                var next = i;
                while (next < s.Length && char.IsWhiteSpace(s[next])) next++;
                if (next < s.Length && s[next] == ':') sb.Append('"').Append(word).Append('"');
                else sb.Append(word.ToLowerInvariant() is var known && known is "true" or "false" or "null" ? known : throw NotJson());
            }
            else { sb.Append(c); i++; }
        }
        return sb.ToString();
    }

    public static bool Is(string s, string item, bool strict, bool unique)
    {
        try
        {
            using var d = strict ? JsonDocument.Parse(s) : Parse(s);
            var kind = d.RootElement.ValueKind;
            if (unique && !Unique(d.RootElement)) return false;
            return item switch
            {
                "OBJECT" => kind == JsonValueKind.Object, "ARRAY" => kind == JsonValueKind.Array,
                "SCALAR" => kind is not (JsonValueKind.Object or JsonValueKind.Array), "DISALLOW" => kind is JsonValueKind.Object or JsonValueKind.Array, _ => true
            };
        }
        catch (JsonException) { return false; }
        catch (DnpDbException) { return false; }

        static bool Unique(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => e.EnumerateObject().Select(p => p.Name).Distinct().Count() == e.EnumerateObject().Count() && e.EnumerateObject().All(p => Unique(p.Value)),
            JsonValueKind.Array => e.EnumerateArray().All(Unique),
            _ => true
        };
    }

    /// <summary>Without blanks. A value of type JSON also has no zeros at the end of a number.</summary>
    private static string Written(JsonElement e, bool stored = false)
    {
        var sb = new StringBuilder();
        Write(e, sb, stored, -1);
        return sb.ToString();
    }

    // The depth is less than 0 if all stands on one line
    private static void Write(JsonElement e, StringBuilder sb, bool stored, int depth)
    {
        var (open, close) = e.ValueKind == JsonValueKind.Object ? ('{', '}') : ('[', ']');
        var next = depth < 0 ? -1 : depth + 1;
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
            {
                sb.Append(open);
                var first = true;
                foreach (var p in e.EnumerateObject())
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Line(next);
                    sb.Append(Quoted(p.Name)).Append(depth < 0 ? ":" : " :");
                    if (depth >= 0) { if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Line(next); else sb.Append(' '); }
                    Write(p.Value, sb, stored, next);
                }
                Line(depth);
                sb.Append(close);
                break;
            }
            case JsonValueKind.Array:
            {
                sb.Append(open);
                var first = true;
                foreach (var x in e.EnumerateArray())
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Line(next);
                    Write(x, sb, stored, next);
                }
                Line(depth);
                sb.Append(close);
                break;
            }
            case JsonValueKind.String: sb.Append(Quoted(e.GetString()!)); break;
            case JsonValueKind.Number: sb.Append(stored && e.TryGetDecimal(out var d) ? OracleText.Strip(d).ToString(Inv) : e.GetRawText()); break;
            default: sb.Append(e.GetRawText()); break;
        }

        void Line(int n) { if (n >= 0) sb.Append('\n').Append(' ', n * 2); }
    }

    private static string Pretty(JsonElement e)
    {
        var sb = new StringBuilder();
        Write(e, sb, false, 0);
        return sb.ToString();
    }

    private static string Quoted(string s) => "\"" + JsonEncodedText.Encode(s, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";

    /// <summary>A text as a value of type JSON.</summary>
    public static SqlValue Read(string s)
    {
        using var d = Parse(s);
        return SqlValue.Json(Written(d.RootElement, true));
    }

    /// <summary>A value of SQL as JSON.</summary>
    private static string Of(in SqlValue v, SqlType type) => v.Kind switch
    {
        Kind.Null => "null",
        Kind.Json => v.AsString,
        Kind.Boolean => v.IsTrue ? "true" : "false",
        Kind.Integer or Kind.Decimal => v.AsDecimal.ToString(Inv),
        Kind.Double => ((decimal)v.AsDouble).ToString(Inv),
        Kind.Binary => $"\"{System.Convert.ToHexString(v.AsBytes)}\"",
        Kind.Timestamp when OracleText.IsDate(type) => $"\"{new DateTime(v.Bits):yyyy-MM-dd'T'HH:mm:ss}\"",
        Kind.Timestamp => $"\"{new DateTime(v.Bits):yyyy-MM-dd'T'HH:mm:ss.ffffff}\"",
        Kind.TimestampTz => $"\"{new DateTime(v.LocalTicks):yyyy-MM-dd'T'HH:mm:ss.ffffff}{(v.OffsetMinutes == 0 ? "Z" : Convert.Offset(v.OffsetMinutes))}\"",
        Kind.IntervalDT => $"\"{System.Xml.XmlConvert.ToString(new TimeSpan(v.Bits))}\"",
        Kind.IntervalYM => $"\"{(v.Bits < 0 ? "-" : "")}P{(Math.Abs(v.Bits) / 12 is > 0 and var y ? $"{y}Y" : "")}{(Math.Abs(v.Bits) % 12 is var m && (m > 0 || v.Bits == 0) ? $"{m}M" : "")}\"",
        _ => Quoted(v.AsString)
    };

    /// <summary>A single value of JSON as a type of SQL. NULL stands for what cannot be converted.</summary>
    private static SqlValue Scalar(JsonElement e, SqlType type, bool truncate = false)
    {
        if (e.ValueKind == JsonValueKind.Null) return SqlValue.Null;
        if (type.Code == SqlTypeCode.Json) return SqlValue.Json(Written(e, true));
        if (e.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return type.Code == SqlTypeCode.Boolean ? SqlValue.Bool(e.ValueKind == JsonValueKind.True) : type.IsString ? SqlValue.Str(e.GetRawText())
                : throw Err.Make("22018", "The JSON value cannot be converted.").As(40799);
        var text = e.ValueKind == JsonValueKind.String ? e.GetString()! : e.TryGetDecimal(out var d) ? OracleText.Text(d) is var t && t.StartsWith('.') ? "0" + t : t.Replace("-.", "-0.") : e.GetRawText();
        if (type.IsString)
        {
            if (type.Length >= 0 && type.Code != SqlTypeCode.Clob && OracleText.LengthOf(text, type) > type.Length)
                text = truncate ? text[..type.Length] : throw Err.Make("22001", $"The value found by the JSON path exceeds the maximum ({type.Length}).").As(61723);
            return SqlValue.Str(text);
        }
        if (type.IsNumber) return OracleText.Number(text) is var n && type.IsFloat ? SqlValue.Dbl(n.AsDouble) : OracleText.Fit(n.AsDecimal, type);
        if (type.Code == SqlTypeCode.Boolean) return OracleText.Boolean(text);
        if (type.IsDateTime)
        {
            if (!DateTimeOffset.TryParse(text, Inv, DateTimeStyles.AssumeUniversal, out var moment)) throw Err.Make("22007", "literal does not match format string").As(1861);
            if (type.Code == SqlTypeCode.TimestampTz) return SqlValue.TimestampTz(moment.UtcTicks, (int)moment.Offset.TotalMinutes);
            // A DATE has a time only if it asks for it; Oracle keeps it with the ISO format
            var ticks = moment.Ticks;
            return SqlValue.Timestamp(OracleText.IsDate(type) ? ticks - ticks % TimeSpan.TicksPerDay : ticks);
        }
        return Convert.Cast(SqlValue.Str(text), type);
    }

    /// <summary>A value of type JSON where another type is asked for: a string loses its quotes.</summary>
    public static SqlValue Plain(in SqlValue v, SqlType type)
    {
        using var d = Parse(v.AsString);
        if (d.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            return type.IsString ? SqlValue.Str(v.AsString) : throw Err.Make("22018", "A JSON object or array is no single value.").As(40799);
        return Scalar(d.RootElement, type);
    }

    // ---- Paths

    private static JsonPath PathOf(string path)
    {
        try { return JsonPath.Oracle(path); }
        catch (DnpDbException ex) when (ex.SqlState is "42601" or "0A000") { throw Err.Make("42601", $"JSON path expression syntax error ('{path}')").As(path.TrimStart().StartsWith('$') ? 40442 : 40597); }
    }

    private static List<JsonElement> Find(JsonElement e, string path) => PathOf(path).Find(e);

    /// <summary>What alias.column.name.name gives. Out of a text, single values lose their quotes.</summary>
    public static X Dotted(X column, string tail)
    {
        var path = "$" + tail;
        PathOf(path);
        var method = tail.EndsWith("()") ? tail[(tail.LastIndexOf('.') + 1)..^2] : null;
        var type = method switch
        {
            null => column.Type.Code == SqlTypeCode.Json ? SqlType.Json : Text,
            "string" or "stringOnly" or "upper" or "lower" or "type" => Text,
            "date" => SqlType.OracleDate, "timestamp" => new SqlType(SqlTypeCode.Timestamp, -1, 6), "boolean" or "booleanOnly" => SqlType.Boolean, "double" => SqlType.Double, _ => SqlType.Number
        };
        return new XCall($"JSON {path}", type, [column], (_, v) =>
        {
            using var d = Parse(v[0].AsString);
            var found = Find(d.RootElement, path);
            if (found.Count == 0) return SqlValue.Null;
            if (found.Count > 1) return method != null ? SqlValue.Null : type.Code == SqlTypeCode.Json ? SqlValue.Json(Wrapped(found)) : SqlValue.Str(Wrapped(found));
            if (type.Code == SqlTypeCode.Json) return SqlValue.Json(Written(found[0], true));
            if (found[0].ValueKind is JsonValueKind.Object or JsonValueKind.Array) return type.IsString ? SqlValue.Str(Written(found[0])) : SqlValue.Null;
            try { return Scalar(found[0], type); }
            catch (DnpDbException ex) when (ex.SqlState.StartsWith("22")) { return SqlValue.Null; }
        });
    }

    private static string Wrapped(List<JsonElement> found) => $"[{string.Join(',', found.Select(f => Written(f)))}]";

    // PASSING x AS "v": $v is the value in the path
    private static string Passed(string path, List<string>? names, SqlValue[] v, X[] a, int from)
    {
        if (names == null) return path;
        return Regex.Replace(path, "\"[^\"]*\"|\\$([A-Za-z_]\\w*)", m =>
            !m.Groups[1].Success ? m.Value : names.IndexOf(m.Groups[1].Value) is >= 0 and var i ? Of(v[from + i], a[from + i].Type) : throw Err.Make("42601", $"The JSON path has no value for {m.Value}.").As(40594));
    }

    // ---- Functions

    /// <summary>Whether an argument is JSON already, and not a text to put in quotes.</summary>
    private static bool Gives(Expr e, X x) => x.Type.Code == SqlTypeCode.Json
        || e is FunctionExpr { Name: "JSON_OBJECT" or "JSON_ARRAY" or "JSON_QUERY" or "JSON_ARRAYAGG" or "JSON_OBJECTAGG" or "JSON_TRANSFORM" or "JSON_MERGEPATCH" or "JSON_SCALAR" or "JSON" or "FORMAT JSON" };

    public static X Embedded(Expr e, X x)
    {
        if (x.Type.Code == SqlTypeCode.Json) return x;
        var (json, type) = (Gives(e, x), x.Type);
        return new XCall(json ? "FORMAT JSON" : "JSON VALUE", SqlType.Json, [x], (_, v) => v[0].IsNull ? v[0] : SqlValue.Json(json ? v[0].AsString : Of(v[0], type)));
    }

    private static X Input(Binder b, X x) => x.Type.Code == SqlTypeCode.Json || x.Type.IsNull ? x : x.Type.IsBinary
        ? new XCall("UTF8", SqlType.VarChar, [x], (_, v) => SqlValue.Str(Encoding.UTF8.GetString(v[0].AsBytes))) : b.ToText(x);

    /// <summary>JSON as the type that RETURNING asks for.</summary>
    public static SqlValue Result(string json, SqlType type)
    {
        if (type.Code == SqlTypeCode.Json) return SqlValue.Json(json);
        if (type.IsBinary) return SqlValue.Bytes(Encoding.UTF8.GetBytes(json));
        if (type.Length >= 0 && type.Code != SqlTypeCode.Clob && OracleText.LengthOf(json, type) > type.Length)
            throw Err.Make("22001", $"output value too large (maximum: {type.Length})").As(40478);
        return SqlValue.Str(json);
    }

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        var options = f.Options;
        var returning = Option("RETURNING") as SqlType;
        var name = f.Name;
        var text = options == null ? name : $"{name} {string.Join(' ', options.Select(o => $"{o.Key}={(o.Value is System.Collections.IEnumerable and not string ? string.Join(',', ((System.Collections.IEnumerable)o.Value).Cast<object>()) : o.Value)}"))}";
        switch (name)
        {
            case "FORMAT JSON": return Embedded(f, b.ToText(a[0]));
            case "JSON": return a[0].Type.Code == SqlTypeCode.Json ? a[0] : new XCall(text, SqlType.Json, [Input(b, a[0])], (_, v) => Read(v[0].AsString));
            case "JSON_SCALAR": return a[0].Type.Code == SqlTypeCode.Json ? a[0] : new XCall(text, SqlType.Json, [a[0]], (_, v) => SqlValue.Json(Of(v[0], a[0].Type)));
            case "JSON_OBJECT" or "JSON_ARRAY":
            {
                var isObject = name == "JSON_OBJECT";
                var absent = Option("NULLS") is "ABSENT" || !isObject && Option("NULLS") is not "NULL";
                var unique = Option("UNIQUE") is true;
                var type = returning ?? Text;
                var args = a.Select((x, i) => isObject && i % 2 == 0 ? b.ToText(x) : Embedded(f.Args[i], x)).ToArray();
                return new XCall(text, type, args, (_, v) =>
                {
                    var sb = new StringBuilder(isObject ? "{" : "[");
                    var keys = unique ? new HashSet<string>() : null;
                    for (var i = isObject ? 1 : 0; i < v.Length; i += isObject ? 2 : 1)
                    {
                        if (absent && v[i].IsNull) continue;
                        if (sb.Length > 1) sb.Append(',');
                        if (isObject)
                        {
                            var key = v[i - 1].IsNull ? throw Err.Make("22004", "The name of a JSON member cannot be NULL.").As(40458) : v[i - 1].AsString;
                            if (keys?.Add(key) == false) throw Err.Make("22030", $"duplicate key names '{key}' in JSON object").As(40473);
                            sb.Append(Quoted(key)).Append(':');
                        }
                        sb.Append(v[i].IsNull ? "null" : v[i].AsString);
                    }
                    return Result(sb.Append(isObject ? '}' : ']').ToString(), type);
                }, strict: false);
            }
            case "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS": return Searched(b, f, a, returning, text);
            case "JSON_EQUAL":
                return new XCall(text, SqlType.Boolean, [Input(b, a[0]), Input(b, a[1])], (_, v) =>
                {
                    using var x = Parse(v[0].AsString);
                    using var y = Parse(v[1].AsString);
                    return SqlValue.Bool(JsonElement.DeepEquals(x.RootElement, y.RootElement));
                });
            case "JSON_SERIALIZE":
            {
                var pretty = Option("PRETTY") is true;
                return new XCall(text, returning ?? Text, [Input(b, a[0])], (_, v) =>
                {
                    using var d = Parse(v[0].AsString);
                    return Result(pretty ? Pretty(d.RootElement) : Written(d.RootElement), returning ?? Text);
                });
            }
            case "JSON_MERGEPATCH":
            {
                var pretty = Option("PRETTY") is true;
                var type = returning ?? (a[0].Type.Code == SqlTypeCode.Json ? SqlType.Json : Text);
                return new XCall(text, type, [Input(b, a[0]), Input(b, a[1])], (_, v) => Shown(MySqlJson.Patched(Node(v[0]), Node(v[1])), type, pretty));
            }
            case "JSON_TRANSFORM":
            {
                var steps = (List<(string How, string Path, int Value, Dictionary<string, string> On)>)Option("STEPS")!;
                var type = returning ?? (a[0].Type.Code == SqlTypeCode.Json ? SqlType.Json : Text);
                var args = a.Select((x, i) => i == 0 ? Input(b, x) : Embedded(f.Args[i], x)).ToArray();
                return new XCall($"{text} {string.Join(' ', steps.Select(s => $"{s.How} {s.Path} {s.Value}"))}", type, args, (_, v) =>
                {
                    if (v[0].IsNull) return v[0];
                    var root = Node(v[0]);
                    var kept = steps.FindAll(s => s.How == "KEEP");
                    if (kept.Count > 0) root = Kept(root, kept.ConvertAll(k => Legs(k.Path)));
                    foreach (var s in steps)
                        if (s.How != "KEEP") root = Changed(root, s.How, Legs(s.Path), s.Value < 0 ? null : v[s.Value].IsNull ? null : JsonNode.Parse(v[s.Value].AsString), s.On);
                    return Shown(root, type, Option("PRETTY") is true);
                }, strict: false);
            }
            case "JSON_DATAGUIDE" or "XMLELEMENT" or "XMLAGG" or "XMLTYPE" or "XMLFOREST" or "XMLSERIALIZE" or "EXTRACTVALUE" or "XMLQUERY" or "XMLCONCAT" or "COLLECT" or "DUMP": throw Err.Unsupported(name, f.Pos);
        }
        return null;

        object? Option(string key) => options?.GetValueOrDefault(key);
    }

    private static JsonNode? Node(in SqlValue v)
    {
        using var d = Parse(v.AsString);
        return JsonNode.Parse(Written(d.RootElement));
    }

    private static SqlValue Shown(JsonNode? n, SqlType type, bool pretty)
    {
        using var d = JsonDocument.Parse(n?.ToJsonString() ?? "null");
        return Result(pretty ? Pretty(d.RootElement) : Written(d.RootElement, type.Code == SqlTypeCode.Json), type);
    }

    private static X Searched(Binder b, FunctionExpr f, X[] a, SqlType? returning, string text)
    {
        var options = f.Options!;
        var name = f.Name;
        var type = name == "JSON_EXISTS" ? SqlType.Boolean : returning ?? (name == "JSON_QUERY" && a[0].Type.Code == SqlTypeCode.Json ? SqlType.Json : Text);
        a[0] = Input(b, a[0]);
        a[1] = b.ToText(a[1]);
        if (a[1] is XConst { Value: { IsNull: false } known }) PathOf(options.ContainsKey("PASSING") ? Regex.Replace(known.AsString, "\"[^\"]*\"|\\$[A-Za-z_]\\w*", m => m.Value[0] == '"' ? m.Value : "0") : known.AsString);
        object? onEmpty = options.GetValueOrDefault("EMPTY"), onError = options.GetValueOrDefault("ERROR");
        foreach (var choice in new[] { onEmpty, onError })
            if (choice is int i)
            {
                if (name == "JSON_VALUE" && a[i].Type is { IsNull: false } given && type.IsString != given.IsString && !type.IsDateTime) throw Err.Make("42804", "default value not matching type defined in RETURNING clause", f.Pos).As(40452);
                a[i] = b.ToOra(a[i], type, false);
            }
        var passing = options.GetValueOrDefault("PASSING") as List<string>;
        var wrapper = options.GetValueOrDefault("WRAPPER") as string;
        var (pretty, truncate) = (options.GetValueOrDefault("PRETTY") is true, options.GetValueOrDefault("TRUNCATE") is true);
        var from = passing == null ? 0 : (int)options["PASSED"]!;
        return new XCall(text, type, a, (_, v) =>
        {
            if (v[0].IsNull || v[1].IsNull) return name == "JSON_EXISTS" && v[0].IsNull ? SqlValue.False : SqlValue.Null;
            var path = Passed(v[1].AsString, passing, v, a, from);
            PathOf(path);
            var empty = false;
            try
            {
                using var d = Parse(v[0].AsString);
                var found = Find(d.RootElement, path);
                if (name == "JSON_EXISTS") return SqlValue.Bool(found.Count > 0);
                if (found.Count == 0)
                {
                    empty = true;
                    throw Err.Make("22035", $"JSON path '{path}' evaluated to no value.").As(40462);
                }
                if (name == "JSON_VALUE")
                {
                    if (found.Count > 1) throw Err.Make("22034", $"JSON query '{path}' evaluated to multiple values.").As(40470);
                    if (found[0].ValueKind is JsonValueKind.Object or JsonValueKind.Array) throw Err.Make("2203F", $"JSON path '{path}' evaluated to non-scalar value.").As(40456);
                    return Scalar(found[0], type, truncate);
                }
                var wrap = wrapper == "WITH" || wrapper == "CONDITIONAL" && found.Count > 1;
                if (!wrap && found.Count > 1) throw Err.Make("22034", $"JSON query '{path}' evaluated to multiple values.").As(40480);
                if (!wrap && !pretty) return Result(Written(found[0]), type);
                using var whole = JsonDocument.Parse(wrap ? Wrapped(found) : found[0].GetRawText());
                return Result(pretty ? Pretty(whole.RootElement) : Written(whole.RootElement), type);
            }
            catch (DnpDbException ex) when (ex.SqlState.StartsWith("22"))
            {
                // Without ON EMPTY, nothing is an error like others
                var choice = empty && onEmpty != null ? onEmpty : onError;
                return choice switch
                {
                    "ERROR" => throw Err.Make(ex.SqlState, ex.Message).As(ex.Number),
                    int i => v[i],
                    "TRUE" => SqlValue.True, "FALSE" => SqlValue.False,
                    "{}" or "[]" => Result((string)choice, type),
                    _ => name == "JSON_EXISTS" ? SqlValue.False : SqlValue.Null
                };
            }
        }, strict: false);
    }

    // ---- JSON_TRANSFORM

    // A step is a name, a place, or -1 for all
    private static object[] Legs(string path)
    {
        var legs = new List<object>();
        var m = Regex.Match(path.Trim(), "^\\$(?:\\s*(?:\\.\\s*(?:\"(?<n>[^\"]*)\"|(?<n>[\\w$]+))|\\[\\s*(?<i>\\d+|\\*|last)\\s*\\]))*$");
        if (!m.Success) throw Err.Unsupported($"The path '{path}' in JSON_TRANSFORM");
        foreach (var (at, leg) in m.Groups["n"].Captures.Select(c => (c.Index, (object)c.Value)).Concat(m.Groups["i"].Captures.Select(c => (c.Index, (object)(c.Value switch { "*" => -1, "last" => -2, var n => int.Parse(n) })))).OrderBy(x => x.Item1))
            legs.Add(leg);
        return [.. legs];
    }

    private static JsonNode? Kept(JsonNode? n, List<object[]> paths, int depth = 0)
    {
        if (paths.Exists(p => p.Length == depth)) return n?.DeepClone();
        if (n is JsonObject o)
        {
            var result = new JsonObject();
            foreach (var (k, v) in o)
                if (paths.FindAll(p => p[depth] is string s && s == k) is { Count: > 0 } below) result[k] = Kept(v, below, depth + 1);
            return result;
        }
        return n is JsonArray a ? new JsonArray([.. a.Select(x => Kept(x, paths.FindAll(p => p[depth] is int), depth + 1))]) : null;
    }

    private static JsonNode? Changed(JsonNode? root, string how, object[] legs, JsonNode? value, Dictionary<string, string> on)
    {
        if (legs.Length == 0) return how is "SET" or "REPLACE" ? value : throw Err.Unsupported($"{how} '$' in JSON_TRANSFORM");
        Walk(root, 0);
        return root;

        void Walk(JsonNode? n, int depth)
        {
            var last = depth == legs.Length - 1;
            if (n is JsonArray array)
            {
                if (legs[depth] is string) { foreach (var x in array.ToList()) Walk(x, depth); return; }
                var at = (int)legs[depth];
                var places = at == -1 ? Enumerable.Range(0, array.Count).Reverse().ToList() : [at == -2 ? array.Count - 1 : at];
                foreach (var i in places)
                {
                    if (!last) { if (i < array.Count) Walk(array[i], depth + 1); continue; }
                    Apply(i < array.Count && i >= 0, () => array[i], v => { if (i < array.Count) array[i] = v; else { while (array.Count < i) array.Add(null); array.Add(v); } }, () => array.RemoveAt(i), v => array.Insert(Math.Min(i, array.Count), v), _ => { });
                }
                return;
            }
            if (n is not JsonObject o || legs[depth] is not string name) { if (last) Missing(); return; }
            if (!last)
            {
                if (o.ContainsKey(name)) Walk(o[name], depth + 1);
                else Missing();
                return;
            }
            Apply(o.ContainsKey(name), () => o[name], v => o[name] = v, () => o.Remove(name), v => o[name] = v, to =>
            {
                // The name goes to the end
                var v = o[name];
                o.Remove(name);
                o[to] = v;
            });
        }

        void Missing() { if (on.GetValueOrDefault("MISSING") == "ERROR") throw Err.Make("22035", "missing value in JSON_TRANSFORM").As(40762); }

        void Apply(bool there, Func<JsonNode?> get, Action<JsonNode?> set, Action remove, Action<JsonNode?> insert, Action<string> rename)
        {
            if (value == null && how is not ("REMOVE" or "RENAME") && on.GetValueOrDefault("NULL") is { } nulls)
            {
                if (nulls == "IGNORE") return;
                if (nulls == "ERROR") throw Err.Make("22004", "NULL value in JSON_TRANSFORM").As(40764);
                if (nulls == "REMOVE") { if (there) remove(); return; }
            }
            switch (how)
            {
                case "SET":
                    if (there && on.GetValueOrDefault("EXISTING") is { } existing) { if (existing == "IGNORE") return; if (existing == "ERROR") throw Exists(); if (existing == "REMOVE") { remove(); return; } }
                    if (!there && on.GetValueOrDefault("MISSING") is "IGNORE" or "ERROR") { Missing(); return; }
                    set(value?.DeepClone());
                    break;
                case "REPLACE":
                    if (there) set(value?.DeepClone());
                    else if (on.GetValueOrDefault("MISSING") == "CREATE") set(value?.DeepClone());
                    else Missing();
                    break;
                case "INSERT":
                    if (there && get()?.Parent is not JsonArray)
                    {
                        if (on.GetValueOrDefault("EXISTING") is "IGNORE") return;
                        if (on.GetValueOrDefault("EXISTING") is not "REPLACE") throw Exists();
                        set(value?.DeepClone());
                    }
                    else insert(value?.DeepClone());
                    break;
                case "REMOVE": if (there) remove(); else Missing(); break;
                case "RENAME": if (there) rename(value!.GetValue<string>()); else Missing(); break;
                case "APPEND" or "PREPEND":
                {
                    if (!there) { if (on.GetValueOrDefault("MISSING") == "CREATE") set(new JsonArray(value?.DeepClone())); else Missing(); return; }
                    var items = get() as JsonArray;
                    if (items == null) set(items = new JsonArray(get()?.DeepClone()));
                    if (how == "APPEND") items.Add(value?.DeepClone());
                    else items.Insert(0, value?.DeepClone());
                    break;
                }
                default: throw Err.Internal(how);
            }

            static DnpDbException Exists() => Err.Make("22030", "value already exists in JSON_TRANSFORM").As(40763);
        }
    }

    // ---- JSON_TABLE

    public static Col[] Columns(List<JsonColumn> list) => [.. list.SelectMany(c => c.Nested != null ? Columns(c.Nested) : [new Col(c.Name, c.Type ?? SqlType.Number)])];

    public static IEnumerable<SqlValue[]> Rows(Ctx c, SqlValue v, string path, List<JsonColumn> columns, bool fails)
    {
        if (v.IsNull) yield break;
        JsonDocument? d = null;
        try { d = Parse(v.AsString); }
        catch (DnpDbException) when (!fails) { }
        if (d == null) yield break;
        using (d) foreach (var row in Of(d.RootElement, path, columns, Columns(columns).Length)) yield return row;

        List<SqlValue[]> Of(JsonElement e, string at, List<JsonColumn> list, int width)
        {
            var rows = new List<SqlValue[]>();
            var number = 0;
            foreach (var one in Find(e, at))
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
                foreach (var (start, values) in below)
                {
                    var full = (SqlValue[])row.Clone();
                    values.CopyTo(full, start);
                    rows.Add(full);
                }
            }
            return rows;
        }

        SqlValue Cell(JsonElement e, JsonColumn x, SqlType type)
        {
            var found = Find(e, x.Path);
            if (x.Exists) return type.IsNumber ? SqlValue.Int(found.Count > 0 ? 1 : 0) : type.Code == SqlTypeCode.Boolean ? SqlValue.Bool(found.Count > 0) : SqlValue.Str(found.Count > 0 ? "true" : "false");
            if (found.Count == 0) return Otherwise(x.Empty.Fails || x.Empty.Text != null ? x.Empty : x.Error, () => Err.Make("22035", $"JSON path '{x.Path}' evaluated to no value.").As(40462));
            try
            {
                if (x.Format || type.Code == SqlTypeCode.Json)
                    return found.Count > 1 && x.Wrapper is not ("WITH" or "CONDITIONAL") ? throw Err.Make("22034", $"JSON query '{x.Path}' evaluated to multiple values.").As(40480)
                        : Result(x.Wrapper == "WITH" || found.Count > 1 ? Wrapped(found) : Written(found[0]), type);
                if (found.Count > 1) throw Err.Make("22034", $"JSON query '{x.Path}' evaluated to multiple values.").As(40470);
                if (found[0].ValueKind is JsonValueKind.Object or JsonValueKind.Array) throw Err.Make("2203F", $"JSON path '{x.Path}' evaluated to non-scalar value.").As(40456);
                return Scalar(found[0], type);
            }
            catch (DnpDbException ex) when (ex.SqlState.StartsWith("22")) { return Otherwise(x.Error, () => ex); }

            SqlValue Otherwise((bool Fails, string? Text) choice, Func<DnpDbException> error) => choice.Fails || fails && choice.Text == null ? throw error()
                : choice.Text == null ? SqlValue.Null : type.IsNumber ? OracleText.Number(choice.Text) : type.IsString ? SqlValue.Str(choice.Text) : Convert.Cast(SqlValue.Str(choice.Text), type);
        }
    }
}

/// <summary>JSON_ARRAYAGG and JSON_OBJECTAGG, whose arguments are JSON already.</summary>
internal sealed class OracleJsonOf(bool isObject, bool absent, SqlType type) : Accumulator
{
    private StringBuilder? _sb;

    public override void Add(SqlValue[] v)
    {
        var value = v[isObject ? 1 : 0];
        _sb ??= new StringBuilder(isObject ? "{" : "[");
        if (value.IsNull && absent) return;
        if (_sb.Length > 1) _sb.Append(',');
        if (isObject) _sb.Append(v[0].IsNull ? throw Err.Make("22004", "The name of a JSON member cannot be NULL.").As(40458) : v[0].AsString).Append(':');
        _sb.Append(value.IsNull ? "null" : value.AsString);
    }

    public override SqlValue Result() => _sb == null ? SqlValue.Null : OracleJson.Result(_sb + (isObject ? "}" : "]"), type);
}
