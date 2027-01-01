using System.Data;
using System.Numerics;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>What programs see of Firebird through .NET. The scripts in Sql/firebird test its SQL.</summary>
[TestClass]
public class FirebirdTests
{
    protected virtual string Memory => "Database=:memory:;Dialect=FIREBIRD";

    private DnpDbConnection Open()
    {
        var db = new DnpDbConnection(Memory);
        db.Open();
        return db;
    }

    private static object? Scalar(DnpDbConnection db, string sql, params (string Name, object? Value)[] parameters)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (name, value) in parameters) c.Parameters.AddWithValue(name, value);
        return c.ExecuteScalar();
    }

    [TestMethod]
    public void ValuesAreThoseOfTheProvider()
    {
        using var db = Open();
        Assert.AreEqual(1, Scalar(db, "SELECT 1 FROM RDB$DATABASE"));
        Assert.AreEqual(2L, Scalar(db, "SELECT 1 + 1 FROM RDB$DATABASE"));
        Assert.AreEqual(1.5m, Scalar(db, "SELECT CAST(1.5 AS NUMERIC(9, 2)) FROM RDB$DATABASE"));
        Assert.AreEqual(new BigInteger(7), Scalar(db, "SELECT CAST(7 AS INT128) FROM RDB$DATABASE"));
        Assert.AreEqual(new DateTime(2024, 2, 29), Scalar(db, "SELECT DATE '2024-02-29' FROM RDB$DATABASE"));
        Assert.AreEqual(new TimeSpan(13, 14, 15), Scalar(db, "SELECT TIME '13:14:15' FROM RDB$DATABASE"));
        Assert.AreEqual("ab   ", Scalar(db, "SELECT CAST('ab' AS CHAR(5)) FROM RDB$DATABASE"));
    }

    [TestMethod]
    public void ParametersGoWithEveryType()
    {
        using var db = Open();
        Scalar(db, "CREATE TABLE t (id CHAR(16) CHARACTER SET OCTETS PRIMARY KEY, n NUMERIC(9, 2), d DATE, tm TIME, ts TIMESTAMP, b BOOLEAN, s VARCHAR(10), x BLOB)");
        var (id, now) = (Guid.NewGuid(), new DateTime(2024, 2, 29, 1, 2, 3).AddTicks(4_567_891));
        Scalar(db, "INSERT INTO t VALUES (@id, @n, @d, @tm, @ts, @b, @s, @x)", ("id", id), ("n", 1.255m), ("d", now), ("tm", new TimeSpan(1, 2, 3)), ("ts", now), ("b", true), ("s", "ä"), ("x", new byte[] { 1, 2 }));
        using var c = db.CreateCommand();
        c.CommandText = "SELECT * FROM t WHERE id = @id AND s = @s";
        c.Parameters.AddWithValue("@id", id);
        c.Parameters.AddWithValue("s", "ä");
        using var r = c.ExecuteReader();
        Assert.IsTrue(r.Read());
        Assert.AreEqual(typeof(Guid), r.GetFieldType(0));
        Assert.AreEqual(id, r.GetValue(0));
        Assert.AreEqual(id, r.GetGuid(0));
        Assert.AreEqual(1.26m, r.GetDecimal(1));
        Assert.AreEqual(new DateTime(2024, 2, 29), r.GetValue(2));
        Assert.AreEqual(new TimeSpan(1, 2, 3), r.GetValue(3));
        // Firebird keeps four decimals
        Assert.AreEqual(new DateTime(2024, 2, 29, 1, 2, 3).AddTicks(4_567_000), r.GetValue(4));
        Assert.AreEqual(true, r.GetValue(5));
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, (byte[])r.GetValue(7));
        Assert.AreEqual("CHAR,NUMERIC,DATE,TIME,TIMESTAMP,BOOLEAN,VARCHAR,BLOB", string.Join(',', Enumerable.Range(0, 8).Select(r.GetDataTypeName)));
    }

    [TestMethod]
    public void QuestionMarksAreParametersInOrder()
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT ? - ? FROM RDB$DATABASE";
        c.Parameters.Add(new DnpDbParameter { Value = 5 });
        c.Parameters.Add(new DnpDbParameter { Value = 3 });
        Assert.AreEqual(2L, c.ExecuteScalar());
    }

    [TestMethod]
    public void TransactionsRollBack()
    {
        using var db = Open();
        Scalar(db, "CREATE TABLE t (id INTEGER PRIMARY KEY)");
        using (var tx = db.BeginTransaction(IsolationLevel.Snapshot))
        {
            Scalar(db, "INSERT INTO t VALUES (1)");
            // An error takes back only its statement
            var ex = Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "INSERT INTO t VALUES (1)"));
            Assert.AreEqual("23000", ex.SqlState);
            Assert.AreEqual(335544665, ex.Number);
            Assert.AreEqual(1L, Scalar(db, "SELECT COUNT(*) FROM t"));
            tx.Rollback();
        }
        Assert.AreEqual(0L, Scalar(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public void ChangesReturnRowsAndTakeParameters()
    {
        using var db = Open();
        Scalar(db, "CREATE TABLE t (id INTEGER PRIMARY KEY, v VARCHAR(10))");
        Assert.AreEqual(1, Scalar(db, "INSERT INTO t VALUES (@id, @v) RETURNING id", ("id", 1), ("v", "a")));
        Assert.AreEqual("a", Scalar(db, "UPDATE OR INSERT INTO t (id, v) VALUES (@id, @v) RETURNING OLD.v", ("id", 1), ("v", "b")));
        Assert.AreEqual("c", Scalar(db, "UPDATE OR INSERT INTO t (id, v) VALUES (@id, @v) MATCHING (id) RETURNING v", ("id", 2), ("v", "c")));
        Assert.AreEqual(2, Scalar(db, "SELECT FIRST (@n) SKIP (@s) id FROM t ORDER BY id", ("n", 1), ("s", 1)));
        Assert.AreEqual(2, Scalar(db, "SELECT id FROM t ORDER BY id ROWS @a TO @b", ("a", 2), ("b", 2)));
        using var c = db.CreateCommand();
        c.CommandText = "DELETE FROM t ORDER BY id ROWS 1";
        Assert.AreEqual(1, c.ExecuteNonQuery());
        Assert.AreEqual(1L, Scalar(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public void VariablesEndWithTheirTransactionOrSession()
    {
        using var db = Open();
        const string read = "SELECT RDB$GET_CONTEXT('USER_TRANSACTION', 'a') FROM RDB$DATABASE", kept = "SELECT RDB$GET_CONTEXT('USER_SESSION', 'a') FROM RDB$DATABASE";
        using (var tx = db.BeginTransaction())
        {
            Assert.AreEqual(0, In("SELECT RDB$SET_CONTEXT('USER_TRANSACTION', 'a', 'x') FROM RDB$DATABASE"));
            Assert.AreEqual(0, In("SELECT RDB$SET_CONTEXT('USER_SESSION', 'a', 'y') FROM RDB$DATABASE"));
            Assert.AreEqual("x", In(read));
            tx.Commit();

            object? In(string sql)
            {
                using var c = db.CreateCommand();
                (c.CommandText, c.Transaction) = (sql, tx);
                return c.ExecuteScalar();
            }
        }
        Assert.AreEqual(DBNull.Value, Scalar(db, read));
        Assert.AreEqual("y", Scalar(db, kept));
        using var other = Open();
        Assert.AreEqual(DBNull.Value, Scalar(other, kept));
    }

    [TestMethod]
    public void FilesRememberTheDialect()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dnpdb_{Guid.NewGuid():N}.db");
        try
        {
            using (var db = new DnpDbConnection($"File={file};Dialect=FIREBIRD"))
            {
                db.Open();
                Scalar(db, "CREATE TABLE t (d DECIMAL(9, 3), h INT128, n NUMERIC(18, 2), c CHAR(3), tz TIMESTAMP WITH TIME ZONE)");
                Scalar(db, "INSERT INTO t VALUES (1.5, 2, 3.25, 'a', '2024-02-29 12:00 +02:00')");
            }
            using (var db = new DnpDbConnection($"File={file}"))
            {
                db.Open();
                using var c = db.CreateCommand();
                c.CommandText = "SELECT d, h, n, c, tz FROM t";
                using var r = c.ExecuteReader();
                Assert.IsTrue(r.Read());
                Assert.AreEqual("DECIMAL,INT128,NUMERIC,CHAR,TIMESTAMP WITH TIME ZONE", string.Join(',', Enumerable.Range(0, 5).Select(r.GetDataTypeName)));
                Assert.AreEqual(new BigInteger(2), r.GetValue(1));
                Assert.AreEqual("a  ", r.GetValue(3));
                Assert.AreEqual(new DateTimeOffset(2024, 2, 29, 12, 0, 0, TimeSpan.FromHours(2)), r.GetFieldValue<DateTimeOffset>(4));
            }
        }
        finally { File.Delete(file); }
    }
}

[TestClass]
public class FirebirdThroughServerTests : FirebirdTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=FIREBIRD"); }
