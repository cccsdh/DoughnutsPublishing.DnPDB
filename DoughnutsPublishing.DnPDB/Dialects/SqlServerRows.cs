using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions of SQL Server that give rows, and rows as JSON or XML.</summary>
internal static class SqlServerRows
{
    public static (Col[], Func<SqlValue[], IEnumerable<SqlValue[]>>) Of(Binder b, FunctionTable f, X[] a)
    {
        switch (f.Name)
        {
            case "STRING_SPLIT":
            {
                Need(2, 3);
                a[0] = b.Assigned(a[0], SqlServerTypes.NVarChar);
                a[1] = b.Assigned(a[1], SqlServerTypes.NVarChar);
                Col value = new("value", a[0].Type), ordinal = new("ordinal", SqlType.BigInt);
                var numbered = a.Length > 2 && a[2] is XConst { Value: { IsNull: false, Bits: 1 } };
                return (numbered ? [value, ordinal] : [value], v =>
                {
                    if (v[0].IsNull) return [];
                    if (v[1].IsNull || v[1].AsString.Length != 1) throw Err.Make("22023", "The separator of STRING_SPLIT must be one character.");
                    return v[0].AsString.Split(v[1].AsString[0]).Select((s, i) => numbered ? new[] { SqlValue.Str(s), SqlValue.Int(i + 1) } : [SqlValue.Str(s)]);
                });
            }
            case "GENERATE_SERIES":
            {
                Need(2, 3);
                a = b.Unify(a, f.Pos, out var type);
                if (!type.IsNumber || type.IsFloat) throw Err.Make("42804", $"GENERATE_SERIES takes numbers, not {type}.", f.Pos);
                return ([new Col("value", type)], v => Series(v, type));
            }
            default:
            {
                Need(1, 2);
                a[0] = b.Assigned(a[0], SqlServerTypes.NVarChar);
                if (f.With == null)
                    return ([new Col("key", SqlServerTypes.NVarChar with { Length = 4000 }), new Col("value", SqlServerTypes.NVarChar), new Col("type", new SqlType(SqlTypeCode.TinyInt) { Variant = Variant.Byte })], Members);
                var with = f.With;
                return ([.. with.Select(w => new Col(w.Name, w.Type))], v => Records(v, with));
            }
        }

        void Need(int min, int max) { if (a.Length < min || a.Length > max) throw Err.Make("42883", $"{f.Name} takes {min} to {max} arguments, not {a.Length}.", f.Pos); }
    }

    private static IEnumerable<SqlValue[]> Series(SqlValue[] v, SqlType type)
    {
        if (Array.Exists(v, x => x.IsNull)) yield break;
        decimal from = v[0].AsDecimal, to = v[1].AsDecimal, step = v.Length > 2 ? v[2].AsDecimal : from <= to ? 1 : -1;
        if (step == 0) throw Err.Make("22023", "The step of GENERATE_SERIES cannot be 0.");
        for (var n = from; step > 0 ? n <= to : n >= to; n += step) yield return [Convert.Cast(SqlValue.Dec(n), type)];
    }

    // ---- Reading JSON

    /// <summary>The element at a path such as $.a.b[0]; null when there is none and the path does not start with strict.</summary>
    public static JsonElement? Find(JsonElement root, string path, out bool strict)
    {
        var at = root;
        strict = false;
        foreach (var step in Steps(path, out strict))
        {
            if (step is string name ? at.ValueKind == JsonValueKind.Object && at.TryGetProperty(name, out var next) : at.ValueKind == JsonValueKind.Array && (int)step < at.GetArrayLength() && at[(int)step] is var element && (next = element).ValueKind != JsonValueKind.Undefined) { at = next; continue; }
            return strict ? throw Err.Make("22035", $"The JSON path '{path}' found nothing.") : null;
        }
        return at;
    }

