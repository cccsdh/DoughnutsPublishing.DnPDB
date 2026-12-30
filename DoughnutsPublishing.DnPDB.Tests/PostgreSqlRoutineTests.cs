using System.Data;
using System.Diagnostics;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Functions, procedures and triggers of PostgreSQL in files, in other processes and through .NET.</summary>
[TestClass]
public class PostgreSqlRoutineTests
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dnpdb_" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_folder, "a.db");

    [TestInitialize] public void Create() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Remove() => Directory.Delete(_folder, true);

    protected virtual string Memory => "Database=:memory:;Dialect=POSTGRESQL";

    private static DnpDbConnection Open(string text)
    {
        var c = new DnpDbConnection(text);
        c.Open();
        return c;
    }

    private static string Run(DnpDbConnection db, string sql) => SqlScriptTests.Run(db, sql);

    private const string Work = """
        CREATE SCHEMA app;
        CREATE TABLE app.item (id serial PRIMARY KEY, name text, price numeric(10,2), changed int NOT NULL DEFAULT 0);
        CREATE TABLE app.log (nr serial, what text);
        CREATE FUNCTION app.tax(p numeric, rate numeric DEFAULT 0.5) RETURNS numeric LANGUAGE sql IMMUTABLE AS $$ SELECT round(p * rate, 2) $$;
        CREATE FUNCTION app.tax(p text) RETURNS text LANGUAGE sql AS 'SELECT p || ''!''';
        CREATE FUNCTION app.stamp() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          NEW.changed := OLD.changed + 1;
          RETURN NEW;
        END $$;
        CREATE FUNCTION app.note() RETURNS trigger LANGUAGE plpgsql SET search_path = app AS $$
        DECLARE n int;
        BEGIN
          SELECT count(*) INTO n FROM made;
          INSERT INTO log (what) VALUES (TG_OP || ' ' || n || ' ' || TG_ARGV[0]);
          RETURN NULL;
        END $$;
        CREATE TRIGGER stamp BEFORE UPDATE OF name ON app.item FOR EACH ROW WHEN (NEW.name <> OLD.name) EXECUTE FUNCTION app.stamp();
        CREATE TRIGGER note AFTER INSERT ON app.item REFERENCING NEW TABLE AS made FOR EACH STATEMENT EXECUTE FUNCTION app.note('x''y');
        CREATE PROCEDURE app.add(name text, price numeric, INOUT total int DEFAULT 0) LANGUAGE plpgsql AS $$
        BEGIN
          INSERT INTO app.item (name, price) VALUES (add.name, add.price);
          SELECT count(*) INTO total FROM app.item;
          RAISE NOTICE 'there are %', total;
        END $$;
        CREATE VIEW app.names AS SELECT id, name FROM app.item;
        CREATE FUNCTION app.rename() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN UPDATE app.item SET name = 'v' || NEW.name WHERE id = NEW.id; RETURN NEW; END $$;
        CREATE TRIGGER rename INSTEAD OF UPDATE ON app.names FOR EACH ROW EXECUTE FUNCTION app.rename();
        ALTER TABLE app.item ADD CHECK (app.tax(price) < 100);
        """;

    private static void Works(DnpDbConnection db)
    {
        db.Execute("BEGIN");
        Assert.AreEqual("5.00 | 2.00 | x!", Run(db, "SELECT app.tax(10), app.tax(10, 0.2), app.tax('x'::text)"));
        Assert.AreEqual("1", Run(db, "CALL app.add('pen', 3)").Split('\n')[^1]);
        Assert.AreEqual("INSERT 1 x'y", Run(db, "SELECT what FROM app.log"));
        Assert.AreEqual("0", Run(db, "UPDATE app.item SET price = 4 RETURNING changed"));
        Assert.AreEqual("1", Run(db, "UPDATE app.item SET name = 'ink' RETURNING changed"));
        db.Execute("UPDATE app.names SET name = 'cup'");
        Assert.AreEqual("vcup | 2", Run(db, "SELECT name, changed FROM app.item"));
        StringAssert.StartsWith(Run(db, "INSERT INTO app.item (price) VALUES (500)"), "error 23514");
        db.Execute("ROLLBACK");
        Assert.AreEqual("note | note\nrename | rename\nstamp | stamp", Run(db, "SELECT t.tgname, p.proname FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid ORDER BY 1"));
    }

    [TestMethod]
    public void AFile_KeepsFunctionsAndTriggers()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=POSTGRESQL")) { db.Execute(Work); Works(db); }
        // First from the log, then from the snapshot
        for (var i = 0; i < 2; i++) using (var db = Open($"File={File_};Close Delay=0")) Works(db);
        using (var db = Open($"File={File_};Close Delay=0"))
        {
            db.Execute("ALTER TABLE app.item DISABLE TRIGGER stamp; DROP FUNCTION app.tax(text)");
            Assert.AreEqual("note | O\nrename | O\nstamp | D", Run(db, "SELECT tgname, tgenabled FROM pg_trigger ORDER BY 1"));
        }
        using var last = Open($"File={File_};Close Delay=0");
        Assert.AreEqual("note | O\nrename | O\nstamp | D", Run(last, "SELECT tgname, tgenabled FROM pg_trigger ORDER BY 1"));
        StringAssert.StartsWith(Run(last, "SELECT app.tax('x'::text)"), "error 42883");
        last.Execute("ALTER TABLE app.item ENABLE TRIGGER ALL; CREATE FUNCTION app.tax(p text) RETURNS text LANGUAGE sql AS 'SELECT p || ''!'''");
        Works(last);
    }

    [TestMethod]
    public void AnotherProcess_SeesFunctionsAndTriggers()
    {
        using (var db = Open($"File={File_};Close Delay=0;Dialect=POSTGRESQL")) db.Execute(Work);
        using var p = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.DnPDB.TestHost.dll"), File_, "shell"])
            { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            Assert.AreEqual("open", p.StandardOutput.ReadLine());
            Assert.AreEqual("ok", Ask("INSERT INTO app.item (name, price) VALUES ('pen', 3)"));
            using var db = Open($"File={File_}");
            Assert.AreEqual("INSERT 1 x'y", Run(db, "SELECT what FROM app.log"));
            db.Execute("CREATE OR REPLACE FUNCTION app.tax(p numeric, rate numeric DEFAULT 0.5) RETURNS numeric LANGUAGE sql IMMUTABLE AS $$ SELECT 7.0 $$");
            Assert.AreEqual("7.0", Ask("SELECT app.tax(10)"));
            Assert.AreEqual("ok", Ask("UPDATE app.item SET name = 'ink'"));
            Assert.AreEqual("1", Run(db, "SELECT changed FROM app.item"));
        }
        finally { p.Kill(); p.WaitForExit(); }
        using var after = Open($"File={File_};Close Delay=0");
        Assert.AreEqual("ink | 7.0", Run(after, "SELECT name, app.tax(1) FROM app.item"));

        string? Ask(string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); return p.StandardOutput.ReadLine(); }
    }

    [TestMethod]
    public void Clone_HasFunctionsAndTriggers()
    {
        using var database = new DnpDatabase(null, DnpDialect.PostgreSql);
        using (var db = Open(database.ConnectionString)) db.Execute(Work);
        using var clone = database.Clone();
        using (var db = Open(clone.ConnectionString)) { Works(db); db.Execute("DROP TRIGGER stamp ON app.item"); }
        using (var db = Open(database.ConnectionString)) Works(db);
    }

    // ---- Through .NET

    private static DnpDbCommand Procedure(DnpDbConnection db, string name, params DnpDbParameter[] parameters)
    {
        var c = db.CreateCommand();
        (c.CommandText, c.CommandType) = (name, CommandType.StoredProcedure);
        foreach (var p in parameters) c.Parameters.Add(p);
        return c;
    }

    [TestMethod]
    public async Task AStoredProcedure_IsCalled()
    {
        using var db = Open(Memory);
        db.Execute(Work);
        var total = new DnpDbParameter("total", 0) { Direction = ParameterDirection.InputOutput };
        using (var c = Procedure(db, "app.add", new("price", 2.5m), new("@name", "pen"), total)) Assert.AreEqual(-1, c.ExecuteNonQuery());
        Assert.AreEqual(1, total.Value);
        // By place, and through a scalar
        using (var c = Procedure(db, "app.add", new("", "ink"), new("", 3m))) Assert.AreEqual(2, await c.ExecuteScalarAsync());

        db.Execute("CREATE PROCEDURE \"Both\"(a int, OUT \"Twice\" int, OUT word text) LANGUAGE plpgsql AS $$ BEGIN \"Twice\" := a * 2; word := 'w' || a; END $$");
        DnpDbParameter twice = new("Twice", null) { Direction = ParameterDirection.Output }, word = new("word", null) { Direction = ParameterDirection.Output };
        using (var c = Procedure(db, "\"Both\"", new("a", 4), word, twice)) await c.ExecuteNonQueryAsync();
        Assert.AreEqual("8 w4", $"{twice.Value} {word.Value}");
        twice = new("", null) { Direction = ParameterDirection.Output };
        word = new("", null) { Direction = ParameterDirection.Output };
        using (var c = Procedure(db, "\"Both\"", new("", 5), twice, word)) c.ExecuteNonQuery();
        Assert.AreEqual("10 w5", $"{twice.Value} {word.Value}");

        using (var c = Procedure(db, "missing")) Assert.AreEqual("42883", Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery()).SqlState);
        using (var c = Procedure(db, "app.add(1); DROP TABLE app.item")) Assert.ThrowsExactly<DnpDbException>(() => c.ExecuteNonQuery());
    }

    [TestMethod]
    public void Notices_ReachTheConnection()
    {
        using var db = Open(Memory);
        var said = new List<string>();
        db.InfoMessage += (_, e) => said.Add(e.Message);
        db.Execute("DO $$ BEGIN RAISE NOTICE 'one %', 1; RAISE DEBUG 'quiet'; RAISE WARNING 'two'; END $$");
        Assert.AreEqual("one 1,two", string.Join(",", said));
        said.Clear();
        db.Execute("CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RAISE NOTICE 'here'; RETURN 1; END $$");
        Assert.AreEqual("1", Run(db, "SELECT f()").Split('\n')[^1]);
        var error = Assert.ThrowsExactly<DnpDbException>(() => db.Execute("DO $$ BEGIN RAISE NOTICE 'before'; RAISE EXCEPTION 'no %', 'way' USING ERRCODE = 'AB123', HINT = 'think', DETAIL = 'more'; END $$"));
        Assert.AreEqual("AB123 no way think more", $"{error.SqlState} {error.Message} {error.Hint} {error.Detail}");
        Assert.AreEqual("here,before", string.Join(",", said));
    }

    [TestMethod]
    public void Errors_SayWhatTheyAreAbout()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE a (id int PRIMARY KEY, n int NOT NULL CONSTRAINT small CHECK (n < 5), code text CONSTRAINT one_code UNIQUE); CREATE TABLE b (a_id int CONSTRAINT b_to_a REFERENCES a); INSERT INTO a VALUES (1, 1, 'x'); INSERT INTO b VALUES (1)");
        Assert.AreEqual("23505 public a  one_code", About("INSERT INTO a VALUES (2, 1, 'x')"));
        Assert.AreEqual("23514 public a  small", About("INSERT INTO a VALUES (2, 7, 'y')"));
        Assert.AreEqual("23502 public a n ", About("INSERT INTO a VALUES (2, NULL, 'y')"));
        Assert.AreEqual("23503 public b  b_to_a", About("INSERT INTO b VALUES (2)"));
        Assert.AreEqual("23503 public b  b_to_a", About("DELETE FROM a"));
        Assert.AreEqual("P0001  own c k", About("DO $$ BEGIN RAISE EXCEPTION 'x' USING TABLE = 'own', COLUMN = 'c', CONSTRAINT = 'k'; END $$"));

        string About(string sql)
        {
            var e = Assert.ThrowsExactly<DnpDbException>(() => db.Execute(sql));
            return $"{e.SqlState} {e.SchemaName} {e.TableName} {e.ColumnName} {e.ConstraintName}";
        }
    }

    [TestMethod]
    public void Rows_OfAFunction_CanBeReadWhileOthersRun()
    {
        using var db = Open(Memory);
        db.Execute("CREATE TABLE t (n int); INSERT INTO t SELECT generate_series(1, 5); CREATE FUNCTION up(top int) RETURNS SETOF int LANGUAGE plpgsql AS $$ DECLARE r record; BEGIN FOR r IN SELECT n FROM t WHERE n <= top ORDER BY n LOOP RETURN NEXT r.n * 10; END LOOP; END $$");
        using var c = db.CreateCommand();
        c.CommandText = "SELECT * FROM up(@top)";
        c.Parameters.Add(new DnpDbParameter("top", 3));
        using var r = c.ExecuteReader();
        var sum = 0;
        while (r.Read()) sum += r.GetInt32(0);
        Assert.AreEqual(60, sum);
    }

    // As dotnet ef migrations script --idempotent writes it with Npgsql's provider
    [TestMethod]
    public void AMigrationScript_CanRunTwice()
    {
        const string script = """
            CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                "MigrationId" character varying(150) NOT NULL,
                "ProductVersion" character varying(32) NOT NULL,
                CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
            );

            START TRANSACTION;

            DO $EF$
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20240101000000_First') THEN
                CREATE TABLE "Blogs" (
                    "Id" integer GENERATED BY DEFAULT AS IDENTITY,
                    "Url" text NOT NULL,
                    "Tags" text[] NOT NULL DEFAULT ARRAY[]::text[],
                    CONSTRAINT "PK_Blogs" PRIMARY KEY ("Id")
                );
                END IF;
            END $EF$;

            DO $EF$
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20240101000000_First') THEN
                CREATE UNIQUE INDEX "IX_Blogs_Url" ON "Blogs" ("Url");
                END IF;
            END $EF$;

            DO $EF$
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20240101000000_First') THEN
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ('20240101000000_First', '10.0.0');
                END IF;
            END $EF$;
            COMMIT;

            START TRANSACTION;

            DO $EF$
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20240202000000_Second') THEN
                ALTER TABLE "Blogs" ADD "Rating" integer NOT NULL DEFAULT 3;
                END IF;
            END $EF$;

            DO $EF$
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20240202000000_Second') THEN
                INSERT INTO "Blogs" ("Id", "Url")
                VALUES (1, 'a');
                PERFORM setval(
                    pg_get_serial_sequence('"Blogs"', 'Id'),
                    GREATEST(
                        (SELECT MAX("Id") FROM "Blogs") + 1,
                        nextval(pg_get_serial_sequence('"Blogs"', 'Id'))),
                    false);
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ('20240202000000_Second', '10.0.0');
                END IF;
            END $EF$;
            COMMIT;
            """;
        using var db = Open(Memory);
        for (var i = 0; i < 2; i++) db.Execute(script);
        Assert.AreEqual("2 | b | 3", Run(db, "INSERT INTO \"Blogs\" (\"Url\") VALUES ('b') RETURNING \"Id\", \"Url\", \"Rating\""));
        Assert.AreEqual("2", Run(db, "SELECT count(*) FROM \"__EFMigrationsHistory\""));
    }
}

[TestClass]
public class PostgreSqlRoutinesThroughServerTests : PostgreSqlRoutineTests { protected override string Memory => SharedServer.Through("Database=:memory:;Dialect=POSTGRESQL"); }
