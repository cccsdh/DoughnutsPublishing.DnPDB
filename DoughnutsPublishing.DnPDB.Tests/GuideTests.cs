using System.Data;
using System.Data.Common;
using DoughnutsPublishing.DnPDB;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

// The examples of docs/guide.md. TheGuideShowsTheseExamples compares the two: change them together.
namespace DoughnutsPublishing.DnPDB.Tests.Guide;

// ---- What all examples share

public class Order
{
    public int Id { get; set; }
    public string Customer { get; set; } = "";
    public decimal Total { get; set; }
}

public class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Order>().Property(o => o.Customer).HasMaxLength(50);
        model.Entity<Order>().Property(o => o.Total).HasPrecision(10, 2);
    }
}

public static class DbExtensions
{
    public static DbCommand Command(this DbConnection db, string sql, params (string Name, object Value)[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            (parameter.ParameterName, parameter.Value) = (name, value);
            command.Parameters.Add(parameter);
        }
        return command;
    }
}

public static class TestDatabase
{
    // Runs the schema script once. Each test then takes a copy with Clone()
    public static Lazy<DnpDatabase> From(DnpDialect dialect, string script) => new(() =>
    {
        var database = new DnpDatabase(null, dialect);
        using var db = database.OpenConnection();
        db.Execute(script);
        return database;
    });
}

// ---- The first test

[TestClass]
public class FirstTests
{
    [TestMethod]
    public void AnOrderNeedsAPositiveTotal()
    {
        using var db = new DnpDbConnection("Database=:memory:;Dialect=SQLSERVER");
        db.Open();
        db.Execute("CREATE TABLE Orders (Id INT IDENTITY PRIMARY KEY, Total MONEY NOT NULL CHECK (Total > 0))");

        var error = Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO Orders (Total) VALUES (0)"));

        Assert.AreEqual(547, error.Number); // SQL Server's number for a broken CHECK
    }
}

// ---- Entity Framework Core, the same on every dialect

public class OrderService(ShopContext shop)
{
    public async Task<int> PlaceAsync(string customer, decimal total)
    {
        var order = new Order { Customer = customer, Total = total };
        shop.Orders.Add(order);
        await shop.SaveChangesAsync();
        return order.Id;
    }

    public Task<List<string>> BestCustomersAsync(int count) => shop.Orders
        .GroupBy(o => o.Customer)
        .OrderByDescending(g => g.Sum(o => o.Total))
        .Select(g => g.Key)
        .Take(count)
        .ToListAsync();
}

[TestClass]
public class OrderServiceTests
{
    [TestMethod]
    [DataRow("DB2"), DataRow("SQLSERVER"), DataRow("POSTGRESQL"), DataRow("MYSQL"), DataRow("ORACLE"), DataRow("DUCKDB"), DataRow("FIREBIRD")]
    public async Task BestCustomers_ComeFirst(string dialect)
    {
        using var database = new DnpDatabase(null, Enum.Parse<DnpDialect>(dialect, ignoreCase: true));
        var options = new DbContextOptionsBuilder<ShopContext>().UseDnPDB(database.ConnectionString).Options;

        using (var shop = new ShopContext(options))
        {
            shop.Database.EnsureCreated();
            var service = new OrderService(shop);
            await service.PlaceAsync("Ann", 20);
            await service.PlaceAsync("Bob", 50);
            await service.PlaceAsync("Ann", 40);
        }

        // A new context reads what was really saved
        using (var shop = new ShopContext(options))
            CollectionAssert.AreEqual(new[] { "Ann", "Bob" }, await new OrderService(shop).BestCustomersAsync(5));
    }

    private static IServiceCollection ProductionServices() =>
        new ServiceCollection().AddDbContext<ShopContext>(o => o.UseDnPDB("Server=production.invalid;Database=shop")).AddScoped<OrderService>();

    [TestMethod]
    public async Task TheApplicationsServices_UseTheTestDatabase()
    {
        using var database = new DnpDatabase(null, DnpDialect.SqlServer);
        var services = ProductionServices(); // what Program.cs registers, with UseSqlServer

        services.RemoveAll<DbContextOptions<ShopContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<ShopContext>>();
        services.AddDbContext<ShopContext>(o => o.UseDnPDB(database.ConnectionString));

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ShopContext>().Database.EnsureCreated();
        Assert.AreEqual(1, await scope.ServiceProvider.GetRequiredService<OrderService>().PlaceAsync("Ann", 20));
    }

