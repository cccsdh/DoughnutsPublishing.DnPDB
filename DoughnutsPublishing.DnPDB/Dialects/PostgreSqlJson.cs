using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>json, which keeps its text, and jsonb, which is kept in one normal form: keys in order, each once, with blanks after : and ,.</summary>
internal static class PostgreSqlJson
{
    private static readonly JsonDocumentOptions Deep = new() { MaxDepth = 512 };

    private static JsonDocument Parse(string s)
    {
        try { return JsonDocument.Parse(s, Deep); }
        catch (JsonException) { throw Err.Make("22P02", $"'{(s.Length <= 60 ? s : s[..60] + "...")}' is not valid JSON."); }
    }

    public static SqlValue Read(string s, bool normal)
    {
        using var d = Parse(s);
        return SqlValue.Json(normal ? Normal(d.RootElement) : s);
    }

    public static string Normal(JsonElement e)
    {
        var sb = new StringBuilder();
        Write(e, sb);
        return sb.ToString();
    }

    private static void Write(JsonElement e, StringBuilder sb)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                // The last of equal keys counts
                var members = new Dictionary<string, JsonElement>();
                foreach (var p in e.EnumerateObject()) members[p.Name] = p.Value;
                sb.Append('{');
                var first = true;
                foreach (var name in Sorted(members.Keys))
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    Quote(name, sb);
                    sb.Append(": ");
                    Write(members[name], sb);
                }
                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                var n = 0;
                foreach (var x in e.EnumerateArray())
                {
                    if (n++ > 0) sb.Append(", ");
                    Write(x, sb);
                }
                sb.Append(']');
                break;
            case JsonValueKind.String: Quote(e.GetString()!, sb); break;
            case JsonValueKind.Number: sb.Append(Number(e.GetRawText())); break;
            default: sb.Append(e.GetRawText()); break;
        }
    }

    // jsonb sorts keys by length first
    private static IEnumerable<string> Sorted(IEnumerable<string> keys) => keys.OrderBy(Encoding.UTF8.GetByteCount).ThenBy(k => k, StringComparer.Ordinal);

    // Numbers are numeric, which has no exponent
    private static string Number(string raw) => raw.AsSpan().IndexOfAny('e', 'E') < 0 ? raw == "-0" ? "0" : raw
        : decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d.ToString(CultureInfo.InvariantCulture) : raw;

    public static void Quote(string s, StringBuilder sb)
    {
        sb.Append('"');
        foreach (var c in s)
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case < ' ': sb.Append($"\\u{(int)c:x4}"); break;
                default: sb.Append(c); break;
            }
        sb.Append('"');
    }

    public static string Quoted(string s)
    {
        var sb = new StringBuilder();
        Quote(s, sb);
        return sb.ToString();
    }

    /// <summary>jsonb as another type; only what is a number becomes one.</summary>
    public static SqlValue Scalar(string json, SqlType to, TimeZoneInfo? zone)
    {
        using var d = Parse(json);
        var e = d.RootElement;
        if (e.ValueKind == JsonValueKind.Null) return SqlValue.Null;
        if (to.Code == SqlTypeCode.Boolean && e.ValueKind is JsonValueKind.True or JsonValueKind.False && to.Code == SqlTypeCode.Boolean) return SqlValue.Bool(e.ValueKind == JsonValueKind.True);
        if (to.IsNumber && e.ValueKind == JsonValueKind.Number) return PostgreSqlText.Cast(PostgreSqlText.Read(e.GetRawText(), SqlType.Numeric, zone), SqlType.Numeric, to, zone);
        throw Err.Make("22023", $"A jsonb {TypeOf(e)} cannot be converted to {PostgreSqlText.NameOf(to)}.");
    }

    public static string TypeOf(JsonElement e) => e.ValueKind switch { JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string", JsonValueKind.Number => "number", JsonValueKind.Null => "null", _ => "boolean" };

    // ---- What a value is as JSON

    public static void Append(StringBuilder sb, in SqlValue v, SqlType type, TimeZoneInfo? zone, bool normal)
    {
        switch (v.Kind)
        {
            case Kind.Null: sb.Append("null"); break;
            case Kind.Boolean: sb.Append(v.IsTrue ? "true" : "false"); break;
            case Kind.Integer or Kind.Decimal: sb.Append(PostgreSqlText.Write(v, SqlType.Numeric, zone)); break;
            case Kind.Double when double.IsFinite(v.AsDouble): sb.Append(PostgreSqlText.Write(v, type, zone)); break;
            case Kind.Json:
                if (!normal || type.Variant == Variant.Jsonb) { sb.Append(v.AsString); break; }
                using (var d = Parse(v.AsString)) Write(d.RootElement, sb);
                break;
            case Kind.Timestamp: Quote(PostgreSqlText.Write(v, type, zone).Replace(' ', 'T'), sb); break;
            case Kind.TimestampTz: Quote(PostgreSqlText.Write(v, type, zone).Replace(' ', 'T') is var t && t[^3] is '+' or '-' ? t + ":00" : t, sb); break;
            case Kind.Array when type.Variant == Variant.Row: Record(sb, v.AsArray, type.Fields!, zone, normal); break;
            case Kind.Array:
                sb.Append('[');
                for (var i = 0; i < v.AsArray.Length; i++)
                {
                    if (i > 0) sb.Append(normal ? ", " : ",");
                    Append(sb, v.AsArray[i], type.Element!, zone, normal);
                }
                sb.Append(']');
                break;
            default: Quote(PostgreSqlText.Write(v, type, zone), sb); break;
        }
    }

    public static void Record(StringBuilder sb, SqlValue[] row, Col[] cols, TimeZoneInfo? zone, bool normal)
    {
        sb.Append('{');
        var order = Enumerable.Range(0, cols.Length);
        if (normal) order = [.. Sorted(cols.Select(c => c.Name).Distinct()).Select(n => Array.FindLastIndex(cols, c => c.Name == n))];
        var first = true;
        foreach (var i in order)
        {
            if (!first) sb.Append(normal ? ", " : ",");
            first = false;
            Quote(cols[i].Name, sb);
            sb.Append(normal ? ": " : ":");
            Append(sb, row[i], cols[i].Type, zone, normal);
        }
        sb.Append('}');
    }

    public static SqlValue Of(in SqlValue v, SqlType type, TimeZoneInfo? zone, bool normal)
    {
        var sb = new StringBuilder();
        Append(sb, v, type, zone, normal);
        return SqlValue.Json(sb.ToString());
    }

    // ---- Reading parts

    private static SqlValue Part(JsonElement e, bool text)
    {
        if (!text) return SqlValue.Json(e.GetRawText());
        return e.ValueKind switch { JsonValueKind.Null => SqlValue.Null, JsonValueKind.String => SqlValue.Str(e.GetString()!), _ => SqlValue.Str(e.GetRawText()) };
    }

    private static JsonElement? Step(JsonElement e, string key, bool numeric)
    {
        if (e.ValueKind == JsonValueKind.Object && !numeric)
        {
            JsonElement? found = null;
            foreach (var p in e.EnumerateObject()) if (p.NameEquals(key)) found = p.Value;
            return found;
        }
        if (e.ValueKind != JsonValueKind.Array || !int.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) return null;
        var n = e.GetArrayLength();
        if (i < 0) i += n;
        return i >= 0 && i < n ? e[i] : null;
    }

    public static SqlValue Get(in SqlValue json, in SqlValue key, bool text)
    {
        using var d = Parse(json.AsString);
        var found = key.Kind == Kind.Integer ? Step(d.RootElement, key.Bits.ToString(CultureInfo.InvariantCulture), true) : d.RootElement.ValueKind == JsonValueKind.Object ? Step(d.RootElement, key.AsString, false) : null;
        return found is { } e ? Part(e, text) : SqlValue.Null;
    }

    public static SqlValue GetPath(in SqlValue json, SqlValue[] path, bool text)
    {
        using var d = Parse(json.AsString);
        var e = d.RootElement;
        foreach (var p in path)
        {
            if (p.IsNull || Step(e, p.AsString, false) is not { } next) return SqlValue.Null;
            e = next;
        }
        return Part(e, text);
    }

    public static JsonDocument Open(in SqlValue json) => Parse(json.AsString);
    public static SqlValue Element(JsonElement e, bool text) => Part(e, text);

    // ---- Comparing

    public static bool Contains(in SqlValue a, in SqlValue b)
    {
        using JsonDocument x = Parse(a.AsString), y = Parse(b.AsString);
        // An array contains a single value too
        if (x.RootElement.ValueKind == JsonValueKind.Array && y.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)) return x.RootElement.EnumerateArray().Any(e => Equal(e, y.RootElement));
        return Contains(x.RootElement, y.RootElement);
    }

    private static bool Contains(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        return a.ValueKind switch
        {
            JsonValueKind.Object => b.EnumerateObject().All(p => a.TryGetProperty(p.Name, out var v) && Contains(v, p.Value)),
            JsonValueKind.Array => b.EnumerateArray().All(x => a.EnumerateArray().Any(y => Contains(y, x))),
            _ => Equal(a, b)
        };
    }

    private static bool Equal(JsonElement a, JsonElement b) => a.ValueKind == b.ValueKind && a.ValueKind switch
    {
        JsonValueKind.Number => a.GetRawText() == b.GetRawText() || a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y) && x == y,
        JsonValueKind.String => a.GetString() == b.GetString(),
        JsonValueKind.Object or JsonValueKind.Array => Normal(a) == Normal(b),
        _ => true
    };

    public static bool Has(in SqlValue json, string key)
    {
        using var d = Parse(json.AsString);
        return d.RootElement.ValueKind switch
        {
            JsonValueKind.Object => d.RootElement.TryGetProperty(key, out _),
            JsonValueKind.Array => d.RootElement.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && e.GetString() == key),
            JsonValueKind.String => d.RootElement.GetString() == key,
            _ => false
        };
    }

    // ---- Changing jsonb

    private static JsonNode? Node(string s) => JsonNode.Parse(s, null, Deep);
    private static SqlValue Value(JsonNode? n)
    {
        if (n == null) return SqlValue.Json("null");
        using var d = Parse(n.ToJsonString());
        return SqlValue.Json(Normal(d.RootElement));
    }

    public static SqlValue Join(in SqlValue a, in SqlValue b)
    {
        JsonNode? x = Node(a.AsString), y = Node(b.AsString);
        if (x is JsonObject o && y is JsonObject p)
        {
            foreach (var (k, v) in p) o[k] = v?.DeepClone();
            return Value(o);
        }
        var all = new JsonArray();
        foreach (var n in new[] { x, y })
            if (n is JsonArray items) foreach (var i in items) all.Add(i?.DeepClone());
            else all.Add(n?.DeepClone());
        return Value(all);
    }

    public static SqlValue Without(in SqlValue json, in SqlValue key)
    {
        var n = Node(json.AsString);
        if (n is not (JsonObject or JsonArray)) throw Err.Make("22023", "Nothing can be removed from a single value.");
        if (key.Kind == Kind.Integer)
        {
            if (n is not JsonArray a) throw Err.Make("22023", "Only an array has items by number.");
            var i = (int)(key.Bits < 0 ? key.Bits + a.Count : key.Bits);
            if (i >= 0 && i < a.Count) a.RemoveAt(i);
            return Value(a);
        }
        foreach (var k in key.Kind == Kind.Array ? key.AsArray : [key])
        {
            if (k.IsNull) continue;
            if (n is JsonObject o) o.Remove(k.AsString);
            else if (n is JsonArray a)
                for (var i = a.Count - 1; i >= 0; i--)
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var s) && s == k.AsString) a.RemoveAt(i);
        }
        return Value(n);
    }

    public static SqlValue WithoutPath(in SqlValue json, SqlValue[] path)
    {
        var n = Node(json.AsString);
        var at = n;
        for (var i = 0; i < path.Length; i++)
        {
            var key = path[i].AsString;
            var last = i == path.Length - 1;
            if (at is JsonObject o) { if (last) o.Remove(key); else at = o[key]; }
            else if (at is JsonArray a)
            {
                var k = Index(a, key, i);
                if (k < 0 || k >= a.Count) break;
                if (last) a.RemoveAt(k); else at = a[k];
            }
            else break;
        }
        return Value(n);
    }

    private static int Index(JsonArray a, string key, int position)
    {
        if (!int.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) throw Err.Make("22P02", $"The path element at position {position + 1} is not a whole number: '{key}'.");
        return i < 0 ? i + a.Count : i;
    }

    /// <summary>jsonb_set and jsonb_insert.</summary>
    public static SqlValue Set(in SqlValue json, SqlValue[] path, in SqlValue value, bool create, bool insert, bool after)
    {
        var n = Node(json.AsString);
        if (n is not (JsonObject or JsonArray)) throw Err.Make("22023", "A path cannot be set in a single value.");
        if (path.Length == 0) return json;
        var at = n;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i].IsNull) throw Err.Make("22004", $"The path element at position {i + 1} is NULL.");
            var key = path[i].AsString;
            var last = i == path.Length - 1;
            switch (at)
            {
                case JsonObject o:
                    if (!last) { if (!o.ContainsKey(key)) return json; at = o[key]; continue; }
                    if (insert && o.ContainsKey(key)) throw Err.Make("22023", "The key exists already. Use jsonb_set to replace its value.");
                    if (create || insert || o.ContainsKey(key)) o[key] = Node(value.AsString);
                    break;
                case JsonArray a:
                    var k = Index(a, key, i);
                    if (!last) { if (k < 0 || k >= a.Count) return json; at = a[k]; continue; }
                    if (insert) a.Insert(Math.Clamp(after ? k + 1 : k, 0, a.Count), Node(value.AsString));
                    else if (k >= 0 && k < a.Count) a[k] = Node(value.AsString);
                    else if (create) a.Insert(k < 0 ? 0 : a.Count, Node(value.AsString));
                    break;
                default: return json;
            }
        }
        return Value(n);
    }

    public static string WithoutNulls(JsonElement e, bool normal)
    {
        var sb = new StringBuilder();
        Strip(e);
        return sb.ToString();

        void Strip(JsonElement x)
        {
            var first = true;
            switch (x.ValueKind)
            {
                case JsonValueKind.Object:
                    sb.Append('{');
                    foreach (var p in x.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.Null) continue;
                        if (!first) sb.Append(normal ? ", " : ",");
                        first = false;
                        Quote(p.Name, sb);
                        sb.Append(normal ? ": " : ":");
                        Strip(p.Value);
                    }
                    sb.Append('}');
                    break;
                case JsonValueKind.Array:
                    sb.Append('[');
                    foreach (var i in x.EnumerateArray())
                    {
                        if (!first) sb.Append(normal ? ", " : ",");
                        first = false;
                        Strip(i);
                    }
                    sb.Append(']');
                    break;
                default: sb.Append(x.GetRawText()); break;
            }
        }
    }

    public static string Pretty(JsonElement e)
    {
        var sb = new StringBuilder();
        Show(e, 0);
        return sb.ToString();

        void Show(JsonElement x, int depth)
        {
            var first = true;
            switch (x.ValueKind)
            {
                case JsonValueKind.Object:
                    sb.Append('{');
                    foreach (var p in x.EnumerateObject()) { Line(depth + 1); Quote(p.Name, sb); sb.Append(": "); Show(p.Value, depth + 1); }
                    Close('}');
                    break;
                case JsonValueKind.Array:
                    sb.Append('[');
                    foreach (var i in x.EnumerateArray()) { Line(depth + 1); Show(i, depth + 1); }
                    Close(']');
                    break;
                default: sb.Append(x.GetRawText()); break;
            }

            void Line(int d)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('\n').Append(' ', d * 4);
            }
            void Close(char c) { sb.Append('\n').Append(' ', depth * 4).Append(c); }
        }
    }
}
