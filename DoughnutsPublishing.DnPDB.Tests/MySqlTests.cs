using System.Diagnostics;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>What the MySQL dialect has beyond SQL: files, parameters, sessions, and values in .NET.</summary>
[TestClass]
public class MySqlTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "shop.db");

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    protected virtual string Memory => "Database=:memory:;Dialect=MYSQL";

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private static string Run(DnpDbConnection db, string sql) => SqlScriptTests.Run(db, sql);
    private static void Fails(string error, DnpDbConnection db, string sql)
    {
        var ex = Assert.ThrowsExactly<DnpDbException>(() => db.Execute(sql), sql);
        Assert.AreEqual(error, $"{ex.SqlState} {ex.Number}", sql);
    }

    private static DnpDbCommand Command(DnpDbConnection db, string sql, params (string Name, object? Value)[] values)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (name, value) in values) c.Parameters.Add(new DnpDbParameter(name, value ?? DBNull.Value));
        return c;
    }

    private static object? One(DnpDbConnection db, string sql, params (string Name, object? Value)[] values)
    {
        using var c = Command(db, sql, values);
        return c.ExecuteScalar();
    }

    private static T Read<T>(DnpDbConnection db, string sql)
    {
        using var c = Command(db, sql);
        using var r = c.ExecuteReader();
        Assert.IsTrue(r.Read());
        return r.GetFieldValue<T>(0);
    }

    // ---- Files

    private const string Work = """
        CREATE TABLE p (id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY, email VARCHAR(50) COLLATE utf8mb4_bin, name VARCHAR(50), kind ENUM('new', 'old') DEFAULT 'old', flags SET('a', 'b'),
            big BIGINT UNSIGNED DEFAULT 18446744073709551615, info JSON, at DATETIME(3) DEFAULT '2024-01-02 03:04:05.678', changed TIMESTAMP NULL ON UPDATE CURRENT_TIMESTAMP, t TIME,
            loud VARCHAR(60) AS (CONCAT(name, '!')) STORED COMMENT 'with a !', UNIQUE KEY (email), KEY first (name(3) DESC), UNIQUE KEY ((LOWER(email)))) COMMENT 'people';
        SET foreign_key_checks = 0;
        CREATE TABLE c (id INT AUTO_INCREMENT PRIMARY KEY, p_id INT UNSIGNED, FOREIGN KEY (p_id) REFERENCES p (id), FOREIGN KEY (p_id) REFERENCES later (id));
        SET foreign_key_checks = 1;
        CREATE DATABASE other; CREATE TABLE other.o (a INT);
        SET sql_mode = 'ANSI_QUOTES,PIPES_AS_CONCAT';
        """;
    // Text is read in the new way only from the next command on
    private const string More = """
        CREATE VIEW v AS SELECT "id" AS "the id", 'n' || "name" AS n FROM p; SET sql_mode = DEFAULT;
        """;
    private const string Data = "INSERT INTO p (email, name, flags, info, t) VALUES ('Ann@x.org', 'Ann', 'b,a', '{\"b\": 1, \"a\": [2]}', '-10:00:00')";

    private static void Works(DnpDbConnection db)
    {
        Assert.AreEqual("1 | Ann@x.org | Ann | old | a,b | 18446744073709551615 | {\"a\": [2], \"b\": 1} | 2024-01-02 03:04:05.678 | NULL | -10:00:00 | Ann!", Run(db, "SELECT * FROM p"));
        Assert.AreEqual("1 | nAnn", Run(db, "SELECT * FROM v"));
        Assert.AreEqual("1", Run(db, "SELECT id FROM p WHERE name = 'ÁNN' AND email <> 'ann@x.org'"));
        Fails("23000 1062", db, "INSERT INTO p (email) VALUES ('ANN@x.org')");
        Fails("23000 1452", db, "INSERT INTO c (p_id) VALUES (9)");
        Assert.AreEqual("none", Run(db, "SELECT * FROM other.o"));
        var made = Run(db, "SHOW CREATE TABLE p");
        StringAssert.Contains(made, "`loud` varchar(60) GENERATED ALWAYS AS (CONCAT(name, '!')) STORED COMMENT 'with a !'");
        StringAssert.Contains(made, "KEY `first` (`name`(3) DESC)");
        StringAssert.Contains(made, "`changed` timestamp NULL DEFAULT NULL ON UPDATE CURRENT_TIMESTAMP");
        StringAssert.Contains(made, "COMMENT='people'");
        StringAssert.Contains(Run(db, "SHOW CREATE TABLE c"), "REFERENCES `later` (`id`)");
    }

    [TestMethod]
    public void AFile_KeepsEverything()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=MYSQL")) { db.Execute(Work); db.Execute(More); db.Execute(Data); Works(db); }
        // First from the log, then from the snapshot
        for (var i = 0; i < 2; i++) using (var db = Open($"File={File_};Close Delay=0")) Works(db);
        using var last = Open($"File={File_};Close Delay=0");
        Assert.AreEqual("shop", Run(last, "SELECT DATABASE()"));
        Assert.AreEqual("Ann", Run(last, "SELECT shop.p.name FROM shop.p"));
        Assert.AreEqual("shop | p", Run(last, "SELECT TABLE_SCHEMA, TABLE_NAME FROM information_schema.TABLES WHERE TABLE_NAME = 'p'"));
        last.Execute("CREATE DATABASE IF NOT EXISTS shop; USE shop; ALTER TABLE shop.p RENAME TO q; ALTER TABLE q RENAME p");
        Works(last);
    }

    [TestMethod]
    public void AnotherProcess_SeesTheSchema_AndAKillLosesNothing()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=MYSQL")) { db.Execute(Work); db.Execute(More); db.Execute(Data); }
        using var p = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), File_, "shell"])
            { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            Assert.AreEqual("open", p.StandardOutput.ReadLine());
            Assert.AreEqual("1", Ask("SELECT COUNT(*) FROM shop.p WHERE kind = 'OLD' AND FIND_IN_SET('b', flags)"));
            Assert.AreEqual("ok", Ask("ALTER TABLE p MODIFY kind ENUM('new', 'old', 'gone')"));
            Assert.AreEqual("ok", Ask("INSERT INTO p (id, email, kind) VALUES (50, 'b@x.org', 'gone')"));
            using var db = Open($"File={File_}");
            Assert.AreEqual("50 | gone", Run(db, "SELECT id, kind FROM shop.p WHERE kind > 2"));
        }
        finally { p.Kill(); p.WaitForExit(); }
        using (var db = Open($"File={File_};Close Delay=0"))
        {
            db.Execute("DELETE FROM p WHERE id = 50");
            Works(db);
        }

        string? Ask(string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); return p.StandardOutput.ReadLine(); }
    }

    // ---- Parameters and sessions

    [TestMethod]
    public void ParametersAndVariables_LookTheSame()
    {
        using var db = Open(Memory);
        Assert.AreEqual(DBNull.Value, One(db, "SELECT @a"));
        Assert.AreEqual(5L, Convert.ToInt64(One(db, "SELECT @a", ("a", 5))));
        db.Execute("SET @a = 7, @b = 'x'");
        Assert.AreEqual(7L, One(db, "SELECT @a"));
        Assert.AreEqual(12L, Convert.ToInt64(One(db, "SELECT @a + @p", ("@p", 5))));
        Assert.AreEqual(5L, Convert.ToInt64(One(db, "SELECT @a", ("a", 5))));
        Assert.AreEqual("x1", One(db, "SELECT CONCAT(@b, ?)", ("", 1)));
        using var c = Command(db, "SET @n = @n0; SELECT @n := @n + 1", ("n0", 41));
        Assert.AreEqual(42L, Convert.ToInt64(c.ExecuteScalar()));
    }

    [TestMethod]
    public void TheMode_CountsFromTheNextCommandOn()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (a INT); INSERT INTO t VALUES (3)");
        Assert.AreEqual("a", One(db, "SET sql_mode = 'ANSI_QUOTES'; SELECT \"a\" FROM t"));
        Assert.AreEqual(3, One(db, "SELECT \"a\" FROM t"));
        db.Execute("SET sql_mode = 'NO_BACKSLASH_ESCAPES'");
        Assert.AreEqual("a\\nb", One(db, "SELECT 'a\\nb'"));
        db.Execute("SET sql_mode = DEFAULT");
        Assert.AreEqual("a\nb", One(db, "SELECT 'a\\nb'"));
    }

    [TestMethod]
    public void Locks_KeepOtherSessionsOut()
    {
        using var db = Open(Memory.Replace(":memory:", "locks" + GetType().Name));
        using var other = Open(Memory.Replace(":memory:", "locks" + GetType().Name));
        Assert.AreEqual(1L, One(db, "SELECT GET_LOCK('a', 1)"));
        Assert.AreEqual(0L, One(other, "SELECT GET_LOCK('A', 0.05)"));
        Assert.AreEqual(0L, One(other, "SELECT RELEASE_LOCK('a')"));
        Assert.AreEqual(1L, One(db, "SELECT RELEASE_LOCK('a')"));
        Assert.AreEqual(1L, One(other, "SELECT GET_LOCK('a', 1)"));
    }

    // ---- Values in .NET

    [TestMethod]
    public void Values_HaveTheTypesOfMySqlConnector()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (b TINYINT(1), ub TINYINT UNSIGNED, s SMALLINT UNSIGNED, u INT UNSIGNED, l BIGINT UNSIGNED, y YEAR, bits BIT(9), t TIME(3), d DATE, dt DATETIME(6), ts TIMESTAMP, j JSON, e ENUM('x'), f FLOAT, dec1 DECIMAL(5,2), bin BINARY(2), tx TEXT)");
        db.Execute("INSERT INTO t VALUES (1, 200, 60000, 4000000000, 18446744073709551615, 2024, 257, '-100:00:01.5', '2024-01-02', '2024-01-02 03:04:05.123456', '2024-01-02 03:04:05', '[1]', 'x', 1.5, 2.5, 0x0102, 'text')");
        using var c = Command(db, "SELECT * FROM t");
        using var r = c.ExecuteReader();
        Assert.IsTrue(r.Read());
        object[] expected =
        [
            true, (byte)200, (ushort)60000, 4000000000u, ulong.MaxValue, 2024, 257ul, -new TimeSpan(4, 4, 0, 1, 500), new DateOnly(2024, 1, 2), new DateTime(2024, 1, 2, 3, 4, 5).AddTicks(1234560), new DateTime(2024, 1, 2, 3, 4, 5), "[1]", "x", 1.5f, 2.50m,
            new byte[] { 1, 2 }, "text"
        ];
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.AreEqual(expected[i].GetType(), r.GetFieldType(i), r.GetName(i));
            if (expected[i] is byte[] bytes) CollectionAssert.AreEqual(bytes, (byte[])r.GetValue(i));
            else Assert.AreEqual(expected[i], r.GetValue(i), r.GetName(i));
        }
    }

    [TestMethod]
    public void Values_GoInAsParameters()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (id INT AUTO_INCREMENT PRIMARY KEY, b TINYINT(1), l BIGINT UNSIGNED, t TIME(6), d DATE, dt DATETIME(6), g CHAR(36), j JSON, bin BLOB)");
        var g = Guid.NewGuid();
        var at = new DateTime(2024, 1, 2, 3, 4, 5).AddTicks(1234560);
        using (var c = Command(db, "INSERT INTO t (b, l, t, d, dt, g, j, bin) VALUES (@b, @l, @t, @d, @dt, @g, @j, @bin); SELECT LAST_INSERT_ID()",
            ("b", true), ("l", ulong.MaxValue), ("t", TimeSpan.FromHours(30)), ("d", new DateOnly(2024, 1, 2)), ("dt", at), ("g", g), ("j", "{\"a\": 1}"), ("bin", new byte[] { 1, 255 })))
            Assert.AreEqual(1, Convert.ToInt32(c.ExecuteScalar()));
        Assert.IsTrue(Read<bool>(db, "SELECT b FROM t"));
        Assert.AreEqual(ulong.MaxValue, Read<ulong>(db, "SELECT l FROM t"));
        Assert.AreEqual(TimeSpan.FromHours(30), Read<TimeSpan>(db, "SELECT t FROM t"));
        Assert.AreEqual(new DateOnly(2024, 1, 2), Read<DateOnly>(db, "SELECT d FROM t"));
        Assert.AreEqual(at, Read<DateTime>(db, "SELECT dt FROM t"));
        Assert.AreEqual(g, Read<Guid>(db, "SELECT g FROM t"));
        CollectionAssert.AreEqual(new byte[] { 1, 255 }, Read<byte[]>(db, "SELECT bin FROM t"));
        Assert.AreEqual(1L, One(db, "SELECT COUNT(*) FROM t WHERE b = @b AND g = @g AND dt = @dt AND l = @l", ("b", true), ("g", g), ("dt", at), ("l", ulong.MaxValue)));
        Assert.IsTrue(Read<bool>(db, "SELECT COUNT(*) > 0 FROM t"));
        Assert.AreEqual(1L, Read<long>(db, "SELECT 1 = 1"));
    }

    [TestMethod]
    public void AnError_UndoesItsStatementOnly()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (id INT PRIMARY KEY)");
        using (var tx = db.BeginTransaction())
        {
            db.Execute("INSERT INTO t VALUES (1)");
            var ex = Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO t VALUES (2), (1)"));
            Assert.AreEqual((1062, "23000"), (ex.Number, ex.SqlState));
            db.Execute("INSERT INTO t VALUES (3)");
            tx.Commit();
        }
        Assert.AreEqual("1\n3", Run(db, "SELECT id FROM t ORDER BY id"));
    }
}

[TestClass]
public class MySqlThroughServerTests : MySqlTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=MYSQL"); }
