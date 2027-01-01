namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Writes change a version in place when nobody looks at it. These tests look at it.</summary>
[TestClass]
public class VersionTests
{
    private static readonly string[] Dialects = ["ISO", "DB2", "SQLSERVER", "POSTGRESQL", "MYSQL", "ORACLE", "DUCKDB", "FIREBIRD"];
    public static IEnumerable<object[]> All => Dialects.Select(d => new object[] { d });

    private static DnpDbConnection Open(string dialect, string name = ":memory:")
    {
        var db = new DnpDbConnection($"Database={name};Dialect={dialect}");
        db.Open();
        return db;
    }

    private static DnpDbConnection Filled(string dialect, string name = ":memory:", int rows = 200)
    {
        var db = Open(dialect, name);
        db.Execute("CREATE TABLE t (id INTEGER NOT NULL PRIMARY KEY, a INTEGER, b INTEGER NOT NULL UNIQUE, CHECK (a >= 0))");
        using var all = db.BeginTransaction();
        for (var i = 0; i < rows; i++) db.Execute($"INSERT INTO t VALUES ({i}, 0, {i})");
        all.Commit();
        return db;
    }

    private static long Ask(DnpDbConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        return long.Parse(c.ExecuteScalar()!.ToString()!);
    }

    private static List<long> Rest(DnpDbDataReader r)
    {
        var all = new List<long>();
        while (r.Read()) all.Add(System.Convert.ToInt64(r.GetValue(0)));
        return all;
    }

    [TestMethod, DynamicData(nameof(All))]
    public void AnOpenReaderKeepsWhatItSaw(string dialect)
    {
        var name = Guid.NewGuid().ToString("N");
        using var db = Filled(dialect, name);
        using var other = Open(dialect, name);
        using var c = other.CreateCommand();
        c.CommandText = "SELECT a FROM t ORDER BY id";
        using (var r = c.ExecuteReader())
        {
            Assert.IsTrue(r.Read());
            for (var i = 0; i < 200; i++) db.Execute($"UPDATE t SET a = 1 WHERE id = {i}");
            db.Execute("INSERT INTO t VALUES (1000, 1, 1000)");
            var rest = Rest(r);
            Assert.HasCount(199, rest);
            Assert.AreEqual(0, rest.Sum());
        }
        Assert.AreEqual(201, Ask(other, "SELECT SUM(a) FROM t"));
    }

    [TestMethod, DynamicData(nameof(All))]
    public void AReaderInTheTransactionKeepsWhatItSaw(string dialect)
    {
        using var db = Filled(dialect);
        using var t = db.BeginTransaction();
        db.Execute("UPDATE t SET a = 2 WHERE id = 5");
        using var c = db.CreateCommand();
        c.CommandText = "SELECT a FROM t ORDER BY id";
        using (var r = c.ExecuteReader())
        {
            Assert.IsTrue(r.Read());
            for (var i = 0; i < 200; i++) db.Execute($"UPDATE t SET a = 1 WHERE id = {i}");
            Assert.AreEqual(2, Rest(r).Sum());
        }
        Assert.AreEqual(200, Ask(db, "SELECT SUM(a) FROM t"));
        t.Rollback();
        Assert.AreEqual(0, Ask(db, "SELECT SUM(a) FROM t"));
    }

    [TestMethod, DynamicData(nameof(All))]
    public void ARowThatFailsLeavesNothingBehind(string dialect)
    {
        using var db = Filled(dialect);
        foreach (var inTransaction in new[] { false, true })
        {
            // In PostgreSQL and DuckDB, an error ends the transaction
            if (inTransaction && dialect is "POSTGRESQL" or "DUCKDB" && inTransaction) continue;
            using var t = inTransaction ? db.BeginTransaction() : null;
            db.Execute("UPDATE t SET a = a + 1 WHERE id = 1");
            // The primary key is free, and the other key is not
            Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO t VALUES (500, 0, 7)"));
            Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO t VALUES (7, 0, 500)"));
            Assert.ThrowsExactly<DnpDbException>(() => db.Execute("UPDATE t SET b = 8 WHERE id = 7"));
            Assert.ThrowsExactly<DnpDbException>(() => db.Execute("UPDATE t SET a = -1 WHERE id = 7"));
            Assert.AreEqual(200, Ask(db, "SELECT COUNT(*) FROM t"));
            Assert.AreEqual(0, Ask(db, "SELECT COUNT(*) FROM t WHERE b = 500 OR id = 500"));
            Assert.AreEqual(7, Ask(db, "SELECT b FROM t WHERE id = 7"));
            db.Execute("UPDATE t SET a = a + 1 WHERE id = 1");
            t?.Commit();
        }
        Assert.AreEqual(dialect is "POSTGRESQL" or "DUCKDB" ? 2 : 4, Ask(db, "SELECT a FROM t WHERE id = 1"));
        db.Execute("INSERT INTO t VALUES (500, 0, 500)");
        Assert.AreEqual(500, Ask(db, "SELECT id FROM t WHERE b = 500"));
    }

