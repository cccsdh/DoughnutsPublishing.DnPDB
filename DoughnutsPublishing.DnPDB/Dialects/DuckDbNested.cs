using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// STRUCT, TUPLE, MAP and UNION of DuckDB. Their values are arrays: the fields in their order, the entries as pairs, and the number of the member with its value.
/// </summary>
internal static partial class DuckDbText
{
    public static readonly SqlType Dynamic = SqlType.Json with { Variant = Variant.Dynamic };

    public static bool IsList(SqlType t) => t is { Code: SqlTypeCode.Array, Element: not null };
    public static bool IsStruct(SqlType t) => t.Variant is Variant.Struct or Variant.Tuple;
    public static bool IsMap(SqlType t) => t.Variant == Variant.Map;
    public static bool IsUnion(SqlType t) => t.Variant == Variant.Union;
    /// <summary>A type with fields.</summary>
    public static bool IsNested(SqlType t) => t.Variant is >= Variant.Struct and <= Variant.Union;

    // Equal types share their fields, because records compare these by reference
    private static readonly ConcurrentDictionary<string, SqlType> Made = new();

    private static SqlType Make(Variant variant, IEnumerable<Col> fields)
    {
        var t = new SqlType(SqlTypeCode.Array) { Variant = variant, Fields = [.. fields.Select(f => new Col(f.Name, f.Type))] };
        // What still has to be looked up is not final
        if (Array.Exists(t.Fields, f => IsWanted(f.Type))) return t;
        if (Made.Count > 10_000) Made.Clear();
        var key = new StringBuilder();
        Add(t);
        return Made.GetOrAdd(key.ToString(), t);

        void Add(SqlType x)
        {
            key.Append((int)x.Code).Append(',').Append((int)x.Variant).Append(',').Append(x.Length).Append(',').Append(x.Scale);
            if (x.Domain != null) key.Append('=').Append(x.Domain);
            if (x.Enum is { } e) key.Append('=').Append(e.Schema).Append('\0').Append(e.Name);
            if (x.Element != null) { key.Append('['); Add(x.Element); }
            if (x.Fields == null) return;
            key.Append('(');
            foreach (var f in x.Fields) { key.Append(f.Name).Append('\0'); Add(f.Type); }
            key.Append(')');
        }
    }

    public static bool IsWanted(SqlType t) => t.Wanted != null || t.Element is { } e && IsWanted(e) || t.Fields != null && Array.Exists(t.Fields, f => IsWanted(f.Type));

    public static SqlType StructOf(IEnumerable<Col> fields) => Make(Variant.Struct, fields);
    public static SqlType TupleOf(IEnumerable<SqlType> types) => Make(Variant.Tuple, types.Select(t => new Col("", t)));
    public static SqlType MapOf(SqlType key, SqlType value) => Make(Variant.Map, [new Col("key", key), new Col("value", value)]);
    public static SqlType UnionOf(IEnumerable<Col> members) => Make(Variant.Union, members);
    public static SqlType WithFields(SqlType t, IEnumerable<SqlType> types) => Make(t.Variant, t.Fields!.Zip(types, (f, x) => f with { Type = x }));

