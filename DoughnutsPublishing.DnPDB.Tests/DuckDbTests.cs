namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>What the DuckDB dialect has beyond SQL: files, and values in .NET.</summary>
[TestClass]
public class DuckDbTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "a.db");

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    protected virtual string Memory => "Database=:memory:;Dialect=DUCKDB";

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private static string Run(DnpDbConnection db, string sql) => SqlScriptTests.Run(db, sql);

    private static T Value<T>(DnpDbConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        using var r = command.ExecuteReader();
        Assert.IsTrue(r.Read());
        return r.GetFieldValue<T>(0);
    }

    // ---- Files

    private const string Work = """
        CREATE TABLE p (id INTEGER PRIMARY KEY, place STRUCT(x INTEGER, "a b" STRUCT(z VARCHAR)), tags VARCHAR[], rate MAP(VARCHAR, DECIMAL(9,2)[]), either UNION(n INTEGER, s VARCHAR), three INTEGER[3], j JSON, big HUGEINT);
        INSERT INTO p VALUES (1, {'x': 5, 'a b': {'z': 'q'}}, ['a', NULL], MAP {'k': [1.5]}, 7, [1, 2, 3], '{"a": 1}', 12345678901234567890);
        INSERT INTO p (id, either) VALUES (2, union_value(s := 'text'));
        """;

    private static void Works(DnpDbConnection db)
    {
        Assert.AreEqual("{'x': 5, 'a b': {'z': q}} | [a, NULL] | {k=[1.50]} | 7 | [1, 2, 3] | 1 | 12345678901234567890", Run(db, "SELECT place::VARCHAR, tags::VARCHAR, rate::VARCHAR, either::VARCHAR, three::VARCHAR, j->>'a', big::VARCHAR FROM p WHERE id = 1"));
        Assert.AreEqual("s | text", Run(db, "SELECT union_tag(either)::VARCHAR, either.s FROM p WHERE id = 2"));
        Assert.AreEqual("STRUCT(x INTEGER, \"a b\" STRUCT(z VARCHAR)) | VARCHAR[] | MAP(VARCHAR, DECIMAL(9,2)[]) | UNION(n INTEGER, s VARCHAR) | INTEGER[3]", Run(db, "SELECT typeof(place), typeof(tags), typeof(rate), typeof(either), typeof(three) FROM p WHERE id = 1"));
        Assert.AreEqual("q", Run(db, "SELECT place.\"a b\".z FROM p WHERE place.x = 5"));
    }

    [TestMethod]
    public void NestedValues_SurviveReopening()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=DUCKDB")) { db.Execute(Work); Works(db); }
        // From the log, and then from the file that the first time wrote
        for (var i = 0; i < 2; i++) using (var db = Open($"File={File_};Close Delay=0")) Works(db);
    }

    // ---- Values in .NET

    private sealed class Place { public int X { get; set; } public string? Name { get; set; } }

    [TestMethod]
    public void NestedValues_AsDotNetHasThem()
    {
        using var db = Open(Memory);
        CollectionAssert.AreEqual(new List<int> { 1, 2 }, Value<List<int>>(db, "SELECT [1, 2]"));
        CollectionAssert.AreEqual(new[] { 1, 2 }, Value<int[]>(db, "SELECT [1, 2]"));
        CollectionAssert.AreEqual(new List<int?> { 1, null }, Value<List<int?>>(db, "SELECT [1, NULL]"));
        CollectionAssert.AreEqual(new List<int> { 3 }, Value<List<List<int>>>(db, "SELECT [[1, 2], [3]]")[1]);

        var struct_ = Value<Dictionary<string, object?>>(db, "SELECT {'a': 1, 'b': ['x'], 'c': NULL}");
        Assert.AreEqual(1, struct_["a"]);
        CollectionAssert.AreEqual(new List<string> { "x" }, (List<string>)struct_["b"]!);
        Assert.IsNull(struct_["c"]);

        var place = Value<Place>(db, "SELECT {'x': 4, 'name': 'here'}");
        Assert.AreEqual((4, "here"), (place.X, place.Name));

        var map = Value<Dictionary<string, int>>(db, "SELECT MAP {'a': 1, 'b': 2}");
        Assert.AreEqual(2, map["b"]);
        Assert.AreEqual(5, Value<object>(db, "SELECT union_value(n := 5)"));
    }

    [TestMethod]
    public void WholeNumbers_OfEverySize()
    {
        using var db = Open(Memory);
        Assert.AreEqual((Int128)12345678901234567890, Value<Int128>(db, "SELECT 12345678901234567890::HUGEINT"));
        Assert.AreEqual(ulong.MaxValue, Value<ulong>(db, "SELECT 18446744073709551615::UBIGINT"));
        Assert.AreEqual(6L, Value<long>(db, "SELECT sum(x) FROM (VALUES (1), (2), (3)) t(x)"));
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1::TINYINT, 1::USMALLINT, 1::UINTEGER, 1::HUGEINT, [1], {'a': 1}, MAP {1: 'a'}";
        using var r = command.ExecuteReader();
        Type[] types = [typeof(sbyte), typeof(ushort), typeof(uint), typeof(Int128), typeof(List<int>), typeof(Dictionary<string, object?>), typeof(Dictionary<int, string>)];
        r.Read();
        for (var i = 0; i < types.Length; i++)
        {
            Assert.AreEqual(types[i], r.GetFieldType(i));
            Assert.IsInstanceOfType(r.GetValue(i), types[i]);
        }
    }
}

[TestClass]
public class DuckDbThroughServerTests : DuckDbTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=DUCKDB"); }