    [TestMethod, DynamicData(nameof(All))]
    public void SavepointsAndRollbacksGoBack(string dialect)
    {
        // DuckDB has no savepoints
        using var db = Filled(dialect);
        using (var t = db.BeginTransaction())
        {
            db.Execute("UPDATE t SET a = 1 WHERE id = 1");
            db.Execute("UPDATE t SET a = 1 WHERE id = 2");
            if (dialect != "DUCKDB")
            {
                t.Save("s");
                for (var i = 1; i < 50; i++) { db.Execute($"UPDATE t SET a = 9 WHERE id = {i}"); db.Execute($"INSERT INTO t VALUES ({i + 300}, 9, {i + 300})"); }
                t.Rollback("s");
                Assert.AreEqual(2, Ask(db, "SELECT SUM(a) FROM t"));
                db.Execute("UPDATE t SET a = 5 WHERE id = 3");
                t.Rollback("s");
            }
            Assert.AreEqual(2, Ask(db, "SELECT SUM(a) FROM t"));
            db.Execute("UPDATE t SET a = 1 WHERE id = 3");
            t.Rollback();
        }
        Assert.AreEqual(0, Ask(db, "SELECT SUM(a) FROM t"));
        Assert.AreEqual(200, Ask(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod, DataRow("POSTGRESQL"), DataRow("FIREBIRD"), DataRow("MYSQL")]
    public void WhatATriggerWroteGoesWithItsStatement(string dialect)
    {
        using var db = Filled(dialect, rows: 5);
        db.Execute("CREATE TABLE log (id INTEGER NOT NULL PRIMARY KEY)");
        // The trigger writes one row, and then the statement fails
        if (dialect == "POSTGRESQL") db.Execute("CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO log VALUES (NEW.id); RETURN NEW; END $$; CREATE TRIGGER g BEFORE INSERT ON t FOR EACH ROW EXECUTE FUNCTION f()");
        else if (dialect == "MYSQL") db.Execute("CREATE TRIGGER g BEFORE INSERT ON t FOR EACH ROW INSERT INTO log VALUES (NEW.id)");
        else db.Execute("CREATE TRIGGER g FOR t BEFORE INSERT AS BEGIN INSERT INTO log VALUES (NEW.id); END");
        db.Execute("INSERT INTO t VALUES (10, 0, 10)");
        Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO t VALUES (11, 0, 3)"));
        Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO t VALUES (12, -1, 12)"));
        Assert.AreEqual(1, Ask(db, "SELECT COUNT(*) FROM log"));
        db.Execute("INSERT INTO t VALUES (11, 0, 11)");
        Assert.AreEqual(2, Ask(db, "SELECT COUNT(*) FROM log"));
        Assert.AreEqual(7, Ask(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public void ACopyOfADatabaseStaysApart()
    {
        using var first = new DnpDatabase();
        using var a = new DnpDbConnection(first.ConnectionString);
        a.Open();
        a.Execute("CREATE TABLE t (id INTEGER PRIMARY KEY, a INTEGER); INSERT INTO t VALUES (1, 1)");
        a.Execute("UPDATE t SET a = 2 WHERE id = 1");
        using var second = first.Clone();
        using var b = new DnpDbConnection(second.ConnectionString);
        b.Open();
        a.Execute("UPDATE t SET a = 3 WHERE id = 1");
        Assert.AreEqual(2, Ask(b, "SELECT a FROM t"));
        b.Execute("UPDATE t SET a = 4 WHERE id = 1");
        b.Execute("UPDATE t SET a = 5 WHERE id = 1");
        Assert.AreEqual(3, Ask(a, "SELECT a FROM t"));
    }

    // Each row moves by one at a time, in order, so that in any version the values fall by at most one from row to row
    [TestMethod, DataRow("ISO"), DataRow("SQLSERVER"), DataRow("POSTGRESQL")]
    public void ReadersSeeOneVersionWhileOthersWrite(string dialect)
    {
        var name = Guid.NewGuid().ToString("N");
        using var keep = Filled(dialect, name, 300);
        using var stop = new CancellationTokenSource();
        long writes = 0;
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
        {
            using var db = Open(dialect, name);
            using var c = db.CreateCommand();
            c.CommandText = "SELECT a FROM t ORDER BY id";
            for (var n = 0; n < 300; n++)
            {
                using var r = c.ExecuteReader();
                var all = Rest(r);
                Assert.HasCount(300, all);
                for (var i = 1; i < all.Count; i++) Assert.IsTrue(all[i] <= all[i - 1], "The rows are from different versions.");
                Assert.IsTrue(all[0] - all[^1] <= 1, "The rows are from different versions.");
            }
        }, TaskCreationOptions.LongRunning)).ToArray();
        var writer = Task.Factory.StartNew(() =>
        {
            using var db = Open(dialect, name);
            while (!stop.IsCancellationRequested) for (var i = 0; i < 300; i++) { db.Execute($"UPDATE t SET a = a + 1 WHERE id = {i}"); writes++; }
        }, TaskCreationOptions.LongRunning);
        try { Task.WaitAll(readers); }
        finally { stop.Cancel(); }
        writer.Wait();
        Assert.IsGreaterThan(0, writes);
        Assert.AreEqual(writes, Ask(keep, "SELECT SUM(a) FROM t"));
    }
}
