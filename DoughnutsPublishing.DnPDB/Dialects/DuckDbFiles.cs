using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a function such as read_csv gives.</summary>
internal sealed record FileRows(Col[] Cols, Func<Ctx, IEnumerable<SqlValue[]>> Rows);

/// <summary>The options of a function or of COPY, by their names in small letters.</summary>
internal sealed class FileOptions(string function, bool copy, Func<string, SqlType> typeOf)
{
    private readonly Dictionary<string, (SqlValue Value, SqlType Type)> _all = [];
    public string Function => function;
    public void Add(string name, SqlValue value, SqlType type) => _all[name.ToLowerInvariant()] = (value, type);
    public bool Has(string name) => _all.ContainsKey(name);

    /// <summary>The names that nothing knows are errors.</summary>
    public void Check(string format, HashSet<string> known)
    {
        foreach (var name in _all.Keys)
            if (!known.Contains(name))
                throw copy ? Err.Make("0A000", $"Not implemented Error: Unrecognized option \"{name}\" for {format}") : Err.Make("42703", $"Binder Error: Invalid named parameter \"{name}\" for function {function}");
    }

    public string? Text(params ReadOnlySpan<string> names)
    {
        foreach (var n in names) if (_all.TryGetValue(n, out var v) && !v.Value.IsNull) return DuckDbText.Write(v.Value, DuckDbText.Plain(v.Type), null);
        return null;
    }

    public bool? Flag(string name) => !_all.TryGetValue(name, out var v) ? null : v.Value.IsNull ? true
        : v.Value.Kind switch { Kind.Boolean => v.Value.IsTrue, Kind.Integer => v.Value.Bits != 0, _ => Text(name)!.ToLowerInvariant() is "true" or "1" or "on" or "yes" };

    public int? Number(string name) => Text(name) is not { } s ? null : int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : throw Err.Make("22018", $"Binder Error: {name} takes a whole number, not \"{s}\"");

    public string[]? List(params ReadOnlySpan<string> names)
    {
        foreach (var n in names)
            if (_all.TryGetValue(n, out var v) && !v.Value.IsNull) return v.Value.Kind == Kind.Array ? [.. v.Value.AsArray.Select(x => x.IsNull ? "" : DuckDbText.Write(x, v.Type.Element ?? SqlType.VarChar, null))] : [Text(n)!];
        return null;
    }

    /// <summary>{'a': 'INTEGER'}</summary>
    public (string Name, SqlType Type)[]? Types(params ReadOnlySpan<string> names)
    {
        foreach (var n in names)
            if (_all.TryGetValue(n, out var v) && DuckDbText.IsStruct(v.Type)) return [.. v.Type.Fields!.Select((f, i) => (f.Name, typeOf(v.Value.AsArray[i].AsString)))];
        return null;
    }

    public SqlType TypeOf(string name) => typeOf(name);
}

