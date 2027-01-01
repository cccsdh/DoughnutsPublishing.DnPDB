using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>One server for the test classes that repeat others through it. It has the databases in memory of this process.</summary>
internal static class SharedServer
{
    private static readonly Lazy<DnpServer> Server = new(() => DnpServer.Start(new DnpServerOptions { Port = 0, Password = "secret", AllowFiles = true }));
    public static string Through(string text) => text.Contains("File=") ? text : $"{text};Server=localhost;Port={Server.Value.Port};Password=secret";
}

[TestClass]
public class AdoNetThroughServerTests : AdoNetTests
{
    protected override string Through(string text) => SharedServer.Through(text);
    protected override bool StaysOpen => true;
}

[TestClass]
public class SqlScriptThroughServerTests : SqlScriptTests { protected override string Memory => SharedServer.Through("Database=:memory:"); }

[TestClass]
public class EntityFrameworkThroughServerTests : EntityFrameworkTests { protected override string Through(string text) => SharedServer.Through(text); }

[TestClass]
public class ServerTests
{
    // Alone, because all tests share the thread pool that it blocks
    [TestMethod, DoNotParallelize]
    public void BlockedThreadPool_DoesNotStopTheServer()
    {
        using var server = DnpServer.Start(new() { Port = 0, Password = "x" });
        var text = server.ConnectionString("blocked");
        using var first = Open(text);
        first.Execute("CREATE TABLE T(N INT); INSERT INTO T VALUES (0)");
        // Far more clients than the pool has threads at first, all blocking theirs
        var clients = Enumerable.Range(0, Environment.ProcessorCount * 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 5; i++)
            {
                Assert.IsTrue(DnpDatabase.Exists(text));
                using var db = Open(text);
                using (db.AcquireLock("x")) { }
                using var tx = db.BeginTransaction();
                db.Execute("UPDATE T SET N = N + 1");
                tx.Commit();
            }
        })).ToArray();
        Assert.IsTrue(Task.WaitAll(clients, 60_000));
        Assert.AreEqual(clients.Length * 5, Scalar(first, "SELECT N FROM T"));
    }

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private static object? Scalar(DnpDbConnection c, string sql) => new DnpDbCommand(sql, c).ExecuteScalar();
    private static string Name() => "s" + Guid.NewGuid().ToString("N");

    [TestMethod]
    public void Memory_LivesBetweenClients_AndEndsWithTheServer()
    {
        var name = Name();
        using (var server = DnpServer.Start(new() { Port = 0 }))
        {
            var text = server.ConnectionString(name);
            Assert.IsFalse(DnpDatabase.Exists(text));
            using (var c = Open(text)) c.Execute("CREATE TABLE T(A INTEGER); INSERT INTO T VALUES (1), (2)");
            Assert.IsTrue(DnpDatabase.Exists(text));
            using (var c = Open(text)) Assert.AreEqual(2L, Scalar(c, "SELECT COUNT(*) FROM T"));
            using (var here = Open("Database=" + name)) Assert.AreEqual(2L, Scalar(here, "SELECT COUNT(*) FROM T"));
        }
        Assert.IsFalse(DnpDatabase.Exists("Database=" + name));
    }

    [TestMethod]
    public void Files_StayAndCanBeDeleted_AndNamesCannotLeaveTheDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("dnpdb").FullName;
        try
        {
            using (var server = DnpServer.Start(new() { Port = 0, Directory = directory }))
            {
                using (var c = Open(server.ConnectionString("shop"))) c.Execute("CREATE TABLE T(A INTEGER); INSERT INTO T VALUES (7)");
                foreach (var bad in new[] { "../x", "..\\x", "a/b", "C:x", "a:b", "..", ".x", "x.", "NUL", "nul.txt", "COM1", "~", "a%2fb", new string('x', 101) })
                {
                    var s = new DnpDbConnectionStringBuilder(server.ConnectionString("x")) { Database = bad }.ConnectionString;
                    Assert.AreEqual("08004", Assert.ThrowsExactly<DnpDbException>(() => Open(s), bad).SqlState, bad);
                    Assert.AreEqual("08004", Assert.ThrowsExactly<DnpDbException>(() => DnpDatabase.Delete(s), bad).SqlState, bad);
                    Assert.AreEqual("08004", Assert.ThrowsExactly<DnpDbException>(() => DnpDatabase.Create(s), bad).SqlState, bad);
                }
                // Create=false makes nothing
                Assert.ThrowsExactly<DnpDbException>(() => Open(server.ConnectionString("other") + ";Create=false"));
            }
            CollectionAssert.AreEqual(new[] { "shop.db" }, Directory.GetFiles(directory).Select(Path.GetFileName).ToArray());
            using (var c = Open($"File={Path.Combine(directory, "shop.db")};Close Delay=0")) Assert.AreEqual(7, Scalar(c, "SELECT A FROM T"));
            using (var server = DnpServer.Start(new() { Port = 0, Directory = directory }))
            {
                using (var c = Open(server.ConnectionString("shop"))) Assert.AreEqual(7, Scalar(c, "SELECT A FROM T"));
                Assert.IsTrue(DnpDatabase.Delete(server.ConnectionString("shop")));
                Assert.IsFalse(DnpDatabase.Exists(server.ConnectionString("shop")));
                Assert.IsEmpty(Directory.GetFiles(directory));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Password_IsNeededAndChecked()
    {
        Assert.ThrowsExactly<ArgumentException>(() => DnpServer.Start(new() { Port = 0, Address = IPAddress.Any }));
        using var server = DnpServer.Start(new() { Port = 0, Password = "right" });
        using var open = DnpServer.Start(new() { Port = 0 });
        Open(server.ConnectionString("x")).Dispose();
        var plain = $"Server=localhost;Port={server.Port};Database=x";
        Assert.AreEqual("28000", Assert.ThrowsExactly<DnpDbException>(() => Open(plain)).SqlState);
        Assert.AreEqual("28000", Assert.ThrowsExactly<DnpDbException>(() => Open(plain + ";Password=wrong")).SqlState);
        Assert.AreEqual("28000", Assert.ThrowsExactly<DnpDbException>(() => Open($"Server=localhost;Port={open.Port};Database=x;Password=right")).SqlState);
    }

    [TestMethod]
    public void Strangers_DoNoHarm()
    {
        using var server = DnpServer.Start(new() { Port = 0 });
        byte[] hello = [.. "DnPDB\0"u8, 1, 0];
        foreach (var bytes in new[] { "GET / HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray(), [], [.. hello, 255, 255, 255, 255], [.. hello, 255, 255, 255, 127, 1, 2], [.. hello, 5, 0, 0, 0, 1, 0, 0, 0, 200], [.. hello, 5, 0, 0, 0, 1, 0, 0, 0, 8] })
        {
            using var c = new TcpClient("127.0.0.1", server.Port);
            c.GetStream().Write(bytes);
        }
        using var good = Open(server.ConnectionString(":memory:"));
        Assert.AreEqual(1, Scalar(good, "VALUES 1"));
    }

    [TestMethod]
    public async Task ManyRows_SeveralReaders_AndOnesLeftEarly()
    {
        using var server = DnpServer.Start(new() { Port = 0 });
        await using var c = Open(server.ConnectionString(":memory:"));
        c.Execute("CREATE TABLE T(A INTEGER PRIMARY KEY, B VARCHAR); INSERT INTO T WITH RECURSIVE R(N) AS (VALUES 1 UNION ALL SELECT N + 1 FROM R WHERE N < 50000) SELECT N, 'text ' || CAST(N AS VARCHAR) FROM R");
        await using var one = await new DnpDbCommand("SELECT A, B FROM T ORDER BY A", c).ExecuteReaderAsync();
        using var two = new DnpDbCommand("SELECT A FROM T ORDER BY A DESC", c).ExecuteReader();
        for (var i = 1; i <= 50000; i++)
        {
            Assert.IsTrue(await one.ReadAsync());
            Assert.IsTrue(two.Read());
            if (one.GetInt32(0) != i || one.GetString(1) != "text " + i || two.GetInt32(0) != 50001 - i) Assert.Fail($"Row {i}");
        }
        Assert.IsFalse(one.Read());
        for (var i = 0; i < 20; i++) { using var r = new DnpDbCommand("SELECT * FROM T", c).ExecuteReader(); Assert.IsTrue(r.Read()); }
        // An error after many rows comes after them
        using var late = new DnpDbCommand("SELECT 1 / (40000 - A) FROM T", c).ExecuteReader();
        var n = 0;
        Assert.AreEqual("22012", Assert.ThrowsExactly<DnpDbException>(() => { while (late.Read()) n++; }).SqlState);
        Assert.AreEqual(39999, n);
        var big = new string('x', 5_000_000);
        var command = new DnpDbCommand("VALUES :p || 'y'", c);
        command.Parameters.AddWithValue("p", big);
        Assert.AreEqual(big + "y", command.ExecuteScalar());
    }

    private const string Endless = "WITH RECURSIVE R(N) AS (VALUES 1 UNION ALL SELECT N + 1 FROM R) SELECT COUNT(*) FROM R WHERE N < 0";

    [TestMethod]
    public async Task Cancel_StopsTheServer_AndTheConnectionGoesOn()
    {
        using var server = DnpServer.Start(new() { Port = 0 });
        await using var c = Open(server.ConnectionString(":memory:"));
        using var source = new CancellationTokenSource(200);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<OperationCanceledException>(() => new DnpDbCommand(Endless, c).ExecuteScalarAsync(source.Token));
        var command = new DnpDbCommand(Endless, c);
        _ = Task.Delay(200).ContinueWith(_ => command.Cancel());
        Assert.AreEqual("57014", Assert.ThrowsExactly<DnpDbException>(() => command.ExecuteScalar()).SqlState);
        Assert.AreEqual("57014", Assert.ThrowsExactly<DnpDbException>(() => new DnpDbCommand(Endless, c) { CommandTimeout = 1 }.ExecuteScalar()).SqlState);
        Assert.IsLessThan(10_000, watch.ElapsedMilliseconds);
        Assert.AreEqual(1, Scalar(c, "VALUES 1"));
    }

    [TestMethod]
    public async Task ClientThatVanishes_IsRolledBack()
    {
        var name = Name();
        using var server = DnpServer.Start(new() { Port = 0 });
        using var other = Open(server.ConnectionString(name) + ";Lock Timeout=10");
        other.Execute("CREATE TABLE T(A INTEGER)");
        // A relay, so that the connection can be cut
        var relay = new TcpListener(IPAddress.Loopback, 0);
        relay.Start();
        var cut = new CancellationTokenSource();
        var relaying = Task.Run(async () =>
        {
            using var a = await relay.AcceptTcpClientAsync();
            using var b = new TcpClient("127.0.0.1", server.Port);
            await Task.WhenAny(a.GetStream().CopyToAsync(b.GetStream(), cut.Token), b.GetStream().CopyToAsync(a.GetStream(), cut.Token));
        });
        var c = Open($"Server=127.0.0.1;Port={((IPEndPoint)relay.LocalEndpoint).Port};Database={name}");
        var transaction = c.BeginTransaction();
        c.Execute("INSERT INTO T VALUES (1)");
        cut.Cancel();
        await relaying;
        relay.Stop();
        other.Execute("INSERT INTO T VALUES (2)");
        Assert.AreEqual(2, Scalar(other, "SELECT SUM(A) FROM T") is long n ? (int)n : -1);
        Assert.AreEqual("08007", Assert.ThrowsExactly<DnpDbException>(transaction.Commit).SqlState);
        Assert.AreEqual(ConnectionState.Broken, c.State);
        c.Dispose();
    }

    [TestMethod]
    public void ServerThatRestarts_IsFoundAgain()
    {
        var server = DnpServer.Start(new() { Port = 0 });
        var text = server.ConnectionString("x");
        using (var c = Open(text)) Scalar(c, "VALUES 1");
        var broken = Open(text);
        server.Dispose();
        Assert.AreEqual("08006", Assert.ThrowsExactly<DnpDbException>(() => Scalar(broken, "VALUES 1")).SqlState);
        Assert.AreEqual("08001", Assert.ThrowsExactly<DnpDbException>(() => Open(text)).SqlState);
        using var again = DnpServer.Start(new() { Port = new DnpDbConnectionStringBuilder(text).Port });
        broken.Close();
        broken.Open();
        Assert.AreEqual(1, Scalar(broken, "VALUES 1"));
        broken.Dispose();
    }

    [TestMethod]
    public async Task NamedLock_LetsOneInAtATime()
    {
        using var server = DnpServer.Start(new() { Port = 0 });
        using var a = Open(server.ConnectionString("x"));
        var b = Open(server.ConnectionString("x"));
        using (a.AcquireLock("l"))
        {
            using var soon = new CancellationTokenSource(200);
            await Assert.ThrowsAsync<OperationCanceledException>(() => b.AcquireLockAsync("l", soon.Token));
        }
        b.AcquireLock("l");
        b.Dispose();
        a.AcquireLock("l").Dispose();
    }

    [TestMethod]
    public async Task ManyClients_AtOnce()
    {
        using var server = DnpServer.Start(new() { Port = 0 });
        using var c = Open(server.ConnectionString("x"));
        c.Execute("CREATE TABLE T(A INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, B INTEGER)");
        await Task.WhenAll(Enumerable.Range(0, 16).Select(k => Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                await using var mine = new DnpDbConnection(server.ConnectionString("x"));
                await mine.OpenAsync();
                await new DnpDbCommand($"INSERT INTO T(B) VALUES ({k})", mine).ExecuteNonQueryAsync();
            }
        })));
        Assert.AreEqual(1600L, Scalar(c, "SELECT COUNT(DISTINCT A) FROM T"));
    }

    [TestMethod]
    public void WrongSettings_AreRefused()
    {
        foreach (var bad in new[] { "Server=x;File=y", "Database=x;Password=y", "Port=5", "Server=x;Port=0", "Server=x;Port=70000" })
            Assert.ThrowsExactly<ArgumentException>(() => new DnpDbConnection(bad), bad);
    }
}