    [TestMethod]
    public void AnotherProcess_CanUseTheTestDatabase()
    {
        using var database = new DnpDatabase("shop-under-test", DnpDialect.PostgreSql);
        using var server = DnpServer.Start(new DnpServerOptions { Port = 0 }); // 0 takes a free port
        var connectionString = server.ConnectionString("shop-under-test"); // give this to the application

        using var application = new DnpDbConnection(connectionString);
        application.Open();
        application.Execute("CREATE TABLE orders (id serial PRIMARY KEY, total numeric); INSERT INTO orders (total) VALUES (12.5)");

        using var test = database.OpenConnection();
        Assert.AreEqual(12.5m, test.Command("SELECT total FROM orders").ExecuteScalar());
    }
}

// ---- SQL Server

public sealed class SqlServerOrders(DbConnection db)
{
    public int Add(string customer, decimal total)
    {
        using var command = db.Command("dbo.AddOrder", ("@customer", customer), ("@total", total));
        command.CommandType = CommandType.StoredProcedure;
        var id = command.CreateParameter();
        (id.ParameterName, id.DbType, id.Direction) = ("@id", DbType.Int32, ParameterDirection.Output);
        command.Parameters.Add(id);
        command.ExecuteNonQuery();
        return (int)id.Value!;
    }

    public string? Largest() => (string?)db.Command("SELECT TOP (1) Customer FROM dbo.Orders WITH (NOLOCK) ORDER BY Total DESC").ExecuteScalar();
}

[TestClass]
public class SqlServerGuideTests
{
    private static readonly Lazy<DnpDatabase> Shop = TestDatabase.From(DnpDialect.SqlServer, """
        CREATE TABLE [dbo].[Orders] (
            [Id]       INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Orders] PRIMARY KEY CLUSTERED,
            [Customer] NVARCHAR(50) NOT NULL,
            [Total]    DECIMAL(10,2) NOT NULL,
            [Placed]   DATETIME2 NOT NULL CONSTRAINT [DF_Placed] DEFAULT (SYSUTCDATETIME())
        ) ON [PRIMARY]
        GO
        CREATE PROCEDURE dbo.AddOrder @customer NVARCHAR(50), @total DECIMAL(10,2), @id INT = NULL OUTPUT AS
        BEGIN
            SET NOCOUNT ON;
            IF @total <= 0 THROW 50001, 'The total must be positive.', 1;
            INSERT INTO dbo.Orders (Customer, Total) VALUES (@customer, @total);
            SET @id = SCOPE_IDENTITY();
        END
        GO
        """);

    [TestMethod]
    public void TheProcedure_AddsAnOrder()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new SqlServerOrders(db);

        Assert.AreEqual(1, orders.Add("Ann", 20));
        Assert.AreEqual(2, orders.Add("Bob", 50));
        Assert.AreEqual("Bob", orders.Largest());
    }

    [TestMethod]
    public void TheProcedure_RefusesATotalOfZero()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();

        var error = Assert.ThrowsExactly<DnpDbException>(() => new SqlServerOrders(db).Add("Ann", 0));

        Assert.AreEqual(50001, error.Number);
    }

    [TestMethod]
    public void EntityFramework_WorksWithTheProcedure()
    {
        using var database = Shop.Value.Clone();
        using var shop = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseDnPDB(database.ConnectionString).Options);

        shop.Database.ExecuteSql($"EXEC dbo.AddOrder @customer = {"Ann"}, @total = {20m}");
        shop.Orders.Add(new Order { Customer = "Bob", Total = 50 });
        shop.SaveChanges();

        // Strings compare without regard to case, as in SQL Server
        Assert.AreEqual(20, shop.Orders.Single(o => o.Customer == "ANN").Total);
        Assert.AreEqual("Bob", shop.Orders.FromSql($"SELECT TOP (1) * FROM [dbo].[Orders] ORDER BY [Total] DESC").Single().Customer);
    }

    [TestMethod]
    public void TheScriptOfTheMigrations_Runs()
    {
        // From: dotnet ef migrations script
        var script = """
            IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
            BEGIN
                CREATE TABLE [__EFMigrationsHistory] (
                    [MigrationId] nvarchar(150) NOT NULL,
                    [ProductVersion] nvarchar(32) NOT NULL,
                    CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
                );
            END;
            GO

            BEGIN TRANSACTION;
            CREATE TABLE [Orders] (
                [Id] int NOT NULL IDENTITY,
                [Customer] nvarchar(50) NOT NULL,
                [Total] decimal(10,2) NOT NULL,
                CONSTRAINT [PK_Orders] PRIMARY KEY ([Id])
            );

            INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
            VALUES (N'20270101120000_First', N'10.0.16');

            COMMIT;
            GO
            """;
        using var database = new DnpDatabase(null, DnpDialect.SqlServer);
        using (var db = database.OpenConnection()) db.Execute(script);

        using var shop = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseDnPDB(database.ConnectionString).Options);
        Assert.AreEqual(0, shop.Orders.Count());
    }
}

