using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The SQL/JSON path language: members, elements, wildcards, last, size(), type() and filters. Arithmetic is left out.</summary>
internal sealed partial class JsonPath
{
    private abstract record Step;
    private sealed record Member(string Name) : Step;
    private sealed record AllMembers : Step;
    private sealed record Element(int From, int To, bool Last) : Step;
    private sealed record AllElements : Step;
    private sealed record Method(string Name) : Step;
    private sealed record Filter(Test Test) : Step;

    // What a test compares: a path from the item (@) or the root ($), or a constant
    private sealed record Operand(bool FromItem, List<Step>? Steps, JsonElement Constant);
    /// <summary>Gives null for unknown.</summary>
    private delegate bool? Test(JsonElement root, JsonElement item);

    private bool _strict;
    private List<Step> _steps = [];
    private static readonly ConcurrentDictionary<string, JsonPath> Known = new();

    public static JsonPath Get(string text)
    {
        if (Known.Count > 1000) Known.Clear();
        return Known.GetOrAdd(text, t =>
        {
            var path = new JsonPath();
            new Reader(t, path).Read();
            return path;
        });
    }

    private sealed partial class Reader(string text, JsonPath path, bool more = false)
    {
        private int _i;

        public void Read()
        {
            if (Word("strict")) path._strict = true;
            else Word("lax");
            if (!Take("$")) throw Bad();
            path._steps = Steps();
            if (_i < text.Length) throw Bad();
        }

        private DnpDbException Bad() => Err.Make("42601", $"'{text}' is not a valid JSON path at character {_i + 1}. A path looks like '$.name[0]'.");

        private void Blank() { while (_i < text.Length && char.IsWhiteSpace(text[_i])) _i++; }

        private bool Take(string symbol)
        {
            Blank();
            if (!text.AsSpan(_i).StartsWith(symbol)) return false;
            _i += symbol.Length;
            Blank();
            return true;
        }

        private bool Word(string word)
        {
            var start = _i;
            if (Take(word) && (_i > start + word.Length || _i >= text.Length || !char.IsLetterOrDigit(text[_i]))) return true;
            _i = start;
            return false;
        }

        private string String()
        {
            var start = _i++;
            while (_i < text.Length && text[_i] != '"') _i += text[_i] == '\\' ? 2 : 1;
            if (_i >= text.Length) throw Bad();
            _i++;
            try { return JsonSerializer.Deserialize<string>(text.AsSpan(start, _i - start))!; }
            catch (JsonException) { throw Bad(); }
        }

        private int Whole()
        {
            Blank();
            var start = _i;
            while (_i < text.Length && char.IsAsciiDigit(text[_i])) _i++;
            if (!int.TryParse(text.AsSpan(start, _i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var n)) throw Bad();
            Blank();
            return n;
        }

        private List<Step> Steps()
        {
            var steps = new List<Step>();
            while (true)
            {
                if (more && More(steps)) continue;
                if (Take("."))
                {
                    if (Take("*")) { steps.Add(new AllMembers()); continue; }
                    if (_i < text.Length && text[_i] == '"') { steps.Add(new Member(String())); continue; }
                    var start = _i;
                    while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '_' or '$')) _i++;
                    if (_i == start) throw Bad();
                    var name = text[start.._i];
                    if (!Take("(")) { steps.Add(new Member(name)); continue; }
                    if (!Take(")") || name is not ("size" or "type")) throw Err.Unsupported($"The JSON path method {name}()");
                    steps.Add(new Method(name));
                }
                else if (Take("["))
                {
                    if (Take("*")) steps.Add(new AllElements());
                    else if (Word("last")) steps.Add(new Element(0, 0, true));
                    else
                    {
                        var from = Whole();
                        steps.Add(new Element(from, Word("to") ? Whole() : from, false));
                    }
                    if (!Take("]")) throw Bad();
                }
                else if (Take("?"))
                {
                    if (!Take("(")) throw Bad();
                    var test = Or();
                    if (!Take(")")) throw Bad();
                    steps.Add(new Filter(test));
                }
                else return steps;
            }
        }

