namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>What the DuckDB dialect has beyond SQL: files, and values in .NET.</summary>
[TestClass]
public class DuckDbTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "a.db");

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    protected virtual string Memory => "Database=:memory:;Dialect=DUCKDB";

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private static string Run(DnpDbConnection db, string sql) => SqlScriptTests.Run(db, sql);

    private static T Value<T>(DnpDbConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        using var r = command.ExecuteReader();
        Assert.IsTrue(r.Read());
        return r.GetFieldValue<T>(0);
    }

    // ---- Files

    private const string Work = """
        CREATE TABLE p (id INTEGER PRIMARY KEY, place STRUCT(x INTEGER, "a b" STRUCT(z VARCHAR)), tags VARCHAR[], rate MAP(VARCHAR, DECIMAL(9,2)[]), either UNION(n INTEGER, s VARCHAR), three INTEGER[3], j JSON, big HUGEINT);
        INSERT INTO p VALUES (1, {'x': 5, 'a b': {'z': 'q'}}, ['a', NULL], MAP {'k': [1.5]}, 7, [1, 2, 3], '{"a": 1}', 12345678901234567890);
        INSERT INTO p (id, either) VALUES (2, union_value(s := 'text'));
        """;

    private static void Works(DnpDbConnection db)
    {
        Assert.AreEqual("{'x': 5, 'a b': {'z': q}} | [a, NULL] | {k=[1.50]} | 7 | [1, 2, 3] | 1 | 12345678901234567890", Run(db, "SELECT place::VARCHAR, tags::VARCHAR, rate::VARCHAR, either::VARCHAR, three::VARCHAR, j->>'a', big::VARCHAR FROM p WHERE id = 1"));
        Assert.AreEqual("s | text", Run(db, "SELECT union_tag(either)::VARCHAR, either.s FROM p WHERE id = 2"));
        Assert.AreEqual("STRUCT(x INTEGER, \"a b\" STRUCT(z VARCHAR)) | VARCHAR[] | MAP(VARCHAR, DECIMAL(9,2)[]) | UNION(n INTEGER, s VARCHAR) | INTEGER[3]", Run(db, "SELECT typeof(place), typeof(tags), typeof(rate), typeof(either), typeof(three) FROM p WHERE id = 1"));
        Assert.AreEqual("q", Run(db, "SELECT place.\"a b\".z FROM p WHERE place.x = 5"));
    }

    [TestMethod]
    public void NestedValues_SurviveReopening()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=DUCKDB")) { db.Execute(Work); Works(db); }
        // From the log, and then from the file that the first time wrote
        for (var i = 0; i < 2; i++) using (var db = Open($"File={File_};Close Delay=0")) Works(db);
    }

    private const string Schema = """
        CREATE TYPE mood AS ENUM ('sad', 'ok');
        CREATE SCHEMA app;
        CREATE SEQUENCE ids START 10;
        CREATE TABLE app.person (id INTEGER DEFAULT nextval('ids') PRIMARY KEY, name VARCHAR COLLATE NOCASE NOT NULL, twice AS (id * 2), feels mood DEFAULT 'ok', CHECK (id > 0));
        CREATE TABLE app.pet (id INTEGER, owner INTEGER REFERENCES app.person(id));
        CREATE TABLE seen (name VARCHAR);
        CREATE UNIQUE INDEX pet_id ON app.pet (id);
        CREATE VIEW app.names AS SELECT name FROM app.person;
        CREATE MACRO plus(a, b := 1) AS a + b;
        CREATE MACRO top_people(n) AS TABLE SELECT * FROM app.person ORDER BY id LIMIT n;
        CREATE TRIGGER note AFTER INSERT ON app.person REFERENCING NEW TABLE AS n FOR EACH STATEMENT INSERT INTO seen SELECT name FROM n;
        COMMENT ON TABLE app.person IS 'who';
        COMMENT ON COLUMN app.person.name IS 'what we call them';
        COMMENT ON COLUMN app.names.name IS 'of the view';
        CREATE TEMP TABLE mine (a INTEGER);
        CREATE TEMP MACRO only_here() AS 1;
        INSERT INTO app.person (name) VALUES ('Ann');
        """;

    private const string Shown = "SELECT string_agg(sql, ' ' ORDER BY sql) FROM (SELECT sql FROM duckdb_tables() UNION ALL SELECT sql FROM duckdb_indexes() UNION ALL SELECT sql FROM duckdb_views() WHERE NOT internal UNION ALL SELECT sql FROM duckdb_triggers())";

    [TestMethod]
    public void Definitions_SurviveReopening()
    {
        string before;
        using (var db = Open($"File={File_};Close Delay=0;Dialect=DUCKDB"))
        {
            db.Execute(Schema);
            Assert.AreEqual("1", Run(db, "SELECT only_here()"));
            db.Execute("DROP TABLE mine");
            before = Run(db, Shown);
        }
        // From the log, and then from the file that the first time wrote
        for (var i = 0; i < 2; i++)
            using (var db = Open($"File={File_};Close Delay=0"))
            {
                Assert.AreEqual(before, Run(db, Shown));
                Assert.AreEqual("who | what we call them | of the view", Run(db, "SELECT (SELECT comment FROM duckdb_tables() WHERE table_name = 'person'), (SELECT comment FROM duckdb_columns() WHERE table_name = 'person' AND column_name = 'name'), (SELECT comment FROM duckdb_columns() WHERE table_name = 'names')"));
                db.Execute($"INSERT INTO app.person (name) VALUES ('Bob{i}')");
                Assert.AreEqual($"{11 + i} | {22 + 2 * i} | ok", Run(db, $"SELECT id, twice, feels FROM app.person WHERE name = 'BOB{i}'"));
                Assert.AreEqual($"{2 + i} | 6 | 10", Run(db, "SELECT (SELECT count(*) FROM seen), plus(5), (SELECT id FROM top_people(1))"));
                StringAssert.StartsWith(Assert.ThrowsExactly<DnpDbException>(() => db.Execute("SELECT only_here()")).Message, "Catalog Error");
                Assert.ThrowsExactly<DnpDbException>(() => db.Execute("SELECT * FROM mine"));
                Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO app.pet VALUES (1, 99)"));
                Assert.ThrowsExactly<DnpDbException>(() => db.Execute("DROP TYPE mood"));
            }
    }

    [TestMethod]
    public void TemporaryObjects_BelongToOneConnection()
    {
        var name = "duck" + Guid.NewGuid().ToString("N");
        var text = Memory.Replace(":memory:", name);
        using var one = Open(text);
        using var two = Open(text);
        one.Execute("CREATE TABLE shared (a INTEGER); CREATE TEMP TABLE own (a INTEGER); INSERT INTO own VALUES (1); CREATE TEMP MACRO m() AS 7");
        Assert.AreEqual("1 | 7", Run(one, "SELECT a, m() FROM own"));
        Assert.AreEqual("0", Run(two, "SELECT count(*) FROM shared"));
        StringAssert.StartsWith(Assert.ThrowsExactly<DnpDbException>(() => two.Execute("SELECT * FROM own")).Message, "Catalog Error: Table with name own does not exist!");
        Assert.ThrowsExactly<DnpDbException>(() => two.Execute("SELECT m()"));
    }

    [TestMethod]
    public void Attach_ReadsAnotherFile()
    {
        using (var db = Open($"File={File_};Dialect=DUCKDB"))
            db.Execute("""
                CREATE SCHEMA app; CREATE TYPE app.mood AS ENUM ('ok', 'bad'); CREATE SEQUENCE app.s START 7;
                CREATE TABLE app.parent (id INTEGER PRIMARY KEY, name VARCHAR NOT NULL DEFAULT 'x', twice INTEGER GENERATED ALWAYS AS (id * 2));
                CREATE TABLE app.child (id INTEGER DEFAULT nextval('app.s'), parent INTEGER REFERENCES app.parent(id), m app.mood, l INTEGER[]);
                CREATE INDEX ix ON app.child (parent); CREATE VIEW app.v AS SELECT p.name, c.m FROM app.child c JOIN app.parent p ON p.id = c.parent; CREATE MACRO inc(x) AS x + 1;
                INSERT INTO app.parent VALUES (1, 'one'), (2, 'two'); INSERT INTO app.child (parent, m, l) VALUES (2, 'bad', [1, 2]);
                """);
        using var main = Open(Memory);
        main.Execute("CREATE TABLE t (a INTEGER); INSERT INTO t VALUES (2)");
        var refused = Assert.ThrowsExactly<DnpDbException>(() => main.Execute($"ATTACH '{File_}' AS src"));
        StringAssert.Contains(refused.Message, "READ_ONLY");
        main.Execute($"ATTACH '{File_}' AS src (READ_ONLY)");
        Assert.AreEqual("7 | 2 | bad | [1, 2] | two | 4", Run(main, "SELECT c.id, c.parent, c.m, c.l::VARCHAR, p.name, p.twice FROM src.app.child c JOIN src.app.parent p ON p.id = c.parent JOIN t ON t.a = p.id"));
        Assert.AreEqual("two | bad", Run(main, "SELECT * FROM src.app.v"));
        Assert.AreEqual("app | child\napp | parent\nmain | t", Run(main, "SELECT schema_name, table_name FROM duckdb_tables() ORDER BY ALL"));
        Assert.AreEqual("src | True", Run(main, "SELECT database_name, readonly::VARCHAR = 'true' FROM duckdb_databases() WHERE database_name = 'src'").Replace("TRUE", "True"));
        foreach (var sql in new[] { "INSERT INTO src.app.parent VALUES (3, 'three')", "DELETE FROM src.app.child", "DROP TABLE src.app.child", "CREATE TABLE src.app.n (a INTEGER)", "CREATE SCHEMA src.more" })
            StringAssert.Contains(Assert.ThrowsExactly<DnpDbException>(() => main.Execute(sql), sql).Message, "read-only mode");
        main.Execute("USE src.app");
        Assert.AreEqual("2", Run(main, "SELECT count(*) FROM parent"));
        main.Execute("USE memory; DETACH src");
        Assert.ThrowsExactly<DnpDbException>(() => main.Execute("SELECT * FROM src.app.child"));
    }

    [TestMethod]
    public void AttachedDatabases_StayOutOfTheFile()
    {
        using (var db = Open($"File={File_};Dialect=DUCKDB"))
        {
            db.Execute("ATTACH ':memory:' AS m; CREATE TABLE m.x (a INTEGER PRIMARY KEY); INSERT INTO m.x VALUES (1); CREATE TABLE kept AS FROM m.x");
            using (var tx = db.BeginTransaction()) { db.Execute("INSERT INTO m.x VALUES (2); INSERT INTO kept VALUES (2)"); tx.Rollback(); }
            Assert.AreEqual("1 | 1", Run(db, "SELECT (SELECT count(*) FROM m.x), (SELECT count(*) FROM kept)"));
        }
        using var again = Open($"File={File_};Dialect=DUCKDB");
        Assert.AreEqual("kept", Run(again, "SHOW TABLES"));
        Assert.ThrowsExactly<DnpDbException>(() => again.Execute("SELECT * FROM m.x"));
    }

    [TestMethod]
    public void Files_AreReadAgainEachTime()
    {
        using var db = Open(Memory);
        var file = Path.Combine(_folder, "x.csv").Replace('\\', '/');
        File.WriteAllText(file, "a\n1\n");
        db.Execute($"CREATE VIEW v AS SELECT * FROM '{file}'");
        Assert.AreEqual("1", Run(db, "SELECT * FROM v"));
        File.WriteAllText(file, "a\n5\n6\n");
        Assert.AreEqual("5\n6", Run(db, "SELECT * FROM v"));
        // A query that fails leaves the file that is there
        Assert.ThrowsExactly<DnpDbException>(() => db.Execute($"COPY (SELECT CASE WHEN range > 1 THEN error('no')::INTEGER ELSE 1 END AS a FROM range(5)) TO '{file}'"));
        Assert.AreEqual("a\n5\n6\n", File.ReadAllText(file));
        Assert.AreEqual(1, Directory.GetFiles(_folder).Length);
    }

    [TestMethod]
    public void Server_RefusesFilesUnlessAllowed()
    {
        using var server = DnpServer.Start(new() { Port = 0, Password = "x" });
        using var db = Open(server.ConnectionString(":memory:") + ";Dialect=DUCKDB");
        var file = Path.Combine(_folder, "x.csv").Replace('\\', '/');
        File.WriteAllText(file, "a\n1\n");
        foreach (var sql in new[]
        {
            $"SELECT * FROM '{file}'", $"SELECT * FROM read_csv('{file}')", $"SELECT * FROM read_text('{file}')", $"SELECT * FROM glob('{_folder}/*')", $"COPY (SELECT 1) TO '{file}2'", $"CREATE VIEW v AS FROM '{file}'",
            $"EXPORT DATABASE '{_folder}/e'", $"IMPORT DATABASE '{_folder}'", $"ATTACH '{file}' AS a (READ_ONLY)", "SET enable_external_access = true"
        })
            Assert.AreEqual("42501", Assert.ThrowsExactly<DnpDbException>(() => db.Execute(sql), sql).SqlState, sql);
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_folder).Length);
        db.Execute("ATTACH ':memory:' AS m; CREATE TABLE m.t (a INTEGER)");
    }

    // ---- What ISO SQL has and DuckDB does not

    [TestMethod]
    public void IdentityAndCascade_SurviveReopening()
    {
        using (var db = Open("File=" + File_ + ";Dialect=DUCKDB"))
        {
            db.Execute("""
                CREATE TABLE p (id INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, x INTEGER);
                CREATE TABLE c (id INTEGER PRIMARY KEY, p_id INTEGER, q INTEGER REFERENCES p (id) ON DELETE SET NULL);
                INSERT INTO p (x) VALUES (10), (20), (30);
                INSERT INTO c VALUES (1, 1, 2), (2, 3, 3);
                ALTER TABLE c ADD CONSTRAINT fk FOREIGN KEY (p_id) REFERENCES p (id) ON DELETE CASCADE
                """);
            Assert.AreEqual("23503", Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO c VALUES (3, 9, 1)")).SqlState);
        }
        var sql = "";
        using (var db = Open("File=" + File_ + ";Dialect=DUCKDB"))
        {
            db.Execute("INSERT INTO p (x) VALUES (40); DELETE FROM p WHERE x IN (10, 20)");
            Assert.AreEqual("3,4", Value<string>(db, "SELECT string_agg(id, ',' ORDER BY id) FROM p"));
            Assert.AreEqual(1L, Value<long>(db, "SELECT count(*) FROM c"));
            sql = Value<string>(db, "SELECT string_agg(sql, '' ORDER BY table_oid) FROM duckdb_tables()");
            Assert.AreEqual("CASCADE,SET NULL", Value<string>(db, "SELECT string_agg(delete_rule, ',' ORDER BY delete_rule) FROM information_schema.referential_constraints"));
            db.Execute("ALTER TABLE c DROP CONSTRAINT fk; INSERT INTO c VALUES (3, 9, NULL)");
            Assert.AreEqual("42704", Assert.ThrowsExactly<DnpDbException>(() => db.Execute("ALTER TABLE c DROP CONSTRAINT fk")).SqlState);
        }
        using var again = Open(Memory);
        again.Execute(sql);
        Assert.AreEqual(sql, Value<string>(again, "SELECT string_agg(sql, '' ORDER BY table_oid) FROM duckdb_tables()"));
    }

    // ---- Values in .NET

    private sealed class Place { public int X { get; set; } public string? Name { get; set; } }

    [TestMethod]
    public void NestedValues_AsDotNetHasThem()
    {
        using var db = Open(Memory);
        CollectionAssert.AreEqual(new List<int> { 1, 2 }, Value<List<int>>(db, "SELECT [1, 2]"));
        CollectionAssert.AreEqual(new[] { 1, 2 }, Value<int[]>(db, "SELECT [1, 2]"));
        CollectionAssert.AreEqual(new List<int?> { 1, null }, Value<List<int?>>(db, "SELECT [1, NULL]"));
        CollectionAssert.AreEqual(new List<int> { 3 }, Value<List<List<int>>>(db, "SELECT [[1, 2], [3]]")[1]);

        var struct_ = Value<Dictionary<string, object?>>(db, "SELECT {'a': 1, 'b': ['x'], 'c': NULL}");
        Assert.AreEqual(1, struct_["a"]);
        CollectionAssert.AreEqual(new List<string> { "x" }, (List<string>)struct_["b"]!);
        Assert.IsNull(struct_["c"]);

        var place = Value<Place>(db, "SELECT {'x': 4, 'name': 'here'}");
        Assert.AreEqual((4, "here"), (place.X, place.Name));

        var map = Value<Dictionary<string, int>>(db, "SELECT MAP {'a': 1, 'b': 2}");
        Assert.AreEqual(2, map["b"]);
        Assert.AreEqual(5, Value<object>(db, "SELECT union_value(n := 5)"));
    }

    [TestMethod]
    public void WholeNumbers_OfEverySize()
    {
        using var db = Open(Memory);
        Assert.AreEqual((Int128)12345678901234567890, Value<Int128>(db, "SELECT 12345678901234567890::HUGEINT"));
        Assert.AreEqual(ulong.MaxValue, Value<ulong>(db, "SELECT 18446744073709551615::UBIGINT"));
        Assert.AreEqual(6L, Value<long>(db, "SELECT sum(x) FROM (VALUES (1), (2), (3)) t(x)"));
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1::TINYINT, 1::USMALLINT, 1::UINTEGER, 1::HUGEINT, [1], {'a': 1}, MAP {1: 'a'}";
        using var r = command.ExecuteReader();
        Type[] types = [typeof(sbyte), typeof(ushort), typeof(uint), typeof(Int128), typeof(List<int>), typeof(Dictionary<string, object?>), typeof(Dictionary<int, string>)];
        r.Read();
        for (var i = 0; i < types.Length; i++)
        {
            Assert.AreEqual(types[i], r.GetFieldType(i));
            Assert.IsInstanceOfType(r.GetValue(i), types[i]);
        }
    }
}

[TestClass]
public class DuckDbThroughServerTests : DuckDbTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=DUCKDB"); }
