using System.Data;
using System.Data.Common;

namespace DoughnutsPublishing.DnPDB.Tests;

[TestClass]
public class AdoNetTests
{
    /// <summary>Lets the same tests run through a server.</summary>
    protected virtual string Through(string text) => text;
    /// <summary>A server keeps a database when its last client goes.</summary>
    protected virtual bool StaysOpen => false;

    private DnpDbConnection Open(string text = "Database=:memory:")
    {
        var c = new DnpDbConnection(Through(text));
        c.Open();
        return c;
    }

    private static DnpDbCommand Command(DnpDbConnection db, string sql, params (string, object?)[] parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }

    private static int Run(DnpDbConnection db, string sql, params (string, object?)[] parameters) => Command(db, sql, parameters).ExecuteNonQuery();
    private static object? Scalar(DnpDbConnection db, string sql, params (string, object?)[] parameters) => Command(db, sql, parameters).ExecuteScalar();
    private static string State(Action action) => Assert.ThrowsExactly<DnpDbException>(action).SqlState;

    [TestMethod]
    public async Task Command_ReadsAndWrites()
    {
        await using var db = Open();
        Run(db, "CREATE TABLE T(ID INT PRIMARY KEY, NAME VARCHAR(50), DATA BLOB)");
        var data = Enumerable.Range(0, 300_000).Select(i => (byte)i).ToArray();
        Assert.AreEqual(1, await Command(db, "INSERT INTO T VALUES (@id, :name, @data)", ("@data", data), ("name", "one"), (":id", 1)).ExecuteNonQueryAsync());
        Assert.AreEqual(1, Run(db, "INSERT INTO T VALUES (?, ?, ?)", ("", 2), ("", null), ("", DBNull.Value)));

        await using var reader = await Command(db, "SELECT * FROM T ORDER BY ID").ExecuteReaderAsync();
        Assert.IsTrue(reader.HasRows);
        Assert.IsTrue(await reader.ReadAsync());
        Assert.AreEqual(3, reader.FieldCount);
        Assert.AreEqual(1, reader.GetInt32(0));
        Assert.AreEqual(1L, reader.GetInt64(0));
        Assert.AreEqual("one", reader["name"]);
        CollectionAssert.AreEqual(data, reader.GetFieldValue<byte[]>(2));
        Assert.AreEqual(300_000L, reader.GetBytes(2, 0, null, 0, 0));
        Assert.AreEqual(typeof(byte[]), reader.GetFieldType(2));
        Assert.IsTrue(await reader.ReadAsync());
        Assert.IsTrue(reader.IsDBNull(1));
        Assert.AreEqual(DBNull.Value, reader[1]);
        Assert.IsNull(reader.GetFieldValue<int?>(1));
        Assert.ThrowsExactly<InvalidCastException>(() => reader.GetString(1));
        Assert.ThrowsExactly<IndexOutOfRangeException>(() => reader.GetOrdinal("nope"));
        Assert.IsFalse(await reader.ReadAsync());
        Assert.IsTrue(reader.HasRows);
        Assert.IsFalse(reader.Read());
    }

