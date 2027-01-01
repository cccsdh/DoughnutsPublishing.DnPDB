using System.Data;
using System.Diagnostics;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Procedures, functions and triggers of the MySQL dialect in files, and as .NET calls them.</summary>
[TestClass]
public class MySqlRoutineTests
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

    private const string Work = """
        CREATE TABLE item (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20) NOT NULL, price DECIMAL(8,2));
        CREATE TABLE log (id INT AUTO_INCREMENT PRIMARY KEY, what VARCHAR(50));
        DELIMITER //
        CREATE TRIGGER second BEFORE INSERT ON item FOR EACH ROW SET NEW.name = CONCAT(NEW.name, '2') //
        CREATE TRIGGER first BEFORE INSERT ON item FOR EACH ROW PRECEDES second SET NEW.name = CONCAT(NEW.name, '1') //
        CREATE TRIGGER noted AFTER INSERT ON item FOR EACH ROW INSERT INTO log (what) VALUES (NEW.name) //
        CREATE FUNCTION tax(x DECIMAL(8,2)) RETURNS DECIMAL(8,2) DETERMINISTIC COMMENT 'of 19' RETURN x * 0.19 //
        CREATE PROCEDURE add_item(IN name VARCHAR(20), IN price DECIMAL(8,2), INOUT total INT, OUT id INT) SQL SECURITY INVOKER
        BEGIN
            INSERT INTO item (name, price) VALUES (name, price);
            SET id = LAST_INSERT_ID(), total = total + 1;
            SELECT * FROM item;
            SELECT COUNT(*) FROM log;
        END //
        DELIMITER ;
        ALTER PROCEDURE add_item COMMENT 'adds';
        SET sql_mode = 'ANSI_QUOTES,PIPES_AS_CONCAT';
        """;
    private const string More = "CREATE FUNCTION joined() RETURNS TEXT RETURN 'a' || 'b'; SET sql_mode = DEFAULT;";

    private static void Works(DnpDbConnection db)
    {
        db.Execute("DELETE FROM item; DELETE FROM log; SET @t = 5; CALL add_item('pen', 2, @t, @i)");
        Assert.AreEqual("pen12 | 0.38 | 6", Run(db, "SELECT name, tax(price), @t FROM item WHERE id = @i"));
        Assert.AreEqual("pen12", Run(db, "SELECT what FROM log"));
        Assert.AreEqual("ab", Run(db, "SELECT joined()"));
        Assert.AreEqual("add_item | adds | INVOKER", Run(db, "SELECT ROUTINE_NAME, ROUTINE_COMMENT, SECURITY_TYPE FROM information_schema.ROUTINES WHERE ROUTINE_TYPE = 'PROCEDURE'"));
        Assert.AreEqual("first\nsecond", Run(db, "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE ACTION_TIMING = 'BEFORE' ORDER BY ACTION_ORDER").Replace("\r", ""));
        db.Execute("SET sql_mode = ''; RENAME TABLE item TO thing; INSERT INTO thing (name) VALUES ('x'); RENAME TABLE thing TO item; SET sql_mode = DEFAULT");
        Assert.AreEqual("x12", Run(db, "SELECT name FROM item WHERE price IS NULL"));
    }

    [TestMethod]
    public void AFile_KeepsPrograms()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=MYSQL")) { db.Execute(Work); db.Execute(More); Works(db); }
        // First from the log, then from the snapshot
        for (var i = 0; i < 2; i++) using (var db = Open($"File={File_};Close Delay=0")) Works(db);
        using var last = Open($"File={File_};Close Delay=0");
        last.Execute("DROP TRIGGER first; DROP PROCEDURE add_item; DROP FUNCTION IF EXISTS tax; DROP TABLE item");
        Assert.AreEqual("0", Run(last, "SELECT COUNT(*) FROM information_schema.TRIGGERS"));
        Assert.AreEqual("joined", Run(last, "SELECT ROUTINE_NAME FROM information_schema.ROUTINES"));
    }

    [TestMethod]
    public void AnotherProcess_SeesPrograms_AndAKillLosesNothing()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=MYSQL")) { db.Execute(Work); db.Execute(More); }
        using var p = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), File_, "shell"])
            { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            Assert.AreEqual("open", p.StandardOutput.ReadLine());
            Assert.AreEqual("ok", Ask("INSERT INTO item (name, price) VALUES ('ink', 3)"));
            Assert.AreEqual("ink12", Ask("SELECT what FROM log"));
            Assert.AreEqual("ok", Ask("CREATE FUNCTION three() RETURNS INT RETURN 3"));
            using var db = Open($"File={File_}");
            Assert.AreEqual("3", Run(db, "SELECT three()"));
            Works(db);
        }
        finally { p.Kill(); p.WaitForExit(); }
        using var again = Open($"File={File_};Close Delay=0");
        Assert.AreEqual("3", Run(again, "SELECT three()"));
        Works(again);

        string? Ask(string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); return p.StandardOutput.ReadLine(); }
    }

    [TestMethod]
    public void Clone_HasPrograms()
    {
        using var database = new DnpDatabase(null, DnpDialect.MySql);
        using (var db = Open(database.ConnectionString)) { db.Execute(Work); db.Execute(More); }
        using var clone = database.Clone();
        using (var db = Open(clone.ConnectionString)) { Works(db); db.Execute("DROP TRIGGER first; DROP FUNCTION joined"); }
        using (var db = Open(database.ConnectionString)) Works(db);
    }

    // ---- Through .NET

    private static DnpDbCommand Procedure(DnpDbConnection db, string name, params DnpDbParameter[] parameters)
    {
        var c = db.CreateCommand();
        (c.CommandText, c.CommandType) = (name, CommandType.StoredProcedure);
        foreach (var p in parameters) c.Parameters.Add(p);
        return c;
    }

    private static DnpDbParameter Out(string name, ParameterDirection how = ParameterDirection.Output, object? value = null) => new(name, value) { Direction = how };

    [TestMethod]
    public async Task AStoredProcedure_GivesResultsAndValues()
    {
        using var db = Open(Memory);
        db.Execute(Work);
        foreach (var later in new[] { false, true })
        {
            db.Execute("TRUNCATE TABLE item; TRUNCATE TABLE log");
            // They go by their names, whatever their order
            var (id, total) = (Out("@ID"), Out("total", ParameterDirection.InputOutput, 7));
            using var c = Procedure(db, "add_item", id, new("price", 2.5m), new("@name", "pen"), total);
            using (var r = later ? await c.ExecuteReaderAsync() : c.ExecuteReader())
            {
                Assert.IsTrue(later ? await r.ReadAsync() : r.Read());
                Assert.AreEqual("1 pen12 2.50", FormattableString.Invariant($"{r["id"]} {r["name"]} {r["price"]}"));
                Assert.IsFalse(r.Read());
                Assert.IsTrue(later ? await r.NextResultAsync() : r.NextResult());
                Assert.IsTrue(r.Read());
                Assert.AreEqual(1L, r.GetValue(0));
                Assert.IsFalse(later ? await r.NextResultAsync() : r.NextResult());
            }
            Assert.AreEqual("1 8", $"{id.Value} {total.Value}");
        }
        using (var c = Procedure(db, "add_item", new DnpDbParameter("name", "x"))) Assert.AreEqual(1318, Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery()).Number);
        using (var c = Procedure(db, "missing")) Assert.AreEqual(1305, Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery()).Number);
        using (var c = Procedure(db, "add_item(1); DROP TABLE item")) Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery());
    }

    [TestMethod]
    public async Task AFunction_GivesAReturnValue()
    {
        using var db = Open(Memory);
        db.Execute(Work);
        var tax = Out("", ParameterDirection.ReturnValue);
        using (var c = Procedure(db, "tax", tax, new("x", 100m))) c.ExecuteNonQuery();
        Assert.AreEqual(19m, tax.Value);
        tax = Out("@result", ParameterDirection.ReturnValue);
        using (var c = Procedure(db, "`main`.`tax`".Replace("main", Run(db, "SELECT DATABASE()")), new("x", 200m), tax)) await c.ExecuteNonQueryAsync();
        Assert.AreEqual(38m, tax.Value);
    }

    [TestMethod]
    public void Parameters_TakeWhatCallGives()
    {
        using var db = Open(Memory);
        db.Execute(Work);
        using var c = db.CreateCommand();
        c.CommandText = "CALL add_item(@n, 1, @t, @i); SELECT @i + 1";
        c.Parameters.Add(new("n", "ink"));
        c.Parameters.Add(Out("t", ParameterDirection.InputOutput, 1));
        // @i is a variable of the session, for lack of a parameter
        using (var r = c.ExecuteReader())
        {
            Assert.IsTrue(r.NextResult() && r.NextResult() && r.Read());
            Assert.AreEqual("2", r.GetValue(0).ToString());
        }
        Assert.AreEqual("2", c.Parameters["t"].Value!.ToString());
        Assert.AreEqual("1", Run(db, "SELECT @i"));
    }

    [TestMethod]
    public void AnError_ComesAfterTheRows()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (id INT PRIMARY KEY)");
        db.Execute("CREATE PROCEDURE p() BEGIN INSERT INTO t VALUES (1); SELECT id FROM t; SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'no more', MYSQL_ERRNO = 5000; END");
        using (var c = Procedure(db, "p"))
        using (var r = c.ExecuteReader())
        {
            Assert.IsTrue(r.Read());
            Assert.AreEqual(1, r.GetInt32(0));
            Assert.IsFalse(r.Read());
            var ex = Assert.ThrowsExactly<DnpDbException>(() => r.NextResult());
            Assert.AreEqual("45000 5000 no more", $"{ex.SqlState} {ex.Number} {ex.Message}");
        }
        // Each statement commits by itself, unless there is a transaction
        Assert.AreEqual("1", Run(db, "SELECT COUNT(*) FROM t"));
        db.Execute("DELETE FROM t");
        using (var tx = db.BeginTransaction())
        {
            using (var c = Procedure(db, "p")) Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery());
            Assert.AreEqual("1", Run(db, "SELECT COUNT(*) FROM t"));
            tx.Rollback();
        }
        Assert.AreEqual("0", Run(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public void AnEndlessLoop_CanBeStopped()
    {
        using var db = Open(Memory);
        db.Execute("CREATE PROCEDURE p() BEGIN DECLARE i INT DEFAULT 0; DECLARE CONTINUE HANDLER FOR SQLEXCEPTION SET i = 0; LOOP SET i = 1; END LOOP; END");
        db.Execute("CREATE FUNCTION f() RETURNS INT BEGIN WHILE TRUE DO BEGIN END; END WHILE; RETURN 1; END");
        foreach (var sql in new[] { "CALL p()", "SELECT f()" })
        {
            using var c = db.CreateCommand();
            (c.CommandText, c.CommandTimeout) = (sql, 1);
            Assert.AreEqual("57014", Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteScalar()).SqlState, sql);
        }
        Assert.AreEqual("1", Run(db, "SELECT 1"));
    }

    [TestMethod]
    public void OthersRead_WhileAProcedureWrites()
    {
        using var database = new DnpDatabase(null, DnpDialect.MySql);
        using var db = Open(database.ConnectionString);
        db.Execute("CREATE TABLE t (id INT AUTO_INCREMENT PRIMARY KEY, v INT); CREATE FUNCTION touch() RETURNS INT BEGIN INSERT INTO t (v) VALUES (1); RETURN 1; END");
        db.Execute("CREATE PROCEDURE p() BEGIN DECLARE i INT DEFAULT 0; WHILE i < 200 DO INSERT INTO t (v) VALUES (i); SELECT touch() INTO @x; SET i = i + 1; END WHILE; END");
        var all = Enumerable.Range(0, 4).Select(_ => Task.Run(() => { using var own = Open(database.ConnectionString); own.Execute("CALL p()"); })).ToArray();
        while (!Task.WaitAll(all, 1)) Run(db, "SELECT COUNT(*) FROM t");
        Assert.AreEqual("1600", Run(db, "SELECT COUNT(*) FROM t"));
    }
}

[TestClass]
public class MySqlRoutinesThroughServerTests : MySqlRoutineTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=MYSQL"); }
