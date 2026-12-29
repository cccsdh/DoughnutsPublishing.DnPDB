using System.Diagnostics;
using System.Globalization;
using System.Text;

// Compares Sql/db2/*.sql of the tests with what a real Db2 answers. It needs a running container with IBM's Db2 Community Edition,
// so it is no part of the tests. See docs/dialects.md.
//   dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- <container> <database>[,<database>...] <folder with scripts>
if (args.Length != 3) { Console.Error.WriteLine("Arguments: <container> <database>[,<database>...] <folder with scripts>"); return 2; }
var (container, databases, folder) = (args[0], args[1].Split(','), args[2]);
// Whatever version the container has
const string Java = "$(ls -d /opt/ibm/db2/V*/java | tail -1)";

Docker("cp", Path.Combine(AppContext.BaseDirectory, "Db2Runner.java"), container + ":/tmp/Db2Runner.java");
Docker("exec", container, "bash", "-c", $"mkdir -p /tmp/runner && {Java}/jdk64/bin/javac -encoding UTF-8 -d /tmp/runner /tmp/Db2Runner.java && chmod -R a+rX /tmp/runner");

var cases = Directory.GetFiles(folder, "*.sql").Order().SelectMany(Cases).ToArray();
var next = -1;
var reports = new string[cases.Length];
int same = 0, known = 0, different = 0;
// Each database works on its own cases
await Task.WhenAll(databases.Select(database => Task.Run(() =>
{
    using var db2 = Process.Start(new ProcessStartInfo("docker", ["exec", "-i", container, "su", "-", "db2inst1", "-c", $"{Java}/jdk64/bin/java -cp /tmp/runner:{Java}/db2jcc4.jar Db2Runner {database}"])
        { RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 })!;
    for (int i; (i = Interlocked.Increment(ref next)) < cases.Length;)
    {
        var report = new StringBuilder();
        var ready = Ask("");
        if (ready != "ok") throw new InvalidOperationException($"{database}: {ready}");
        foreach (var (sql, expected, reason) in cases[i].Blocks)
        {
            var actual = "ok";
            foreach (var statement in Statements(sql))
            {
                actual = Ask(System.Convert.ToBase64String(Encoding.UTF8.GetBytes(statement)));
                if (actual.StartsWith("error ")) break;
            }
            if (Same(expected, actual)) { Interlocked.Increment(ref same); continue; }
            if (reason != null) { Interlocked.Increment(ref known); continue; }
            Interlocked.Increment(ref different);
            report.AppendLine($"{sql}\n  expected: {expected.Replace("\n", "\n            ")}\n  Db2:      {actual.Replace("\n", "\n            ")}\n");
        }
        if (report.Length > 0) reports[i] = $"## {cases[i].Name}\n{report}";
    }
    db2.StandardInput.Close();
    db2.WaitForExit();

    string Ask(string line)
    {
        db2.StandardInput.Write(line + "\n");
        db2.StandardInput.Flush();
        return Encoding.UTF8.GetString(System.Convert.FromBase64String(db2.StandardOutput.ReadLine() ?? throw new EndOfStreamException("Db2 runner ended.")));
    }
})));
foreach (var r in reports) if (r != null) Console.WriteLine(r);
Console.WriteLine($"{same} the same, {known} known differences, {different} different");
return different == 0 ? 0 : 1;

static void Docker(params string[] arguments)
{
    using var p = Process.Start("docker", arguments);
    p.WaitForExit();
    if (p.ExitCode != 0) throw new InvalidOperationException("docker " + arguments[0] + " failed.");
}

static IEnumerable<Case> Cases(string file)
{
    Case? c = null;
    var block = new List<string>();
    foreach (var line in File.ReadLines(file).Append(""))
    {
        if (line.StartsWith("## ")) { if (c != null) yield return c; c = new(line[3..], []); continue; }
        if (line.Length > 0) { block.Add(line); continue; }
        if (block.Count == 0) continue;
        // "-- Db2 differs: why" before a statement marks a difference that is known and documented
        const string mark = "-- Db2 differs: ";
        var reason = block[0].StartsWith(mark) ? block[0][mark.Length..] : null;
        if (reason != null) block.RemoveAt(0);
        var arrow = block.FindIndex(l => l.StartsWith("-->"));
        c!.Blocks.Add((string.Join("\n", arrow < 0 ? block : block[..arrow]), arrow < 0 ? "ok" : string.Join("\n", block[arrow..].Select(l => l.Length > 4 ? l[4..] : "")), reason));
        block.Clear();
    }
    if (c != null) yield return c;
}

// As the db2 command line does it; its own commands are not SQL
static IEnumerable<string> Statements(string sql)
{
    var end = sql.TrimEnd().EndsWith('@') ? '@' : ';';
    var b = new StringBuilder();
    foreach (var line in sql.Split('\n'))
    {
        if (line.StartsWith("--#SET TERMINATOR ")) { end = line[^1]; continue; }
        if (line.StartsWith("--")) continue;
        b.Append(line).Append('\n');
        if (line.TrimEnd().EndsWith(end)) { var s = b.ToString().TrimEnd()[..^1]; b.Clear(); if (!Command(s)) yield return s; }
    }
    if (b.ToString().Trim() is { Length: > 0 } last && !Command(last)) yield return last;
}

static bool Command(string s) => s.TrimStart().StartsWith("CONNECT ") || s.Trim() == "TERMINATE";

static bool Same(string expected, string actual)
{
    if (expected == "ok") return !actual.StartsWith("error ");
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
