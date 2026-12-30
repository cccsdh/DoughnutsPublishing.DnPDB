using System.Diagnostics;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>What the PostgreSQL dialect has beyond SQL: files, and values in .NET.</summary>
[TestClass]
public class PostgreSqlTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "a.db");

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    protected virtual string Memory => "Database=:memory:;Dialect=POSTGRESQL";

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private static string Run(DnpDbConnection db, string sql) => SqlScriptTests.Run(db, sql);
    private static void Fails(string state, DnpDbConnection db, string sql) => StringAssert.StartsWith(Run(db, sql), "error " + state, sql);

    // ---- Files

    private const string Work = """
        CREATE SCHEMA app; SET search_path = app, public;
        CREATE TYPE mood AS ENUM ('sad', 'happy'); ALTER TYPE mood ADD VALUE 'ok' BEFORE 'happy';
        CREATE DOMAIN small AS int DEFAULT 7 CHECK (VALUE < 10);
        CREATE TABLE p (id serial PRIMARY KEY, email varchar(50), mood mood DEFAULT 'ok', n small, tags text[], took interval, info jsonb, UNIQUE (n) DEFERRABLE);
        CREATE UNIQUE INDEX by_email ON p (lower(email)) INCLUDE (n);
        CREATE TABLE c (id int GENERATED ALWAYS AS IDENTITY, p_id int REFERENCES p DEFERRABLE INITIALLY DEFERRED);
        CREATE VIEW v AS SELECT id, mood FROM p WHERE mood > 'sad';
        CREATE MATERIALIZED VIEW m AS SELECT count(*) AS n FROM p;
        INSERT INTO p (email, tags, took, info) VALUES ('Ann@x.org', '{a,NULL,"b c"}', '1 mon 2 days 03:00', '{"b": 1, "a": [2]}');
        """;

    private static void Works(DnpDbConnection db)
    {
        db.Execute("SET search_path = app, public");
        Assert.AreEqual("1 | Ann@x.org | ok | 7 | {a,NULL,b c} | 1m 2d 03:00:00 | {\"a\": [2], \"b\": 1}", Run(db, "SELECT * FROM p"));
        Assert.AreEqual("1 | ok", Run(db, "SELECT * FROM v"));
        Assert.AreEqual("0", Run(db, "SELECT n FROM m"));
        Assert.AreEqual("{sad,ok,happy}", Run(db, "SELECT enum_range(NULL::mood)::text"));
        Fails("23505", db, "INSERT INTO p (email, n) VALUES ('ANN@X.ORG', 1)");
        Fails("23505", db, "INSERT INTO p (n) VALUES (7)");
        Fails("23514", db, "INSERT INTO p (n) VALUES (10)");
        Fails("23514", db, "SELECT 11::small");
        Fails("23503", db, "INSERT INTO c (p_id) VALUES (9)");
        Fails("42809", db, "DELETE FROM m");
        Fails("2BP01", db, "DROP TYPE mood");
        Assert.AreEqual("CREATE UNIQUE INDEX by_email ON app.p USING btree (lower(email)) INCLUDE (n)", Run(db, "SELECT indexdef FROM pg_indexes WHERE indexname = 'by_email'"));
        Assert.AreEqual("app.p_id_seq", Run(db, "SELECT pg_get_serial_sequence('p', 'id')"));
    }

    [TestMethod]
    public void AFile_KeepsTypesIndexesAndConstraints()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=POSTGRESQL")) { db.Execute(Work); Works(db); }
        // First from the log, then from the snapshot
        for (var i = 0; i < 2; i++) using (var db = Open($"File={File_};Close Delay=0")) Works(db);
        using var last = Open($"File={File_};Close Delay=0");
        last.Execute("ALTER TYPE app.mood RENAME VALUE 'ok' TO 'fine'; ALTER TYPE app.mood RENAME VALUE 'fine' TO 'ok'");
        Works(last);
    }

    [TestMethod]
    public void AnotherProcess_SeesTheSchema_AndAKillLosesNothing()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=POSTGRESQL")) db.Execute(Work);
        using var p = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), File_, "shell"])
            { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            Assert.AreEqual("open", p.StandardOutput.ReadLine());
            Assert.AreEqual("1", Ask("SELECT COUNT(*) FROM app.p WHERE mood = 'ok' AND 'a' = ANY(tags)"));
            Assert.AreEqual("ok", Ask("ALTER TYPE app.mood ADD VALUE 'great'"));
            Assert.AreEqual("ok", Ask("INSERT INTO app.p (id, email, mood, n) VALUES (50, 'b@x.org', 'great', 2)"));
            using var db = Open($"File={File_}");
            Assert.AreEqual("50", Run(db, "SELECT id FROM app.p WHERE mood = 'great'"));
            Assert.AreEqual("50", Run(db, "SELECT id FROM app.p WHERE mood > 'happy'"));
        }
        finally { p.Kill(); p.WaitForExit(); }
        using (var db = Open($"File={File_};Close Delay=0"))
        {
            Assert.AreEqual("great", Run(db, "DELETE FROM app.p WHERE id = 50 RETURNING mood"));
            Assert.AreEqual("4", Run(db, "SELECT count(*) FROM pg_enum"));
        }

        string? Ask(string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); return p.StandardOutput.ReadLine(); }
    }

    // ---- Values in .NET

    public enum Mood { Sad, VeryHappy }

    private static object? One(DnpDbConnection db, string sql, params object?[] values)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        for (var i = 0; i < values.Length; i++) c.Parameters.Add(new DnpDbParameter("p" + i, values[i] ?? DBNull.Value));
        return c.ExecuteScalar();
    }

    private static T Read<T>(DnpDbConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        using var r = c.ExecuteReader();
        Assert.IsTrue(r.Read());
        return r.GetFieldValue<T>(0);
    }

    [TestMethod]
    public void Arrays_GoBothWays()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (id int, tags text[], n int[])");
        Assert.IsNull(One(db, "INSERT INTO t VALUES (1, @p0, @p1)", new[] { "a", "b c" }, new List<int> { 1, 2 }));
        db.Execute("INSERT INTO t VALUES (2, NULL, '{3,NULL}'), (3, '{}', '{}')");
        CollectionAssert.AreEqual(new[] { "a", "b c" }, (string[])One(db, "SELECT tags FROM t WHERE id = 1")!);
        CollectionAssert.AreEqual(new List<int> { 1, 2 }, Read<List<int>>(db, "SELECT n FROM t WHERE id = 1"));
        CollectionAssert.AreEqual(new int?[] { 3, null }, Read<int?[]>(db, "SELECT n FROM t WHERE id = 2"));
        Assert.ThrowsExactly<InvalidCastException>(() => Read<int[]>(db, "SELECT n FROM t WHERE id = 2"));
        Assert.HasCount(0, Read<string[]>(db, "SELECT tags FROM t WHERE id = 3"));
        Assert.AreEqual(2L, One(db, "SELECT count(*) FROM t WHERE id = ANY(@p0)", new[] { 1, 3, 9 }));
        Assert.AreEqual(1L, One(db, "SELECT count(*) FROM t WHERE tags && @p0", (object)new[] { "a" }));
        Assert.AreEqual(1L, One(db, "SELECT count(*) FROM t WHERE id <> ALL(@p0)", new[] { 1L, 3L }));
        Assert.AreEqual(0L, One(db, "SELECT count(*) FROM t WHERE id = ANY(@p0)", Array.Empty<int>()));
    }

    [TestMethod]
    public void ListsAsDapperWritesThem()
    {
        using var db = Open(Memory);
        Assert.AreEqual(2L, One(db, "SELECT count(*) FROM generate_series(1, 5) n WHERE n = ANY((@p0,@p1))", 2, 4));
        Assert.AreEqual(1L, One(db, "SELECT count(*) FROM generate_series(1, 5) n WHERE n = ANY((@p0))", 2));
        Assert.AreEqual(0L, One(db, "SELECT count(*) FROM generate_series(1, 5) n WHERE n = ANY((SELECT @p0 WHERE 1 = 0))", (object?)null));
        Assert.AreEqual(2L, One(db, "SELECT count(*) FROM generate_series(1, 5) n WHERE n IN (@p0,@p1)", 2, 4));
        Assert.AreEqual(0L, One(db, "SELECT count(*) FROM generate_series(1, 5) n WHERE n IN (SELECT @p0 WHERE 1 = 0)", (object?)null));
    }

    [TestMethod]
    public void EnumsAndIntervals()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TYPE mood AS ENUM ('sad', 'very_happy'); CREATE TABLE t (m mood, i interval, at timestamptz, u uuid)");
        One(db, "INSERT INTO t (m, i) VALUES (@p0::mood, @p1)", "very_happy", new TimeSpan(1, 2, 3, 4));
        Assert.AreEqual("very_happy", One(db, "SELECT m FROM t"));
        Assert.AreEqual(Mood.VeryHappy, Read<Mood>(db, "SELECT m FROM t"));
        Assert.AreEqual(1L, One(db, "SELECT count(*) FROM t WHERE m = @p0::mood", "very_happy"));
        // As through Npgsql, a string parameter has the type text
        Assert.AreEqual("42883", Assert.ThrowsExactly<DnpDbException>(() => One(db, "SELECT count(*) FROM t WHERE m = @p0", "very_happy")).SqlState);
        Assert.AreEqual(new TimeSpan(1, 2, 3, 4), One(db, "SELECT i FROM t"));
        Assert.AreEqual(new DnpDbInterval(1, 2, TimeSpan.FromHours(3)), Read<DnpDbInterval>(db, "SELECT interval '1 month 2 days 3 hours'"));
        Assert.AreEqual("1 mon 2 days 03:00:00", One(db, "SELECT @p0::text", new DnpDbInterval(1, 2, TimeSpan.FromHours(3))));
        Assert.ThrowsExactly<InvalidCastException>(() => Read<TimeSpan>(db, "SELECT interval '1 month'"));
        Assert.ThrowsExactly<InvalidCastException>(() => One(db, "SELECT interval '1 month'"));
        Assert.AreEqual("05:00:00", One(db, "SELECT (@p0 + interval '1 hour')::text", new TimeSpan(4, 0, 0)));
        // A timestamp has six decimals, and TIMESTAMPTZ no offset of its own
        Assert.AreEqual(new DateTime(2024, 1, 2, 3, 4, 5).AddTicks(1234560), One(db, "SELECT @p0", new DateTime(2024, 1, 2, 3, 4, 5).AddTicks(1234560)));
        One(db, "UPDATE t SET at = @p0", new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)));
        Assert.AreEqual(new DateTimeOffset(2024, 1, 2, 1, 4, 5, TimeSpan.Zero), Read<DateTimeOffset>(db, "SELECT at FROM t"));
        Assert.AreEqual(TimeSpan.Zero, Read<DateTimeOffset>(db, "SELECT at FROM t").Offset);
    }

    [TestMethod]
    public void AnErrorSpoilsATransaction()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (id int PRIMARY KEY)");
        using (var tx = db.BeginTransaction())
        {
            db.Execute("INSERT INTO t VALUES (1)");
            Fails("23505", db, "INSERT INTO t VALUES (1)");
            Fails("25P02", db, "SELECT 1");
            tx.Rollback();
        }
        Assert.AreEqual(0L, One(db, "SELECT count(*) FROM t"));
        // Also one that cannot be read, up to a savepoint
        using (var tx = db.BeginTransaction())
        {
            tx.Save("before");
            Fails("42601", db, "SELECT FROM WHERE");
            Fails("25P02", db, "SELECT 1");
            tx.Rollback("before");
            Assert.AreEqual(1, One(db, "SELECT 1"));
        }
        // Several statements in one command stand and fall together
        Fails("23505", db, "INSERT INTO t VALUES (1); INSERT INTO t VALUES (1)");
        Assert.AreEqual(0L, One(db, "SELECT count(*) FROM t"));
    }

    [TestMethod]
    public void Copy_ReadsTextAndCsv()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (a int, b text, c int GENERATED ALWAYS AS (a * 2) STORED);\nCOPY t (a, b) FROM stdin;\n1\ttab\\there\n2\t\\N\n3\t\\\\N \\x41\\101\n\\.\n\nCOPY t (b, a) FROM STDIN WITH (FORMAT csv, HEADER);\nb,a\n\"x, \"\"y\"\"\nz\",4\n,5\n\"\",6\n\\.\nSELECT 1;");
        Assert.AreEqual("1 | tab\there | 2\n2 | NULL | 4\n3 | \\N AA | 6\n4 | x, \"y\"\nz | 8\n5 | NULL | 10\n6 |  | 12", Run(db, "SELECT * FROM t ORDER BY a"));
        Fails("22P04", db, "COPY t (a, b) FROM stdin;\n1\n\\.\n");
        Fails("22P02", db, "COPY t (a, b) FROM stdin;\nx\ty\n\\.\n");
    }
}

[TestClass]
public class PostgreSqlThroughServerTests : PostgreSqlTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=POSTGRESQL"); }