/// <summary>Files of text that DuckDB reads and writes as tables.</summary>
internal static partial class DuckDbFiles
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // ---- Paths

    private static readonly string[] Csvs = [".csv", ".tsv", ".csv.gz", ".tsv.gz"], Jsons = [".json", ".jsonl", ".ndjson", ".json.gz", ".jsonl.gz", ".ndjson.gz"];

    /// <summary>The function that reads a file which stands where a table could.</summary>
    public static string? FunctionFor(string path)
    {
        var p = path.ToLowerInvariant();
        return Array.Exists(Csvs, p.EndsWith) ? "read_csv_auto" : Array.Exists(Jsons, p.EndsWith) ? "read_json_auto" : p.EndsWith(".parquet") ? "read_parquet" : null;
    }

    private static readonly char[] Wild = ['*', '?', '['];

    /// <summary>Only files of this computer can be used.</summary>
    public static string Local(string path)
    {
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) path = path[5..] is ['/', '/', .. var rest] ? rest.StartsWith('/') && OperatingSystem.IsWindows() ? rest[1..] : rest : path[5..];
        return Regex.IsMatch(path, "^[A-Za-z][A-Za-z0-9+.-]+://") ? throw Err.Make("0A000", $"Not implemented Error: Only local files can be used, not \"{path}\"") : path;
    }

    /// <summary>The files of a pattern, in order.</summary>
    public static List<string> Find(string pattern, bool must = true)
    {
        pattern = Local(pattern);
        var found = new List<string>();
        if (pattern.IndexOfAny(Wild) < 0) { if (File.Exists(pattern)) found.Add(pattern); }
        else
        {
            var parts = pattern.Split('/', '\\');
            var first = Array.FindIndex(parts, p => p.IndexOfAny(Wild) >= 0);
            Walk(string.Join('/', parts[..first]) + (first > 0 ? "/" : ""), first);
            found.Sort(StringComparer.Ordinal);

            void Walk(string folder, int at)
            {
                if (!Directory.Exists(folder.Length == 0 ? "." : folder)) return;
                var last = at == parts.Length - 1;
                if (parts[at] == "**")
                {
                    if (last) { foreach (var f in Names(folder, false)) found.Add(folder + f); }
                    else Walk(folder, at + 1);
                    foreach (var d in Names(folder, true)) Walk(folder + d + "/", at);
                    return;
                }
                var match = new Regex("^" + Regex.Replace(Regex.Escape(parts[at]), @"\\\*|\\\?|\\\[(!?)(.*?)\]", m => m.Value switch { "\\*" => ".*", "\\?" => ".", _ => $"[{(m.Groups[1].Length > 0 ? "^" : "")}{m.Groups[2].Value}]" }) + "$", RegexOptions.Singleline);
                foreach (var n in Names(folder, !last).Where(n => match.IsMatch(n))) if (last) found.Add(folder + n); else Walk(folder + n + "/", at + 1);
            }

            static IEnumerable<string> Names(string folder, bool folders)
            {
                var at = folder.Length == 0 ? "." : folder;
                return (folders ? Directory.GetDirectories(at) : Directory.GetFiles(at)).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal);
            }
        }
        return found.Count > 0 || !must ? found : throw Err.Make("58P01", $"IO Error: No files found that match the pattern \"{pattern}\"");
    }

    public static byte[] Bytes(string path, string? compression = null)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var all = new MemoryStream();
            if (Gzipped(path, compression)) { using var plain = new GZipStream(file, CompressionMode.Decompress); plain.CopyTo(all); }
            else file.CopyTo(all);
            return all.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { throw Err.Make("58030", $"IO Error: Cannot open file \"{path}\": {ex.Message}"); }
    }

    private static bool Gzipped(string path, string? compression) => compression?.ToLowerInvariant() switch
    {
        null or "auto" or "auto_detect" => path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase), "gzip" => true, "none" or "uncompressed" => false,
        _ => throw Err.Make("0A000", $"Not implemented Error: Compression \"{compression}\" is not supported, only gzip")
    };

    public static string Text(string path, string? compression = null)
    {
        var bytes = Bytes(path, compression).AsSpan();
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw Err.Make("22021", $"Invalid Input Error: The file \"{path}\" is not UTF-8"); }
    }

    /// <summary>Writes a file under another name first, so that one that is there stays if something goes wrong.</summary>
    public static void Write(string path, string? compression, Action<Stream> write)
    {
        path = Local(path);
        var temporary = Path.Combine(Path.GetDirectoryName(path) is { Length: > 0 } d ? d : ".", $"tmp_{Guid.NewGuid():N}_{Path.GetFileName(path)}");
        try
        {
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    if (Gzipped(path, compression)) { using var packed = new GZipStream(file, CompressionLevel.Fastest); write(packed); }
                    else write(file);
                }
                File.Move(temporary, path, true);
            }
            catch { File.Delete(temporary); throw; }
        }
        catch (DirectoryNotFoundException) { throw Err.Make("58P01", $"IO Error: Cannot open file \"{path.Replace('/', Path.DirectorySeparatorChar)}\": The system cannot find the path specified."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Err.Make("58030", $"IO Error: Cannot open file \"{path}\": {ex.Message}"); }
    }

    // ---- What all readers share: several files, their names, and values in the names of their folders

    private static readonly Regex Key = new("^([^=]+)=(.*)$");

    private static FileRows Joined(List<(string Path, Col[] Cols, Func<Ctx, IEnumerable<SqlValue[]>> Rows)> files, FileOptions o)
    {
        var cols = new List<Col>(files[0].Cols);
        var byName = o.Flag("union_by_name") == true;
        if (byName)
            foreach (var f in files.Skip(1))
                foreach (var c in f.Cols)
                {
                    var at = cols.FindIndex(x => x.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
                    if (at < 0) cols.Add(c);
                    else if (cols[at].Type != c.Type) cols[at] = c with { Type = DuckDbText.Common(cols[at].Type, c.Type) ?? SqlType.VarChar };
                }
        var width = cols.Count;
        // The name of the file
        var named = o.Text("filename") is { } f0 && f0 != "false" ? f0 == "true" ? "filename" : f0 : null;
        if (named != null) cols.Add(new Col(named, SqlType.VarChar));
        // a=1/b=x/data.csv
        var keys = files.ConvertAll(f => f.Path.Split('/', '\\')[..^1].Select(p => Key.Match(p)).Where(m => m.Success).ToDictionary(m => m.Groups[1].Value, m => Uri.UnescapeDataString(m.Groups[2].Value)));
        var hive = o.Flag("hive_partitioning") != false && keys.TrueForAll(k => k.Count > 0 && k.Keys.SequenceEqual(keys[0].Keys)) ? keys[0].Keys.ToArray() : [];
        var hiveTypes = o.Types("hive_types");
        var parts = new List<(string Key, int At, SqlType Type)>();
        foreach (var k in hive)
        {
            var type = Array.Find(hiveTypes ?? [], t => t.Name.Equals(k, StringComparison.OrdinalIgnoreCase)).Type
                ?? (o.Flag("hive_types_autocast") == false ? SqlType.VarChar : Guess(keys.ConvertAll(x => x[k]), new Formats(), [SqlType.Date, DuckDbText.Timestamp, SqlType.BigInt]));
            var at = cols.FindIndex(x => x.Name.Equals(k, StringComparison.OrdinalIgnoreCase));
            if (at < 0) { at = cols.Count; cols.Add(new Col(k, type)); } else cols[at] = new Col(k, type);
            parts.Add((k, at, type));
        }
        Col[] all = [.. cols];
        return new(all, c => files.SelectMany((f, n) =>
        {
            var to = byName ? Array.ConvertAll(f.Cols, x => cols.FindIndex(y => y.Name.Equals(x.Name, StringComparison.OrdinalIgnoreCase))) : null;
            return f.Rows(c).Select(row =>
            {
                if (to == null && all.Length == row.Length) return row;
                var r = new SqlValue[all.Length];
                for (var i = 0; i < row.Length; i++) { var at = to?[i] ?? i; r[at] = f.Cols[i].Type == all[at].Type ? row[i] : DuckDbText.Cast(row[i], f.Cols[i].Type, all[at].Type, c.Zone); }
                if (named != null) r[width] = SqlValue.Str(f.Path);
                foreach (var (key, at, type) in parts) r[at] = DuckDbText.Read(keys[n][key], type, c.Zone);
                return r;
            });
        }));
    }

    // ---- Types of texts

    /// <summary>The forms of dates in a file, which are the same in all of its columns.</summary>
    private sealed class Formats
    {
        public string? Date, Timestamp;
        public char Decimal = '.';
        public char Thousands;
        public bool Fixed;
    }

    private static readonly string[] DateOrders = ["%Y{0}%m{0}%d", "%d{0}%m{0}%Y", "%d{0}%m{0}%y", "%m{0}%d{0}%Y", "%m{0}%d{0}%y", "%y{0}%m{0}%d"];

    [GeneratedRegex(@"^\s*-?(0|[1-9]\d*)\s*$")] private static partial Regex Whole();
    [GeneratedRegex(@"^\s*-?((0|[1-9]\d*)(\.\d*)?|\.\d+)([eE][+-]?\d+)?\s*$")] private static partial Regex Real();
    [GeneratedRegex(@"^\s*\d{1,2}:\d{2}(:\d{2}(\.\d+)?)?\s*$")] private static partial Regex Clock();
    [GeneratedRegex(@"^\s*\d{1,4}([-/. ])\d{1,2}\1\d{1,4}\s*$")] private static partial Regex Day();
    [GeneratedRegex(@"^\s*\d{4}-\d{1,2}-\d{1,2}\s*$")] private static partial Regex IsoDay();
    [GeneratedRegex(@"\d{1,2}:\d{2}(:\d{2}(\.\d+)?)?\s*(Z|UTC|[+-]\d{2}(:?\d{2})?)\s*$")] private static partial Regex Zoned();

    private static readonly SqlType[] Candidates = [SqlType.Boolean, SqlType.BigInt, DuckDbText.Hugeint, SqlType.Double, DuckDbText.Time, SqlType.Date, DuckDbText.Timestamp, DuckDbText.TimestampTz];

    /// <summary>The first type that all texts have.</summary>
    private static SqlType Guess(List<string> values, Formats f, SqlType[] candidates)
    {
        if (values.Count == 0) return SqlType.VarChar;
        foreach (var t in candidates)
        {
            if (t.Code == SqlTypeCode.Date)
            {
                // The first column of dates chooses their form
                if (f.Date != null) { if (values.TrueForAll(v => Is(v, t, f))) return t; continue; }
                if (!values.TrueForAll(v => Day().IsMatch(v))) continue;
                var mark = Day().Match(values[0]).Groups[1].Value;
                foreach (var order in DateOrders)
                {
                    var tried = new Formats { Date = string.Format(order, mark) };
                    if (!values.TrueForAll(v => Is(v, t, tried))) continue;
                    f.Date = tried.Date;
                    return t;
                }
                continue;
            }
            if (values.TrueForAll(v => Is(v, t, f))) return t;
        }
        return SqlType.VarChar;
    }

    private static bool Is(string s, SqlType t, Formats f)
    {
        switch (t.Code)
        {
            case SqlTypeCode.Boolean: return s.Trim().ToLowerInvariant() is "true" or "false" or "t" or "f" or "yes" or "no";
            case SqlTypeCode.BigInt: return Whole().IsMatch(s) && long.TryParse(s, NumberStyles.Integer, Inv, out _);
            case SqlTypeCode.Numeric: return Whole().IsMatch(s) && decimal.TryParse(s, NumberStyles.Integer, Inv, out _);
            case SqlTypeCode.Double:
                if (f.Thousands != 0) s = s.Replace(f.Thousands.ToString(), "");
                if (f.Decimal != '.') { if (s.Contains('.')) return false; s = s.Replace(f.Decimal, '.'); }
                return Real().IsMatch(s) || s.Trim().ToLowerInvariant() is "nan" or "inf" or "-inf" or "infinity" or "-infinity";
            case SqlTypeCode.Time: return Clock().IsMatch(s) && Read(s, t);
            case SqlTypeCode.Date: return f.Date is { } own ? DuckDbFunctions.Parsed(s.Trim(), own) != null : IsoDay().IsMatch(s) && Read(s, t);
            case SqlTypeCode.Timestamp: return f.Timestamp is { } format ? DuckDbFunctions.Parsed(s.Trim(), format) != null : char.IsAsciiDigit(s.TrimStart().FirstOrDefault()) && s.AsSpan().IndexOfAny('-', '/') > 0 && !Zoned().IsMatch(s) && Read(s, t);
            case SqlTypeCode.TimestampTz: return char.IsAsciiDigit(s.TrimStart().FirstOrDefault()) && Zoned().IsMatch(s) && Read(s, t);
            default: return true;
        }

        static bool Read(string s, SqlType t) { try { DuckDbText.Read(s, t, TimeZoneInfo.Utc); return true; } catch (DnpDbException) { return false; } }
    }

    private static SqlValue Value(string s, SqlType t, Formats f, TimeZoneInfo? zone)
    {
        if (DuckDbText.IsText(t) && t.Code != SqlTypeCode.Json) return SqlValue.Str(s);
        switch (t.Code)
        {
            case SqlTypeCode.Date when f.Date is { } form && (f.Fixed || form != "%Y-%m-%d"):
                return DuckDbFunctions.Parsed(s.Trim(), form) is { } day ? SqlValue.Date(DateOnly.FromDateTime(new DateTime(day.Ticks))) : throw Err.Make("22007", "not in the format " + form);
            case SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz when f.Timestamp is { } form:
                return DuckDbFunctions.Parsed(s.Trim(), form) is not { } at ? throw Err.Make("22007", "not in the format " + form)
                    : t.Code == SqlTypeCode.Timestamp ? SqlValue.Timestamp(at.Ticks) : at.Offset is { } offset ? SqlValue.TimestampTz(at.Ticks - offset, 0) : PostgreSqlText.FromLocal(at.Ticks, zone);
        }
        if (t.IsNumber)
        {
            if (f.Thousands != 0) s = s.Replace(f.Thousands.ToString(), "");
            if (f.Decimal != '.') s = s.Replace(f.Decimal, '.');
        }
        return DuckDbText.Read(s, t, zone);
    }

    // ---- CSV

    private static readonly HashSet<string> CsvOptions =
    [
        "all_varchar", "allow_quoted_nulls", "auto_detect", "auto_type_candidates", "buffer_size", "columns", "comment", "compression", "dateformat", "date_format", "decimal_separator", "delim", "delimiter", "sep", "dtypes", "types", "column_types",
        "encoding", "escape", "filename", "force_not_null", "header", "hive_partitioning", "hive_types", "hive_types_autocast", "ignore_errors", "max_line_size", "maximum_line_size", "names", "column_names", "new_line", "normalize_names", "null_padding",
        "nullstr", "null", "nulls", "parallel", "quote", "rejects_limit", "rejects_scan", "rejects_table", "sample_size", "skip", "store_rejects", "strict_mode", "thousands", "timestampformat", "timestamp_format", "union_by_name", "files_to_sniff", "format"
    ];

    /// <summary>How a file is written: what stands between, around and inside values, and where the rows begin.</summary>
    private sealed record Form(string Delimiter, char Quote, char Escape, char Comment);
    private readonly record struct Line(string[] Fields, bool[] Quoted, int Number, int From, int To)
    {
        public bool Blank => Fields.Length == 1 && Fields[0].Length == 0 && !Quoted[0];
    }

    /// <summary>The rows of a text. One that quotes wrongly ends them with an error, or with an empty row if it is only tried.</summary>
    private static IEnumerable<Line> Lines(string s, Form f, int skip, bool trying, bool strict = true)
    {
        int i = 0, number = 1;
        for (; skip > 0 && i < s.Length; skip--) { Past(ref i); number++; }
        var (fields, quoted, sb) = (new List<string>(), new List<bool>(), new StringBuilder());
        while (i < s.Length)
        {
            var (from, line) = (i, number);
            if (f.Comment != 0 && s[i] == f.Comment) { Past(ref i); number++; continue; }
            fields.Clear();
            quoted.Clear();
            while (true)
            {
                sb.Clear();
                var q = f.Quote != 0 && i < s.Length && s[i] == f.Quote;
                if (q)
                {
                    i++;
                    while (true)
                    {
                        if (i >= s.Length)
                        {
                            if (trying) { yield return new([], [], line, from, i); yield break; }
                            throw Wrong(s, line, from, "Value with unterminated quote found.");
                        }
                        var c = s[i];
                        if (c == f.Escape && i + 1 < s.Length && (s[i + 1] == f.Quote || s[i + 1] == f.Escape)) { sb.Append(s[i + 1]); i += 2; continue; }
                        i++;
                        if (c == f.Quote) break;
                        if (c == '\n') number++;
                        sb.Append(c);
                    }
                    if (i < s.Length && s[i] is not ('\n' or '\r') && !At(i) && strict)
                    {
                        if (trying) { yield return new([], [], line, from, i); yield break; }
                        throw Wrong(s, line, from, "Value with unterminated quote found.");
                    }
                }
                var start = i;
                while (i < s.Length && s[i] is not ('\n' or '\r') && !At(i) && !(f.Comment != 0 && s[i] == f.Comment)) i++;
                if (i > start) sb.Append(s, start, i - start);
                fields.Add(sb.ToString());
                quoted.Add(q);
                if (i < s.Length && At(i)) { i += f.Delimiter.Length; continue; }
                break;
            }
            var to = i;
            if (i < s.Length) Past(ref i);
            number++;
            yield return new([.. fields], [.. quoted], line, from, to);
        }

        bool At(int k) => string.CompareOrdinal(s, k, f.Delimiter, 0, f.Delimiter.Length) == 0;
        void Past(ref int k)
        {
            while (k < s.Length && s[k] is not ('\n' or '\r')) k++;
            if (k < s.Length && s[k++] == '\r' && k < s.Length && s[k] == '\n') k++;
        }
    }

    private static DnpDbException Wrong(string s, int line, int from, string why, bool conversion = false)
    {
        var end = s.IndexOfAny(['\n', '\r'], Math.Min(from, s.Length));
        return Err.Make(conversion ? "22018" : "22P04", $"{(conversion ? "Conversion" : "Invalid Input")} Error: CSV Error on Line: {line}\nOriginal Line: {s[from..(end < 0 ? s.Length : end)]}\n{why}");
    }

    /// <summary>What a look at a file found.</summary>
    private sealed record Sniffed(Form Form, int Skip, int Start, bool Header, Col[] Cols, Formats Formats);

    public static FileRows Csv(List<string> paths, FileOptions o, (string Name, SqlType Type)[]? table = null)
    {
        o.Check("csv", CsvOptions);
        if (o.Flag("auto_detect") == false && table == null && o.Types("columns") == null)
            throw Err.Make("42601", "Binder Error: read_csv requires columns to be specified through the 'columns' option. Use read_csv_auto or set read_csv(..., AUTO_DETECT=TRUE) to automatically guess columns.");
        var files = new List<(string, Col[], Func<Ctx, IEnumerable<SqlValue[]>>)>();
        Col[]? first = null;
        foreach (var path in paths)
        {
            var text = Text(path, o.Text("compression"));
            var found = Sniff(path, text, o, table ?? (first != null && o.Flag("union_by_name") != true ? [.. first.Select(c => (c.Name, c.Type))] : null));
            first ??= found.Cols;
            files.Add((path, found.Cols, c => Rows(text, found, o, c.Zone)));
        }
        return Joined(files, o);
    }

    private static string[] Nulls(FileOptions o) => o.List("nullstr", "null", "nulls") ?? [""];
    private static bool IsNull(in Line l, int i, string[] nulls, bool quotedToo) => (quotedToo || !l.Quoted[i]) && Array.IndexOf(nulls, l.Fields[i]) >= 0;

    private static Sniffed Sniff(string path, string text, FileOptions o, (string Name, SqlType Type)[]? table)
    {
        var columns = table ?? o.Types("columns");
        var (loose, padded) = (o.Flag("ignore_errors") == true, o.Flag("null_padding") == true);
        var (skip, sample) = (o.Number("skip") ?? 0, o.Number("sample_size") ?? 20480);
        if (sample < 0) sample = int.MaxValue;
        var detects = o.Flag("auto_detect") != false;

        // The form with the most columns, if the rows agree
        string[] delimiters = o.Text("delim", "delimiter", "sep") is { } d ? [d.Replace("\\t", "\t")] : detects ? [",", "|", ";", "\t"] : [","];
        char? One(string name) => o.Text(name) is not { } s ? null : s.Length == 0 ? '\0' : s.Length == 1 ? s[0] : throw Err.Make("22023", $"Binder Error: The {name} option cannot exceed a size of 1 byte.");
        var (quote, escape, comment) = (One("quote"), One("escape"), One("comment"));
        List<(char Quote, char Escape)> quotes = [];
        foreach (var q in quote is { } own ? [own] : detects ? new[] { '"', '\'', '\0' } : ['"'])
            foreach (var e in escape is { } mine ? [mine == 0 ? q : mine] : detects && q != 0 && text.Contains("\\" + q) ? new[] { q, '\\' } : [q])
                quotes.Add((q, e));
        char[] comments = comment is { } k ? [k] : detects && text.Contains('#') ? ['\0', '#'] : ['\0'];
        (Form Form, int Start, int Width, List<Line> Lines)? best = null;
        (int, int, int, int, int) most = default;
        foreach (var c in comments)
            foreach (var (q, e) in quotes)
                foreach (var delimiter in delimiters)
                {
                    var form = new Form(delimiter, q, e, c);
                    var lines = Lines(text, form, skip, true, o.Flag("strict_mode") != false).Take(sample).ToList();
                    if (lines.Exists(l => l.Fields.Length == 0)) { if (!loose) continue; lines.RemoveAll(l => l.Fields.Length == 0); }
                    var filled = lines.FindAll(l => !l.Blank);
                    var (width, start, fits) = (filled.Count == 0 ? 1 : filled[0].Fields.Length, 0, true);
                    if (padded) width = filled.Count == 0 ? 1 : filled.Max(l => l.Fields.Length);
                    else if (!loose)
                        for (var i = 1; i < filled.Count && fits; i++)
                            if (filled[i].Fields.Length > width) (width, start) = (filled[i].Fields.Length, i);
                            else if (filled[i].Fields.Length < width) fits = false;
                    if (columns != null && width != columns.Length && !(padded && width < columns.Length)) fits = false;
                    if (!fits) continue;
                    var score = (filled.Exists(l => Array.IndexOf(l.Quoted, true) >= 0) ? 1 : 0, width > 1 ? 1 : 0, start == 0 ? 1 : 0, width, filled.Count(l => l.Fields.Length == width));
                    if (best != null && score.CompareTo(most) <= 0) continue;
                    (best, most) = ((form, start == 0 ? 0 : lines.IndexOf(filled[start]), width, lines), score);
                }
        if (best is not { } chosen)
        {
            // With nothing left to choose, the row itself is what is wrong
            if (columns != null && (o.Flag("auto_detect") == false || o.Has("header")))
            {
                var form = new Form(delimiters[0], quotes[0].Quote, quotes[0].Escape, comments[0]);
                foreach (var l in Lines(text, form, skip, false)) if (!l.Blank && l.Fields.Length != columns.Length && l.Number > 1) throw Count(text, l, columns.Length);
            }
            throw Err.Make("22P04", $"Invalid Input Error: Error when sniffing file \"{path}\".\nIt was not possible to automatically detect the CSV parsing dialect");
        }

        // Types, and whether the first row has names
        var all = chosen.Lines.Skip(chosen.Start).Where(l => (!l.Blank || chosen.Width == 1) && (!loose || l.Fields.Length == chosen.Width)).ToList();
        var formats = new Formats { Date = o.Text("dateformat", "date_format"), Timestamp = o.Text("timestampformat", "timestamp_format"), Decimal = One("decimal_separator") ?? '.', Thousands = One("thousands") ?? '\0' };
        formats.Fixed = formats.Date != null;
        var (nulls, quotedNulls, allText) = (Nulls(o), o.Flag("allow_quoted_nulls") != false, o.Flag("all_varchar") == true);
        var candidates = o.List("auto_type_candidates") is { } some ? some.Select(o.TypeOf).ToArray() is var wanted ? [.. Candidates.Where(t => Array.Exists(wanted, w => w.Code == t.Code))] : Candidates : Candidates;
        var notNull = o.List("force_not_null") ?? [];

        SqlType[] Types(IEnumerable<Line> lines)
        {
            var values = Enumerable.Range(0, chosen.Width).Select(_ => new List<string>()).ToArray();
            foreach (var l in lines) for (var i = 0; i < l.Fields.Length && i < chosen.Width; i++) if (!IsNull(l, i, nulls, quotedNulls)) values[i].Add(l.Fields[i]);
            return Array.ConvertAll(values, v => allText ? SqlType.VarChar : Guess(v, formats, candidates));
        }

        var header = o.Flag("header");
        SqlType[] types;
        var before = (formats.Date, formats.Timestamp);
        if (all.Count == 0) (types, header) = ([.. Enumerable.Repeat(SqlType.VarChar, chosen.Width)], header ?? false);
        else
        {
            types = columns != null ? [.. columns.Select(c => c.Type)] : Types(all.Count > 1 && header != false ? all.Skip(1) : all);
            if (columns != null && types.Length < chosen.Width) throw Count(text, all[0], types.Length);
            if (header == null)
            {
                var one = all[0];
                var fits = true;
                for (var i = 0; i < one.Fields.Length && fits; i++)
                    if (!DuckDbText.IsText(types[i]) && !IsNull(one, i, nulls, quotedNulls)) { try { fits = Array.Exists(Candidates, t => t == types[i]) ? Is(one.Fields[i], types[i], formats) : !Value(one.Fields[i], types[i], formats, TimeZoneInfo.Utc).IsNull; } catch (DnpDbException) { fits = false; } }
                header = !fits || Array.TrueForAll(types, t => DuckDbText.IsText(t)) && !Enumerable.Range(0, one.Fields.Length).Any(i => IsNull(one, i, nulls, quotedNulls));
                if (header == false && columns == null && all.Count > 1) { (formats.Date, formats.Timestamp) = before; types = Types(all); }
            }
            else if (header == true && all.Count == 1 && columns == null) types = [.. types.Select(_ => SqlType.VarChar)];
        }

        // Names
        Col[] cols;
        if (columns != null) cols = Array.ConvertAll(columns, c => new Col(c.Name, c.Type));
        else
        {
            cols = new Col[chosen.Width];
            var taken = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var given = o.List("names", "column_names");
            if (given?.Length > cols.Length) throw Err.Make("42601", $"Binder Error: Error when sniffing file \"{path}\".\nThe names option has more names than the file has columns");
            for (var i = 0; i < cols.Length; i++)
            {
                var name = given != null && i < given.Length ? given[i] : header == true && i < all[0].Fields.Length ? all[0].Fields[i].Trim() : "";
                if (name.Length > 0 && o.Flag("normalize_names") == true)
                {
                    name = Regex.Replace(name, @"[^\p{L}\p{N}_]+", "_").Trim('_').ToLowerInvariant();
                    if (name.Length == 0 || char.IsAsciiDigit(name[0]) || DuckDbWriter.IsKeyword(name)) name = "_" + name;
                }
                if (name.Length == 0) name = $"column{i.ToString().PadLeft((cols.Length - 1).ToString().Length, '0')}";
                if (taken.TryGetValue(name, out var n)) { taken[name] = n + 1; name = $"{name}_{n}"; }
                else taken[name] = 1;
                cols[i] = new Col(name, types[i]);
            }
            if (o.Types("types", "dtypes", "column_types") is { } own2)
                foreach (var (name, type) in own2) cols[Array.FindIndex(cols, c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at ? at : throw Err.Make("42703", $"Binder Error: COLUMN_TYPES error: Columns with names: \"{name}\" do not exist in the CSV File")] = new Col(cols[Array.FindIndex(cols, c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))].Name, type);
            else if (o.List("types", "dtypes", "column_types") is { } order) for (var i = 0; i < order.Length && i < cols.Length; i++) cols[i] = cols[i] with { Type = o.TypeOf(order[i]) };
        }
        return new(chosen.Form, skip, chosen.Start, header == true, cols, formats);
    }

    private static DnpDbException Count(string text, in Line l, int wanted) => Wrong(text, l.Number, l.From, $"Expected Number of Columns: {wanted} Found: {l.Fields.Length}");

    private static IEnumerable<SqlValue[]> Rows(string text, Sniffed f, FileOptions o, TimeZoneInfo? zone)
    {
        var (loose, padded, nulls, quotedNulls) = (o.Flag("ignore_errors") == true, o.Flag("null_padding") == true, Nulls(o), o.Flag("allow_quoted_nulls") != false);
        var notNull = o.List("force_not_null") is { } names ? Array.ConvertAll(f.Cols, c => names.Contains(c.Name, StringComparer.OrdinalIgnoreCase)) : null;
        var before = f.Start + (f.Header ? 1 : 0);
        foreach (var l in Lines(text, f.Form, f.Skip, loose, o.Flag("strict_mode") != false))
        {
            if (f.Header && before > 0 && l.Blank && f.Cols.Length > 1) continue;
            if (before-- > 0) continue;
            if (l.Blank && f.Cols.Length > 1) continue;
            if (l.Fields.Length != f.Cols.Length && !(padded && l.Fields.Length < f.Cols.Length)) { if (loose) continue; throw Count(text, l, f.Cols.Length); }
            var row = new SqlValue[f.Cols.Length];
            var good = true;
            for (var i = 0; i < l.Fields.Length && good; i++)
            {
                if (IsNull(l, i, nulls, quotedNulls) && notNull?[i] != true) continue;
                try { row[i] = Value(l.Fields[i], f.Cols[i].Type, f.Formats, zone); }
                catch (DnpDbException) when (loose) { good = false; }
                catch (DnpDbException) { throw Wrong(text, l.Number, l.From, $"Error when converting column \"{f.Cols[i].Name}\". Could not convert string \"{l.Fields[i]}\" to '{DuckDbText.NameOf(f.Cols[i].Type)}'", true); }
            }
            if (good) yield return row;
        }
    }

    /// <summary>sniff_csv: how a file is written.</summary>
    public static FileRows Look(string path, FileOptions o)
    {
        o.Check("csv", CsvOptions);
        var text = Text(path, o.Text("compression"));
        var f = Sniff(path, text, o, null);
        var column = DuckDbText.StructOf([new Col("name", SqlType.VarChar), new Col("type", SqlType.VarChar)]);
        static string Shown(char c) => c == 0 ? "(empty)" : c.ToString();
        return new(
        [
            new Col("Delimiter", SqlType.VarChar), new Col("Quote", SqlType.VarChar), new Col("Escape", SqlType.VarChar), new Col("NewLineDelimiter", SqlType.VarChar), new Col("Comment", SqlType.VarChar), new Col("SkipRows", DuckDbText.Ubigint),
            new Col("HasHeader", SqlType.Boolean), new Col("Columns", SqlType.ArrayOf(column)), new Col("DateFormat", SqlType.VarChar), new Col("TimestampFormat", SqlType.VarChar)
        ], _ => [[
            SqlValue.Str(f.Form.Delimiter), SqlValue.Str(Shown(f.Form.Quote)), SqlValue.Str(f.Form.Escape == f.Form.Quote ? "(empty)" : Shown(f.Form.Escape)), SqlValue.Str(text.Contains("\r\n") ? "\\r\\n" : text.Contains('\r') ? "\\r" : "\\n"), SqlValue.Str(Shown(f.Form.Comment)),
            SqlValue.Int(f.Skip + f.Start), SqlValue.Bool(f.Header), SqlValue.Array([.. f.Cols.Select(c => SqlValue.Array([SqlValue.Str(c.Name), SqlValue.Str(DuckDbText.NameOf(c.Type))]))]),
            f.Formats.Date is { } d && d != "%Y-%m-%d" ? SqlValue.Str(d) : SqlValue.Null, f.Formats.Timestamp is { } t ? SqlValue.Str(t) : SqlValue.Null
        ]]);
    }

    // ---- Writing

    private static readonly HashSet<string> Writing = ["format", "compression", "overwrite", "overwrite_or_ignore", "append", "partition_by", "write_partition_columns", "filename_pattern", "file_extension", "per_thread_output", "file_size_bytes", "use_tmp_file", "return_files", "return_stats", "preserve_order", "write_empty_file"];
    private static readonly HashSet<string> WritingCsv = [.. Writing, "delim", "delimiter", "sep", "quote", "escape", "header", "null", "nullstr", "force_quote", "dateformat", "date_format", "timestampformat", "timestamp_format", "prefix", "suffix", "new_line", "allow_quoted_nulls", "encoding"];
    private static readonly HashSet<string> WritingJson = [.. Writing, "array", "dateformat", "date_format", "timestampformat", "timestamp_format"];

    /// <summary>Checks the options of COPY ... TO, and gives what writes rows.</summary>
    public static Action<Stream, IEnumerable<SqlValue[]>> Writer(string format, Col[] cols, FileOptions o, TimeZoneInfo? zone)
    {
        string? Date(string a, string b) => o.Text(a, b);
        var (dates, times) = (Date("dateformat", "date_format"), Date("timestampformat", "timestamp_format"));
        string Plain(in SqlValue v, SqlType t) => v.Kind switch
        {
            Kind.Date when dates != null => DuckDbFunctions.Formatted(v.Bits * TimeSpan.TicksPerDay, dates, zone, null),
            Kind.Timestamp when times != null => DuckDbFunctions.Formatted(v.Bits, times, zone, null),
            Kind.TimestampTz when times != null => DuckDbFunctions.Formatted(PostgreSqlText.Local(v, zone), times, zone, v.Bits),
            _ => DuckDbText.Write(v, t, zone)
        };
        switch (format)
        {
            case "csv":
            {
                o.Check("csv", WritingCsv);
                var delimiter = (o.Text("delim", "delimiter", "sep") ?? ",").Replace("\\t", "\t");
                char One(string name, char normal) => o.Text(name) is not { } s ? normal : s.Length == 1 ? s[0] : s.Length == 0 ? '\0' : throw Err.Make("22023", $"Binder Error: The {name} option cannot exceed a size of 1 byte.");
                var quote = One("quote", '"');
                var escape = One("escape", '"');
                var nothing = o.Text("null", "nullstr") ?? "";
                var (prefix, suffix) = (o.Text("prefix") ?? "", o.Text("suffix") ?? "");
                var line = o.Text("new_line")?.Replace("\\r", "\r").Replace("\\n", "\n") ?? "\n";
                var forced = o.List("force_quote") is not { } names ? new bool[cols.Length] : Array.ConvertAll(cols, c => names is ["*"] || names.Contains(c.Name, StringComparer.OrdinalIgnoreCase));
                string Written(string s, bool force)
                {
                    if (!force && s != nothing && !s.StartsWith('#') && s.AsSpan().IndexOfAny([quote, escape, '\n', '\r']) < 0 && !s.Contains(delimiter, StringComparison.Ordinal)) return s;
                    if (quote == 0) return s;
                    var sb = new StringBuilder().Append(quote);
                    foreach (var c in s) { if (c == quote || c == escape) sb.Append(escape); sb.Append(c); }
                    return sb.Append(quote).ToString();
                }
                return (stream, rows) =>
                {
                    using var w = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16, true);
                    w.Write(prefix);
                    if (o.Flag("header") ?? prefix.Length + suffix.Length == 0) { w.Write(string.Join(delimiter, cols.Select((c, i) => Written(c.Name, forced[i])))); w.Write(line); }
                    foreach (var r in rows)
                    {
                        for (var i = 0; i < cols.Length; i++) { if (i > 0) w.Write(delimiter); w.Write(r[i].IsNull ? nothing : Written(Plain(r[i], cols[i].Type), forced[i])); }
                        w.Write(line);
                    }
                    w.Write(suffix);
                };
            }
            case "json":
                o.Check("json", WritingJson);
                var list = o.Flag("array") == true;
                return (stream, rows) =>
                {
                    using var w = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16, true);
                    if (list) w.Write("[\n\t");
                    var first = true;
                    foreach (var r in rows)
                    {
                        if (!first) w.Write(list ? ",\n\t" : "\n");
                        first = false;
                        w.Write('{');
                        for (var i = 0; i < cols.Length; i++)
                        {
                            if (i > 0) w.Write(',');
                            w.Write(DuckDbText.Quote(cols[i].Name));
                            w.Write(':');
                            var v = r[i];
                            w.Write(v.Kind == Kind.Double && !double.IsFinite(v.AsDouble) ? double.IsNaN(v.AsDouble) ? "NaN" : v.AsDouble > 0 ? "Infinity" : "-Infinity"
                                : v.Kind is Kind.Date && dates != null || v.Kind is Kind.Timestamp or Kind.TimestampTz && times != null ? DuckDbText.Quote(Plain(v, cols[i].Type)) : DuckDbText.ToJson(v, cols[i].Type, zone));
                        }
                        w.Write('}');
                    }
                    if (list) w.Write("\n]\n");
                    else if (!first) w.Write('\n');
                };
            case "blob":
                o.Check("blob", Writing);
                if (cols is not [{ Type.Code: SqlTypeCode.Blob or SqlTypeCode.VarBinary or SqlTypeCode.Binary }]) throw Err.Make("42601", "Binder Error: \"COPY (FORMAT BLOB)\" only supports a single BLOB column");
                return (stream, rows) => { foreach (var r in rows) if (!r[0].IsNull) stream.Write(r[0].AsBytes); };
            case "parquet": throw NoParquet();
            default: throw Err.Make("42883", $"Catalog Error: Copy Function with name {format} does not exist!");
        }
    }

    public static DnpDbException NoParquet() => Err.Make("0A000", "Not implemented Error: Parquet files are not supported, only CSV and JSON");

    // ---- Whole files

    public static FileRows Whole(List<string> paths, bool text) => new([new Col("filename", SqlType.VarChar), new Col("content", text ? SqlType.VarChar : SqlType.Blob), new Col("size", SqlType.BigInt), new Col("last_modified", DuckDbText.TimestampTz)],
        _ => paths.Select(p =>
        {
            var bytes = Bytes(p, "none");
            return new[] { SqlValue.Str(p), text ? SqlValue.Str(Text(p, "none")) : SqlValue.Bytes(bytes), SqlValue.Int(bytes.Length), SqlValue.TimestampTz(File.GetLastWriteTimeUtc(p).Ticks / 10 * 10, 0) };
        }));
}
