using System.Data;
using System.Data.Common;
using System.Diagnostics;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Batches and procedures of the SQL Server dialect through ADO.NET.</summary>
[TestClass]
public class ProcedureTests
{
    protected virtual string Through(string text) => text;

    private DnpDbConnection Open(string sql = "")
    {
        var c = new DnpDbConnection(Through("Database=:memory:;Dialect=SQLSERVER"));
        c.Open();
        if (sql.Length > 0) c.Execute(sql);
        return c;
    }

    private static DnpDbCommand Command(DnpDbConnection db, string sql, params (string Name, object? Value, ParameterDirection Direction)[] parameters)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (name, value, direction) in parameters) c.Parameters.Add(new DnpDbParameter(name, value) { Direction = direction });
        return c;
    }

    private static DnpDbCommand Procedure(DnpDbConnection db, string name, params (string Name, object? Value, ParameterDirection Direction)[] parameters)
    {
        var c = Command(db, name, parameters);
        c.CommandType = CommandType.StoredProcedure;
        return c;
    }

    // Results are separated by a line with -
    private static async Task<string> All(DbCommand c, bool sync)
    {
        var lines = new List<string>();
        await using var r = sync ? c.ExecuteReader() : await c.ExecuteReaderAsync();
        do
        {
            if (lines.Count > 0) lines.Add("-");
            while (sync ? r.Read() : await r.ReadAsync()) lines.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => SqlScriptTests.Text((DnpDbDataReader)r, i))));
        }
        while (sync ? r.NextResult() : await r.NextResultAsync());
        return string.Join("\n", lines);
    }

    private const string Sum = "CREATE TABLE T(Id INT IDENTITY PRIMARY KEY, S VARCHAR(10));\nGO\nCREATE PROCEDURE [Add Two] @a INT, @b INT = 10, @sum INT OUTPUT, @s VARCHAR(20) = 'x' OUTPUT AS SELECT @a AS A; SELECT @b AS B, 'y' AS Y; SET @sum = @a + @b; SET @s = @s + 'abc'; RETURN 7";

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task AProcedure_GivesRowsAndParameters(bool sync)
    {
        await using var db = Open(Sum);
        using var c = Procedure(db, "dbo.[Add Two]", ("@a", 1, ParameterDirection.Input), ("sum", null, ParameterDirection.Output), ("@s", "in", ParameterDirection.InputOutput), ("@result", null, ParameterDirection.ReturnValue));
        c.Parameters["@sum"].DbType = DbType.Int32;
        c.Parameters["@s"].Size = 4;
        Assert.AreEqual("1\n-\n10 | y", await All(c, sync));
        Assert.AreEqual(11, c.Parameters["@sum"].Value);
        Assert.AreEqual("inab", c.Parameters["@s"].Value);
        Assert.AreEqual(7, c.Parameters["@result"].Value);
        // null leaves an argument out, and DBNull is NULL
        c.Parameters.AddWithValue("@b", null);
        c.Parameters["@a"].Value = 5;
        if (sync) c.ExecuteNonQuery(); else await c.ExecuteNonQueryAsync();
        Assert.AreEqual(15, c.Parameters["@sum"].Value);
        c.Parameters["@b"].Value = DBNull.Value;
        Assert.AreEqual(5, sync ? c.ExecuteScalar() : await c.ExecuteScalarAsync());
        Assert.AreEqual(DBNull.Value, c.Parameters["@sum"].Value);
        c.Parameters.RemoveAt("@a");
        var ex = Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery());
        Assert.AreEqual(201, ex.Number);
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task ABatch_SetsParameters(bool sync)
    {
        await using var db = Open("CREATE TABLE T(Id INT IDENTITY PRIMARY KEY, S VARCHAR(10))");
        using var c = Command(db, "INSERT INTO T(S) VALUES (@s); SET @id = SCOPE_IDENTITY(); SELECT @n = COUNT(*) FROM T; DECLARE @own INT = @id * 2; SELECT @own, @n; SET @s = 'not back'",
            ("s", "a", ParameterDirection.Input), ("id", null, ParameterDirection.Output), ("n", null, ParameterDirection.Output));
        c.Parameters["id"].DbType = DbType.Int32;
        Assert.AreEqual("2 | 1", await All(c, sync));
        Assert.AreEqual(1, c.Parameters["id"].Value);
        Assert.AreEqual(1, c.Parameters["n"].Value);
        Assert.AreEqual("a", c.Parameters["s"].Value);
        Assert.AreEqual("4 | 2", await All(c, sync));
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public async Task Rows_ComeBeforeTheError(bool sync)
    {
        await using var db = Open("CREATE TABLE T(Id INT PRIMARY KEY)");
        foreach (var start in new[] { "", "DECLARE @x INT; " })
        {
            using var c = Command(db, start + "SELECT 1; INSERT INTO T VALUES (1); INSERT INTO T VALUES (1); INSERT INTO T VALUES (2); SELECT 2");
            await using (var r = sync ? c.ExecuteReader() : await c.ExecuteReaderAsync())
            {
                Assert.IsTrue(r.Read());
                Assert.AreEqual(1, r.GetInt32(0));
                Assert.IsFalse(r.Read());
                var ex = await Assert.ThrowsExactlyAsync<DnpDbException>(async () => { while (sync ? r.NextResult() : await r.NextResultAsync()) { } });
                Assert.AreEqual((2627, "23505"), (ex.Number, ex.SqlState));
            }
            // The statement after the error ran
            Assert.AreEqual("1\n2", SqlScriptTests.Run(db, "SELECT Id FROM T ORDER BY Id"));
            db.Execute("DELETE FROM T");
        }
        Assert.AreEqual(51234, Assert.ThrowsExactly<DnpDbException>(() => db.Execute("THROW 51234, 'mine', 1")).Number);
        Assert.AreEqual("mine 5", Assert.ThrowsExactly<DnpDbException>(() => db.Execute("RAISERROR('mine %d', 16, 1, 5)")).Message);
    }

    [TestMethod]
    public void Print_IsAnEvent()
    {
        using var db = Open();
        var said = new List<string>();
        db.InfoMessage += (_, e) => said.Add(e.Message);
        using var c = Command(db, "PRINT 'one'; SELECT 1; PRINT CONCAT('t', 'wo'); RAISERROR('three %s', 0, 1, 'x') WITH NOWAIT; SELECT 2");
        using var r = c.ExecuteReader();
        Assert.AreEqual("one", string.Join(",", said));
        Assert.IsTrue(r.NextResult());
        Assert.AreEqual("one,two,three x", string.Join(",", said));
    }

    [TestMethod]
    public void RowsAffected_AddUp()
    {
        using var db = Open("CREATE TABLE T(Id INT)");
        Assert.AreEqual(3, db.Execute("DECLARE @i INT = 1; INSERT INTO T VALUES (@i), (2); UPDATE T SET Id = 5 WHERE Id = 1"));
        Assert.AreEqual(-1, db.Execute("SET NOCOUNT ON; INSERT INTO T VALUES (1)"));
        Assert.AreEqual(-1, db.Execute("INSERT INTO T VALUES (1)"));
        db.Execute("SET NOCOUNT OFF");
        Assert.AreEqual(1, db.Execute("INSERT INTO T VALUES (1)"));
        // GO with a number repeats
        Assert.AreEqual(3, db.Execute("DELETE FROM T WHERE Id = 77\nGO\nINSERT INTO T VALUES (9)\nGO 3\n"));
        Assert.AreEqual("3", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T WHERE Id = 9"));
    }

    [TestMethod]
    public void ManyRows_AndAReaderThatStopsEarly()
    {
        using var db = Open("CREATE TABLE T(Id INT)");
        const string sql = "DECLARE @n INT = 30000; SELECT value, REPLICATE('x', 50) FROM GENERATE_SERIES(1, @n); SELECT 5; INSERT INTO T VALUES (1)";
        using (var c = Command(db, sql))
        using (var r = c.ExecuteReader())
        {
            for (var i = 1; i <= 30000; i++) { Assert.IsTrue(r.Read()); Assert.AreEqual(i, Convert.ToInt32(r.GetValue(0))); }
            Assert.IsFalse(r.Read());
            Assert.IsTrue(r.NextResult());
            Assert.IsTrue(r.Read());
            Assert.AreEqual(5, r.GetInt32(0));
        }
        using (var c = Command(db, sql)) using (var r = c.ExecuteReader()) r.Read();
        Assert.AreEqual("2", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T"));
    }

    [TestMethod]
    public void TemporaryTables_BelongToOneConnection()
    {
        using var a = Open();
        a.Execute("CREATE TABLE #t(A INT); INSERT INTO #t VALUES (1)");
        using (var c = Command(a, "INSERT INTO #t VALUES (@p); SELECT COUNT(*) FROM #t WHERE A = @p", ("p", 5, ParameterDirection.Input))) Assert.AreEqual(1, c.ExecuteScalar());
        using var b = Open();
        StringAssert.StartsWith(SqlScriptTests.Run(b, "SELECT * FROM #t"), "error 42P01");
        // A reader keeps what it began with
        using (var c = Command(a, "SELECT A FROM #t"))
        using (var r = c.ExecuteReader())
        {
            a.Execute("DELETE FROM #t");
            Assert.IsTrue(r.Read() && r.Read());
        }
        a.Close();
        a.Open();
        StringAssert.StartsWith(SqlScriptTests.Run(a, "SELECT * FROM #t"), "error 42P01");
    }

    [TestMethod]
    public void Transactions_OfAdoNetAndSql()
    {
        using var db = Open("CREATE TABLE T(Id INT PRIMARY KEY)");
        using (var tx = db.BeginTransaction())
        {
            Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT @@TRANCOUNT"));
            db.Execute("BEGIN TRAN; INSERT INTO T VALUES (1); COMMIT");
            tx.Rollback();
        }
        Assert.AreEqual("0", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T"));
        using (var tx = db.BeginTransaction())
        {
            db.Execute("INSERT INTO T VALUES (1)");
            Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO T VALUES (1)"));
            tx.Commit();
        }
        Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T"));
        // A conversion error ends the transaction, also when it comes while rows are read
        using (var tx = db.BeginTransaction())
        {
            db.Execute("INSERT INTO T VALUES (2)");
            Assert.ThrowsExactly<DnpDbException>(() => db.Execute("SELECT CAST('x' + CAST(Id AS VARCHAR(5)) AS INT) FROM T"));
            Assert.ThrowsExactly<InvalidOperationException>(tx.Commit);
        }
        Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM T"));
    }

    [TestMethod]
    public void TimeAndCancel_StopABatch()
    {
        using var db = Open();
        using var c = Command(db, "BEGIN TRY WHILE 1 = 1 BEGIN DECLARE @x INT = 1 END END TRY BEGIN CATCH SELECT 'caught' END CATCH");
        c.CommandTimeout = 1;
        Assert.AreEqual("57014", Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery()).SqlState);
        c.CommandText = "WAITFOR DELAY '00:01:00'";
        c.CommandTimeout = 0;
        var watch = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource(100);
        Assert.ThrowsAsync<OperationCanceledException>(() => c.ExecuteNonQueryAsync(stop.Token)).GetAwaiter().GetResult();
        Assert.IsTrue(watch.ElapsedMilliseconds < 20_000);
        Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT 1"));
    }

    [TestMethod]
    public void OtherDialects_HaveNoProcedures()
    {
        using var db = new DnpDbConnection(Through("Database=:memory:"));
        db.Open();
        Assert.ThrowsExactly<NotSupportedException>(() => Procedure(db, "p").ExecuteNonQuery());
        Assert.ThrowsExactly<NotSupportedException>(() => Command(db, "VALUES 1", ("a", 1, ParameterDirection.Output)).ExecuteNonQuery());
        Assert.ThrowsExactly<NotSupportedException>(() => Command(db, "T").CommandType = CommandType.TableDirect);
        foreach (var sql in new[] { "DECLARE @x INT", "BEGIN SELECT 1 END", "PRINT 'x'", "EXEC p", "CREATE PROCEDURE P AS SELECT 1" }) StringAssert.StartsWith(SqlScriptTests.Run(db, sql), "error ");
    }
}

[TestClass]
public class ProcedureThroughServerTests : ProcedureTests { protected override string Through(string text) => SharedServer.Through(text); }

[TestClass]
public class ProcedureFileTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "a.db");

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    private DnpDbConnection Open()
    {
        var c = new DnpDbConnection($"File={File_};Close Delay=0;Dialect=SQLSERVER");
        c.Open();
        return c;
    }

    private const string Work = "CREATE TABLE T(Id INT IDENTITY PRIMARY KEY, S NVARCHAR(10), V ROWVERSION)\nGO\nCREATE VIEW W AS SELECT Id, S FROM T\nGO\nCREATE PROC P @s NVARCHAR(10) AS CREATE TABLE #t(A INT); INSERT INTO #t VALUES (1); INSERT INTO T(S) VALUES (@s); SELECT COUNT(*) FROM W\nGO\nCREATE PROC Q AS SELECT 1\nGO\nDROP PROC Q";

    [TestMethod]
    public void Procedures_AreInTheFile()
    {
        using (var db = Open()) { db.Execute(Work); Assert.AreEqual("1", SqlScriptTests.Run(db, "EXEC P 'a'")); }
        // From the log, and then from the snapshot
        for (var i = 2; i < 5; i++) using (var db = Open()) Assert.AreEqual(i.ToString(), SqlScriptTests.Run(db, "EXEC P 'b'"));
        using (var db = Open())
        {
            Assert.AreEqual("P", SqlScriptTests.Run(db, "SELECT name FROM sys.procedures"));
            StringAssert.StartsWith(SqlScriptTests.Run(db, "EXEC Q"), "error 42P01");
            Assert.AreEqual("TRUE", SqlScriptTests.Run(db, "SELECT CAST(CASE WHEN COUNT(DISTINCT V) = 4 THEN 1 ELSE 0 END AS BIT) FROM T"));
        }
    }

    [TestMethod]
    public void AnotherProcess_SeesThem_AndAKillLosesNothing()
    {
        using (var db = Open()) db.Execute(Work);
        using var p = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), File_, "shell"])
            { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            Assert.AreEqual("open", p.StandardOutput.ReadLine());
            Assert.AreEqual("1", Ask("EXEC P 'x'"));
            using var db = Open();
            Assert.AreEqual("2", SqlScriptTests.Run(db, "EXEC P 'y'"));
            Assert.AreEqual("ok", Ask("CREATE PROC FromThere AS SELECT 'there'"));
            Assert.AreEqual("there", SqlScriptTests.Run(db, "EXEC FromThere"));
            db.Execute("CREATE TABLE #t(A INT); INSERT INTO #t VALUES (1)");
            Assert.AreEqual("3", Ask("EXEC P 'z'"));
            Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM #t"));
        }
        finally { p.Kill(); p.WaitForExit(); }
        using (var db = Open()) Assert.AreEqual("4 | there", SqlScriptTests.Run(db, "EXEC P 'q'; EXEC FromThere").Replace("\n", " | "));

        string? Ask(string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); return p.StandardOutput.ReadLine(); }
    }

    [TestMethod]
    public void AClone_HasThem()
    {
        using var database = new DnpDatabase(null, DnpDialect.SqlServer);
        using (var db = new DnpDbConnection(database.ConnectionString)) { db.Open(); db.Execute(Work); db.Execute("EXEC P 'a'"); }
        using var clone = database.Clone();
        using (var db = new DnpDbConnection(clone.ConnectionString)) { db.Open(); Assert.AreEqual("2", SqlScriptTests.Run(db, "EXEC P 'b'")); }
    }
}