// ---- PostgreSQL

public sealed class PostgreSqlOrders(DbConnection db)
{
    public int Add(string customer, decimal total, string json) =>
        (int)db.Command("INSERT INTO orders (customer, total, info) VALUES (@customer, @total, @json::jsonb) RETURNING id", ("customer", customer), ("total", total), ("json", json)).ExecuteScalar()!;

    public int Stock(string item, int count) =>
        (int)db.Command("""
            INSERT INTO stock (item, count) VALUES (@item, @count)
            ON CONFLICT (item) DO UPDATE SET count = stock.count + EXCLUDED.count
            RETURNING count
            """, ("item", item), ("count", count)).ExecuteScalar()!;

    public decimal Sum(params int[] ids) => (decimal)db.Command("SELECT sum(total) FROM orders WHERE id = ANY(@ids)", ("ids", ids)).ExecuteScalar()!;
}

public class PostgreSqlShop(DbContextOptions<PostgreSqlShop> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    // The tables exist already, with PostgreSQL's names in lower case
    protected override void OnModelCreating(ModelBuilder model) => model.Entity<Order>(order =>
    {
        order.ToTable("orders");
        order.Property(o => o.Id).HasColumnName("id");
        order.Property(o => o.Customer).HasColumnName("customer");
        order.Property(o => o.Total).HasColumnName("total");
    });
}

[TestClass]
public class PostgreSqlGuideTests
{
    private static readonly Lazy<DnpDatabase> Shop = TestDatabase.From(DnpDialect.PostgreSql, """
        CREATE TABLE orders (
            id       serial PRIMARY KEY,
            customer text NOT NULL,
            total    numeric(10,2) NOT NULL,
            info     jsonb NOT NULL DEFAULT '{}');
        CREATE TABLE stock (item text PRIMARY KEY, count integer NOT NULL);
        CREATE TABLE history (order_id integer, old_total numeric, new_total numeric);

        CREATE FUNCTION keep_history() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO history VALUES (NEW.id, OLD.total, NEW.total);
            RETURN NEW;
        END $$;
        CREATE TRIGGER orders_history AFTER UPDATE OF total ON orders
            FOR EACH ROW WHEN (OLD.total <> NEW.total) EXECUTE FUNCTION keep_history();
        """);

    [TestMethod]
    public void UpsertsAndArrays_Work()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new PostgreSqlOrders(db);

        var first = orders.Add("Ann", 20, """{"channel": "web"}""");
        var second = orders.Add("Bob", 50, """{"channel": "shop"}""");

        Assert.AreEqual(70, orders.Sum(first, second));
        Assert.AreEqual(5, orders.Stock("doughnut", 5));
        Assert.AreEqual(8, orders.Stock("doughnut", 3));
    }

    [TestMethod]
    public void EntityFramework_FiresTheTrigger()
    {
        using var database = Shop.Value.Clone();
        using var shop = new PostgreSqlShop(new DbContextOptionsBuilder<PostgreSqlShop>().UseDnPDB(database.ConnectionString).Options);
        var order = new Order { Customer = "Ann", Total = 20 };
        shop.Orders.Add(order);
        shop.SaveChanges();

        order.Total = 25;
        shop.SaveChanges();

        using var db = database.OpenConnection();
        Assert.AreEqual(20m, db.Command("SELECT old_total FROM history").ExecuteScalar());
        Assert.AreEqual(1, shop.Orders.FromSql($"SELECT * FROM orders WHERE customer ILIKE {"a%"} AND info = '{{}}'").Count());
    }
}

