using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a JSON path of Oracle has beyond ISO SQL: ..name, [0, 2 to last-1], more methods and more comparisons.</summary>
internal sealed partial class JsonPath
{
    private sealed record Descendants(string Name) : Step;
    private sealed record Places(List<(int From, bool FromEnd, int To, bool ToEnd)> Ranges) : Step;
    private sealed record Item(string Name) : Step;

    private static readonly HashSet<string> Methods =
    [
        "size", "type", "count", "number", "numberOnly", "double", "string", "stringOnly", "upper", "lower", "length", "boolean", "booleanOnly", "abs", "ceiling", "floor", "date", "timestamp"
    ];

    public static bool IsMethod(string name) => Methods.Contains(name);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonPath> KnownOra = new();

    public static JsonPath Oracle(string text)
    {
        if (KnownOra.Count > 1000) KnownOra.Clear();
        return KnownOra.GetOrAdd(text, t =>
        {
            var path = new JsonPath();
            if (t.StartsWith("strict")) throw Err.Make("42601", $"'{t}' is not a valid JSON path.");
            new Reader(t, path, true).Read();
            return path;
        });
    }

    private sealed partial class Reader
    {
        private bool More(List<Step> steps)
        {
            var start = _i;
            if (Take(".."))
            {
                steps.Add(new Descendants(_i < text.Length && text[_i] == '"' ? String() : Letters() is { Length: > 0 } name ? name : throw Bad()));
                return true;
            }
            if (Take("["))
            {
                if (Take("*")) { _i = start; return false; }
                var ranges = new List<(int, bool, int, bool)>();
                do
                {
                    var (from, fromEnd) = Place();
                    var (to, toEnd) = Word("to") ? Place() : (from, fromEnd);
                    ranges.Add((from, fromEnd, to, toEnd));
                }
                while (Take(","));
                if (!Take("]")) throw Bad();
                steps.Add(new Places(ranges));
                return true;
            }
            if (Take("."))
            {
                var name = Letters();
                if (name.Length > 0 && Take("("))
                {
                    if (!Take(")") || !Methods.Contains(name)) throw Bad();
                    steps.Add(name is "size" or "type" ? new Method(name) : new Item(name));
                    return true;
                }
            }
            _i = start;
            return false;
        }

        private string Letters()
        {
            var start = _i;
            while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '_' or '$')) _i++;
            return text[start.._i];
        }

        private (int, bool) Place()
        {
            if (!Word("last")) return (Whole(), false);
            return (Take("-") ? Whole() : 0, true);
        }

        private Test? MoreTests(Operand left)
        {
            if (Word("has"))
            {
                if (!Word("substring")) throw Bad();
                return Both(Value(), (a, b) => a.Contains(b, StringComparison.Ordinal));
            }
            if (Word("like_regex")) return Both(Value(), (a, b) => OracleRegex.Like(a, b, ""));
            if (Word("eq_regex")) return Both(Value(), (a, b) => OracleRegex.Like(a, $"^({b})$", ""));
            if (Word("like"))
                return Both(Value(), (a, b) => Regex.IsMatch(a, "^" + Regex.Escape(b).Replace("%", ".*").Replace("_", ".") + "$", RegexOptions.Singleline));
            if (Word("in"))
            {
                if (!Take("(")) throw Bad();
                var values = new List<Operand>();
                do values.Add(Value()); while (Take(","));
                if (!Take(")")) throw Bad();
                return (root, item) => values.Exists(v => path.Any(left, v, root, item, (a, b) => Compare(a, b) == 0) is true);
            }
            return null;

            Test Both(Operand right, Func<string, string, bool> test) => (root, item) => path.Any(left, right, root, item,
                (a, b) => a.ValueKind == JsonValueKind.String && b.ValueKind == JsonValueKind.String ? test(a.GetString()!, b.GetString()!) : null);
        }
    }

    private static bool MoreSteps(Step step, JsonElement e, List<JsonElement> result)
    {
        switch (step)
        {
            case Descendants d: Below(e); return true;
            case Places p:
            {
                var items = e.ValueKind == JsonValueKind.Array ? [.. e.EnumerateArray()] : new List<JsonElement> { e };
                foreach (var r in p.Ranges)
                {
                    var (from, to) = (r.FromEnd ? items.Count - 1 - r.From : r.From, r.ToEnd ? items.Count - 1 - r.To : r.To);
                    for (var i = Math.Max(0, from); i <= to && i < items.Count; i++) result.Add(items[i]);
                }
                return true;
            }
            case Item m:
            {
                if (Applied(m.Name, e) is { } value) result.Add(value);
                return true;
            }
            default: return false;
        }

        void Below(JsonElement x)
        {
            if (x.ValueKind == JsonValueKind.Object)
                foreach (var p in x.EnumerateObject())
                {
                    if (p.Name == ((Descendants)step).Name) result.Add(p.Value);
                    Below(p.Value);
                }
            else if (x.ValueKind == JsonValueKind.Array) foreach (var y in x.EnumerateArray()) Below(y);
        }
    }

    private static JsonElement? Applied(string name, JsonElement e)
    {
        var text = e.ValueKind == JsonValueKind.String ? e.GetString()! : e.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null ? null : e.GetRawText();
        switch (name)
        {
            case "count": return JsonSerializer.SerializeToElement(1);
            case "string": return text == null ? null : JsonSerializer.SerializeToElement(text);
            case "stringOnly" or "date" or "timestamp": return e.ValueKind == JsonValueKind.String ? e : null;
            case "upper": return text == null ? null : JsonSerializer.SerializeToElement(text.ToUpperInvariant());
            case "lower": return text == null ? null : JsonSerializer.SerializeToElement(text.ToLowerInvariant());
            case "length": return text == null ? null : JsonSerializer.SerializeToElement(text.Length);
            case "boolean" when e.ValueKind == JsonValueKind.String && text is "true" or "false": return JsonSerializer.SerializeToElement(text == "true");
            case "boolean" or "booleanOnly": return e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e : null;
        }
        if (name == "numberOnly" && e.ValueKind != JsonValueKind.Number || !decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return null;
        return JsonSerializer.SerializeToElement(OracleText.Strip(name switch { "abs" => Math.Abs(d), "ceiling" => decimal.Ceiling(d), "floor" => decimal.Floor(d), _ => d }));
    }
}
