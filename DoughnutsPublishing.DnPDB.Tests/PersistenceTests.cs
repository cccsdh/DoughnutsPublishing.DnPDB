using System.Diagnostics;

namespace DoughnutsPublishing.DnPDB.Tests;

[TestClass]
public class PersistenceTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string Text(string name = "a.db") => $"File={Path.Combine(_folder, name)};Close Delay=0";

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private const string Everything = """
        CREATE SCHEMA APP;
        CREATE SEQUENCE APP.S START WITH 5;
        CREATE TABLE P(ID INT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, NAME VARCHAR(20) DEFAULT 'none' NOT NULL UNIQUE, D NUMERIC(10,2), LEN INT GENERATED ALWAYS AS (CHAR_LENGTH(NAME)), CHECK (D > 0));
        CREATE TABLE APP.C(P INT REFERENCES P ON DELETE CASCADE, B BOOLEAN, F DOUBLE PRECISION, X BLOB, DA DATE, T TIME(7), TS TIMESTAMP, TZ TIMESTAMP WITH TIME ZONE, U UUID, J JSON, I INTERVAL DAY TO SECOND, Y INTERVAL YEAR TO MONTH);
        CREATE INDEX IX ON APP.C(DA, T);
        CREATE VIEW V(N) AS SELECT NAME FROM P;
        INSERT INTO P(NAME, D) VALUES ('one', 1.5), ('two', NULL);
        INSERT INTO APP.C VALUES (1, TRUE, 1.25e10, X'00FF', DATE '2024-02-29', TIME '01:02:03.1234567', TIMESTAMP '2024-01-01 10:00:00', TIMESTAMP '2024-01-01 10:00:00+05:30',
          UUID '00112233-4455-6677-8899-aabbccddeeff', JSON('{"a":1}'), INTERVAL '-1 02:03:04.5' DAY TO SECOND, INTERVAL '1-2' YEAR TO MONTH);
        INSERT INTO APP.C(P) VALUES (NULL);
        VALUES NEXT VALUE FOR APP.S;
        """;

    private static string Dump(DnpDbConnection db) =>
        string.Join("\n", "SELECT * FROM P ORDER BY 1|SELECT * FROM APP.C ORDER BY P|SELECT * FROM V ORDER BY N|SELECT TABLE_NAME, INDEX_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.INDEX_COLUMNS ORDER BY 1, 2, 3".Split('|').Select(q => SqlScriptTests.Run(db, q)));

    [TestMethod]
    public void Everything_IsThereAfterOpeningAgain()
    {
        string before;
        using (var db = Open(Text()))
        {
            db.Execute(Everything);
            before = Dump(db);
            StringAssert.Contains(before, "X'00FF'");
        }
        for (var i = 0; i < 2; i++)
        {
            using var db = Open(Text());
            Assert.AreEqual(before, Dump(db));
        }
        using (var db = Open(Text()))
        {
            Assert.AreEqual((6 + 0).ToString(), SqlScriptTests.Run(db, "VALUES NEXT VALUE FOR APP.S"));
            db.Execute("INSERT INTO P(NAME, D) VALUES ('three', 3)");
            Assert.AreEqual("3", SqlScriptTests.Run(db, "SELECT ID FROM P WHERE NAME = 'three'"));
            StringAssert.StartsWith(SqlScriptTests.Run(db, "INSERT INTO P(NAME) VALUES ('one')"), "error 23505");
            StringAssert.StartsWith(SqlScriptTests.Run(db, "INSERT INTO P(NAME, D) VALUES ('x', 0)"), "error 23513");
            db.Execute("DELETE FROM P WHERE ID = 1");
            Assert.AreEqual("1", SqlScriptTests.Run(db, "SELECT COUNT(*) FROM APP.C"));
        }
    }

    [TestMethod]
    public void LogCutAnywhere_GivesACommittedState()
    {
        var states = new List<(long Length, string State)>();
        var path = Path.Combine(_folder, "a.db");
        using (var db = Open(Text()))
        {
            void Commit() => states.Add((new FileInfo(path + ".log").Length, SqlScriptTests.Run(db, "SELECT * FROM T ORDER BY ID")));
            db.Execute("CREATE TABLE T(ID INT PRIMARY KEY, V VARCHAR(20) UNIQUE, N BIGINT GENERATED ALWAYS AS IDENTITY)");
            Commit();
            for (var i = 0; i < 12; i++)
            {
                using (var tx = db.BeginTransaction())
                {
                    db.Execute($"INSERT INTO T(ID, V) VALUES ({i * 10}, 'v{i}'), ({i * 10 + 1}, NULL)");
                    if (i % 3 == 1) db.Execute($"UPDATE T SET V = V || '!', ID = ID + 1000 WHERE ID < {i * 5}");
                    if (i % 4 == 2) db.Execute($"DELETE FROM T WHERE ID = {i * 10 - 9}");
                    if (i % 5 == 4) tx.Rollback(); else tx.Commit();
                }
                Commit();
            }
            Registry.Crash(new DnpDbConnectionStringBuilder(Text()));
        }
        byte[] snapshot = File.ReadAllBytes(path), log = File.ReadAllBytes(path + ".log");
        Assert.AreEqual(states[^1].Length, log.Length);
        Parallel.For(0, log.Length + 1, new ParallelOptions { MaxDegreeOfParallelism = 8 }, length =>
        {
            var name = $"cut{length}.db";
            var cut = Path.Combine(_folder, name);
            File.WriteAllBytes(cut, snapshot);
            File.WriteAllBytes(cut + ".log", log[..length]);
            var expected = states.LastOrDefault(s => s.Length <= length).State ?? states[0].State;
            using (var db = Open(Text(name)))
            {
                Assert.AreEqual(expected, SqlScriptTests.Run(db, "SELECT * FROM T ORDER BY ID"), $"cut at {length}");
                // And it can go on from there
                if (length % 20 == 0) db.Execute("INSERT INTO T(ID) VALUES (-1)");
            }
            if (length % 20 != 0) return;
            using var again = Open(Text(name));
            Assert.AreEqual("1", SqlScriptTests.Run(again, "SELECT COUNT(*) FROM T WHERE ID = -1"));
        });
    }

    [TestMethod]
    public void DamagedSnapshot_IsAnError()
    {
        var path = Path.Combine(_folder, "a.db");
        using (var db = Open(Text())) db.Execute("CREATE TABLE T(ID INT); INSERT INTO T VALUES (1)");
        var bytes = File.ReadAllBytes(path);
        Parallel.For(0, bytes.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var bad = (byte[])bytes.Clone();
            bad[i] ^= 0x10;
            File.WriteAllBytes(Path.Combine(_folder, $"bad{i}.db"), bad);
            Assert.AreEqual("XX001", Assert.ThrowsExactly<DnpDbException>(() => Open(Text($"bad{i}.db"))).SqlState, $"byte {i}");
        });
        using var ok = Open(Text());
        Assert.AreEqual("1", SqlScriptTests.Run(ok, "SELECT * FROM T"));
    }

    [TestMethod]
    public void KilledProcess_LosesNothingCommitted()
    {
        var path = Path.Combine(_folder, "kill.db");
        var random = new Random(1);
        var last = 0;
        for (var round = 0; round < 8; round++)
        {
            var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), path]) { RedirectStandardOutput = true, UseShellExecute = false };
            using var process = Process.Start(start)!;
            try
            {
                var target = last + 20 + random.Next(300);
                while (process.StandardOutput.ReadLine() is { } line && (last = int.Parse(line)) < target) { }
                if (round == 0) StringAssert.Contains(Assert.ThrowsExactly<DnpDbException>(() => Open($"File={path}")).Message, "Another process");
            }
            finally { process.Kill(); process.WaitForExit(); }
            while (process.StandardOutput.ReadLine() is { } line) if (int.TryParse(line, out var n) && n > last) last = n;
            using var db = Open($"File={path};Close Delay=0");
            // Every batch that was reported, perhaps one more, and none of them in part
            var found = int.Parse(SqlScriptTests.Run(db, "SELECT COUNT(DISTINCT BATCH) FROM T"));
            Assert.IsTrue(found >= last && found <= last + 1, $"{last} reported, {found} found");
            Assert.AreEqual($"{found * 2} | {found}", SqlScriptTests.Run(db, "SELECT COUNT(*), MAX(BATCH) FROM T"));
        }
    }

    [TestMethod]
    public void File_IsCreatedClosedAndDeleted()
    {
        Assert.AreEqual("08001", Assert.ThrowsExactly<DnpDbException>(() => Open(Text() + ";Create=false")).SqlState);
        var text = $"File={Path.Combine(_folder, "b.db")};Close Delay=60";
        Assert.IsFalse(DnpDatabase.Exists(text));
        Assert.IsTrue(DnpDatabase.Create(text));
        Assert.IsTrue(DnpDatabase.Exists(text));
        using (var db = Open(text))
        {
            db.Execute("CREATE TABLE T(A INT)");
            Assert.IsFalse(DnpDatabase.Close(text));
        }
        Assert.IsTrue(DnpDatabase.Close(text));
        File.Move(Path.Combine(_folder, "b.db"), Path.Combine(_folder, "c.db"));
        using (var db = Open(Text("c.db"))) db.Execute("INSERT INTO T VALUES (1); TRUNCATE TABLE T; INSERT INTO T VALUES (2)");
        using (var db = Open(Text("c.db"))) Assert.AreEqual("2", SqlScriptTests.Run(db, "SELECT A FROM T"));
        Assert.IsTrue(DnpDatabase.Delete(Text("c.db")));
        Assert.IsFalse(File.Exists(Path.Combine(_folder, "c.db")));
    }
}
