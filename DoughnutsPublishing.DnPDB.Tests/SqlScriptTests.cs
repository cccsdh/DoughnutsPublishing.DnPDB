using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DoughnutsPublishing.DnPDB;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>
/// Runs Sql/*.sql. A line "## E011 Numeric types" starts a case with a new database. Blocks are separated by empty lines; what a
/// statement gives follows after a line "--> ": rows with " | " between values, "count n", or "error SQLSTATE", for MySQL with its number,
/// and for DuckDB with the beginning of its text.
/// </summary>
[TestClass]
public class SqlScriptTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Sql");

    public static IEnumerable<object[]> Cases() => CasesIn("");

    internal static IEnumerable<object[]> CasesIn(string dialect)
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Folder, dialect), "*.sql").Order())
            foreach (var line in File.ReadLines(file))
                if (line.StartsWith("## ")) yield return [Path.Combine(dialect, Path.GetFileName(file)), line[3..].Trim()];
    }

    protected virtual string Memory => "Database=:memory:";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => RunCase(Memory, file, name);

    internal static void RunCase(string connection, string file, string name, string? before = null)
    {
        var lines = File.ReadAllLines(Path.Combine(Folder, file)).SkipWhile(l => l != "## " + name).Skip(1).TakeWhile(l => !l.StartsWith("## "));
        using var db = new DnpDbConnection(connection);
        db.Open();
        if (before != null && Run(db, File.ReadAllText(Path.Combine(Folder, before))) is var made && made.StartsWith("error")) Assert.Fail(made);
        var failures = new StringBuilder();
        // Statements can use files in {dir}, a folder of their own
        var folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N")).Replace('\\', '/');
        try { foreach (var block in Blocks(lines)) Check(block); }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        if (failures.Length > 0) Assert.Fail("\n" + failures);

        void Check(List<string> block)
        {
            var arrow = block.FindIndex(l => l.StartsWith("-->"));
            var sql = string.Join("\n", arrow < 0 ? block : block[..arrow]);
            var expected = arrow < 0 ? "ok" : string.Join("\n", block[arrow..]).Replace("--> ", "").Replace("-->", "").Trim('\n');
            // Paths in messages were recorded on Windows
            if (!OperatingSystem.IsWindows()) expected = Regex.Replace(expected, @"\{dir\}[\\\w.]+", m => m.Value.Replace('\\', '/'));
            if (sql.Contains("{dir}")) Directory.CreateDirectory(folder);
            var actual = Run(db, sql.Replace("{dir}", folder), expected.Replace("{dir}", folder)).Trim('\n').Replace(folder, "{dir}").Replace(folder.Replace('/', '\\'), "{dir}");
            if (actual != expected && (OperatingSystem.IsWindows() || Rounded(actual) != Rounded(expected))) failures.AppendLine($"{sql}\n  expected: {expected.Replace("\n", "\n            ")}\n  actual:   {actual.Replace("\n", "\n            ")}\n");
        }
    }

    // The last digit of functions such as TAN depends on the mathematical library of the system
    private static string Rounded(string text) => Regex.Replace(text, @"(?<![\d.])-?\d+\.\d{14,16}(?!\d)", m => double.Parse(m.Value, CultureInfo.InvariantCulture).ToString("G14", CultureInfo.InvariantCulture));

    private static IEnumerable<List<string>> Blocks(IEnumerable<string> lines)
    {
        var block = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length > 0) { block.Add(line); continue; }
            if (block.Count > 0) yield return block;
            block = [];
        }
        if (block.Count > 0) yield return block;
    }

    internal static string Run(DnpDbConnection db, string sql, string expected = "")
    {
        var (said, duck) = (new List<string>(), db.ConnectionString.Contains("DUCKDB", StringComparison.OrdinalIgnoreCase));
        void Hear(object? _, DnpDbInfoMessageEventArgs e) => said.Add("! " + e.Message);
        db.InfoMessage += Hear;
        try
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            using var r = command.ExecuteReader();
            var rows = new List<string>();
            do
            {
                while (r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => duck ? DuckText(r, i) : Text(r, i))));
            }
            while (r.NextResult());
            // What was said comes last, if the script shows it
            if (expected.StartsWith("! ") || expected.Contains("\n! ")) rows.AddRange(said);
            if (expected == "ok") return "ok";
            return expected.StartsWith("count ") ? $"count {r.RecordsAffected}" : rows.Count == 0 ? "none" : string.Join("\n", rows);
        }
        // DuckDB tells errors apart by their text
        catch (DnpDbException ex) when (expected.Split(' ', 3) is ["error", _, [not (>= '0' and <= '9'), ..]] && $"error {ex.SqlState} {ex.Message}" is var text) { return text.StartsWith(expected, StringComparison.Ordinal) ? expected : text; }
        catch (DnpDbException ex) { return expected.StartsWith("error ") ? $"error {ex.SqlState}{(expected.Split(' ').Length > 2 ? $" {ex.Number}" : "")}" : $"error {ex.SqlState} {ex.Message}"; }
        finally { db.InfoMessage -= Hear; }
    }

    internal static string Text(DnpDbDataReader r, int i) =>
        r.GetDataTypeName(i) == "INTERVAL" && r.GetFieldType(i) == typeof(TimeSpan) && !r.IsDBNull(i) && r.GetFieldValue<DnpDbInterval>(i) is var v ? $"{v.Months}m {v.Days}d {v.Time:c}" : Text(r.GetValue(i));

    // As DuckDB's provider for .NET has the values: DateTime in UTC for a time with a zone, and TimeSpan for an interval
    private static string DuckText(DnpDbDataReader r, int i) =>
        Text(r.GetValue(i)) + (r.GetDataTypeName(i) is "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE" && !r.IsDBNull(i) ? "+00:00" : "");

    private static string Text(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "TRUE" : "FALSE",
        byte[] b => "X'" + Convert.ToHexString(b) + "'",
        Array a => "{" + string.Join(",", a.Cast<object?>().Select(Text)) + "}",
        System.Collections.IDictionary d => "{" + string.Join(",", d.Keys.Cast<object>().Select(k => $"{Text(k)}={Text(d[k])}")) + "}",
        System.Collections.IList l => "{" + string.Join(",", l.Cast<object?>().Select(Text)) + "}",
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        var o => o.ToString()!
    };
}
