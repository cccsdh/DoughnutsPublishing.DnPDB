using System.Text;
using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class PostgreSqlFunctions
{
    private static void Json()
    {
        foreach (var type in new[] { "json", "jsonb" })
        {
            var normal = type == "jsonb";
            foreach (var (op, text) in new[] { ("->", false), ("->>", true) })
            {
                Add($"{op}({type},text) {(text ? "text" : type)}", v => PostgreSqlJson.Get(v[0], v[1], text));
                Add($"{op}({type},int) {(text ? "text" : type)}", v => PostgreSqlJson.Get(v[0], v[1], text));
                Add($"#{op[1..]}({type},text[]) {(text ? "text" : type)}", v => PostgreSqlJson.GetPath(v[0], v[1].AsArray, text));
                Add($"{type}_extract_path{(text ? "_text" : "")}({type},...text) {(text ? "text" : type)}", v => PostgreSqlJson.GetPath(v[0], v[1..], text));
            }
            Add($"{type}_typeof({type}) text", v => { using var d = PostgreSqlJson.Open(v[0]); return S(PostgreSqlJson.TypeOf(d.RootElement)); });
            Add($"{type}_array_length({type}) int", v =>
            {
                using var d = PostgreSqlJson.Open(v[0]);
                return d.RootElement.ValueKind switch { JsonValueKind.Array => N(d.RootElement.GetArrayLength()), JsonValueKind.Object => throw Bad("The length of an object is unknown; it takes an array."), _ => throw Bad("The length of a single value is unknown; it takes an array.") };
            });
            Add($"{type}_strip_nulls({type}) {type}", v => { using var d = PostgreSqlJson.Open(v[0]); return SqlValue.Json(PostgreSqlJson.WithoutNulls(d.RootElement, normal)); });
            Add($"to_{type}(any) {type}", (c, v, t) => v[0].Kind == Kind.Json && t[0].Variant == Variant.Jsonb == normal ? v[0] : PostgreSqlJson.Of(v[0], t[0], c.Zone, normal));
            Add($"{type}_build_array(|...any) {type}", (c, v, t) =>
            {
                var sb = new StringBuilder("[");
                for (var i = 0; i < v.Length; i++) { if (i > 0) sb.Append(", "); PostgreSqlJson.Append(sb, v[i], t[i], c.Zone, normal); }
                return Whole(sb.Append(']'), normal);
            }, strict: false);
            Add($"{type}_build_object(|...any) {type}", (c, v, t) =>
            {
                if (v.Length % 2 != 0) throw Bad("The arguments must be keys and values in turn.");
                var sb = new StringBuilder("{");
                for (var i = 0; i < v.Length; i += 2)
                {
                    if (v[i].IsNull) throw Err.Make(normal ? "22023" : "22004", $"Argument {i + 1} is a key, and cannot be NULL.");
                    if (i > 0) sb.Append(", ");
                    PostgreSqlJson.Quote(PostgreSqlText.Write(v[i], t[i], c.Zone), sb);
                    sb.Append(normal ? ": " : " : ");
                    PostgreSqlJson.Append(sb, v[i + 1], t[i + 1], c.Zone, normal);
                }
                return Whole(sb.Append('}'), normal);
            }, strict: false);
            Add($"{type}_object(text[]) {type}", v => v[0].AsArray.Length % 2 != 0 ? throw Err.Make("2202E", "The array must have an even number of elements.") : Pairs([.. v[0].AsArray.Where((_, i) => i % 2 == 0)], [.. v[0].AsArray.Where((_, i) => i % 2 == 1)], normal));
            Add($"{type}_object(text[],text[]) {type}", v => v[0].AsArray.Length != v[1].AsArray.Length ? throw Err.Make("2202E", "The arrays must have the same length.") : Pairs(v[0].AsArray, v[1].AsArray, normal));
        }
        Add("row_to_json(any|bool) json", (c, v, t) => t[0].Variant == Variant.Row ? PostgreSqlJson.Of(v[0], t[0], c.Zone, false) : throw Err.Make("42883", $"row_to_json takes a row, not {PostgreSqlText.NameOf(t[0])}."));
        Add("array_to_json(anyarray|bool) json", (c, v, t) => PostgreSqlJson.Of(v[0], t[0], c.Zone, false));
        Add("@>(jsonb,jsonb) bool", v => B(PostgreSqlJson.Contains(v[0], v[1])));
        Add("<@(jsonb,jsonb) bool", v => B(PostgreSqlJson.Contains(v[1], v[0])));
        Add("?(jsonb,text) bool", v => B(PostgreSqlJson.Has(v[0], v[1].AsString)));
        Add("?|(jsonb,text[]) bool", v => B(v[1].AsArray.Any(k => !k.IsNull && PostgreSqlJson.Has(v[0], k.AsString))));
        Add("?&(jsonb,text[]) bool", v => B(v[1].AsArray.All(k => k.IsNull || PostgreSqlJson.Has(v[0], k.AsString))));
        Add("-(jsonb,text) jsonb", v => PostgreSqlJson.Without(v[0], v[1]));
        Add("-(jsonb,int) jsonb", v => PostgreSqlJson.Without(v[0], v[1]));
        Add("-(jsonb,text[]) jsonb", v => PostgreSqlJson.Without(v[0], v[1]));
        Add("#-(jsonb,text[]) jsonb", v => PostgreSqlJson.WithoutPath(v[0], v[1].AsArray));
        Add("jsonb_set(jsonb,text[],jsonb|bool) jsonb", v => PostgreSqlJson.Set(v[0], v[1].AsArray, v[2], v.Length < 4 || v[3].IsTrue, false, false));
        Add("jsonb_insert(jsonb,text[],jsonb|bool) jsonb", v => PostgreSqlJson.Set(v[0], v[1].AsArray, v[2], true, true, v.Length > 3 && v[3].IsTrue));
        Add("jsonb_pretty(jsonb) text", v => { using var d = PostgreSqlJson.Open(v[0]); return S(PostgreSqlJson.Pretty(d.RootElement)); });
        foreach (var name in new[] { "jsonb_path_exists", "@?" }) Add(name + "(jsonb,text|jsonb,bool) bool", v => B(Path(v).Count > 0));
        foreach (var name in new[] { "jsonb_path_match", "@@" }) Add(name + "(jsonb,text|jsonb,bool) bool", v => Path(v) is [{ ValueKind: JsonValueKind.True or JsonValueKind.False } e] ? B(e.ValueKind == JsonValueKind.True) : SqlValue.Null);
        Add("jsonb_path_query_first(jsonb,text|jsonb,bool) jsonb", v => Path(v) is [var e, ..] ? PostgreSqlJson.Element(e, false) : SqlValue.Null);
        Add("jsonb_path_query_array(jsonb,text|jsonb,bool) jsonb", v => PostgreSqlJson.Read(JsonPath.Wrap(Path(v)), true));

        static SqlValue Whole(StringBuilder sb, bool normal) => normal ? PostgreSqlJson.Read(sb.ToString(), true) : SqlValue.Json(sb.ToString());

        static SqlValue Pairs(SqlValue[] keys, SqlValue[] values, bool normal)
        {
            var sb = new StringBuilder("{");
            for (var i = 0; i < keys.Length; i++)
            {
                if (keys[i].IsNull) throw Err.Make("22004", "NULL cannot be the key of an object.");
                if (i > 0) sb.Append(", ");
                PostgreSqlJson.Quote(keys[i].AsString, sb);
                sb.Append(normal ? ": " : " : ");
                if (values[i].IsNull) sb.Append("null"); else PostgreSqlJson.Quote(values[i].AsString, sb);
            }
            return Whole(sb.Append('}'), normal);
        }
    }

    public static List<JsonElement> Path(SqlValue[] v)
    {
        if (v.Length > 2 && !v[2].IsNull && v[2].AsString.Trim() != "{}") throw Err.Unsupported("Variables in a JSON path");
        using var d = PostgreSqlJson.Open(v[0]);
        var path = v[1].AsString;
        JsonPath steps;
        try { steps = JsonPath.Get(path); }
        catch (DnpDbException)
        {
            // $.a > 3 is a condition as a whole, which a filter can test
            var test = System.Text.RegularExpressions.Regex.Replace(path, "\"[^\"]*\"|\\$", m => m.Value == "$" ? "@" : m.Value);
            using var answer = JsonDocument.Parse(JsonPath.Get($"$ ? ({test})").Find(d.RootElement).Count > 0 ? "true" : "false");
            return [answer.RootElement.Clone()];
        }
        return [.. steps.Find(d.RootElement).Select(e => e.Clone())];
    }
}
