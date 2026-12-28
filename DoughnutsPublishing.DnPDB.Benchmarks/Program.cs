using System.Data.Common;
using System.Diagnostics;
using DoughnutsPublishing.DnPDB;
using Microsoft.Data.Sqlite;

// Compares DnPDB with SQLite, both in memory. Run with: dotnet run -c Release
#if DEBUG
Console.WriteLine("This is a Debug build, so the numbers mean little. Add -c Release.");
#endif

if (args is ["cold", var which])
{
    var watch = Stopwatch.StartNew();
    using var c = Open(which);
    Run(c, "CREATE TABLE t(id INTEGER PRIMARY KEY, name VARCHAR(50))");
    Console.Write(watch.Elapsed.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
    return;
}

Console.WriteLine($"{"",-44}{"DnPDB",12}{"SQLite",12}{"Ratio",8}");
double cold = Cold("dnpdb"), coldLite = Cold("sqlite");
Line("First table in a new process (median of 15)", cold, coldLite, "ms");

const int Rows = 20_000;
(string Name, Func<DbConnection, Action> Prepare, int Times)[] tests =
[
    ("Insert a row, one transaction each", c => { var p = Command(c, "INSERT INTO w VALUES (@id, @a, @b)"); var n = 1_000_000; return () => { p["id"].Value = n++; p["a"].Value = n % 1000; p["b"].Value = "row"; p.Run(); }; }, 2000),
    ("Insert 1000 rows, one transaction", c =>
    {
        var p = Command(c, "INSERT INTO w VALUES (@id, @a, @b)");
        var n = 10_000_000;
        return () =>
        {
            using var t = c.BeginTransaction();
            p.Text.Transaction = t;
            for (var i = 0; i < 1000; i++) { p["id"].Value = n++; p["a"].Value = i; p["b"].Value = "row"; p.Run(); }
            t.Commit();
            p.Text.Transaction = null;
        };
    }, 5),
    ("Find a row by primary key", c => { var p = Command(c, "SELECT a, b FROM t WHERE id = @id", "id"); var n = 0; return () => { p["id"].Value = n = (n + 7919) % Rows; p.Read(); }; }, 5000),
    ("Find 20 rows by an index", c => { var p = Command(c, "SELECT id, b FROM t WHERE a = @a", "a"); var n = 0; return () => { p["a"].Value = n = (n + 7) % 1000; p.Read(); }; }, 1000),
    ("Update a row by primary key", c => { var p = Command(c, "UPDATE t SET b = @b WHERE id = @id", "id", "b"); var n = 0; return () => { p["id"].Value = n = (n + 7919) % Rows; p["b"].Value = "changed"; p.Run(); }; }, 2000),
    ("Read all 20,000 rows", c => { var p = Command(c, "SELECT id, a, b FROM t"); return p.Read; }, 5),
    ("Group 20,000 rows", c => { var p = Command(c, "SELECT a, COUNT(*), SUM(id) FROM t GROUP BY a"); return p.Read; }, 5),
    ("Join 20,000 rows with 1,000 and sum", c => { var p = Command(c, "SELECT s.name, SUM(t.id) FROM t JOIN s ON s.id = t.a GROUP BY s.name"); return p.Read; }, 5),
    ("Sort 20,000 rows, take 10", c => { var p = Command(c, c is SqliteConnection ? "SELECT id FROM t ORDER BY b DESC, id LIMIT 10" : "SELECT id FROM t ORDER BY b DESC, id FETCH FIRST 10 ROWS ONLY"); return p.Read; }, 5)
];

using DbConnection ours = Fill("dnpdb"), lite = Fill("sqlite");
foreach (var (name, prepare, times) in tests)
{
    Action a = prepare(ours), b = prepare(lite);
    // Alternating, so that both see the same state of the machine
    var (x, y) = (new List<double>(), new List<double>());
    var until = Stopwatch.StartNew();
    while (until.Elapsed.TotalSeconds < 2.5) { x.Add(Time(a, times)); y.Add(Time(b, times)); }
    Line(name, Median(x), Median(y), "us");
}
Console.WriteLine($"\nEngine assembly: {new FileInfo(typeof(DnpDbConnection).Assembly.Location).Length / 1024.0:0} KB");

static double Time(Action a, int times)
{
    var w = Stopwatch.StartNew();
    for (var i = 0; i < times; i++) a();
    return w.Elapsed.TotalMicroseconds / times;
}

// The first half warms up
static double Median(List<double> all) => all.Skip(all.Count / 2).Order().ElementAt((all.Count - all.Count / 2) / 2);
static void Line(string name, double a, double b, string unit) => Console.WriteLine(FormattableString.Invariant($"{name,-44}{a,9:0.0} {unit}{b,9:0.0} {unit}{a / b,8:0.00}"));

static double Cold(string which) => Median([.. Enumerable.Range(0, 30).Select(_ =>
{
    using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["cold", which]) { RedirectStandardOutput = true })!;
    return double.Parse(p.StandardOutput.ReadToEnd(), System.Globalization.CultureInfo.InvariantCulture);
})]);

static DbConnection Open(string which)
{
    DbConnection c = which == "sqlite" ? new SqliteConnection("Data Source=:memory:") : new DnpDbConnection("Database=:memory:");
    c.Open();
    return c;
}

static void Run(DbConnection c, string sql) { using var k = c.CreateCommand(); k.CommandText = sql; k.ExecuteNonQuery(); }

static DbConnection Fill(string which)
{
    var c = Open(which);
    foreach (var sql in new[] { "CREATE TABLE t(id INTEGER PRIMARY KEY, a INTEGER, b VARCHAR(50))", "CREATE INDEX ta ON t(a)", "CREATE TABLE s(id INTEGER PRIMARY KEY, name VARCHAR(50))", "CREATE TABLE w(id INTEGER PRIMARY KEY, a INTEGER, b VARCHAR(50))" }) Run(c, sql);
    using var transaction = c.BeginTransaction();
    foreach (var (table, count) in new[] { ("t", Rows), ("s", 1000) })
    {
        var p = Command(c, table == "t" ? "INSERT INTO t VALUES (@id, @a, @b)" : "INSERT INTO s VALUES (@id, @b)", table == "t" ? ["id", "a", "b"] : ["id", "b"]);
        p.Text.Transaction = transaction;
        for (var i = 0; i < count; i++) { p["id"].Value = i; if (table == "t") p["a"].Value = i % 1000; p["b"].Value = "name " + i * 7919 % 10007; p.Run(); }
    }
    transaction.Commit();
    return c;
}

static Prepared Command(DbConnection c, string sql, params string[] names)
{
    var k = c.CreateCommand();
    k.CommandText = sql;
    foreach (var n in names.Length > 0 || !sql.Contains('@') ? names : ["id", "a", "b"]) { var p = k.CreateParameter(); p.ParameterName = "@" + n; p.Value = 0; k.Parameters.Add(p); }
    return new Prepared(k);
}

internal sealed class Prepared(DbCommand command)
{
    public DbCommand Text => command;
    public DbParameter this[string name] => command.Parameters["@" + name];
    public void Run() => command.ExecuteNonQuery();
    public void Read()
    {
        using var r = command.ExecuteReader();
        while (r.Read()) for (var i = 0; i < r.FieldCount; i++) r.GetValue(i);
    }
}
