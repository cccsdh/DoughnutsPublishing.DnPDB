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

    [TestMethod]
    public void FilesKeepTheSchema()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dnpdb_{Guid.NewGuid():N}.db");
        // What the catalog says must be the same after reopening
        string[] questions =
        [
            "SELECT TRIM(rf.RDB$RELATION_NAME) || '.' || TRIM(rf.RDB$FIELD_NAME) || ' ' || TRIM(rf.RDB$FIELD_SOURCE) || ' ' || f.RDB$FIELD_TYPE || ' ' || COALESCE(rf.RDB$COLLATION_ID, '-') || ' ' || COALESCE(rf.RDB$DESCRIPTION, '-') || ' ' || COALESCE(f.RDB$COMPUTED_SOURCE, '-') || COALESCE(rf.RDB$DEFAULT_SOURCE, '-') FROM RDB$RELATION_FIELDS rf JOIN RDB$FIELDS f ON f.RDB$FIELD_NAME = rf.RDB$FIELD_SOURCE WHERE rf.RDB$SYSTEM_FLAG = 0 ORDER BY 1",
            "SELECT TRIM(RDB$FIELD_NAME) || COALESCE(RDB$VALIDATION_SOURCE, '-') || COALESCE(RDB$DEFAULT_SOURCE, '-') || COALESCE(RDB$NULL_FLAG, '-') || RDB$CHARACTER_SET_ID || RDB$COLLATION_ID FROM RDB$FIELDS WHERE RDB$FIELD_NAME STARTING WITH 'D_' ORDER BY 1",
            "SELECT TRIM(RDB$RELATION_NAME) || ' ' || RDB$RELATION_ID || ' ' || RDB$RELATION_TYPE || ' ' || COALESCE(RDB$VIEW_SOURCE, '-') FROM RDB$RELATIONS WHERE RDB$SYSTEM_FLAG = 0 ORDER BY 1",
            "SELECT TRIM(RDB$INDEX_NAME) || ' ' || RDB$INDEX_INACTIVE || ' ' || COALESCE(RDB$INDEX_TYPE, '-') || COALESCE(RDB$EXPRESSION_SOURCE, '-') || COALESCE(RDB$CONDITION_SOURCE, '-') FROM RDB$INDICES WHERE RDB$SYSTEM_FLAG = 0 ORDER BY 1",
            "SELECT TRIM(RDB$EXCEPTION_NAME) || ' ' || RDB$MESSAGE FROM RDB$EXCEPTIONS ORDER BY 1",
            "SELECT TRIM(RDB$GENERATOR_NAME) || ' ' || RDB$INITIAL_VALUE || ' ' || RDB$GENERATOR_INCREMENT FROM RDB$GENERATORS WHERE RDB$SYSTEM_FLAG = 0 ORDER BY 1",
        ];
        try
        {
            List<string> before;
            using (var db = new DnpDbConnection($"File={file};Dialect=FIREBIRD"))
            {
                db.Open();
                foreach (var sql in new[]
                {
                    "CREATE DOMAIN d_ci AS VARCHAR(10) CHARACTER SET UTF8 DEFAULT 'x' NOT NULL CHECK (VALUE <> '') COLLATE UNICODE_CI",
                    "CREATE SEQUENCE sq START WITH 10 INCREMENT BY 5", "CREATE EXCEPTION e_bad 'bad @1'",
                    "CREATE TABLE p (id INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, c d_ci, n INTEGER DEFAULT 3, twice COMPUTED BY (n * 2), l VARCHAR(5) CHARACTER SET WIN1252)",
                    "CREATE GLOBAL TEMPORARY TABLE g (id INTEGER) ON COMMIT PRESERVE ROWS", "CREATE GLOBAL TEMPORARY TABLE gd (id INTEGER)",
                    "CREATE DESCENDING INDEX ix_n ON p (n)", "CREATE UNIQUE INDEX ix_u ON p COMPUTED BY (UPPER(l))", "ALTER INDEX ix_u INACTIVE", "CREATE INDEX ix_p ON p (n) WHERE n > 1",
                    "CREATE VIEW v (k, c) AS SELECT id, c FROM p WHERE id < 100 WITH CHECK OPTION", "COMMENT ON COLUMN p.c IS 'a code'", "INSERT INTO p (c) VALUES ('Abc')", "SELECT NEXT VALUE FOR sq FROM RDB$DATABASE",
                }) Scalar(db, sql);
                before = Answers(db);
            }
            using (var db = new DnpDbConnection($"File={file}"))
            {
                db.Open();
                CollectionAssert.AreEqual(before, Answers(db));
                Assert.AreEqual(1, Scalar(db, "SELECT k FROM v WHERE c = 'aBC'"));
                Assert.AreEqual(335544347, Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "INSERT INTO p (c) VALUES ('')")).Number);
                Assert.AreEqual(335544558, Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "INSERT INTO v VALUES (200, 'q')")).Number);
                Assert.AreEqual(15L, Scalar(db, "SELECT NEXT VALUE FOR sq FROM RDB$DATABASE"));
                // Switched off, the unique index allows both
                Scalar(db, "INSERT INTO p (c, l) VALUES ('a', 'q')");
                Scalar(db, "INSERT INTO p (c, l) VALUES ('a', 'Q')");
                Assert.AreEqual(335544349, Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "ALTER INDEX ix_u ACTIVE")).Number);
            }

            List<string> Answers(DnpDbConnection db)
            {
                var all = new List<string>();
                foreach (var sql in questions)
                {
                    using var c = db.CreateCommand();
                    c.CommandText = sql;
                    using var r = c.ExecuteReader();
                    var rows = all.Count;
                    while (r.Read()) all.Add(r.GetString(0));
                    Assert.AreNotEqual(rows, all.Count, sql);
                }
                return all;
            }
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void ProceduresAreCalledByTheirName()
    {
        using var db = Open();
        Scalar(db, "CREATE PROCEDURE p (a INTEGER, b VARCHAR(10) = 'x') RETURNS (s INTEGER, t VARCHAR(20)) AS BEGIN s = a * 2; t = b || a; END");
        using var c = db.CreateCommand();
        (c.CommandText, c.CommandType) = ("p", CommandType.StoredProcedure);
        c.Parameters.Add(new DnpDbParameter("a", 4));
        var s = new DnpDbParameter("s", DbType.Int32) { Direction = ParameterDirection.Output };
        var t = new DnpDbParameter("t", DbType.String) { Direction = ParameterDirection.Output };
        c.Parameters.Add(s);
        c.Parameters.Add(t);
        c.ExecuteNonQuery();
        Assert.AreEqual(8, s.Value);
        Assert.AreEqual("x4", t.Value);
        c.Parameters.Insert(1, new DnpDbParameter("b", "y"));
        Assert.AreEqual(8, c.ExecuteScalar());
        Assert.AreEqual("y4", t.Value);
    }

    [TestMethod]
    public void SetTermSeparatesStatements()
    {
        using var db = Open();
        Scalar(db, "CREATE TABLE t (id INTEGER); SET TERM ^ ; CREATE PROCEDURE p AS DECLARE i INTEGER = 0; BEGIN WHILE (i < 3) DO BEGIN i = i + 1; INSERT INTO t VALUES (:i); END END^ EXECUTE PROCEDURE p^ SET TERM ; ^ INSERT INTO t VALUES (9);");
        Assert.AreEqual(4L, Scalar(db, "SELECT COUNT(*) FROM t"));
        // Without it, a block still is one statement
        Scalar(db, "EXECUTE BLOCK AS BEGIN DELETE FROM t WHERE id = 1; DELETE FROM t WHERE id = 2; END; INSERT INTO t VALUES (10)");
        Assert.AreEqual(3L, Scalar(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public void BlocksTakeParametersAndSayWhereTheyFail()
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "EXECUTE BLOCK (a INTEGER = @a, b INTEGER = @b) RETURNS (r INTEGER) AS\nBEGIN\n  r = a / b;\n  SUSPEND;\nEND";
        c.Parameters.Add(new DnpDbParameter("a", 12));
        c.Parameters.Add(new DnpDbParameter("b", 4));
        Assert.AreEqual(3, c.ExecuteScalar());
        c.Parameters[1].Value = 0;
        var ex = Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteScalar());
        Assert.AreEqual(335544321, ex.Number);
        StringAssert.Contains(ex.Message, "At block line: 3, col: 3");
    }

    [TestMethod]
    public void OnlyReadingNeedsNoRightToWrite()
    {
        using var db = Open();
        Scalar(db, "CREATE TABLE t (id INTEGER)");
        Scalar(db, "CREATE FUNCTION f RETURNS INTEGER AS BEGIN INSERT INTO t VALUES (1); RETURN ROW_COUNT; END");
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SET TRANSACTION READ ONLY";
            c.ExecuteNonQuery();
        }
        Assert.AreEqual(5, Scalar(db, "EXECUTE BLOCK RETURNS (r INTEGER) AS BEGIN SELECT COUNT(*) + 5 FROM t INTO r; SUSPEND; END"));
        Assert.AreEqual(335544361, Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "SELECT f() FROM RDB$DATABASE")).Number);
        Scalar(db, "ROLLBACK");
        Assert.AreEqual(1, Scalar(db, "SELECT f() FROM RDB$DATABASE"));
        Assert.AreEqual(1L, Scalar(db, "SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public void FilesKeepPrograms()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dnpdb-{Guid.NewGuid():N}.db");
        try
        {
            using (var db = new DnpDbConnection($"File={file};Dialect=FIREBIRD"))
            {
                db.Open();
                Scalar(db, "CREATE FUNCTION twice (n INTEGER) RETURNS INTEGER AS BEGIN RETURN n * 2; END");
                Scalar(db, "CREATE PROCEDURE upto (n INTEGER) RETURNS (i INTEGER) AS BEGIN i = 0; WHILE (i < n) DO BEGIN i = i + 1; SUSPEND; END END");
                Scalar(db, "CREATE VIEW v AS SELECT twice(i) AS t FROM upto(4)");
            }
            using (var db = new DnpDbConnection($"File={file}"))
            {
                db.Open();
                Assert.AreEqual(20L, Scalar(db, "SELECT SUM(t) FROM v"));
                Assert.AreEqual(335544351, Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "DROP FUNCTION twice")).Number);
            }
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void TriggersFireForConnectionsAndTransactions()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dnpdb-{Guid.NewGuid():N}.db");
        try
        {
            using (var db = new DnpDbConnection($"File={file};Dialect=FIREBIRD"))
            {
                db.Open();
                Scalar(db, "CREATE TABLE log (msg VARCHAR(50))");
                Scalar(db, "CREATE EXCEPTION e_no 'not now'");
                Scalar(db, "CREATE TRIGGER tr_in ON CONNECT AS BEGIN INSERT INTO log VALUES ('in'); END");
                Scalar(db, "CREATE TRIGGER tr_out ON DISCONNECT AS BEGIN INSERT INTO log VALUES ('out'); END");
            }
            using (var db = new DnpDbConnection($"File={file}"))
            {
                db.Open();
                Assert.AreEqual("out,in", Scalar(db, "SELECT LIST(msg) FROM log"));
                Scalar(db, "CREATE TRIGGER tr_start ON TRANSACTION START AS BEGIN INSERT INTO log VALUES ('start'); END");
                Scalar(db, "CREATE TRIGGER tr_end ON TRANSACTION COMMIT AS BEGIN IF (EXISTS (SELECT 1 FROM log WHERE msg = 'bad')) THEN EXCEPTION e_no; END");
                Scalar(db, "DELETE FROM log");
                using (var tx = db.BeginTransaction())
                {
                    using var c = db.CreateCommand();
                    (c.Transaction, c.CommandText) = (tx, "SELECT COUNT(*) FROM log");
                    Assert.AreEqual(1L, c.ExecuteScalar());
                    c.CommandText = "INSERT INTO log VALUES ('bad')";
                    c.ExecuteNonQuery();
                    StringAssert.Contains(Assert.ThrowsExactly<DnpDbException>(tx.Commit).Message, "not now");
                    tx.Rollback();
                }
                Scalar(db, "DROP TRIGGER tr_start");
                Scalar(db, "DROP TRIGGER tr_out");
                Scalar(db, "ALTER TRIGGER tr_in AS BEGIN EXCEPTION e_no; END");
            }
            using (var db = new DnpDbConnection($"File={file}"))
            {
                StringAssert.Contains(Assert.ThrowsExactly<DnpDbException>(db.Open).Message, "not now");
                Assert.AreEqual(ConnectionState.Closed, db.State);
            }
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void TheExampleInTheDocumentationWorks()
    {
        using var db = new DnpDbConnection("Database=:memory:;Dialect=FIREBIRD");
        db.Open();
        var folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "docs"))) folder = Path.GetDirectoryName(folder)!;
        var text = File.ReadAllText(Path.Combine(folder, "docs", "dialects.md"));
        var from = text.IndexOf("CREATE DOMAIN", text.IndexOf("## Firebird", StringComparison.Ordinal), StringComparison.Ordinal);
        db.Execute(text[from..text.IndexOf("\"\"\")", from, StringComparison.Ordinal)]);
        Assert.AreEqual("A1", Scalar(db, "SELECT code FROM p_open(5) WHERE id = 1"));
        Assert.AreEqual(10L, Scalar(db, "SELECT total FROM orders WHERE due > CURRENT_DATE"));
    }

    [TestMethod]
    public void FilesKeepTriggersAndPackages()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dnpdb-{Guid.NewGuid():N}.db");
        string[] questions =
        [
            "SELECT LIST(TRIM(RDB$TRIGGER_NAME) || RDB$TRIGGER_TYPE || '.' || RDB$TRIGGER_SEQUENCE || RDB$TRIGGER_INACTIVE) FROM RDB$TRIGGERS WHERE RDB$SYSTEM_FLAG = 0", "SELECT RDB$PACKAGE_BODY_SOURCE FROM RDB$PACKAGES",
            "SELECT LIST(TRIM(RDB$PARAMETER_NAME)) FROM RDB$PROCEDURE_PARAMETERS", "SELECT RDB$DESCRIPTION FROM RDB$TRIGGERS WHERE RDB$TRIGGER_NAME = 'T_BI'", "SELECT k.f(20) FROM RDB$DATABASE"
        ];
        try
        {
            object?[] before;
            using (var db = new DnpDbConnection($"File={file};Dialect=FIREBIRD"))
            {
                db.Open();
                foreach (var sql in new[]
                {
                    "CREATE TABLE t (id INTEGER, v VARCHAR(10))", "CREATE TRIGGER t_bi FOR t BEFORE INSERT OR UPDATE POSITION 4 AS BEGIN NEW.v = UPPER(NEW.v); END", "CREATE TRIGGER t_ad FOR t INACTIVE AFTER DELETE AS BEGIN DELETE FROM t; END",
                    "COMMENT ON TRIGGER t_bi IS 'in capitals'", "CREATE PACKAGE k AS BEGIN FUNCTION f (n INTEGER) RETURNS INTEGER; PROCEDURE p (a INTEGER) RETURNS (b INTEGER); END",
                    "CREATE PACKAGE BODY k AS BEGIN FUNCTION f (n INTEGER) RETURNS INTEGER AS BEGIN RETURN n + 1; END PROCEDURE p (a INTEGER) RETURNS (b INTEGER) AS BEGIN b = f(a); SUSPEND; END END"
                }) Scalar(db, sql);
                before = Array.ConvertAll(questions, q => Scalar(db, q));
            }
            using (var db = new DnpDbConnection($"File={file}"))
            {
                db.Open();
                CollectionAssert.AreEqual(before, Array.ConvertAll(questions, q => Scalar(db, q)));
                Scalar(db, "INSERT INTO t VALUES (1, 'abc')");
                Scalar(db, "INSERT INTO t VALUES (2, 'def')");
                Scalar(db, "DELETE FROM t WHERE id = 1");
                Assert.AreEqual("DEF", Scalar(db, "SELECT v FROM t"));
                Assert.AreEqual(8, Scalar(db, "SELECT b FROM k.p(7)"));
            }
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void TemporaryTablesBelongToTheirConnection()
    {
        using var db = Open();
        Scalar(db, "CREATE GLOBAL TEMPORARY TABLE g (id INTEGER) ON COMMIT PRESERVE ROWS");
        Scalar(db, "CREATE GLOBAL TEMPORARY TABLE gd (id INTEGER)");
        Scalar(db, "INSERT INTO g VALUES (1)");
        Assert.AreEqual(1L, Scalar(db, "SELECT COUNT(*) FROM g"));
        using (var tx = db.BeginTransaction())
        {
            Scalar(db, "INSERT INTO gd VALUES (1)");
            Assert.AreEqual(1L, Scalar(db, "SELECT COUNT(*) FROM gd"));
            tx.Commit();
        }
        Assert.AreEqual(0L, Scalar(db, "SELECT COUNT(*) FROM gd"));
    }
}

[TestClass]
public class FirebirdThroughServerTests : FirebirdTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=FIREBIRD"); }