// ---- MySQL

public sealed class MySqlOrders(DbConnection db)
{
    public ulong Add(string customer, decimal total)
    {
        db.Command("INSERT INTO `orders` (customer, total) VALUES (@customer, @total)", ("customer", customer), ("total", total)).ExecuteNonQuery();
        return (ulong)db.Command("SELECT LAST_INSERT_ID()").ExecuteScalar()!;
    }

    public void Visit(string customer) =>
        db.Command("INSERT INTO visits (customer) VALUES (@customer) ON DUPLICATE KEY UPDATE times = times + 1", ("customer", customer)).ExecuteNonQuery();
}

[TestClass]
public class MySqlGuideTests
{
    private static readonly Lazy<DnpDatabase> Shop = TestDatabase.From(DnpDialect.MySql, """
        CREATE TABLE `orders` (
            `id`       INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
            `customer` VARCHAR(50) NOT NULL,
            `total`    DECIMAL(10,2) NOT NULL,
            `state`    ENUM('open', 'paid') NOT NULL DEFAULT 'open'
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
        CREATE TABLE visits (customer VARCHAR(50) PRIMARY KEY, times INT NOT NULL DEFAULT 1);

        DELIMITER //
        CREATE PROCEDURE pay(IN p_id INT)
        BEGIN
            UPDATE `orders` SET state = 'paid' WHERE id = p_id AND state = 'open';
            IF ROW_COUNT() = 0 THEN
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'There is no open order with this number.';
            END IF;
        END //
        DELIMITER ;
        """);

    [TestMethod]
    public void AnOrder_IsPaidOnlyOnce()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var id = new MySqlOrders(db).Add("Ann", 20);

        db.Command("CALL pay(@id)", ("id", id)).ExecuteNonQuery();
        var error = Assert.ThrowsExactly<DnpDbException>(() => db.Command("CALL pay(@id)", ("id", id)).ExecuteNonQuery());

        Assert.AreEqual("45000", error.SqlState);
    }

    [TestMethod]
    public void VisitsAreCounted_WhateverTheCase()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new MySqlOrders(db);

        orders.Visit("Ann");
        orders.Visit("ANN"); // the same key, since MySQL compares without regard to case

        Assert.AreEqual(2, db.Command("SELECT times FROM visits").ExecuteScalar());
    }

    [TestMethod]
    public void EntityFramework_SeesWhatTheProcedureDid()
    {
        using var database = Shop.Value.Clone();
        using var shop = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseDnPDB(database.ConnectionString).Options);
        var order = new Order { Customer = "Ann", Total = 20 };
        shop.Orders.Add(order);
        shop.SaveChanges();

        shop.Database.ExecuteSql($"CALL pay({order.Id})");

        Assert.AreEqual(order.Id, shop.Orders.FromSql($"SELECT * FROM `orders` WHERE state = 'paid' LIMIT 1").Single().Id);
    }
}

// ---- Oracle

public sealed class OracleOrders(DbConnection db)
{
    public decimal Add(string customer, decimal total)
    {
        using var command = db.Command("shop_api.add_order", ("p_customer", customer), ("p_total", total));
        command.CommandType = CommandType.StoredProcedure;
        var id = command.CreateParameter();
        (id.ParameterName, id.DbType, id.Direction) = ("p_id", DbType.Decimal, ParameterDirection.Output);
        command.Parameters.Add(id);
        command.ExecuteNonQuery();
        return (decimal)id.Value!;
    }

    public decimal Spent(string customer) => (decimal)db.Command("SELECT shop_api.spent(:customer) FROM dual", ("customer", customer)).ExecuteScalar()!;
}

public class OracleShop(DbContextOptions<OracleShop> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    // The tables exist already, with Oracle's names in capitals
    protected override void OnModelCreating(ModelBuilder model) => model.Entity<Order>(order =>
    {
        order.ToTable("ORDERS");
        order.Property(o => o.Id).HasColumnName("ID");
        order.Property(o => o.Customer).HasColumnName("CUSTOMER");
        order.Property(o => o.Total).HasColumnName("TOTAL").HasPrecision(10, 2);
    });
}

