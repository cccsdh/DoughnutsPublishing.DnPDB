using System.Data;

namespace DoughnutsPublishing.DnPDB.TestHost;

internal static class Work
{
    /// <summary>Runs each line of the input as SQL, and answers with one line.</summary>
    public static void Shell(string path)
    {
        using var db = new DnpDbConnection($"File={path};Close Delay=0;Lock Timeout=1");
        IDisposable? held = null;
        try { db.Open(); Console.WriteLine("open"); }
        catch (DnpDbException ex) { Console.WriteLine("error " + ex.SqlState); return; }
        while (Console.ReadLine() is { } line)
        {
            try
            {
                if (line == "delete") Console.WriteLine(DnpDatabase.Delete(db.ConnectionString));
                else if (line == "lock") { held = db.AcquireLock("x"); Console.WriteLine("ok"); }
                else if (line == "unlock") { held!.Dispose(); Console.WriteLine("ok"); }
                else if (line == "crash") Environment.FailFast(null);
                else Console.WriteLine(Run(db, line));
            }
            catch (DnpDbException ex) { Console.WriteLine("error " + ex.SqlState); }
        }
    }

    private static string Run(DnpDbConnection db, string sql)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        using var r = c.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(string.Join(",", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "null" : r.GetValue(i).ToString())));
        return r.FieldCount == 0 ? "ok" : string.Join(";", rows);
    }

    /// <summary>
    /// Changes data in every way, together with others that do the same. Says after each round how far it got. What must hold: ACCOUNT sums
    /// to 1000; COUNTER is the number of rows in ENTRY; every number that the sequence gave is given once.
    /// </summary>
    public static void Mixed(string path, int who, int rounds)
    {
        using var db = new DnpDbConnection($"File={path};Close Delay=0;Lock Timeout=60");
        db.Open();
        var random = new Random(who);
        for (var i = 1; i <= rounds; i++)
        {
            using (var tx = db.BeginTransaction())
            {
                int a = random.Next(10), b = (a + 1 + random.Next(9)) % 10, n = random.Next(20);
                db.Execute($"""
                    UPDATE ACCOUNT SET BALANCE = BALANCE - {n} WHERE ID = {a};
                    UPDATE ACCOUNT SET BALANCE = BALANCE + {n} WHERE ID = {b};
                    UPDATE COUNTER SET N = N + 1;
                    INSERT INTO ENTRY(WHO, ROUND, FILL) VALUES ({who}, {i}, '{new string('x', random.Next(300))}')
                    """);
                tx.Commit();
            }
            // Rows that exchange unique values, and a table without a key
            db.Execute("UPDATE PLACE SET POS = CASE POS WHEN 1 THEN 2 WHEN 2 THEN 3 ELSE 1 END; INSERT INTO HEAP VALUES (" + i + "); DELETE FROM HEAP WHERE V < " + (i - 5));
            Need(db, "SELECT SUM(BALANCE) FROM ACCOUNT", "1000");
            Need(db, "SELECT (SELECT N FROM COUNTER) - COUNT(*) FROM ENTRY", "0");
            Need(db, $"SELECT MAX(ROUND) FROM ENTRY WHERE WHO = {who}", i.ToString());
            var value = Run(db, "VALUES NEXT VALUE FOR SEQ");
            using (var tx = db.BeginTransaction())
            {
                // Not used, so it must not come again
                Run(db, "VALUES NEXT VALUE FOR SEQ");
                db.Execute("DELETE FROM ENTRY");
                tx.Rollback();
            }
            if (i % 10 == 0) db.Execute($"CREATE TABLE T{who}_{i}(A INT); INSERT INTO T{who}_{i} VALUES (1); DROP TABLE T{who}_{i}");
            Console.WriteLine($"{i} {value}");
        }
    }

    private static void Need(DnpDbConnection db, string sql, string expected)
    {
        var found = Run(db, sql);
        if (found == expected) return;
        Console.WriteLine($"WRONG {sql}: {found}, not {expected}");
        Environment.Exit(3);
    }
}