        private Test Or()
        {
            var left = And();
            while (Take("||"))
            {
                var (l, r) = (left, And());
                left = (root, item) => l(root, item) is true ? true : r(root, item) is var b && b is true ? true : l(root, item) is null ? null : b;
            }
            return left;
        }

        private Test And()
        {
            var left = Not();
            while (Take("&&"))
            {
                var (l, r) = (left, Not());
                left = (root, item) => l(root, item) is false ? false : r(root, item) is var b && b is false ? false : l(root, item) is null ? null : b;
            }
            return left;
        }

        private Test Not()
        {
            if (Take("!"))
            {
                var inner = more && text[_i..].StartsWith("exists") ? Comparison() : Group();
                return (root, item) => !inner(root, item);
            }
            return _i < text.Length && text[_i] == '(' ? Group() : Comparison();
        }

        private Test Group()
        {
            if (!Take("(")) throw Bad();
            var test = Or();
            if (!Take(")")) throw Bad();
            return test;
        }

        private Test Comparison()
        {
            if (Word("exists"))
            {
                if (!Take("(")) throw Bad();
                var what = Value();
                if (!Take(")")) throw Bad();
                return (root, item) => path.Values(what, root, item).Count > 0;
            }
            var left = Value();
            if (Word("starts"))
            {
                if (!Word("with")) throw Bad();
                var prefix = Value();
                return (root, item) => path.Any(left, prefix, root, item, (a, b) => a.ValueKind == JsonValueKind.String && b.ValueKind == JsonValueKind.String ? a.GetString()!.StartsWith(b.GetString()!, StringComparison.Ordinal) : null);
            }
            if (more && MoreTests(left) is { } own) return own;
            var op = Array.Find(["==", "!=", "<>", "<=", ">=", "<", ">"], Take) ?? throw Bad();
            var right = Value();
            return (root, item) => path.Any(left, right, root, item, (a, b) => Compare(a, b) is not { } c ? null : op switch
            {
                "==" => c == 0, "!=" or "<>" => c != 0, "<" => c < 0, "<=" => c <= 0, ">" => c > 0, _ => c >= 0
            });
        }