[TestClass]
public class OracleGuideTests
{
    private static readonly Lazy<DnpDatabase> Shop = TestDatabase.From(DnpDialect.Oracle, """
        CREATE TABLE orders (
            id       NUMBER(10) GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            customer VARCHAR2(50) NOT NULL,
            total    NUMBER(10,2) NOT NULL);

        CREATE OR REPLACE PACKAGE shop_api AS
            PROCEDURE add_order(p_customer IN VARCHAR2, p_total IN NUMBER, p_id OUT NUMBER);
            FUNCTION spent(p_customer IN VARCHAR2) RETURN NUMBER;
        END shop_api;
        /
        CREATE OR REPLACE PACKAGE BODY shop_api AS
            PROCEDURE add_order(p_customer IN VARCHAR2, p_total IN NUMBER, p_id OUT NUMBER) IS
            BEGIN
                IF p_total <= 0 THEN
                    RAISE_APPLICATION_ERROR(-20001, 'The total must be positive.');
                END IF;
                INSERT INTO orders (customer, total) VALUES (p_customer, p_total) RETURNING id INTO p_id;
            END;

            FUNCTION spent(p_customer IN VARCHAR2) RETURN NUMBER IS
                v_sum NUMBER;
            BEGIN
                SELECT NVL(SUM(total), 0) INTO v_sum FROM orders WHERE customer = p_customer;
                RETURN v_sum;
            END;
        END shop_api;
        /
        """);

    [TestMethod]
    public void ThePackage_AddsOrdersAndSums()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new OracleOrders(db);

        orders.Add("Ann", 20);
        orders.Add("Ann", 22.50m);

        Assert.AreEqual(42.50m, orders.Spent("Ann"));
        Assert.AreEqual(0, orders.Spent("Bob"));
        Assert.AreEqual(20001, Assert.ThrowsExactly<DnpDbException>(() => orders.Add("Ann", 0)).Number);
    }

    [TestMethod]
    public void EntityFramework_UsesTheSameTables()
    {
        using var database = Shop.Value.Clone();
        using var shop = new OracleShop(new DbContextOptionsBuilder<OracleShop>().UseDnPDB(database.ConnectionString).Options);
        shop.Orders.AddRange(new Order { Customer = "Ann", Total = 20 }, new Order { Customer = "Bob", Total = 50 });
        shop.SaveChanges();

        using var db = database.OpenConnection();
        Assert.AreEqual(50, new OracleOrders(db).Spent("Bob"));
        Assert.AreEqual("Ann", shop.Orders.FromSql($"SELECT * FROM orders WHERE shop_api.spent(customer) < {30} AND ROWNUM <= 1").Single().Customer);
    }
}

// ---- Db2

public sealed class Db2Orders(DbConnection db)
{
    public int Add(string customer, decimal total) =>
        (int)db.Command("SELECT id FROM FINAL TABLE (INSERT INTO shop.orders (customer, total) VALUES (@customer, @total))", ("customer", customer), ("total", total)).ExecuteScalar()!;

    public int DueWithin(int days) =>
        (int)db.Command("SELECT COUNT(*) FROM shop.orders WHERE due <= CURRENT DATE + @days DAYS WITH UR", ("days", days)).ExecuteScalar()!;
}

public class Db2Shop(DbContextOptions<Db2Shop> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    // The tables exist already, with Db2's names in capitals
    protected override void OnModelCreating(ModelBuilder model) => model.Entity<Order>(order =>
    {
        order.ToTable("ORDERS", "SHOP");
        order.Property(o => o.Id).HasColumnName("ID");
        order.Property(o => o.Customer).HasColumnName("CUSTOMER");
        order.Property(o => o.Total).HasColumnName("TOTAL").HasPrecision(10, 2);
    });
}