    [TestMethod]
    public void EveryType_ComesBackAsItWas()
    {
        using var db = Open();
        var when = new DateTime(2024, 5, 6, 7, 8, 9).AddTicks(1234567);
        object[] values =
        [
            true, (sbyte)-3, (short)-300, 70000, 1L << 40, 12.345m, 1.5f, 2.25, "hé\u0000llo 😀", new byte[] { 0, 1, 255 }, new DateOnly(2024, 2, 29), new TimeOnly(1, 2, 3, 4),
            when, new DateTimeOffset(when, TimeSpan.FromHours(-5)), new TimeSpan(-1, 2, 3, 4, 5), Guid.NewGuid(), 'c', (byte)200, (ushort)60000, uint.MaxValue, ulong.MaxValue, DayOfWeek.Friday
        ];
        var types = new[]
        {
            "BOOLEAN", "TINYINT", "SMALLINT", "INT", "BIGINT", "NUMERIC(10,3)", "REAL", "DOUBLE PRECISION", "CLOB", "BLOB", "DATE", "TIME(7)", "TIMESTAMP(7)",
            "TIMESTAMP(7) WITH TIME ZONE", "INTERVAL DAY(8) TO SECOND(7)", "UUID", "CHAR(1)", "SMALLINT", "INT", "BIGINT", "NUMERIC(20)", "INT"
        };
        Run(db, $"CREATE TABLE T({string.Join(", ", types.Select((t, i) => $"C{i} {t}"))})");
        Run(db, $"INSERT INTO T VALUES ({string.Join(", ", types.Select((_, i) => $"@p{i}"))})", [.. values.Select((v, i) => ($"p{i}", (object?)v))]);
        using var r = Command(db, "SELECT * FROM T").ExecuteReader();
        Assert.IsTrue(r.Read());
        for (var i = 0; i < values.Length; i++)
        {
            var read = typeof(DbDataReader).GetMethod("GetFieldValue")!.MakeGenericMethod(values[i].GetType()).Invoke(r, [i]);
            if (values[i] is byte[] b) CollectionAssert.AreEqual(b, (byte[])read!);
            else Assert.AreEqual(values[i], read, types[i]);
            Assert.AreEqual(r.GetFieldType(i), r.GetValue(i).GetType());
        }
    }

    [TestMethod]
    public void SeveralStatements_GiveSeveralResults()
    {
        using var db = Open();
        using var r = Command(db, "CREATE TABLE T(A INT); INSERT INTO T VALUES (1), (2); SELECT A FROM T; UPDATE T SET A = A + 1; VALUES 'x'; DELETE FROM T").ExecuteReader();
        Assert.IsTrue(r.Read());
        Assert.IsTrue(r.NextResult());
        Assert.IsTrue(r.Read());
        Assert.AreEqual("x", r.GetString(0));
        Assert.IsFalse(r.NextResult());
        Assert.AreEqual(6, r.RecordsAffected);
        r.Close();
        Assert.AreEqual(0L, Scalar(db, "SELECT COUNT(*) FROM T"));
        // The rest runs when a reader closes early
        using (Command(db, "VALUES 1; INSERT INTO T VALUES (5)").ExecuteReader()) { }
        Assert.AreEqual(1L, Scalar(db, "SELECT COUNT(*) FROM T"));
    }

    [TestMethod]
    public void OpenReader_KeepsItsView_WhileOthersWrite()
    {
        using var db = Open();
        Run(db, "CREATE TABLE T(A INT PRIMARY KEY)");
        for (var i = 0; i < 500; i++) Run(db, "INSERT INTO T VALUES (?)", ("", i));
        using var r = Command(db, "SELECT A FROM T").ExecuteReader();
        var n = 0;
        while (r.Read())
        {
            Assert.AreEqual(n++, r.GetInt32(0));
            Run(db, "DELETE FROM T WHERE A = ?", ("", 499 - r.GetInt32(0)));
            using var second = Command(db, "SELECT COUNT(*) FROM T").ExecuteReader();
            Assert.IsTrue(second.Read());
        }
        Assert.AreEqual(500, n);
        Assert.AreEqual(0L, Scalar(db, "SELECT COUNT(*) FROM T"));
    }

    [TestMethod]
    public async Task Transaction_CommitsRollsBackAndSavepoints()
    {
        using var shared = new DnpDatabase();
        await using var db = shared.OpenConnection();
        await using var other = shared.OpenConnection();
        Run(db, "CREATE TABLE T(ID INT PRIMARY KEY)");
        await using (var tx = await db.BeginTransactionAsync())
        {
            Run(db, "INSERT INTO T VALUES (1)");
            await tx.SaveAsync("a b");
            Run(db, "INSERT INTO T VALUES (2)");
            await tx.RollbackAsync("a b");
            Assert.AreEqual(0L, Scalar(other, "SELECT COUNT(*) FROM T"));
            await tx.CommitAsync();
        }
        using (db.BeginTransaction()) Run(db, "INSERT INTO T VALUES (3)"); // not committed
        Assert.AreEqual(1L, Scalar(other, "SELECT COUNT(*) FROM T"));
        Run(other, "INSERT INTO T VALUES (3)"); // the lock is free again
    }

