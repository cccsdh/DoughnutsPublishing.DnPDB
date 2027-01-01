using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class DuckDbFiles
{
    private static readonly HashSet<string> JsonOptions =
    [
        "auto_detect", "columns", "compression", "convert_strings_to_integers", "dateformat", "date_format", "field_appearance_threshold", "filename", "format", "hive_partitioning", "hive_types", "hive_types_autocast", "ignore_errors",
        "map_inference_threshold", "maximum_depth", "maximum_object_size", "maximum_sample_files", "records", "sample_size", "timestampformat", "timestamp_format", "union_by_name", "array"
    ];

    /// <summary>Where the documents of a file begin and end. In an array, they are its elements.</summary>
    private static List<(int From, int To)> Documents(string path, string s, string format)
    {
        var all = new List<(int, int)>();
        var i = 0;
        Blank();
        var list = i < s.Length && s[i] == '[' && format is "auto" or "array";
        if (format == "array" && !list && i < s.Length) throw Err.Make("22032", $"Invalid Input Error: Expected top-level JSON array with format='array', but first character is '{s[i]}' in file \"{path}\".");
        if (list) i++;
        while (true)
        {
            Blank();
            if (i >= s.Length) { if (list) throw Cut(); return all; }
            if (list && s[i] == ']') return all;
            var from = i;
            var depth = 0;
            do
            {
                if (i >= s.Length) throw Cut();
                switch (s[i])
                {
                    case '"':
                        for (i++; i < s.Length && s[i] != '"'; i++) if (s[i] == '\\') i++;
                        if (i >= s.Length) throw Cut();
                        i++;
                        break;
                    case '{' or '[': depth++; i++; break;
                    case '}' or ']': depth--; i++; break;
                    default:
                        if (depth > 0) i++;
                        else while (i < s.Length && s[i] is not (',' or ']' or '}' or '{' or '[' or '"' or ' ' or '\t' or '\r' or '\n')) i++;
                        break;
                }
                if (i == from) throw Bad(0, "unexpected character");
            }
            while (depth > 0);
            if (!DuckDbJson.IsValid(s[from..i])) throw Bad(0, DuckDbJson.Fault(s[from..i]) is { } why && why.IndexOf(": ", StringComparison.Ordinal) is > 0 and var at ? why[(at + 2)..].Split(".  Input")[0] : "unexpected character");
            all.Add((from, i));
            Blank();
            if (i < s.Length && s[i] == ',' && list) i++;
            else if (list && i < s.Length && s[i] != ']') throw Bad(0, "unexpected character");
        }

        void Blank() { while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\r') i++; }
        DnpDbException Cut() => Bad(s.Length + 1, "unexpected end of data");
        DnpDbException Bad(int at, string why) => Err.Make("22032", $"Invalid Input Error: Malformed JSON in file \"{path}\", at byte {Encoding.UTF8.GetByteCount(s.AsSpan(0, Math.Min(at == 0 ? i : at, s.Length))) + (at > s.Length ? 1 : 0)} in record/value {all.Count + 2}: {why}.");
    }

    /// <summary>What a part of the documents looks like: a type, or the fields or the element that it has.</summary>
    private sealed class Shape
    {
        public SqlType? Type;
        public List<(string Name, Shape Shape)>? Fields;
        public Shape? Element;
        // Values that no type describes
        public bool Mixed;
        public List<string>? Texts;

        public void See(JsonElement e, int depth)
        {
            if (e.ValueKind == JsonValueKind.Null || Mixed) return;
            if (depth == 0) { Mixed = true; return; }
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    if (Type != null || Element != null || Texts != null) { Mixed = true; return; }
                    Fields ??= [];
                    foreach (var p in e.EnumerateObject())
                    {
                        var at = Fields.FindIndex(f => f.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
                        if (at < 0) { at = Fields.Count; Fields.Add((p.Name, new Shape())); }
                        Fields[at].Shape.See(p.Value, depth - 1);
                    }
                    break;
                case JsonValueKind.Array:
                    if (Type != null || Fields != null || Texts != null) { Mixed = true; return; }
                    Element ??= new Shape();
                    foreach (var x in e.EnumerateArray()) Element.See(x, depth - 1);
                    break;
                case JsonValueKind.String:
                    if (Type != null || Fields != null || Element != null) { Mixed = true; return; }
                    (Texts ??= []).Add(e.GetString()!);
                    break;
                default:
                    if (Fields != null || Element != null || Texts != null) { Mixed = true; return; }
                    var t = e.ValueKind is JsonValueKind.True or JsonValueKind.False ? SqlType.Boolean : DuckDbJson.Raw(e) is var n && n.AsSpan().IndexOfAnyExcept("-0123456789") >= 0 ? SqlType.Double
                        : long.TryParse(n, out _) ? SqlType.BigInt : ulong.TryParse(n, out _) ? DuckDbText.Ubigint : SqlType.Double;
                    if (Type == null || Type == t) Type = t;
                    else if (Type.Code == SqlTypeCode.Boolean || t.Code == SqlTypeCode.Boolean) Mixed = true;
                    else Type = Type == SqlType.Double || t == SqlType.Double ? SqlType.Double : DuckDbText.Hugeint;
                    break;
            }
        }

        private static readonly SqlType[] OfTexts = [SqlType.Date, DuckDbText.Time, DuckDbText.Timestamp, DuckDbText.TimestampTz];

        /// <summary>The type. What is only NULL has none, which is JSON inside a list.</summary>
        public SqlType Found(Formats formats, bool inside) => Mixed ? SqlType.Json : Type ?? (Texts != null
            ? Texts.TrueForAll(s => s.Length == 36 && Guid.TryParseExact(s, "D", out _)) ? SqlType.Uuid : Texts.TrueForAll(s => s.Length > 0) ? Guess(Texts, formats, OfTexts) : SqlType.VarChar
            : Element != null ? SqlType.ArrayOf(Element.Found(formats, true)) : Fields == null || Fields.Count == 0 ? Fields == null && !inside ? SqlType.Null : SqlType.Json
            : DuckDbText.StructOf(Fields.Select(f => new Col(f.Name, f.Shape.Found(formats, true)))));
    }

    public static FileRows Json(List<string> paths, FileOptions o, string format, (string Name, SqlType Type)[]? table = null)
    {
        o.Check("json", JsonOptions);
        format = o.Text("format")?.ToLowerInvariant() switch
        {
            null or "auto" => format, "json" when table != null => format, "array" => "array", "newline_delimited" or "nd" => "newline_delimited", "unstructured" => "unstructured",
            var x => throw Err.Make("22023", $"Binder Error: format must be one of ['auto', 'unstructured', 'newline_delimited', 'array'], not '{x}'")
        };
        if (o.Flag("array") == true) format = "array";
        var formats = new Formats { Date = o.Text("dateformat", "date_format") is { } d && d != "iso" ? d : null, Timestamp = o.Text("timestampformat", "timestamp_format") is { } t && t != "iso" ? t : null };
        formats.Fixed = formats.Date != null;
        var loose = o.Flag("ignore_errors") == true;
        var columns = table ?? o.Types("columns");
        var depth = o.Number("maximum_depth") is { } most and >= 0 ? most : int.MaxValue;
        var sample = o.Number("sample_size") is { } size ? size < 0 ? int.MaxValue : size : 20480;
        var texts = paths.ConvertAll(p => (Path: p, Text: Text(p, o.Text("compression"))));
        var documents = texts.ConvertAll(x => Documents(x.Path, x.Text, format));

        // Together, the files say what the types are
        var shape = new Shape();
        var records = o.Text("records")?.ToLowerInvariant() switch { null or "auto" => (bool?)null, "true" => true, "false" => false, var x => throw Err.Make("22023", $"Binder Error: read_json requires \"records\" to be one of ['auto', 'true', 'false'], not '{x}'") };
        if (columns == null)
        {
            foreach (var ((_, text), list) in texts.Zip(documents))
                foreach (var (from, to) in list.Take(sample)) { using var one = DuckDbJson.Open(text[from..to]); shape.See(one.RootElement, depth); }
            var found = shape.Found(formats, false);
            if (records != false && !shape.Mixed && shape.Fields is { Count: > 0 } && DuckDbText.IsStruct(found)) columns = [.. shape.Fields.Select(f => (f.Name, f.Shape.Found(formats, false)))];
            else if (records == true && documents.Exists(x => x.Count > 0)) throw Err.Make("42804", "Binder Error: json_read expected records, but got non-record JSON instead.");
            else { columns = [("json", found.IsNull ? SqlType.Json : found)]; records = false; }
        }
        else records ??= true;
        var (cols, rows) = (Array.ConvertAll(columns, c => new Col(c.Name, c.Type)), records != false);
        return Joined([.. texts.Zip(documents, (x, list) => (x.Path, cols, (Func<Ctx, IEnumerable<SqlValue[]>>)(c => Read(x.Path, x.Text, list, c.Zone))))], o);

        IEnumerable<SqlValue[]> Read(string path, string text, List<(int From, int To)> list, TimeZoneInfo? zone)
        {
            var at = 0;
            foreach (var (from, to) in list)
            {
                at++;
                using var one = DuckDbJson.Open(text[from..to]);
                var row = new SqlValue[cols.Length];
                try
                {
                    if (rows && one.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw Err.Make("22018", $"Invalid Input Error: Expected OBJECT, but got {DuckDbJson.TypeOf(one.RootElement)}: {DuckDbJson.Raw(one.RootElement)}");
                    for (var i = 0; i < cols.Length; i++) row[i] = !rows ? As(one.RootElement, cols[i].Type, zone) : one.RootElement.ValueKind == JsonValueKind.Object && DuckDbJson.Member(one.RootElement, cols[i].Name) is { } v ? As(v, cols[i].Type, zone) : SqlValue.Null;
                }
                catch (DnpDbException) when (loose) { continue; }
                catch (DnpDbException ex) { throw Err.Make("22032", $"Invalid Input Error: JSON transform error in file \"{path}\", in record/value {at}: {ex.Message.Split(": ", 2)[^1]}"); }
                yield return row;
            }
        }

        SqlValue As(JsonElement e, SqlType type, TimeZoneInfo? zone) => e.ValueKind == JsonValueKind.String && (type.Code == SqlTypeCode.Date && formats.Date != null || type.Code is SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz && formats.Timestamp != null)
            ? Value(e.GetString()!, type, formats, zone) : DuckDbText.FromJson(e, type, zone, lacking: true);
    }

    /// <summary>read_json_objects: the documents as they are.</summary>
    public static FileRows Objects(List<string> paths, FileOptions o, string format)
    {
        o.Check("json", JsonOptions);
        return Joined(paths.ConvertAll(p =>
        {
            var text = Text(p, o.Text("compression"));
            var list = Documents(p, text, o.Text("format") is { } f and not "auto" ? f : format);
            return (p, new[] { new Col("json", SqlType.Json) }, (Func<Ctx, IEnumerable<SqlValue[]>>)(_ => list.Select(x => new[] { SqlValue.Json(text[x.From..x.To]) })));
        }), o);
    }
}