        private Operand Value()
        {
            if (Take("@")) return new Operand(true, Steps(), default);
            if (Take("$")) return new Operand(false, Steps(), default);
            Blank();
            var start = _i;
            if (_i < text.Length && text[_i] == '"') String();
            else while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '.' or '-' or '+')) _i++;
            try { return new Operand(false, null, JsonSerializer.Deserialize<JsonElement>(text.AsSpan(start, _i - start))); }
            catch (JsonException) { throw Bad(); }
        }

        private static int? Compare(JsonElement a, JsonElement b)
        {
            if (a.ValueKind == JsonValueKind.Null || b.ValueKind == JsonValueKind.Null) return a.ValueKind == b.ValueKind ? 0 : 1;
            return (a.ValueKind, b.ValueKind) switch
            {
                (JsonValueKind.Number, JsonValueKind.Number) => a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y) ? x.CompareTo(y) : a.GetDouble().CompareTo(b.GetDouble()),
                (JsonValueKind.String, JsonValueKind.String) => string.CompareOrdinal(a.GetString(), b.GetString()),
                (JsonValueKind.True or JsonValueKind.False, JsonValueKind.True or JsonValueKind.False) => a.GetBoolean().CompareTo(b.GetBoolean()),
                _ => null
            };
        }
    }

    private List<JsonElement> Values(Operand o, JsonElement root, JsonElement item) => o.Steps == null ? [o.Constant] : Follow(o.Steps, root, o.FromItem ? item : root);

    // True if any pair passes, which is how the path language compares sequences
    private bool? Any(Operand left, Operand right, JsonElement root, JsonElement item, Func<JsonElement, JsonElement, bool?> test)
    {
        var (rights, unknown) = (Values(right, root, item), false);
        foreach (var a in Values(left, root, item))
            foreach (var b in rights)
            {
                var t = test(a, b);
                if (t is true) return true;
                unknown |= t is null;
            }
        return unknown ? null : false;
    }

    /// <summary>What the path finds. In strict mode, a missing part is an error.</summary>
    public List<JsonElement> Find(JsonElement root) => Follow(_steps, root, root);

    private List<JsonElement> Follow(List<Step> steps, JsonElement root, JsonElement start)
    {
        var found = new List<JsonElement> { start };
        foreach (var step in steps)
        {
            var next = new List<JsonElement>();
            foreach (var item in found)
            {
                // Lax mode looks for members, and filters, in the elements of an array
                if (step is Member or AllMembers or Filter && !_strict && item.ValueKind == JsonValueKind.Array)
                    foreach (var e in item.EnumerateArray()) Apply(step, root, e, next);
                else Apply(step, root, item, next);
            }
            found = next;
        }
        return found;
    }

    private void Apply(Step step, JsonElement root, JsonElement e, List<JsonElement> result)
    {
        if (MoreSteps(step, e, result)) return;
        switch (step)
        {
            case Filter f: if (f.Test(root, e) is true) result.Add(e); return;
            case Member m when e.ValueKind == JsonValueKind.Object && e.TryGetProperty(m.Name, out var v): result.Add(v); return;
            case Member m: if (_strict) throw Err.Make("2203A", $"The JSON value has no member '{m.Name}'."); return;
            case AllMembers when e.ValueKind == JsonValueKind.Object: result.AddRange(e.EnumerateObject().Select(p => p.Value)); return;
            case AllMembers: if (_strict) throw Err.Make("2203C", "The JSON value is not an object."); return;
            case Method { Name: "size" }: result.Add(JsonSerializer.SerializeToElement(e.ValueKind == JsonValueKind.Array ? e.GetArrayLength() : 1)); return;
            case Method:
                result.Add(JsonSerializer.SerializeToElement(e.ValueKind switch { JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string", JsonValueKind.Number => "number", JsonValueKind.Null => "null", _ => "boolean" }));
                return;
        }
        if (e.ValueKind != JsonValueKind.Array)
        {
            if (_strict) throw Err.Make("22039", "The JSON value is not an array.");
            // Lax mode takes a single value for an array of one
            if (step is AllElements or Element { From: 0 }) result.Add(e);
            return;
        }
        var n = e.GetArrayLength();
        var (from, to) = step is Element x ? x.Last ? (n - 1, n - 1) : (x.From, x.To) : (0, n - 1);
        if (_strict && step is Element && (from < 0 || to >= n)) throw Err.Make("22033", "The JSON array has no such element.");
        for (var i = Math.Max(0, from); i <= to && i < n; i++) result.Add(e[i]);
    }

    public static JsonDocument Parse(SqlValue v)
    {
        try { return JsonDocument.Parse(v.AsString); }
        catch (JsonException) { throw Err.Make("22032", "The value is not JSON."); }
    }

    /// <summary>A JSON scalar as an SQL value of the type asked for.</summary>
    public static SqlValue Scalar(JsonElement e, SqlType type)
    {
        var v = e.ValueKind switch
        {
            JsonValueKind.Null => SqlValue.Null,
            JsonValueKind.True => SqlValue.True,
            JsonValueKind.False => SqlValue.False,
            JsonValueKind.String => SqlValue.Str(e.GetString()!),
            JsonValueKind.Number => e.TryGetInt64(out var n) ? SqlValue.Int(n) : e.TryGetDecimal(out var d) ? SqlValue.Dec(d) : SqlValue.Dbl(e.GetDouble()),
            _ => throw Err.Make("2203F", "JSON_VALUE found an object or array. Use JSON_QUERY.")
        };
        if (v.IsNull) return v;
        if (v.Kind == Kind.Boolean && type.IsString) return SqlValue.Str(v.IsTrue ? "true" : "false");
        // JSON has no binary strings; .NET writes them in Base64
        if (type.IsBinary && v.Kind == Kind.String)
        {
            try { return SqlValue.Bytes(System.Convert.FromBase64String(v.AsString)); }
            catch (FormatException) { throw Err.Make("22018", "The JSON string is not Base64."); }
        }
        return Convert.Cast(v, type);
    }

    public static string Wrap(List<JsonElement> items) => new StringBuilder("[").AppendJoin(',', items.Select(i => i.GetRawText())).Append(']').ToString();
}