    [TestMethod]
    public void Isolation_FollowsTheLevel()
    {
        using var shared = new DnpDatabase();
        using var a = shared.OpenConnection();
        using var b = shared.OpenConnection();
        Run(a, "CREATE TABLE T(ID INT PRIMARY KEY)");
        using (a.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            Assert.AreEqual(0L, Scalar(a, "SELECT COUNT(*) FROM T"));
            Run(b, "INSERT INTO T VALUES (1)");
            Assert.AreEqual(1L, Scalar(a, "SELECT COUNT(*) FROM T"));
        }
        using (a.BeginTransaction(IsolationLevel.Serializable))
        {
            Assert.AreEqual(1L, Scalar(a, "SELECT COUNT(*) FROM T"));
            Run(b, "INSERT INTO T VALUES (2)");
            Assert.AreEqual(1L, Scalar(a, "SELECT COUNT(*) FROM T"));
            var ex = Assert.ThrowsExactly<DnpDbException>(() => Run(a, "INSERT INTO T VALUES (3)"));
            Assert.AreEqual("40001", ex.SqlState);
            Assert.IsTrue(ex.IsTransient);
        }
        Assert.AreEqual(2L, Scalar(a, "SELECT COUNT(*) FROM T"));
        Run(a, "INSERT INTO T VALUES (3)");
    }

    [TestMethod]
    public async Task SecondWriter_WaitsAndTimesOut()
    {
        using var shared = new DnpDatabase();
        using var a = shared.OpenConnection();
        using var b = Open(shared.ConnectionString + ";Lock Timeout=1");
        Run(a, "CREATE TABLE T(ID INT PRIMARY KEY)");
        var tx = a.BeginTransaction();
        Run(a, "INSERT INTO T VALUES (1)");
        Assert.AreEqual("HYT00", State(() => Run(b, "INSERT INTO T VALUES (2)")));
        var late = Command(b, "INSERT INTO T VALUES (2)").ExecuteNonQueryAsync();
        Assert.IsFalse(late.IsCompleted);
        tx.Commit();
        Assert.AreEqual(1, await late);
    }

