using System.Diagnostics;
using DoughnutsPublishing.DnPDB;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Runs Sql/db2/*.sql, in the format of <see cref="SqlScriptTests"/>, on databases with the dialect.</summary>
[TestClass]
public class Db2ScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("db2");

    protected virtual string Memory => "Database=:memory:;Dialect=DB2";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);
}

[TestClass]
public class Db2ScriptThroughServerTests : Db2ScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=DB2"); }

[TestClass]
public class SqlServerScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("sqlserver");

    protected virtual string Memory => "Database=:memory:;Dialect=SQLSERVER";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);
}

[TestClass]
public class SqlServerScriptThroughServerTests : SqlServerScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=SQLSERVER"); }

[TestClass]
public class PostgreSqlScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("postgresql");

    protected virtual string Memory => "Database=:memory:;Dialect=POSTGRESQL";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);

    /// <summary>What pg_dump wrote from a PostgreSQL database, and what that database answers.</summary>
    [TestMethod]
    [DataRow("copy")]
    [DataRow("inserts")]
    public void Dump(string how) => SqlScriptTests.RunCase(Memory, "postgresql/dump/questions.sql", "Questions", $"postgresql/dump/shop-{how}.sql");
}

[TestClass]
public class PostgreSqlScriptThroughServerTests : PostgreSqlScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=POSTGRESQL"); }

[TestClass]
public class MySqlScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("mysql");

    protected virtual string Memory => "Database=:memory:;Dialect=MYSQL";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);

    /// <summary>What mysqldump wrote from a MySQL database, and what that database answers.</summary>
    [TestMethod]
    public void Dump() => SqlScriptTests.RunCase(Memory, "mysql/dump/questions.sql", "Questions", "mysql/dump/shop.sql");
}

[TestClass]
public class MySqlScriptThroughServerTests : MySqlScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=MYSQL"); }

[TestClass]
public class OracleScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("oracle");

    protected virtual string Memory => "Database=:memory:;Dialect=ORACLE";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);
}

[TestClass]
public class OracleScriptThroughServerTests : OracleScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=ORACLE"); }

[TestClass]
public class DuckDbScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("duckdb");

    protected virtual string Memory => "Database=:memory:;Dialect=DUCKDB";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);
}

[TestClass]
public class DuckDbScriptThroughServerTests : DuckDbScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=DUCKDB"); }

[TestClass]
public class FirebirdScriptTests
{
    public static IEnumerable<object[]> Cases() => SqlScriptTests.CasesIn("firebird");

    protected virtual string Memory => "Database=:memory:;Dialect=FIREBIRD";

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Script(string file, string name) => SqlScriptTests.RunCase(Memory, file, name);
}

[TestClass]
public class FirebirdScriptThroughServerTests : FirebirdScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=FIREBIRD"); }

/// <summary>What EF Core writes is ISO SQL, which a database with a dialect understands too.</summary>
[TestClass]
public class EntityFrameworkOnDb2Tests : EntityFrameworkTests { protected override DnpDialect Dialect => DnpDialect.Db2; }

[TestClass]
public class EntityFrameworkOnSqlServerTests : EntityFrameworkTests
{
    protected override DnpDialect Dialect => DnpDialect.SqlServer;
    // TINYINT has no sign there
    protected override sbyte SmallestByte => 0;
    protected override int QuotientScale => 6;
}

[TestClass]
public class EntityFrameworkOnPostgreSqlTests : EntityFrameworkTests
{
    protected override DnpDialect Dialect => DnpDialect.PostgreSql;
    protected override int SmallestTicks => 10;
    protected override bool KeepsOffsets => false;
    protected override bool BackslashEscapes => true;
}

[TestClass]
public class EntityFrameworkOnMySqlTests : EntityFrameworkTests
{
    protected override DnpDialect Dialect => DnpDialect.MySql;
    protected override int SmallestTicks => 10;
    protected override bool KeepsOffsets => false;
    protected override bool BackslashEscapes => true;
    protected override int QuotientScale => 6;
    protected override string DuplicateKey => "23000";
}

[TestClass]
public class EntityFrameworkOnDuckDbTests : EntityFrameworkTests
{
    protected override DnpDialect Dialect => DnpDialect.DuckDb;
    protected override int SmallestTicks => 10;
    protected override bool KeepsOffsets => false;
}

[TestClass]
public class EntityFrameworkOnDuckDbThroughServerTests : EntityFrameworkOnDuckDbTests
{
    protected override string Through(string text) => SharedServer.Through(text);
}

[TestClass]
public class EntityFrameworkOnOracleTests : EntityFrameworkTests
{
    protected override DnpDialect Dialect => DnpDialect.Oracle;
    protected override bool EmptyIsNull => true;
}

[TestClass]
public class EntityFrameworkOnOracleThroughServerTests : EntityFrameworkOnOracleTests
{
    protected override string Through(string text) => SharedServer.Through(text);
}

[TestClass]
public class DialectTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "a.db");
    private string Text(string more = "") => $"File={File_};Close Delay=0;{more}";

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private const string Work = "CREATE TABLE T(S VARCHAR(5) WITH DEFAULT 'd', D DATE, CHECK (S != 'no')); CREATE UNIQUE INDEX I ON T(S); CREATE VIEW V AS SELECT S, D + 1 DAY AS N FROM T; INSERT INTO T VALUES ('a  ', '2024-01-01'); INSERT INTO T(D) VALUES (NULL)";
    private static void Works(DnpDbConnection db)
    {
        Assert.AreEqual("a   | 2024-01-02\nd | NULL", SqlScriptTests.Run(db, "SELECT * FROM V ORDER BY N"));
        Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T WHERE S = 'a'"));
        StringAssert.StartsWith(SqlScriptTests.Run(db, "INSERT INTO T VALUES ('a', NULL)"), "error 23505");
        StringAssert.StartsWith(SqlScriptTests.Run(db, "INSERT INTO T VALUES ('no', NULL)"), "error 23513");
    }

    [TestMethod]
    public void AFile_KeepsItsDialect()
    {
        using (var db = Open(Text("Dialect=DB2"))) { db.Execute(Work); Works(db); }
        // Later connections need not name it; the second time, all is in the snapshot
        for (var i = 0; i < 2; i++) using (var db = Open(Text())) Works(db);
        using (var db = Open(Text("Dialect=db2"))) Works(db);
        var ex = Assert.ThrowsExactly<DnpDbException>(() => Open(Text("Dialect=ISO")));
        Assert.AreEqual("08004", ex.SqlState);
        StringAssert.Contains(ex.Message, "has the dialect DB2, not ISO");
        // While it is open, too
        using var open = Open(Text());
        Assert.ThrowsExactly<DnpDbException>(() => Open(Text("Dialect=ISO")));
        Works(open);
    }

    [TestMethod]
    public void AnotherProcess_SeesTheDialect_AndAKillLosesNothing()
    {
        using (var db = Open(Text("Dialect=DB2"))) db.Execute(Work);
        using var p = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), File_, "shell"])
            { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            Assert.AreEqual("open", p.StandardOutput.ReadLine());
            Assert.AreEqual("1", Ask("SELECT COUNT(*) FROM T WHERE S = 'a' WITH UR"));
            using (var db = Open(Text()))
            {
                Assert.AreEqual("ok", Ask("INSERT INTO T VALUES ('b ', '2024-05-05')"));
                Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T WHERE S = 'b'"));
                StringAssert.StartsWith(SqlScriptTests.Run(db, "INSERT INTO T(S) VALUES ('b')"), "error 23505");
            }
        }
        finally { p.Kill(); p.WaitForExit(); }
        // From the log, since the other process could not write a snapshot
        using (var db = Open(Text()))
        {
            Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T WHERE S = 'b'"));
            db.Execute("DELETE FROM T WHERE S = 'b'");
            Works(db);
        }

        string? Ask(string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); return p.StandardOutput.ReadLine(); }
    }

    [TestMethod]
    public void OnlyFilesWithADialect_HaveTheNewFormat()
    {
        using (var db = Open(Text())) db.Execute("CREATE TABLE T(A INT)");
        Assert.AreEqual("DnPDB01", Mark());
        File.Delete(File_);
        using (var db = Open(Text("Dialect=DB2"))) db.Execute("CREATE TABLE T(A INT)");
        Assert.AreEqual("DnPDB02", Mark());

        string Mark() => string.Concat(File.ReadAllBytes(File_)[..8].Where(b => b > 0).Select(b => (char)b));
    }

    [TestMethod]
    public void InMemory_TheFirstConnectionDecides()
    {
        using var database = new DnpDatabase(null, DnpDialect.Db2);
        using (var db = Open(database.ConnectionString)) { db.Execute(Work); Works(db); }
        using var clone = database.Clone();
        using (var db = Open(clone.ConnectionString)) Works(db);
        Assert.ThrowsExactly<DnpDbException>(() => Open(clone.ConnectionString + ";Dialect=ISO"));
        Assert.ThrowsExactly<ArgumentException>(() => Open("Database=:memory:;Dialect=DB2;Strict=true"));
        Assert.ThrowsExactly<ArgumentException>(() => new DnpDbConnection("Database=x;Dialect=Informix"));
        using var iso = Open("Database=:memory:");
        StringAssert.StartsWith(SqlScriptTests.Run(iso, "SELECT 1 FROM SYSIBM.SYSDUMMY1"), "error 42P01");
        StringAssert.StartsWith(SqlScriptTests.Run(iso, "VALUES CURRENT DATE"), "error 42");
    }

    [TestMethod]
    public void ThroughAServer_TheClientLearnsTheDialect()
    {
        var name = "d" + Guid.NewGuid().ToString("N");
        using (var db = Open(SharedServer.Through($"Database={name};Dialect=DB2"))) { db.Execute(Work); Works(db); }
        using (var db = Open(SharedServer.Through($"Database={name}"))) Works(db);
        Assert.AreEqual("08004", Assert.ThrowsExactly<DnpDbException>(() => Open(SharedServer.Through($"Database={name};Dialect=ISO"))).SqlState);
        Assert.AreEqual("08004", Assert.ThrowsExactly<DnpDbException>(() => Open(SharedServer.Through($"Database={name};Strict=true"))).SqlState);
        DnpDatabase.Delete(SharedServer.Through($"Database={name}"));
        using (var db = Open(SharedServer.Through($"Database={name}"))) StringAssert.StartsWith(SqlScriptTests.Run(db, "VALUES CURRENT DATE"), "error 42");
        DnpDatabase.Delete(SharedServer.Through($"Database={name}"));
    }

    [TestMethod]
    public void Parameters_CompareAndConvert()
    {
        using var db = Open("Database=:memory:;Dialect=DB2");
        db.Execute("CREATE TABLE T(ID INTEGER NOT NULL PRIMARY KEY, S CHAR(5), D DATE, TS TIMESTAMP, N DECIMAL(5,2)); INSERT INTO T VALUES (1, 'a', '2024-01-01', '2024-01-01-10.00.00', 1)");
        Assert.AreEqual(1, One("SELECT ID FROM T WHERE S = ?", "a"));
        Assert.AreEqual(1, One("SELECT ID FROM T WHERE S IN (@p, 'x')", "a  "));
        Assert.AreEqual(1, One("SELECT ID FROM T WHERE D = ?", "2024-01-01"));
        Assert.AreEqual(1, One("SELECT ID FROM T WHERE D = ?", new DateTime(2024, 1, 1)));
        Assert.AreEqual(1, One("SELECT ID FROM T WHERE ID = ?", "1"));
        Assert.AreEqual(1, One("SELECT ID FROM T WHERE D + ? DAYS = '2024-01-03'", 2));
        Assert.AreEqual(1, One("SELECT COUNT(*) FROM (SELECT S FROM T UNION SELECT CAST(? AS VARCHAR(9)) FROM T) X", "a "));
        One("UPDATE T SET N = ?", 2.999m);
        Assert.AreEqual(2.99m, One("SELECT N FROM T WHERE ID = ?", 1));

        object? One(string sql, object value)
        {
            using var c = db.CreateCommand();
            c.CommandText = sql;
            c.Parameters.AddWithValue("p", value);
            return c.ExecuteScalar();
        }
    }

    [TestMethod]
    public void AnIndex_ServesConvertedValues()
    {
        using var db = Open("Database=:memory:;Dialect=DB2");
        db.Execute("CREATE TABLE T(ID INTEGER NOT NULL PRIMARY KEY, D DATE, C CHAR(5)); CREATE INDEX ID ON T(D); CREATE INDEX IC ON T(C)");
        foreach (var where in new[] { "ID = '1'", "D = '2024-01-01'", "C = 'x'", "C IN ('x', 'y')", "D BETWEEN '2024-01-01' AND '2024-12-31'" })
            StringAssert.Contains(SqlScriptTests.Run(db, "EXPLAIN SELECT * FROM T WHERE " + where), "Seek T", where);
    }
}