    /// <summary>The names and numbers of a path.</summary>
    public static List<object> Steps(string path, out bool strict)
    {
        var s = path.Trim();
        strict = s.StartsWith("strict ", StringComparison.OrdinalIgnoreCase);
        if (strict || s.StartsWith("lax ", StringComparison.OrdinalIgnoreCase)) s = s[(strict ? 7 : 4)..].TrimStart();
        var steps = new List<object>();
        if (s.Length == 0 || s[0] != '$') throw Bad();
        for (var i = 1; i < s.Length;)
        {
            if (s[i] == '.')
            {
                i++;
                if (i < s.Length && s[i] == '"')
                {
                    var end = s.IndexOf('"', i + 1);
                    if (end < 0) throw Bad();
                    steps.Add(s[(i + 1)..end]);
                    i = end + 1;
                    continue;
                }
                var start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                if (i == start) throw Bad();
                steps.Add(s[start..i]);
            }
            else if (s[i] == '[' && s.IndexOf(']', i) is var close and > 0 && int.TryParse(s.AsSpan(i + 1, close - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                steps.Add(n);
                i = close + 1;
            }
            else throw Bad();
        }
        return steps;

        DnpDbException Bad() => Err.Make("42601", $"'{path}' is not a valid JSON path. A path looks like '$.name[0]'.");
    }

    public static JsonDocument Parse(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { throw Err.Make("22032", $"The text is not JSON: '{(text.Length > 40 ? text[..40] + "..." : text)}'."); }
    }

    /// <summary>A scalar as text; null for JSON's null.</summary>
    public static string? Text(JsonElement e) => e.ValueKind switch { JsonValueKind.Null => null, JsonValueKind.String => e.GetString(), JsonValueKind.True => "true", JsonValueKind.False => "false", _ => e.GetRawText() };

    private static IEnumerable<SqlValue[]> Members(SqlValue[] v)
    {
        if (v[0].IsNull || v.Length > 1 && v[1].IsNull) yield break;
        using var d = Parse(v[0].AsString);
        if (Find(d.RootElement, v.Length > 1 ? v[1].AsString : "$", out _) is not { } found) yield break;
        if (found.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var e in found.EnumerateArray()) yield return Row((i++).ToString(CultureInfo.InvariantCulture), e);
        }
        else if (found.ValueKind == JsonValueKind.Object) foreach (var p in found.EnumerateObject()) yield return Row(p.Name, p.Value);

        static SqlValue[] Row(string key, JsonElement e) =>
        [
            SqlValue.Str(key), Text(e) is { } text ? SqlValue.Str(text) : SqlValue.Null,
            SqlValue.Int(e.ValueKind switch { JsonValueKind.Null => 0, JsonValueKind.String => 1, JsonValueKind.Number => 2, JsonValueKind.True or JsonValueKind.False => 3, JsonValueKind.Array => 4, _ => 5 })
        ];
    }

    private static IEnumerable<SqlValue[]> Records(SqlValue[] v, List<(string Name, SqlType Type, string? Path, bool Json)> with)
    {
        if (v[0].IsNull || v.Length > 1 && v[1].IsNull) yield break;
        using var d = Parse(v[0].AsString);
        if (Find(d.RootElement, v.Length > 1 ? v[1].AsString : "$", out _) is not { } found) yield break;
        foreach (var record in found.ValueKind == JsonValueKind.Array ? found.EnumerateArray().ToList() : [found])
        {
            var row = new SqlValue[with.Count];
            for (var i = 0; i < row.Length; i++)
            {
                var (name, type, path, json) = with[i];
                if (Find(record, path ?? $"$.\"{name}\"", out var strict) is not { } e) continue;
                var nested = e.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
                if (nested != json)
                {
                    if (strict) throw Err.Make("22034", $"The JSON path of column {name} finds {(nested ? "an object or array" : "a single value")}.");
                    continue;
                }
                if ((json ? e.GetRawText() : Text(e)) is { } text) row[i] = SqlServerText.Convert(SqlValue.Str(text), SqlServerTypes.NVarChar, type);
            }
            yield return row;
        }
    }

    // ---- Writing JSON

    public static string Json(ForClause f, Col[] cols, List<SqlValue[]> rows)
    {
        // In PATH, a dot in a name makes an object within the object
        var paths = Array.ConvertAll(cols, c => f.Row == "AUTO" ? [c.Name] : c.Name.Split('.'));
        var sb = new StringBuilder();
        if (f.Root != null) sb.Append('{').Append(Quoted(f.Root)).Append(':');
        if (f.Wrapper) sb.Append('[');
        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0) sb.Append(',');
            sb.Append('{');
            var open = new List<string>();
            var first = true;
            for (var i = 0; i < cols.Length; i++)
            {
                if (rows[r][i].IsNull && !f.Nulls) continue;
                var path = paths[i];
                var same = 0;
                while (same < open.Count && same < path.Length - 1 && open[same] == path[same]) same++;
                for (; open.Count > same; open.RemoveAt(open.Count - 1)) sb.Append('}');
                if (!first) sb.Append(',');
                first = false;
                for (; open.Count < path.Length - 1; open.Add(path[open.Count])) sb.Append(Quoted(path[open.Count])).Append(":{");
                sb.Append(Quoted(path[^1])).Append(':').Append(Value(rows[r][i], cols[i].Type));
            }
            sb.Append('}', open.Count + 1);
        }
        if (f.Wrapper) sb.Append(']');
        if (f.Root != null) sb.Append('}');
        return sb.ToString();
    }

    public static string Value(in SqlValue v, SqlType t) => v.Kind switch
    {
        Kind.Null => "null",
        Kind.Boolean => v.IsTrue ? "true" : "false",
        Kind.Integer => v.Bits.ToString(CultureInfo.InvariantCulture),
        Kind.Decimal or Kind.Double => SqlServerText.Write(v, t, SqlType.VarChar, 2),
        Kind.Json => v.AsString,
        Kind.String => t.Variant == Variant.Json ? v.AsString : Quoted(v.AsString),
        Kind.Binary => $"\"{System.Convert.ToBase64String(v.AsBytes)}\"",
        _ => Quoted(SqlServerText.Write(v, t, SqlType.VarChar, 126))
    };

    public static string Quoted(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            switch (c)
            {
                case '"' or '\\' or '/': sb.Append('\\').Append(c); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case < ' ': sb.Append($"\\u{(int)c:x4}"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.Append('"').ToString();
    }

    // ---- Writing XML

    public static string Xml(ForClause f, Col[] cols, List<SqlValue[]> rows)
    {
        var sb = new StringBuilder();
        if (f.Root != null) sb.Append('<').Append(f.Root).Append('>');
        foreach (var row in rows)
        {
            if (f.Row!.Length > 0) sb.Append('<').Append(f.Row);
            var inside = f.Row.Length == 0;
            for (var i = 0; i < cols.Length; i++)
            {
                if (row[i].IsNull) continue;
                var (name, text) = (cols[i].Name, Escaped(row[i], cols[i].Type));
                if (name.StartsWith('@'))
                {
                    if (inside) throw Err.Make("42601", "Attributes come before elements, and need an element for the row.");
                    sb.Append($" {name[1..]}=\"{text.Replace("\"", "&quot;")}\"");
                    continue;
                }
                if (!inside) sb.Append('>');
                inside = true;
                sb.Append(name is "" or "*" or "text()" or "data()" ? text : $"<{name}>{text}</{name}>");
            }
            if (f.Row.Length > 0) sb.Append(inside ? $"</{f.Row}>" : "/>");
        }
        if (f.Root != null) sb.Append("</").Append(f.Root).Append('>');
        return sb.ToString();

        static string Escaped(in SqlValue v, SqlType t) => v.Kind switch
        {
            Kind.String => v.AsString.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#x0D;"),
            Kind.Binary => System.Convert.ToBase64String(v.AsBytes),
            _ => SqlServerText.Write(v, t, SqlType.VarChar, v.Kind is Kind.Decimal or Kind.Double ? 2 : 126)
        };
    }

    /// <summary>The text of an XML fragment without its tags, as .value('.', type) gives it.</summary>
    public static string XmlText(string xml)
    {
        try { return System.Xml.Linq.XElement.Parse($"<x>{xml}</x>", System.Xml.Linq.LoadOptions.PreserveWhitespace).Value; }
        catch (System.Xml.XmlException) { throw Err.Make("22018", "The text is not XML."); }
    }
}