    public static int FieldOf(SqlType t, string name) => Array.FindIndex(t.Fields!, f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string NestedName(SqlType t) => t.Variant switch
    {
        Variant.Struct => $"STRUCT({string.Join(", ", t.Fields!.Select(f => $"{DuckDbWriter.Name(f.Name)} {NameOf(f.Type)}"))})",
        Variant.Tuple => $"TUPLE({string.Join(", ", t.Fields!.Select(f => NameOf(f.Type)))})",
        Variant.Map => $"MAP({NameOf(t.Fields![0].Type)}, {NameOf(t.Fields[1].Type)})",
        _ => $"UNION({string.Join(", ", t.Fields!.Select(f => $"{DuckDbWriter.Name(f.Name)} {NameOf(f.Type)}"))})"
    };

    // ---- As text

    private static string WriteNested(in SqlValue v, SqlType t, TimeZoneInfo? zone)
    {
        var items = v.AsArray;
        switch (t.Variant)
        {
            case Variant.Struct: return "{" + string.Join(", ", items.Select((x, i) => $"'{Escaped(t.Fields![i].Name)}': {Inside(x, t.Fields[i].Type, zone)}")) + "}";
            case Variant.Tuple: return "(" + string.Join(", ", items.Select((x, i) => Inside(x, t.Fields![i].Type, zone))) + ")";
            case Variant.Map: return "{" + string.Join(", ", items.Select(x => $"{Inside(x.AsArray[0], t.Fields![0].Type, zone)}={Inside(x.AsArray[1], t.Fields[1].Type, zone)}")) + "}";
            case Variant.Union: return Write(items[1], t.Fields![items[0].Bits].Type, zone);
            default: return "[" + string.Join(", ", items.Select(x => Inside(x, t.Element ?? SqlType.VarChar, zone))) + "]";
        }
    }

    // Within others, text stands in quotes where it could be taken for something else
    private static string Inside(in SqlValue v, SqlType t, TimeZoneInfo? zone)
    {
        var s = Write(v, t, zone);
        if (v.IsNull || t.Code == SqlTypeCode.Array && !IsUnion(t)) return s;
        return s.Length == 0 || char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1]) || s.Equals("NULL", StringComparison.OrdinalIgnoreCase) || s.AsSpan().IndexOfAny("\"'(),:=[\\]{}") >= 0 ? $"'{Escaped(s)}'" : s;
    }

    private static string Escaped(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");

    // ---- From text

    private readonly record struct Piece(string? Text, string? Key);

    /// <summary>The parts between commas, with what stands before a colon or equals sign. Text without quotes that says NULL is null.</summary>
    private static List<Piece>? Pieces(string s, char open, char close, char mark)
    {
        var text = s.Trim();
        if (text.Length < 2 || text[0] != open || text[^1] != close) return null;
        var result = new List<Piece>();
        var (sb, depth, quote, quoted, any, key) = (new StringBuilder(), 0, '\0', false, false, (string?)null);
        for (var i = 1; i < text.Length - 1; i++)
        {
            var c = text[i];
            any |= !char.IsWhiteSpace(c);
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < text.Length - 1) { if (depth > 0) sb.Append(c); sb.Append(text[++i]); continue; }
                if (c == quote) { quote = '\0'; if (depth > 0) sb.Append(c); continue; }
                sb.Append(c);
                continue;
            }
            if (c is '\'' or '"' && (depth > 0 || IsBlank())) { quote = c; if (depth > 0) sb.Append(c); else { sb.Clear(); quoted = true; } continue; }
            if (c is '[' or '{' or '(') depth++;
            if (c is ']' or '}' or ')' && --depth < 0) return null;
            if (c == ',' && depth == 0) { End(); continue; }
            if (c == mark && depth == 0 && key == null) { key = quoted ? sb.ToString() : sb.ToString().Trim(); sb.Clear(); quoted = false; continue; }
            if (quoted && char.IsWhiteSpace(c)) continue;
            sb.Append(c);
        }
        if (quote != '\0' || depth != 0) return null;
        if (any) End();
        return result;

        bool IsBlank()
        {
            for (var i = 0; i < sb.Length; i++) if (!char.IsWhiteSpace(sb[i])) return false;
            return !quoted;
        }

        void End()
        {
            var item = quoted ? sb.ToString() : sb.ToString().Trim();
            result.Add(new Piece(!quoted && item.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : item, key));
            sb.Clear();
            (quoted, key) = (false, null);
        }
    }

    private static DnpDbException NotOne(string s, SqlType to) => Err.Make("22018", $"Conversion Error: Type VARCHAR with value '{s}' can't be cast to the destination type {NameOf(to)}");

    private static SqlValue ReadNested(string s, SqlType to, TimeZoneInfo? zone)
    {
        switch (to.Variant)
        {
            case Variant.Struct:
            {
                var fields = new SqlValue[to.Fields!.Length];
                if (Pieces(s, '(', ')', '\0') is { } row)
                {
                    if (row.Count != fields.Length) throw NotOne(s, to);
                    return SqlValue.Array([.. row.Select((p, i) => One(p.Text, to.Fields[i].Type))]);
                }
                foreach (var p in Pieces(s, '{', '}', ':') ?? throw NotOne(s, to))
                {
                    if (p.Key == null || FieldOf(to, p.Key) is var at && at < 0) throw NotOne(s, to);
                    fields[at] = One(p.Text, to.Fields[at].Type);
                }
                return SqlValue.Array(fields);
            }
            case Variant.Tuple:
            {
                var row = Pieces(s, '(', ')', '\0');
                if (row == null || row.Count != to.Fields!.Length) throw NotOne(s, to);
                return SqlValue.Array([.. row.Select((p, i) => One(p.Text, to.Fields[i].Type))]);
            }
            case Variant.Map:
                return MapFrom((Pieces(s, '{', '}', '=') ?? throw NotOne(s, to)).ConvertAll(p => p.Key == null ? throw NotOne(s, to) : (One(p.Key, to.Fields![0].Type), One(p.Text, to.Fields[1].Type))));
            case Variant.Union:
                // The first member that takes it; text is there for the rest
                for (var i = 0; i < to.Fields!.Length; i++)
                    if (IsText(to.Fields[i].Type)) return Tagged(i, SqlValue.Str(s));
                for (var i = 0; i < to.Fields.Length; i++)
                    try { return Tagged(i, Read(s, to.Fields[i].Type, zone)); }
                    catch (DnpDbException) { }
                throw NotOne(s, to);
            default:
                return Sized(SqlValue.Array([.. (Pieces(s, '[', ']', '\0') ?? throw NotOne(s, to)).Select(p => One(p.Text, to.Element!))]), to);
        }

        SqlValue One(string? text, SqlType type) => text == null ? SqlValue.Null : Read(text, type, zone);
    }

    public static SqlValue Tagged(int member, in SqlValue v) => SqlValue.Array([SqlValue.Int(member), v]);

    public static SqlValue MapFrom(IReadOnlyCollection<(SqlValue Key, SqlValue Value)> entries)
    {
        var seen = new HashSet<SqlValue[]>(RowComparer.Whole);
        foreach (var (key, _) in entries)
        {
            if (key.IsNull) throw Err.Make("22004", "Invalid Input Error: Map keys can not be NULL.");
            if (!seen.Add([key])) throw Err.Make("22023", "Invalid Input Error: Map keys must be unique.");
        }
        return SqlValue.Array([.. entries.Select(e => SqlValue.Array([e.Key, e.Value]))]);
    }

    // ---- Conversions

    /// <summary>Why one of these types cannot become the other, if it cannot.</summary>
    public static DnpDbException? NotNested(SqlType a, SqlType b)
    {
        if (a.Variant == Variant.Struct && b.Variant == Variant.Struct && !Array.Exists(a.Fields!, f => FieldOf(b, f.Name) >= 0))
            return Err.Make("42846", $"Binder Error: STRUCT to STRUCT cast must have at least one matching member, inputs are ({NameOf(a)}) and ({NameOf(b)})");
        if (IsStruct(a) && IsStruct(b) && a.Variant != b.Variant && a.Fields!.Length != b.Fields!.Length) return Err.Make("42846", $"Binder Error: Mismatch in number of struct fields, inputs are ({NameOf(a)}) and ({NameOf(b)})");
        if (IsUnion(b) && !IsUnion(a) && Member(a, b) < 0) return Err.Make("42846", $"Conversion Error: Type {NameOf(a)} can't be cast as {NameOf(b)}. {NameOf(a)} can't be implicitly cast to any of the union member types: {string.Join(", ", b.Fields!.Select(f => NameOf(f.Type)))}");
        return null;
    }

    private static bool CanNest(SqlType a, SqlType b)
    {
        if (IsUnion(b) && !IsUnion(a)) return Member(a, b) >= 0;
        if (IsStruct(a) && IsStruct(b))
            return a.Variant == Variant.Struct && b.Variant == Variant.Struct ? Array.TrueForAll(a.Fields!, f => FieldOf(b, f.Name) is var at && (at < 0 || CanCast(f.Type, b.Fields![at].Type)))
                : a.Fields!.Length == b.Fields!.Length && a.Fields.Zip(b.Fields).All(p => CanCast(p.First.Type, p.Second.Type));
        return a.Variant == b.Variant && a.Fields != null && a.Fields.Length <= b.Fields!.Length && a.Fields.Zip(b.Fields).All(p => CanCast(p.First.Type, p.Second.Type));
    }

    // The member of a union for a value: the one of its type, or the one that costs least
    private static int Member(SqlType a, SqlType union)
    {
        var at = Array.FindIndex(union.Fields!, f => f.Type == Plain(a));
        if (at >= 0) return at;
        var best = int.MaxValue;
        for (var i = 0; i < union.Fields!.Length; i++)
            if (DuckDbFunctions.Cost(a, union.Fields[i].Type) is >= 0 and var cost && cost < best) (at, best) = (i, cost);
        return at;
    }

    private static SqlValue CastNested(in SqlValue v, SqlType from, SqlType to, TimeZoneInfo? zone)
    {
        if (IsUnion(to))
        {
            if (!IsUnion(from)) { var at = Member(from, to); return at < 0 ? throw NoCast(from, to) : Tagged(at, Cast(v, from, to.Fields![at].Type, zone)); }
            var was = (int)v.AsArray[0].Bits;
            var now = FieldOf(to, from.Fields![was].Name);
            return now < 0 ? throw NoCast(from, to) : Tagged(now, Cast(v.AsArray[1], from.Fields[was].Type, to.Fields![now].Type, zone));
        }
        if (v.Kind != Kind.Array || from.Fields is not { } fields) throw NoCast(from, to);
        var items = v.AsArray;
        if (IsMap(to) && IsMap(from)) return MapFrom([.. items.Select(x => (Cast(x.AsArray[0], fields[0].Type, to.Fields![0].Type, zone), Cast(x.AsArray[1], fields[1].Type, to.Fields[1].Type, zone)))]);
        if (!IsStruct(to) || !IsStruct(from)) throw NoCast(from, to);
        var result = new SqlValue[to.Fields!.Length];
        for (var i = 0; i < items.Length; i++)
        {
            var at = from.Variant == Variant.Struct && to.Variant == Variant.Struct ? FieldOf(to, fields[i].Name) : i;
            if (at >= 0) result[at] = Cast(items[i], fields[i].Type, to.Fields[at].Type, zone);
        }
        return SqlValue.Array(result);
    }

    private static SqlType? CommonNested(SqlType a, SqlType b)
    {
        if (IsMap(a) && IsMap(b)) return Common(a.Fields![0].Type, b.Fields![0].Type) is { } key && Common(a.Fields[1].Type, b.Fields[1].Type) is { } value ? MapOf(key, value) : null;
        if (!IsStruct(a) || !IsStruct(b)) return a == b ? a : null;
        if (a.Variant == Variant.Struct && b.Variant == Variant.Struct)
        {
            var fields = new List<Col>();
            foreach (var f in a.Fields!)
            {
                var at = FieldOf(b, f.Name);
                if (at < 0) { fields.Add(f); continue; }
                if (Common(f.Type, b.Fields![at].Type) is not { } type) return null;
                fields.Add(f with { Type = type });
            }
            fields.AddRange(b.Fields!.Where(f => FieldOf(a, f.Name) < 0));
            return StructOf(fields);
        }
        if (a.Fields!.Length != b.Fields!.Length) return null;
        var types = a.Fields.Zip(b.Fields, (x, y) => Common(x.Type, y.Type)).ToArray();
        return Array.Exists(types, t => t == null) ? null : WithFields(a.Variant == Variant.Struct ? a : b, types!);
    }

    // ---- JSON

    private static string NestedJson(in SqlValue v, SqlType t, TimeZoneInfo? zone)
    {
        var items = v.AsArray;
        return t.Variant switch
        {
            Variant.Struct => "{" + string.Join(",", items.Select((x, i) => Quote(t.Fields![i].Name) + ":" + ToJson(x, t.Fields[i].Type, zone))) + "}",
            Variant.Tuple => "[" + string.Join(",", items.Select((x, i) => ToJson(x, t.Fields![i].Type, zone))) + "]",
            Variant.Map => "{" + string.Join(",", items.Select(x => Quote(Write(x.AsArray[0], t.Fields![0].Type, zone)) + ":" + ToJson(x.AsArray[1], t.Fields[1].Type, zone))) + "}",
            Variant.Union => "{" + Quote(t.Fields![items[0].Bits].Name) + ":" + ToJson(items[1], t.Fields[items[0].Bits].Type, zone) + "}",
            _ => "[" + string.Join(",", items.Select(x => ToJson(x, t.Element ?? SqlType.VarChar, zone))) + "]"
        };
    }

    /// <summary>A value of JSON as one of SQL. What has no such form is an error, or NULL if it may be wrong.</summary>
    public static SqlValue FromJson(JsonElement e, SqlType to, TimeZoneInfo? zone, bool strict = true, bool exact = false, bool lacking = false)
    {
        if (e.ValueKind == JsonValueKind.Null) return SqlValue.Null;
        if (to.Code == SqlTypeCode.Json) return SqlValue.Json(lacking ? DuckDbJson.Compact(e) : DuckDbJson.Raw(e));
        if (to.Code != SqlTypeCode.Array || IsUnion(to))
        {
            if (e.ValueKind is JsonValueKind.Object or JsonValueKind.Array && !IsText(to)) return Bad($"Failed to cast value to {(to.IsNumber ? "numerical" : NameOf(to).ToLowerInvariant())}: {DuckDbJson.Raw(e)}");
            try { return Read(e.ValueKind == JsonValueKind.String ? e.GetString()! : DuckDbJson.Raw(e), to, zone); }
            catch (DnpDbException) when (!strict) { return SqlValue.Null; }
            catch (DnpDbException) { return Bad($"Failed to cast value{(to.IsNumber ? " to numerical" : "")}: {DuckDbJson.Raw(e)}"); }
        }
        switch (to.Variant)
        {
            case Variant.Struct:
                if (e.ValueKind != JsonValueKind.Object) return Bad("Expected OBJECT, but got " + DuckDbJson.TypeOf(e) + ": " + DuckDbJson.Raw(e));
                if (strict && !lacking && Array.Find(to.Fields!, f => DuckDbJson.Member(e, f.Name) == null) is { Name: { } lost }) return Bad($"Object {DuckDbJson.Compact(e)} does not have key \"{lost}\"");
                if (exact && e.EnumerateObject().FirstOrDefault(p => FieldOf(to, p.Name) < 0) is { Value.ValueKind: not JsonValueKind.Undefined } more) return Bad($"Object {DuckDbJson.Compact(e)} has unknown key \"{more.Name}\"");
                return SqlValue.Array(Array.ConvertAll(to.Fields!, f => DuckDbJson.Member(e, f.Name) is { } x ? FromJson(x, f.Type, zone, strict, exact, lacking) : SqlValue.Null));
            case Variant.Map:
                if (e.ValueKind != JsonValueKind.Object) return Bad("Expected OBJECT, but got " + DuckDbJson.TypeOf(e) + ": " + DuckDbJson.Raw(e));
                return MapFrom([.. e.EnumerateObject().Select(p => (Read(p.Name, to.Fields![0].Type, zone), FromJson(p.Value, to.Fields[1].Type, zone, strict, exact, lacking)))]);
            case Variant.Tuple:
                if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != to.Fields!.Length) return Bad("Expected ARRAY, but got " + DuckDbJson.TypeOf(e) + ": " + DuckDbJson.Raw(e));
                return SqlValue.Array([.. e.EnumerateArray().Select((x, i) => FromJson(x, to.Fields[i].Type, zone, strict, exact))]);
            default:
                if (e.ValueKind != JsonValueKind.Array) return Bad("Expected ARRAY, but got " + DuckDbJson.TypeOf(e) + ": " + DuckDbJson.Raw(e));
                return Sized(SqlValue.Array([.. e.EnumerateArray().Select(x => FromJson(x, to.Element!, zone, strict, exact, lacking))]), to);
        }

        SqlValue Bad(string why) => strict ? throw Err.Make("22018", "Invalid Input Error: " + why) : SqlValue.Null;
    }
}
