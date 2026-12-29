using DoughnutsPublishing.DnPDB;
using DoughnutsPublishing.DnPDB.TestHost;

if (args.Length > 1)
{
    if (args[1] == "shell") Work.Shell(args[0]);
    else Work.Mixed(args[0], int.Parse(args[1]), int.Parse(args[2]));
    return;
}

// Writes to a database file until it is killed, and says after each commit how far it got
using var db = new DnpDbConnection($"File={args[0]}");
db.Open();
db.Execute("CREATE TABLE IF NOT EXISTS T(ID INT PRIMARY KEY, BATCH INT, FILL VARCHAR(200)); CREATE INDEX IF NOT EXISTS IX ON T(BATCH)");
using var max = db.CreateCommand();
max.CommandText = "SELECT COALESCE(MAX(BATCH), 0) FROM T";
var batch = (int)max.ExecuteScalar()!;
using var insert = db.CreateCommand();
insert.CommandText = "INSERT INTO T VALUES (@b * 2, @b, @f), (@b * 2 + 1, @b, @f)";
var b = insert.Parameters.AddWithValue("b", 0);
insert.Parameters.AddWithValue("f", new string('x', 200));
while (true)
{
    b.Value = ++batch;
    insert.ExecuteNonQuery();
    // Now and then a definition, which writes a new snapshot
    if (batch % 50 == 0) db.Execute($"CREATE SEQUENCE S{batch}");
    Console.WriteLine(batch);
}