    [TestMethod]
    public async Task ManyWriters_LoseNothing()
    {
        using var shared = new DnpDatabase();
        using (var db = shared.OpenConnection()) Run(db, "CREATE TABLE T(ID INT PRIMARY KEY, N INT); INSERT INTO T VALUES (1, 0)");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await using var db = shared.OpenConnection();
            for (var i = 0; i < 200; i++) await Command(db, "UPDATE T SET N = N + 1 WHERE ID = 1").ExecuteNonQueryAsync();
        })));
        using var check = shared.OpenConnection();
        Assert.AreEqual(1600, Scalar(check, "SELECT N FROM T"));
    }

    [TestMethod]
    public void Errors_CarrySqlStateAndPlace()
    {
        using var db = Open();
        var ex = Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "SELECT 1,\n  FROM X"));
        Assert.AreEqual("42601", ex.SqlState);
        StringAssert.Contains(ex.Message, "(line 2, column 3)");
        Assert.AreEqual("07001", State(() => Scalar(db, "VALUES @p")));
        Assert.AreEqual("0A000", State(() => Scalar(Open("Strict=true"), "VALUES BITAND(1, 2)")));
        StringAssert.Contains(Assert.ThrowsExactly<DnpDbException>(() => Scalar(db, "SELECT NOW()")).Message, "CURRENT_TIMESTAMP");
        Assert.ThrowsExactly<ArgumentException>(() => new DnpDbConnection("Databse=x"));
        Assert.ThrowsExactly<ArgumentException>(() => new DnpDbConnection("Strict=maybe"));
    }

    [TestMethod]
    public async Task Command_TimesOutAndCancels()
    {
        const string slow = "WITH RECURSIVE N(I) AS (VALUES 1 UNION ALL SELECT I + 1 FROM N WHERE I < 100000000) SELECT COUNT(*) FROM N";
        await using var db = Open();
        await using var command = Command(db, slow);
        command.CommandTimeout = 1;
        Assert.AreEqual("57014", State(() => command.ExecuteScalar()));
        command.CommandTimeout = 0;
        using var cancel = new CancellationTokenSource(200);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Task.Run(() => command.ExecuteScalarAsync(cancel.Token)));
        _ = Task.Delay(200).ContinueWith(_ => command.Cancel());
        Assert.AreEqual("57014", State(() => command.ExecuteScalar()));
        Assert.AreEqual(1, Scalar(db, "VALUES 1"));
    }

    [TestMethod]
    public void Databases_AreSharedByName_AndClone()
    {
        var name = "db" + Guid.NewGuid().ToString("N");
        using (var a = Open($"Database={name}"))
        using (var b = Open($"Database={name}"))
        {
            Run(a, "CREATE TABLE T(ID INT GENERATED ALWAYS AS IDENTITY, V INT)");
            Run(b, "INSERT INTO T(V) VALUES (1)");
        }
        Assert.AreEqual(StaysOpen, DnpDatabase.Exists($"Database={name}"));
        using var original = new DnpDatabase();
        using var db = original.OpenConnection();
        Run(db, "CREATE TABLE T(ID INT GENERATED ALWAYS AS IDENTITY, V INT); INSERT INTO T(V) VALUES (1)");
        using var copy = original.Clone();
        using var other = copy.OpenConnection();
        Run(db, "INSERT INTO T(V) VALUES (2), (3)");
        Run(other, "INSERT INTO T(V) VALUES (4)");
        Assert.AreEqual(3L, Scalar(db, "SELECT COUNT(*) FROM T"));
        Assert.AreEqual(2, Scalar(other, "SELECT MAX(ID) FROM T"));
        // A private database stays with its connection object, but not on a server
        if (StaysOpen) return;
        using var mine = Open();
        Run(mine, "CREATE TABLE T(A INT)");
        mine.Close();
        mine.Open();
        Assert.AreEqual(0L, Scalar(mine, "SELECT COUNT(*) FROM T"));
    }

    [TestMethod]
    public void Schema_IsAvailable()
    {
        using var db = Open();
        Run(db, "CREATE TABLE T(ID INT PRIMARY KEY, NAME VARCHAR(20), P NUMERIC(10,2))");
        using (var r = Command(db, "SELECT * FROM T").ExecuteReader(CommandBehavior.SchemaOnly))
        {
            var columns = r.GetColumnSchema();
            Assert.AreEqual(20, columns[1].ColumnSize);
            Assert.AreEqual(10, columns[2].NumericPrecision);
            Assert.AreEqual(typeof(decimal), columns[2].DataType);
            Assert.AreEqual(3, r.GetSchemaTable().Rows.Count);
        }
        Assert.AreEqual(3, db.GetSchema("Columns", [null, "PUBLIC", "T"]).Rows.Count);
        var table = new DataTable();
        Run(db, "INSERT INTO T VALUES (1, 'x', 2.5)");
        using (var r = Command(db, "SELECT * FROM T").ExecuteReader()) table.Load(r);
        Assert.AreEqual(2.5m, table.Rows[0]["P"]);
    }

    [TestMethod]
    public void DeclaredDbType_Decides()
    {
        using var db = Open();
        var c = Command(db, "VALUES @p");
        c.Parameters.AddWithValue("p", "5").DbType = DbType.Int32;
        Assert.AreEqual(5, c.ExecuteScalar());
        c.Parameters[0].Value = null;
        Assert.AreEqual(DBNull.Value, c.ExecuteScalar());
    }
}