[TestClass]
public class Db2GuideTests
{
    private static readonly Lazy<DnpDatabase> Shop = TestDatabase.From(DnpDialect.Db2, """
        CREATE SCHEMA shop;
        CREATE TABLE shop.orders (
            id       INTEGER NOT NULL GENERATED BY DEFAULT AS IDENTITY (START WITH 1, INCREMENT BY 1),
            customer VARCHAR(50) NOT NULL,
            total    DECIMAL(10,2) NOT NULL WITH DEFAULT 0,
            due      DATE NOT NULL WITH DEFAULT,
            PRIMARY KEY (id)
        ) IN userspace1;
        CREATE INDEX shop.ix_due ON shop.orders (due DESC) ALLOW REVERSE SCANS;
        """);

    [TestMethod]
    public void NewOrders_AreDueToday()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new Db2Orders(db);

        Assert.AreEqual(1, orders.Add("Ann", 20));
        Assert.AreEqual(1, orders.DueWithin(days: 7));
    }

    [TestMethod]
    public void EntityFramework_ReadsWithUr()
    {
        using var database = Shop.Value.Clone();
        using var shop = new Db2Shop(new DbContextOptionsBuilder<Db2Shop>().UseDnPDB(database.ConnectionString).Options);
        shop.Orders.AddRange(new Order { Customer = "Ann", Total = 20 }, new Order { Customer = "Bob", Total = 50 });
        shop.SaveChanges();

        var largest = shop.Orders.FromSql($"SELECT * FROM shop.orders WHERE total > {10} ORDER BY total DESC FETCH FIRST 1 ROW ONLY WITH UR").AsEnumerable().Single();

        Assert.AreEqual("Bob", largest.Customer);
        Assert.AreEqual(1, shop.Orders.Count(o => o.Customer == "Ann   ")); // spaces at the end do not count, as in Db2
    }
}

// ---- DuckDB

public sealed record ItemTotal(string Item, decimal Total);

public sealed class DuckDbReport(DbConnection db)
{
    public void Load(string csvFile) => db.Command($"CREATE TABLE sales AS FROM read_csv('{csvFile.Replace("'", "''")}')").ExecuteNonQuery();

    public List<ItemTotal> Totals()
    {
        using var reader = db.Command("FROM sales SELECT item, sum(qty * price)::DECIMAL(10,2) AS total GROUP BY ALL ORDER BY total DESC").ExecuteReader();
        var totals = new List<ItemTotal>();
        while (reader.Read()) totals.Add(new(reader.GetString(0), reader.GetDecimal(1)));
        return totals;
    }
}

public class DuckDbShop(DbContextOptions<DuckDbShop> options) : DbContext(options)
{
    public DbSet<Sale> Sales => Set<Sale>();

    protected override void OnModelCreating(ModelBuilder model) => model.Entity<Sale>().ToTable("sales").HasNoKey();

    public class Sale
    {
        public string Item { get; set; } = "";
        public long Qty { get; set; }
        public double Price { get; set; }
    }
}

[TestClass]
public class DuckDbGuideTests
{
    private static readonly Lazy<DnpDatabase> Sales = new(() =>
    {
        var file = Path.GetTempFileName();
        File.WriteAllText(file, "item,qty,price\nplain,10,1.5\njam,20,2.25\nplain,4,1.5\n");
        var database = new DnpDatabase(null, DnpDialect.DuckDb);
        using (var db = database.OpenConnection()) new DuckDbReport(db).Load(file);
        File.Delete(file);
        return database;
    });

    [TestMethod]
    public void TheReport_SumsTheCsvFile()
    {
        using var database = Sales.Value.Clone();
        using var db = database.OpenConnection();

        CollectionAssert.AreEqual(new ItemTotal[] { new("jam", 45), new("plain", 21) }, new DuckDbReport(db).Totals());
    }

    [TestMethod]
    public void EntityFramework_ReadsWhatCameFromTheFile()
    {
        using var database = Sales.Value.Clone();
        using var shop = new DuckDbShop(new DbContextOptionsBuilder<DuckDbShop>().UseDnPDB(database.ConnectionString).Options);

        Assert.AreEqual(14, shop.Sales.Where(s => s.Item == "plain").Sum(s => s.Qty));
        Assert.AreEqual("jam", shop.Sales.FromSql($"SELECT * FROM sales QUALIFY row_number() OVER (ORDER BY qty DESC) = 1").Single().Item);
    }
}

// ---- Firebird

