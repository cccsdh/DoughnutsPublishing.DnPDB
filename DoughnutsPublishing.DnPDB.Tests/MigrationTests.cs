using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Migrations as dotnet ef writes them, and the statements for the differences between two models.</summary>
[TestClass]
public class MigrationTests
{
    // ---- Written migrations, up and down

    public class Migrated(DbContextOptions<Migrated> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model) => Second(model);
        internal static void Second(ModelBuilder model) => model.Entity("Person", b =>
        {
            b.Property<int>("Id").ValueGeneratedOnAdd();
            b.Property<string>("FullName").IsRequired().HasMaxLength(50);
            b.Property<int>("Age").HasDefaultValue(18);
            b.HasKey("Id");
            b.HasIndex("FullName").IsUnique();
            b.ToTable("People");
            b.HasData(new { Id = 1000, FullName = "Ann", Age = 30 });
        });
    }

    [DbContext(typeof(Migrated)), Migration("20240101000000_First")]
    public class First : Migration
    {
        protected override void BuildTargetModel(ModelBuilder model) => model.Entity("Person", b =>
        {
            b.Property<int>("Id").ValueGeneratedOnAdd();
            b.Property<string>("Name").HasMaxLength(50);
            b.ToTable("People");
        });

        protected override void Up(MigrationBuilder m) => m.CreateTable("People",
            t => new { Id = t.Column<int>("INTEGER", nullable: false).Annotation("DnPDB:Identity", true), Name = t.Column<string>("VARCHAR(50)", maxLength: 50, nullable: true) },
            constraints: t => t.PrimaryKey("PK_People", x => x.Id));
        protected override void Down(MigrationBuilder m) => m.DropTable("People");
    }

    [DbContext(typeof(Migrated)), Migration("20240102000000_Second")]
    public class SecondMigration : Migration
    {
        protected override void BuildTargetModel(ModelBuilder model) => Migrated.Second(model);

        protected override void Up(MigrationBuilder m)
        {
            m.RenameColumn("Name", "People", "FullName");
            m.AlterColumn<string>("FullName", "People", "VARCHAR(50)", maxLength: 50, nullable: false, defaultValue: "", oldClrType: typeof(string), oldType: "VARCHAR(50)", oldMaxLength: 50, oldNullable: true);
            m.AddColumn<int>("Age", "People", "INTEGER", nullable: false, defaultValue: 18);
            m.CreateIndex("IX_People_FullName", "People", "FullName", unique: true);
            m.InsertData("People", ["Id", "Age", "FullName"], [1000, 30, "Ann"]);
        }

        protected override void Down(MigrationBuilder m)
        {
            m.DeleteData("People", "Id", 1000);
            m.DropIndex("IX_People_FullName", "People");
            m.DropColumn("Age", "People");
            m.AlterColumn<string>("FullName", "People", "VARCHAR(50)", maxLength: 50, nullable: true, oldClrType: typeof(string), oldType: "VARCHAR(50)", oldMaxLength: 50);
            m.RenameColumn("FullName", "People", "Name");
        }
    }

    private static DbContextOptions<Migrated> Options(string text) => new DbContextOptionsBuilder<Migrated>().UseDnPDB(text).ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)).Options;

    [TestMethod]
    [DataRow("Database=")]
    [DataRow("File=")]
    [DataRow("Dialect=DB2;Database=")]
    [DataRow("Dialect=SQLSERVER;Database=")]
    [DataRow("Dialect=POSTGRESQL;Database=")]
    [DataRow("Dialect=MYSQL;Database=")]
    [DataRow("Dialect=ORACLE;Database=")]
    [DataRow("Dialect=DUCKDB;Database=")]
    [DataRow("Dialect=FIREBIRD;Database=")]
    public async Task Migrate_UpDownAndUp(string kind)
    {
        var text = kind + (kind == "File=" ? Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db") : Guid.NewGuid().ToString());
        await using var db = new Migrated(Options(text));
        Assert.AreEqual(2, (await db.Database.GetPendingMigrationsAsync()).Count());
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("First");
        // MySQL has backticks for names, and CONCAT
        string Sql(string text) => kind.Contains("MYSQL") ? text.Replace('"', '`') : text;
        // In Oracle '' is NULL, so it is no default for a column that must have a value
        var oracle = kind.Contains("ORACLE");
        var firebird = kind.Contains("FIREBIRD");
        foreach (var rows in firebird ? new[] { "('Bob')", "(NULL)" } : [$"('Bob'), ({(oracle ? "'Cid'" : "NULL")})"]) await db.Database.ExecuteSqlRawAsync(Sql($"INSERT INTO \"People\"(\"Name\") VALUES {rows}"));
        db.Database.Migrate();
        Assert.AreEqual("", string.Join(',', db.Database.GetPendingMigrations()));
        Assert.AreEqual(oracle ? "Ann|30,Bob|18,Cid|18" : "Ann|30,Bob|18,|18", string.Join(',', db.Database.SqlQueryRaw<string>(kind.Contains("MYSQL") ? "SELECT CONCAT(FullName, '|', Age) AS Value FROM People" : "SELECT \"FullName\" || '|' || CAST(\"Age\" AS VARCHAR(5)) AS \"Value\" FROM \"People\"").AsEnumerable().Order(StringComparer.Ordinal)));
        await migrator.MigrateAsync("First");
        Assert.AreEqual(2, db.Database.SqlQueryRaw<long>(Sql("SELECT COUNT(\"Id\") AS \"Value\" FROM \"People\"")).Single());
        await migrator.MigrateAsync("0");
        Assert.AreEqual(0, db.Database.SqlQueryRaw<long>(firebird ? "SELECT COUNT(*) AS \"Value\" FROM RDB$RELATIONS WHERE RDB$RELATION_NAME = 'People'" : Sql("SELECT COUNT(*) AS \"Value\" FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'People'")).Single());
        await migrator.MigrateAsync();
        Assert.IsTrue(await db.Database.EnsureDeletedAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManyMigrators_ApplyEachMigrationOnce(bool server)
    {
        using var database = new DnpDatabase();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await using var db = new Migrated(Options(server ? SharedServer.Through(database.ConnectionString) : database.ConnectionString));
            await db.Database.MigrateAsync();
        })));
        await using var check = new Migrated(Options(database.ConnectionString));
        Assert.AreEqual(2, check.Database.GetAppliedMigrations().Count());
    }

    [TestMethod]
    public void IdempotentScript_IsRefused()
    {
        using var db = new Migrated(Options("Database=x"));
        StringAssert.Contains(db.GetService<IMigrator>().GenerateScript(), "CREATE TABLE \"People\"");
        StringAssert.Contains(Assert.ThrowsExactly<NotSupportedException>(() => db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent)).Message, "idempotent");
    }

    // ---- Differences between models

    private sealed class Shape(DbContextOptions options, Action<ModelBuilder> build) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model) => build(model);
    }

    private static Shape Context(DnpDbConnection connection, Action<ModelBuilder> build) =>
        new(new DbContextOptionsBuilder().UseDnPDB(connection).EnableServiceProviderCaching(false).Options, build);

    private static void Change(DnpDbConnection connection, Action<ModelBuilder>? from, Action<ModelBuilder> to)
    {
        using var source = from == null ? null : Context(connection, from);
        using var target = Context(connection, to);
        IModel Design(DbContext c) => c.GetService<IDesignTimeModel>().Model;
        var operations = target.GetService<IMigrationsModelDiffer>().GetDifferences(source == null ? null : Design(source).GetRelationalModel(), Design(target).GetRelationalModel());
        foreach (var command in target.GetService<IMigrationsSqlGenerator>().Generate(operations, Design(target)))
        {
            try { command.ExecuteNonQuery(target.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalConnection>()); }
            catch (Exception ex) { Assert.Fail($"{command.CommandText}\n{ex.Message}"); }
        }
    }

    private static string Describe(DnpDbConnection db) => string.Join("\n", new[]
    {
        "SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, IS_NULLABLE, COLUMN_DEFAULT, IS_IDENTITY, GENERATION_EXPRESSION FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA <> 'INFORMATION_SCHEMA' ORDER BY 1, 2, 3",
        "SELECT TABLE_NAME, CONSTRAINT_NAME, CONSTRAINT_TYPE FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS ORDER BY 1, 2",
        "SELECT TABLE_NAME, INDEX_NAME, COLUMN_NAME, ORDINAL_POSITION FROM INFORMATION_SCHEMA.INDEX_COLUMNS ORDER BY 1, 2, 4",
        "SELECT * FROM INFORMATION_SCHEMA.REFERENTIAL_CONSTRAINTS ORDER BY 3",
        "SELECT SEQUENCE_SCHEMA, SEQUENCE_NAME, INCREMENT, MAXIMUM_VALUE FROM INFORMATION_SCHEMA.SEQUENCES ORDER BY 1, 2"
    }.Select(q => SqlScriptTests.Run(db, q)));

    private static readonly Action<ModelBuilder>[] Shapes =
    [
        m => m.Entity("T", b => { b.Property<int>("Id"); b.Property<string>("A").HasMaxLength(10); b.Property<int?>("B"); }),
        m => m.Entity("T", b =>
        {
            b.Property<int>("Id");
            b.Property<string>("A").HasMaxLength(20).IsRequired().HasDefaultValue("a'b");
            b.Property<long>("B").HasDefaultValueSql("5 + 5");
            b.Property<int>("C").HasComputedColumnSql("\"B\" * 2");
            b.HasIndex("A", "B").IsDescending(true, false);
            b.HasAlternateKey("B");
            b.ToTable(t => t.HasCheckConstraint("CK_B", "\"B\" > 0"));
        }),
        m =>
        {
            m.HasSequence<int>("Seq").StartsAt(5).IncrementsBy(2).HasMax(1000);
            m.Entity("P", b => { b.Property<Guid>("Id"); b.ToTable("Parents", "other"); });
            m.Entity("T", b =>
            {
                b.Property<int>("Id").ValueGeneratedNever();
                b.Property<string>("A");
                b.Property<decimal?>("B").HasPrecision(12, 3);
                b.Property<int>("C").HasDefaultValueSql("2 + 3");
                b.Property<Guid?>("PId");
                b.HasOne("P").WithMany().HasForeignKey("PId").OnDelete(DeleteBehavior.Cascade);
                b.ToTable("Renamed", "moved");
            });
        }
    ];

    // Oracle has no schemas for the third
    [TestMethod]
    [DataRow("", 3)]
    [DataRow(";Dialect=ORACLE", 2)]
    public void EveryChange_GivesWhatCreatingWouldGive(string dialect, int shapes)
    {
        for (var i = 0; i < shapes; i++)
        {
            for (var j = 0; j < shapes; j++)
            {
                using var fresh = new DnpDbConnection("Database=:memory:" + dialect);
                using var changed = new DnpDbConnection("Database=:memory:" + dialect);
                fresh.Open();
                changed.Open();
                Change(fresh, null, Shapes[j]);
                Change(changed, null, Shapes[i]);
                Change(changed, Shapes[i], Shapes[j]);
                Assert.AreEqual(Describe(fresh), Describe(changed), $"from {i} to {j}");
            }
        }
    }

    [TestMethod]
    public void Firebird_GetsItsOwnDefinitions()
    {
        using var connection = new DnpDbConnection("Database=:memory:;Dialect=FIREBIRD");
        connection.Open();
        Action<ModelBuilder>[] shapes =
        [
            m => m.Entity("T", b => { b.Property<int>("Id"); b.Property<string>("A").HasMaxLength(10); b.Property<int?>("B"); }),
            m =>
            {
                m.HasSequence<int>("Seq").StartsAt(5).IncrementsBy(2);
                m.Entity("P", b => { b.Property<Guid>("Id"); b.ToTable("Parents", "other"); });
                m.Entity("T", b =>
                {
                    b.Property<int>("Id").ValueGeneratedNever();
                    b.Property<string>("A").HasMaxLength(20).IsRequired().HasDefaultValue("a'b");
                    b.Property<long>("B").HasDefaultValue(10L);
                    b.Property<long>("C").HasComputedColumnSql("\"B\" * 2");
                    b.Property<Guid?>("PId");
                    b.HasOne("P").WithMany().HasForeignKey("PId").OnDelete(DeleteBehavior.Restrict);
                    b.HasIndex("A", "B").IsDescending();
                    b.HasIndex("B").IsUnique().HasFilter("\"B\" > 5");
                    b.ToTable(t => t.HasCheckConstraint("CK_B", "\"B\" > 0"));
                });
            }
        ];
        Change(connection, null, shapes[0]);
        connection.Execute("INSERT INTO \"T\" (\"A\") VALUES (NULL)");
        Change(connection, shapes[0], shapes[1]);
        Assert.AreEqual("1|a'b|10|20", SqlScriptTests.Run(connection, "SELECT \"Id\" || '|' || \"A\" || '|' || \"B\" || '|' || \"C\" FROM \"T\""));
        Assert.AreEqual("5", SqlScriptTests.Run(connection, "SELECT NEXT VALUE FOR \"Seq\" FROM RDB$DATABASE"));
        Assert.AreEqual("2", SqlScriptTests.Run(connection, "SELECT COUNT(*) FROM RDB$INDICES WHERE RDB$INDEX_TYPE = 1 OR RDB$CONDITION_SOURCE IS NOT NULL"));
        Change(connection, shapes[1], m => m.Entity("T", b => { b.Property<int>("Id").ValueGeneratedNever(); b.Property<string>("A").HasMaxLength(20); }));
        Assert.AreEqual("1", SqlScriptTests.Run(connection, "SELECT COUNT(*) FROM RDB$RELATIONS WHERE RDB$SYSTEM_FLAG = 0"));
        StringAssert.Contains(Assert.ThrowsExactly<NotSupportedException>(() => Change(connection, m => m.Entity("T", b => b.Property<int>("Id")), m => m.Entity("T", b => { b.Property<int>("Id"); b.ToTable("New"); }))).Message, "rename");
    }

    [TestMethod]
    public void Renames_KeepTheData()
    {
        using var connection = new DnpDbConnection();
        connection.Open();
        connection.Execute("CREATE TABLE \"A\"(\"Id\" INTEGER PRIMARY KEY, \"X\" INTEGER); INSERT INTO \"A\" VALUES (1, 2); CREATE INDEX \"I\" ON \"A\"(\"X\"); CREATE SEQUENCE \"S\"; CREATE SCHEMA \"n\"");
        using var db = Context(connection, _ => { });
        MigrationOperation[] operations =
        [
            new RenameColumnOperation { Table = "A", Name = "X", NewName = "Y" }, new RenameIndexOperation { Table = "A", Name = "I", NewName = "J" }, new RenameTableOperation { Name = "A", NewName = "B", NewSchema = "n" },
            new RenameSequenceOperation { Name = "S", NewName = "S2", NewSchema = "n" }, new RestartSequenceOperation { Name = "S2", Schema = "n", StartValue = 7 }, new RenameTableOperation { Name = "B", Schema = "n", NewName = "B" }
        ];
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(operations)) connection.Execute(command.CommandText);
        Assert.AreEqual("2", SqlScriptTests.Run(connection, "SELECT \"Y\" FROM PUBLIC.\"B\""));
        Assert.AreEqual("7", SqlScriptTests.Run(connection, "VALUES NEXT VALUE FOR \"n\".\"S2\""));
    }
}
