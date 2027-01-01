using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;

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
    public void Transactions_FollowTheServer()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (id INT PRIMARY KEY)");
        using (var tx = db.BeginTransaction())
        {
            db.Execute("INSERT INTO t VALUES (1)");
            // Commits, which Commit does not mind
            db.Execute("CREATE TABLE u (id INT)");
            tx.Commit();
        }
        db.Execute("SET autocommit = 0; INSERT INTO t VALUES (2)");
        using (var tx = db.BeginTransaction()) { db.Execute("INSERT INTO t VALUES (3)"); tx.Rollback(); }
        Assert.AreEqual("1\n2", Run(db, "SELECT id FROM t ORDER BY id"));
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
public class MySqlEntityFrameworkTests
{
    private const string Text = "Database=:memory:;Dialect=MYSQL";

    [Table("things")]
    public class Thing
    {
        public int Id { get; set; }
        [MaxLength(20)] public string Name { get; set; } = "";
        public string? Notes { get; set; }
        public TimeSpan Took { get; set; }
        public ulong Big { get; set; }
        public bool Done { get; set; }
        public DateTime At { get; set; }
    }

    public class Things(DbContextOptions options, bool sequence = false) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            model.Entity<Thing>(b =>
            {
                b.HasIndex(t => t.Notes);
                b.Property(t => t.Name).UseCollation("utf8mb4_bin").HasDefaultValue("it's a \\");
                b.Property(t => t.At).HasDefaultValueSql("CURRENT_TIMESTAMP(6)");
            });
            if (sequence) model.HasSequence("s");
        }
    }

    private static DnpDbConnection Database()
    {
        var c = new DnpDbConnection(Text);
        c.Open();
        return c;
    }

    [TestMethod]
    public void Tables_LookLikeThoseOfMySql()
    {
        using var c = Database();
        using var db = new Things(new DbContextOptionsBuilder().UseDnPDB(c).Options);
        db.Database.EnsureCreated();
        Assert.AreEqual("""
            things | CREATE TABLE `things` (
              `Id` int NOT NULL AUTO_INCREMENT,
              `Name` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL DEFAULT 'it''s a \\',
              `Notes` varchar(255) DEFAULT NULL,
              `Took` time(6) NOT NULL,
              `Big` bigint unsigned NOT NULL,
              `Done` tinyint(1) NOT NULL,
              `At` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
              PRIMARY KEY (`Id`),
              KEY `IX_things_Notes` (`Notes`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci
            """.Replace("\r", ""), SqlScriptTests.Run(c, "SHOW CREATE TABLE things"));
    }

    [TestMethod]
    public void Queries_AreWrittenForMySql()
    {
        using var c = Database();
        using var db = new Things(new DbContextOptionsBuilder().UseDnPDB(c).Options);
        db.Database.EnsureCreated();
        db.Add(new Thing { Name = "Ann", Notes = "a\\b", Took = new TimeSpan(-30, 0, 0), Big = ulong.MaxValue, Done = true });
        db.SaveChanges();
        var name = "Ann";
        var query = db.Set<Thing>().Where(t => t.Name + "!" == name + "!" && t.Done).OrderBy(t => t.Id).Skip(0).Take(5);
        StringAssert.Contains(query.ToQueryString(), "CONCAT(`t`.`Name`, '!')");
        StringAssert.Contains(query.ToQueryString(), "LIMIT @");
        var thing = query.Single();
        Assert.AreEqual((new TimeSpan(-30, 0, 0), ulong.MaxValue, "a\\b"), (thing.Took, thing.Big, thing.Notes));
        // The collation of the column, and that of the others
        Assert.AreEqual((0, 1), (db.Set<Thing>().Count(t => t.Name == "ANN"), db.Set<Thing>().Count(t => t.Notes == "A\\B")));
        Assert.AreEqual(1, db.Set<Thing>().FromSqlRaw("SELECT * FROM `things` WHERE `Name` = {0}", "Ann").Count(t => t.Took.Hours == -6 && t.Took.Days == -1));
        // One that a TIME could not hold
        Assert.AreEqual(1, db.Set<Thing>().Count(t => t.At - new DateTime(2000, 1, 1) > TimeSpan.FromDays(8000)));
    }

    [TestMethod]
    public void WhatMySqlLacks_IsSaidClearly()
    {
        using var database = new DnpDatabase(null, DnpDialect.MySql);
        StringAssert.Contains(database.ConnectionString, "MYSQL");
        using var plain = new Things(new DbContextOptionsBuilder().UseDnPDB(database.ConnectionString.Replace("Dialect=MYSQL", "")).Options);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => plain.Set<Thing>().Count()).Message, "Dialect=MYSQL");
        using var c = Database();
        using var db = new Things(new DbContextOptionsBuilder().UseDnPDB(c).EnableServiceProviderCaching(false).Options, true);
        StringAssert.Contains(Assert.ThrowsExactly<NotSupportedException>(() => db.Database.EnsureCreated()).Message, "sequences");
    }

    [TestMethod]
    public void ADatabase_CanBeScaffolded()
    {
        using var c = Database();
        c.Execute("""
            CREATE TABLE a (id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20) NOT NULL DEFAULT 'it''s', n INT DEFAULT 5, on_it TINYINT(1) NOT NULL DEFAULT 1, d DECIMAL(5,2) DEFAULT 1.5,
                at DATETIME(3) DEFAULT CURRENT_TIMESTAMP(3), g CHAR(36), loud VARCHAR(30) AS (UPPER(name)) STORED, kind ENUM('x', 'y') DEFAULT 'y', UNIQUE KEY uq (name), KEY ix (n, d));
            CREATE TABLE b (id BIGINT PRIMARY KEY, a_id INT UNSIGNED, CONSTRAINT fk FOREIGN KEY (a_id) REFERENCES a (id) ON DELETE SET NULL);
            CREATE VIEW v AS SELECT id, name FROM a
            """);
        var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices();
        new EntityFrameworkCore.Design.DnpDesignTimeServices().ConfigureDesignTimeServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var read = scope.ServiceProvider.GetRequiredService<IDatabaseModelFactory>().Create(c, new DatabaseModelFactoryOptions());
        Assert.AreEqual("a,b,v", string.Join(',', read.Tables.Select(t => t.Name).Order()));
        Assert.IsTrue(read.Tables.All(t => t.Schema == null));
        var a = read.Tables.Single(t => t.Name == "a");
        Assert.AreEqual("it's|5|True|1.50|", string.Join('|', new[] { "name", "n", "on_it", "d", "at" }.Select(n => FormattableString.Invariant($"{a.Columns.Single(x => x.Name == n).DefaultValue}"))));
        Assert.AreEqual("ix False,uq True", string.Join(',', a.Indexes.OrderBy(i => i.Name).Select(i => $"{i.Name} {i.IsUnique}")));
        var model = scope.ServiceProvider.GetRequiredService<IScaffoldingModelFactory>().Create(read, new ModelReverseEngineerOptions());
        var entity = model.GetEntityTypes().Single(e => e.GetTableName() == "a");
        Assert.AreEqual("UInt32,String,Int32,Boolean,Decimal,DateTime,Guid,String,String", string.Join(',', new[] { "Id", "Name", "N", "OnIt", "D", "At", "G", "Loud", "Kind" }
            .Select(n => entity.FindProperty(n)!.ClrType).Select(t => (Nullable.GetUnderlyingType(t) ?? t).Name)));
        Assert.AreEqual(DeleteBehavior.SetNull, model.GetEntityTypes().Single(e => e.GetTableName() == "b").GetForeignKeys().Single().DeleteBehavior);
    }
}

[TestClass]
public class MySqlThroughServerTests : MySqlTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=MYSQL"); }
