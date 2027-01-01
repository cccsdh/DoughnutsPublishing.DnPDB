using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class DuckDbFunctions
{
    private static SqlValue With(in SqlValue json, Func<JsonElement, SqlValue> f) { using var d = DuckDbJson.Open(json.AsString); return f(d.RootElement); }

    private static void Jsons()
    {
        Add("json_valid(varchar) boolean", v => SqlValue.Bool(DuckDbJson.IsValid(v[0].AsString)));
        Add("json_structure(varchar) json", v => With(v[0], e => SqlValue.Json(DuckDbJson.Structure(e))));
        Add("json_contains(varchar,varchar) boolean", v => With(v[0], a => { using var d = DuckDbJson.Open(v[1].AsString); return SqlValue.Bool(DuckDbJson.Contains(a, d.RootElement)); }));
        Add("json json_normalize(varchar) json", v => With(v[0], DuckDbJson.AsJson));
        Add("json_pretty(varchar) varchar", v => With(v[0], e => SqlValue.Str(DuckDbJson.Pretty(e))));
        Add("json_merge_patch(varchar,...varchar) json", v => v.Skip(1).Aggregate(v[0], (a, b) => b.IsNull ? SqlValue.Null : a.IsNull ? b : SqlValue.Json(DuckDbJson.Merged(a.AsString, b.AsString))), false);
        Add("json_remove(varchar,varchar) json", v => Changed(v, _ => null, true));
        Add("json_set(varchar,varchar,json) json", v => Changed(v, _ => v[2].AsString, false));
        Add("json_insert(varchar,varchar,json) json", v => Changed(v, old => old == true ? "" : v[2].AsString, false));
        Add("json_replace(varchar,varchar,json) json", v => Changed(v, old => old == true ? v[2].AsString : "", false));
    }

    // What becomes of the value at a path: taken away for null, left as it is for ""
    private static SqlValue Changed(SqlValue[] v, Func<bool?, string?> to, bool remove)
    {
        var path = v[1].AsString;
        var root = JsonNode.Parse(v[0].AsString);
        if (!path.StartsWith("$.") && !path.StartsWith("$[")) path = "$." + path;
        // The last step is what changes
        var cut = Math.Max(path.LastIndexOf('.'), path.LastIndexOf('['));
        var (before, last) = (path[..cut], path[(cut + 1)..].TrimEnd(']').Trim('"'));
        var node = root;
        foreach (var step in before.Split(['.', '['], StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var key = step.TrimEnd(']').Trim('"');
            node = node switch { JsonObject o => o[key], JsonArray l when int.TryParse(key, out var n) && n < l.Count => l[n], _ => null };
        }
        if (node is JsonObject at)
        {
            var has = at.ContainsKey(last);
            if (remove) at.Remove(last);
            else if (to(has) is { Length: > 0 } s) at[last] = JsonNode.Parse(s);
        }
        else if (node is JsonArray list && int.TryParse(last, out var n))
        {
            var has = n < list.Count;
            if (remove) { if (has) list.RemoveAt(n); }
            else if (to(has) is { Length: > 0 } s) { if (has) list[n] = JsonNode.Parse(s); else list.Add(JsonNode.Parse(s)); }
        }
        using var d = JsonDocument.Parse(root?.ToJsonString() ?? "null");
        return DuckDbJson.AsJson(d.RootElement);
    }

    private static string AsJson(in SqlValue v, SqlType t, TimeZoneInfo? zone) => v.IsNull ? "null" : t.Code == SqlTypeCode.Json ? v.AsString : DuckDbText.ToJson(v, t, zone);

    private static X? Json(Binder b, FunctionExpr f, string name, X[] a)
    {
        if (DuckDbJson.Reader(f.Name) is { } reader && a.Length is 1 or 2 && (a.Length == 2 || !reader.NeedsPath))
        {
            if (Array.Exists(a, x => x.Type.IsNull)) return new XConst(SqlValue.Null, reader.Type);
            if (!DuckDbText.IsText(a[0].Type) && a[0].Type.Code != SqlTypeCode.Json) throw f.Name is "->" ? Err.Make("42601", "Binder Error: Deprecated lambda arrow (->) detected. Please transition to the new lambda syntax, i.e.., lambda x, i: x + i, before DuckDB's next release.", f.Pos) : NoMatch(name, Array.ConvertAll(a, x => x.Type), f.Pos);
            if (a.Length == 2 && a[1].Type.Code == SqlTypeCode.Boolean) throw NoMatch(f.Name switch { "->" => "json_extract", "->>" => "json_extract_string", _ => name }, [SqlType.Json, SqlType.Boolean], f.Pos);
            return DuckDbJson.Read(b, f.Name, reader, a);
        }
        var types = Array.ConvertAll(a, x => DuckDbText.Plain(x.Type));
        switch (f.Name)
        {
            case "TO_JSON" or "JSON_QUOTE" or "ARRAY_TO_JSON" or "ROW_TO_JSON" when a.Length == 1:
                if (types[0].IsNull) return new XConst(SqlValue.Null, SqlType.Json);
                if (types[0].Code == SqlTypeCode.Json) return a[0];
                return Binder.FoldedDuck(new XCall("TO_JSON", SqlType.Json, [b.ToDuck(a[0], types[0])], (c, v) => SqlValue.Json(DuckDbText.ToJson(v[0], types[0], c.Zone))));
            case "JSON_ARRAY": return Binder.FoldedDuck(new XCall(f.Name, SqlType.Json, a, (c, v) => SqlValue.Json("[" + string.Join(",", v.Select((x, i) => AsJson(x, types[i], c.Zone))) + "]"), false));
            case "JSON_OBJECT":
                if (a.Length % 2 != 0) throw Err.Make("42883", "Binder Error: json_object() requires an even number of arguments", f.Pos);
                for (var i = 0; i < a.Length; i += 2) a[i] = b.ToDuck(a[i], SqlType.VarChar);
                return Binder.FoldedDuck(new XCall(f.Name, SqlType.Json, a, (c, v) => SqlValue.Json("{" + string.Join(",", Enumerable.Range(0, v.Length / 2).Where(i => !v[2 * i].IsNull).Select(i => DuckDbText.Quote(v[2 * i].AsString) + ":" + AsJson(v[2 * i + 1], types[2 * i + 1], c.Zone))) + "}"), false));
            case "JSON_TRANSFORM" or "FROM_JSON" or "JSON_TRANSFORM_STRICT" or "FROM_JSON_STRICT" when a.Length == 2:
            {
                if (a[1] is not XConst { Value: { Kind: Kind.String or Kind.Json } shape }) throw Err.Make("42601", "Binder Error: JSON structure must be a constant!", f.Pos);
                using var d = DuckDbJson.Open(shape.AsString);
                var type = b.KnownDuck(DuckDbJson.TypeFrom(d.RootElement, s => Parser.ParseType(s, b.Dialect)));
                var strict = f.Name.EndsWith("STRICT");
                return Binder.FoldedDuck(new XCall(f.Name + " " + shape.AsString, type, [b.ToDuck(a[0], SqlType.VarChar)], (c, v) => With(v[0], e => DuckDbText.FromJson(e, type, c.Zone, strict))));
            }
            case "VARIANT_TYPEOF" when a.Length == 1 && types[0].Variant == Variant.Dynamic:
                return Binder.FoldedDuck(new XCall(f.Name, SqlType.VarChar, a, (_, v) => With(v[0], e => SqlValue.Str(e.ValueKind switch
                {
                    JsonValueKind.Object => $"OBJECT({string.Join(", ", e.EnumerateObject().Select(p => p.Name))})", JsonValueKind.Array => $"ARRAY({e.GetArrayLength()})",
                    JsonValueKind.Number when e.TryGetInt32(out var _) => "INT32", JsonValueKind.Number when e.TryGetInt64(out var _) => "INT64", JsonValueKind.Number => "DOUBLE", JsonValueKind.True => "BOOL_TRUE", JsonValueKind.False => "BOOL_FALSE", JsonValueKind.String => "VARCHAR", _ => "VARIANT_NULL"
                }))));
        }
        return null;
    }
}
