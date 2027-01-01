using System.Globalization;
using System.Text;

// Compares the scripts of a dialect in the tests with what the real database answers. It needs a running container, or DuckDB, so it is no part
// of the tests. See docs/dialects.md.
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- db2 <container> <database>[,<database>...] <folder with scripts>
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- sqlserver <connection string> <database>[,<database>...] <folder with scripts>
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- postgresql <connection string> <database>[,<database>...] <folder with scripts>
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- mysql <connection string> <database>[,<database>...] <folder with scripts>
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- oracle <connection string> <schema>[,<schema>...] <folder with scripts>
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- duckdb - <name>[,<name>...] <folder with scripts>
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- firebird <connection string> <database>[,<database>...] <folder with scripts>
// With - instead of a folder, it reads statements from the input, separated by empty lines, and shows the answers.
if (args.Length != 4 || args[0] is not ("db2" or "sqlserver" or "postgresql" or "mysql" or "oracle" or "duckdb" or "firebird")) { Console.Error.WriteLine("Arguments: db2|sqlserver|postgresql|mysql|oracle|duckdb|firebird <container or connection string> <database>[,<database>...] <folder with scripts, or ->"); return 2; }
var (where, databases, folder) = (args[1], args[2].Split(','), args[3]);
if (args[0] == "db2") Db2.Prepare(where);
Func<string, IDatabase> open = args[0] switch { "db2" => name => new Db2(where, name), "sqlserver" => name => new SqlServer(where, name), "mysql" => name => new MySql(where, name), "oracle" => name => new OracleDb(where, name), "duckdb" => _ => new DuckDb(), "firebird" => name => new Firebird(where, name), _ => name => new PostgreSql(where, name) };

if (folder == "-")
{
    Console.OutputEncoding = new UTF8Encoding(false);
    using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
    using var db = open(databases[0]);
    db.Reset();
    foreach (var block in input.ReadToEnd().Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
    {
        var sql = block.Trim('\n');
        // A title begins with an empty database
        if (sql.StartsWith("## ")) { db.Reset(); Console.WriteLine(sql.Split('\n')[0]); sql = sql[(sql.IndexOf('\n') + 1)..]; }
        Console.WriteLine($"{sql}\n--> {db.Run(sql).Replace("rows\n", "").Replace("\n", "\n--> ")}\n");
    }
    return 0;
}

var cases = Directory.GetFiles(folder, "*.sql").Order().SelectMany(Cases).ToArray();
var next = -1;
var reports = new string[cases.Length];
int same = 0, known = 0, different = 0;
// Each database works on its own cases
await Task.WhenAll(databases.Select(database => Task.Run(() =>
{
    using var db = open(database);
    for (int i; (i = Interlocked.Increment(ref next)) < cases.Length;)
    {
        var report = new StringBuilder();
        // Statements can use files in {dir}, a folder of their own
        var folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N")).Replace('\\', '/');
        db.Reset();
        foreach (var (sql, expected, reason) in cases[i].Blocks)
        {
            if (sql.Contains("{dir}")) Directory.CreateDirectory(folder);
            var actual = db.Run(sql.Replace("{dir}", folder)).Replace(folder, "{dir}").Replace(folder.Replace('/', '\\'), "{dir}");
            if (Same(expected, actual)) { Interlocked.Increment(ref same); continue; }
            if (reason != null) { Interlocked.Increment(ref known); continue; }
            Interlocked.Increment(ref different);
            report.AppendLine($"{sql}\n  expected: {expected.Replace("\n", "\n            ")}\n  real:     {actual.Replace("\n", "\n            ")}\n");
        }
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        if (report.Length > 0) reports[i] = $"## {cases[i].Name}\n{report}";
    }
})));
foreach (var r in reports) if (r != null) Console.WriteLine(r);
Console.WriteLine($"{same} the same, {known} known differences, {different} different");
return different == 0 ? 0 : 1;

static IEnumerable<Case> Cases(string file)
{
    Case? c = null;
    var block = new List<string>();
    foreach (var line in File.ReadLines(file).Append(""))
    {
        if (line.StartsWith("## ")) { if (c != null) yield return c; c = new(line[3..], []); continue; }
        if (line.Length > 0) { block.Add(line); continue; }
        if (block.Count == 0) continue;
        // "-- Db2 differs: why" or "-- PostgreSQL differs: why" before a statement marks a difference that is known and documented
        const string mark = " differs: ";
        var reason = block[0].StartsWith("-- ") && block[0].IndexOf(mark) is > 0 and var at ? block[0][(at + mark.Length)..] : null;
        if (reason != null) block.RemoveAt(0);
        var arrow = block.FindIndex(l => l.StartsWith("-->"));
        c!.Blocks.Add((string.Join("\n", arrow < 0 ? block : block[..arrow]), arrow < 0 ? "ok" : string.Join("\n", block[arrow..].Select(l => l.Length > 4 ? l[4..] : "")), reason));
        block.Clear();
    }
    if (c != null) yield return c;
}

static bool Same(string expected, string actual)
{
    if (expected == "ok") return !actual.StartsWith("error ");
    // Oracle has numbers, but no states
    if (expected.StartsWith("error ") && actual.StartsWith("error - ")) return expected.Split(' ') is [_, _, var number, ..] && actual.StartsWith($"error - {number} ");
    // DuckDB has only texts
    if (expected.StartsWith("error ") && actual.StartsWith("error ? ")) return expected.Split(' ', 3) is not [_, _, var said] || actual.StartsWith("error ? " + said);
    if (expected.StartsWith("error ")) return actual.StartsWith(expected);
    if (expected.StartsWith("count ")) return actual == expected;
    if (expected == "none") return actual == "rows";
    if (!actual.StartsWith("rows\n")) return false;
    var (a, b) = (expected.Split('\n'), actual[5..].Split('\n'));
    return a.Length == b.Length && a.Zip(b).All(p => Values(p.First, p.Second));
}

static bool Values(string expected, string actual)
{
    var (a, b) = (expected.Split(" | "), actual.Split(" | "));
    // The number of decimals counts; floating-point numbers may differ in how they are written
    return a.Length == b.Length && a.Zip(b).All(p => p.First == p.Second || p.Second.Contains('E')
        && double.TryParse(p.First, CultureInfo.InvariantCulture, out var x) && double.TryParse(p.Second, CultureInfo.InvariantCulture, out var y) && x == y);
}

internal record Case(string Name, List<(string Sql, string Expected, string? Reason)> Blocks);

/// <summary>A real database. Answers are "rows" and then a line for each row, "count n", or "error state message".</summary>
internal interface IDatabase : IDisposable
{
    /// <summary>Drops everything and connects anew.</summary>
    void Reset();
    string Run(string sql);
}