public sealed class FirebirdOrders(DbConnection db)
{
    public int Add(string customer, decimal total) =>
        (int)db.Command("INSERT INTO orders (customer, total) VALUES (@customer, @total) RETURNING id", ("customer", customer), ("total", total)).ExecuteScalar()!;

    public void SetPrice(string item, decimal price) =>
        db.Command("UPDATE OR INSERT INTO prices (item, price) VALUES (@item, @price) MATCHING (item)", ("item", item), ("price", price)).ExecuteNonQuery();
}

public class FirebirdShop(DbContextOptions<FirebirdShop> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    // The tables exist already, with Firebird's names in capitals
    protected override void OnModelCreating(ModelBuilder model) => model.Entity<Order>(order =>
    {
        order.ToTable("ORDERS");
        order.Property(o => o.Id).HasColumnName("ID");
        order.Property(o => o.Customer).HasColumnName("CUSTOMER");
        order.Property(o => o.Total).HasColumnName("TOTAL").HasPrecision(10, 2);
    });
}

[TestClass]
public class FirebirdGuideTests
{
    private static readonly Lazy<DnpDatabase> Shop = TestDatabase.From(DnpDialect.Firebird, """
        CREATE DOMAIN d_money AS DECIMAL(10,2) NOT NULL CHECK (VALUE > 0);
        CREATE TABLE orders (id INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, customer VARCHAR(50) NOT NULL, total d_money);
        CREATE TABLE prices (item VARCHAR(20) NOT NULL PRIMARY KEY, price d_money);

        SET TERM ^ ;
        CREATE PROCEDURE largest_orders (how_many INTEGER) RETURNS (id INTEGER, customer VARCHAR(50), total DECIMAL(10,2)) AS
        BEGIN
            FOR SELECT id, customer, total FROM orders ORDER BY total DESC ROWS :how_many
                INTO :id, :customer, :total DO SUSPEND;
        END ^
        SET TERM ; ^
        """);

    [TestMethod]
    public void TheProcedure_GivesTheLargestOrders()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new FirebirdOrders(db);
        orders.Add("Ann", 20);
        orders.Add("Bob", 50);

        Assert.AreEqual("Bob", db.Command("SELECT customer FROM largest_orders(1)").ExecuteScalar());
    }

    [TestMethod]
    public void APrice_IsSetOrReplaced()
    {
        using var database = Shop.Value.Clone();
        using var db = database.OpenConnection();
        var orders = new FirebirdOrders(db);

        orders.SetPrice("jam", 2);
        orders.SetPrice("jam", 2.25m);

        Assert.AreEqual(2.25m, db.Command("SELECT price FROM prices").ExecuteScalar());
        Assert.ThrowsExactly<DnpDbException>(() => orders.SetPrice("jam", 0)); // the CHECK of the domain
    }

    [TestMethod]
    public void EntityFramework_ReadsFromTheProcedure()
    {
        using var database = Shop.Value.Clone();
        using var shop = new FirebirdShop(new DbContextOptionsBuilder<FirebirdShop>().UseDnPDB(database.ConnectionString).Options);
        shop.Orders.AddRange(new Order { Customer = "Ann", Total = 20 }, new Order { Customer = "Bob", Total = 50 });
        shop.SaveChanges();

        var largest = shop.Orders.FromSql($"SELECT * FROM largest_orders({1})").Single();

        Assert.AreEqual("Bob", largest.Customer);
    }
}

// ---- The guide

[TestClass]
public class GuideItselfTests
{
    [TestMethod]
    public void TheGuideShowsTheseExamples()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "docs", "guide.md"))) folder = Path.GetDirectoryName(folder)!;
        var tests = Plain(File.ReadAllText(Path.Combine(folder, "DoughnutsPublishing.DnPDB.Tests", "GuideTests.cs")));
        var parts = File.ReadAllText(Path.Combine(folder, "docs", "guide.md")).Split("```csharp").Skip(1).Select(p => p[..p.IndexOf("\n```", StringComparison.Ordinal)]).ToList();
        Assert.IsGreaterThan(25, parts.Count);
        // A block can show several parts, with an empty line between them
        foreach (var part in parts)
            foreach (var piece in part.Replace("\r", "").Split("\n\n"))
                Assert.Contains(Plain(piece), tests);

        static string Plain(string text) => string.Join("\n", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    }
}
