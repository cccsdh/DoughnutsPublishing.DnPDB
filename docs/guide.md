# User guide: .NET tests with a stand-in for your database

Your application runs on SQL Server, PostgreSQL, MySQL, Oracle, Db2, DuckDB or Firebird. Its tests need a database that understands the same SQL, starts at once and belongs to one test alone. This guide shows how DnPDB does that, with and without Entity Framework Core (EF Core), for each of the seven.

Every C# example here is also a test in [GuideTests.cs](https://github.com/cccsdh/DoughnutsPublishing.DnPDB/blob/main/DoughnutsPublishing.DnPDB.Tests/GuideTests.cs), so you can run them all.

- [Set up](#set-up)
- [How it fits together](#how-it-fits-together)
- [One database for each test](#one-database-for-each-test)
- [Entity Framework Core](#entity-framework-core)
- Examples: [SQL Server](#sql-server) · [PostgreSQL](#postgresql) · [MySQL](#mysql) · [Oracle](#oracle) · [Db2](#db2) · [DuckDB](#duckdb) · [Firebird](#firebird)
- [Test a whole application](#test-a-whole-application)
- [What to test on the real database](#what-to-test-on-the-real-database)
- [When something does not work](#when-something-does-not-work)

## Set up

You need .NET 10. Add one package to your test project:

```
dotnet add package DoughnutsPublishing.DnPDB                        # ADO.NET, also for Dapper
dotnet add package DoughnutsPublishing.DnPDB.EntityFrameworkCore    # EF Core; contains the other one
```

A first test, for an application that runs on SQL Server:

```csharp
[TestMethod]
public void AnOrderNeedsAPositiveTotal()
{
    using var db = new DnpDbConnection("Database=:memory:;Dialect=SQLSERVER");
    db.Open();
    db.Execute("CREATE TABLE Orders (Id INT IDENTITY PRIMARY KEY, Total MONEY NOT NULL CHECK (Total > 0))");

    var error = Assert.ThrowsExactly<DnpDbException>(() => db.Execute("INSERT INTO Orders (Total) VALUES (0)"));

    Assert.AreEqual(547, error.Number); // SQL Server's number for a broken CHECK
}
```

`Dialect` chooses the database to stand in for:

| `Dialect=` | `DnpDialect.` | Stands in for | Parameters in SQL |
|---|---|---|---|
| `SQLSERVER` | `SqlServer` | SQL Server | `@name` |
| `POSTGRESQL` | `PostgreSql` | PostgreSQL | `@name`, `$1` |
| `MYSQL` | `MySql` | MySQL | `@name`, `?` |
| `ORACLE` | `Oracle` | Oracle Database | `:name` |
| `DB2` | `Db2` | Db2 for Linux, UNIX and Windows | `@name`, `?` |
| `DUCKDB` | `DuckDb` | DuckDB | `$name`, `$1`, `?`, `@name` |
| `FIREBIRD` | `Firebird` | Firebird 5 | `@name`, `?` |

The examples need these namespaces:

```csharp
using System.Data;
using System.Data.Common;
using DoughnutsPublishing.DnPDB;
using Microsoft.EntityFrameworkCore;
```

Without `Dialect`, a database understands ISO SQL. The examples use MSTest; any other test framework works as well.

## How it fits together

DnPDB is its own ADO.NET provider. It is not a server that `SqlConnection` or `NpgsqlConnection` could connect to. So your application has to take its connection, or its EF Core provider, from outside:

| | In production | In a test |
|---|---|---|
| ADO.NET, Dapper | `new SqlConnection(...)` | `new DnpDbConnection("...;Dialect=SQLSERVER")` |
| EF Core | `options.UseSqlServer(...)` | `options.UseDnPDB("...;Dialect=SQLSERVER")` |

**Without EF Core**, let your classes ask for a `DbConnection`, which every provider has. All examples below do. If a class makes commands from `DbConnection.CreateCommand()`, nothing in it depends on the provider. They use this small helper:

```csharp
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
```

Libraries that extend `DbConnection`, such as Dapper, work with a `DnpDbConnection` too.

**With EF Core**, let your context take its `DbContextOptions`, and choose the provider where you register it.

## One database for each test

Run your schema script once, and give each test a copy. `Clone()` takes the same short time however much data there is, since copies share it until one of them changes it. Tests can then run in parallel, and there is nothing to clean up.

```csharp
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
```

The dialect sections show how to use it. The script can be the one that you use in production: `GO`, `DELIMITER`, `/` and `SET TERM` work in their dialects, and so do scripts from `pg_dump`, `mysqldump` and `db2look`.

## Entity Framework Core

These classes are used in the examples:

```csharp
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
```

The same test runs on every dialect. Your own needs only one:

```csharp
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
```

Two things to know:

- **For MySQL, Oracle, DuckDB and Firebird, `Dialect=` must be in the connection string**, because EF Core writes other SQL for them. `database.ConnectionString` always has it.
- **Migrations belong to the provider that they were made for.** In tests, use `EnsureCreated()`, or run the SQL script that `dotnet ef migrations script` writes for your production database. [SQL Server](#sql-server) has an example.

## SQL Server

**Without EF Core.** The application adds orders through a stored procedure with an output parameter:

```csharp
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
```

The tests use the schema script with its `GO`, and check the error number of `THROW`:

```csharp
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
```

**With EF Core**, on the same database. LINQ, `SaveChanges`, `ExecuteSql` and `FromSql` with T-SQL work together:

```csharp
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
```

The script that EF Core writes for SQL Server runs too, so you can test your migrations:

```csharp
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
```

[More about SQL Server](dialects.md#sql-server)

## PostgreSQL

**Without EF Core.** `RETURNING`, `ON CONFLICT`, `jsonb` and arrays as parameters:

```csharp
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
```

The schema has a trigger in PL/pgSQL:

```csharp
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
```

**With EF Core.** The tables exist already, so the context names them as PostgreSQL does, in lower case:

```csharp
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
```

What `SaveChanges` does fires the trigger:

```csharp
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
```

[More about PostgreSQL](dialects.md#postgresql)

## MySQL

**Without EF Core.** `LAST_INSERT_ID()` and `ON DUPLICATE KEY UPDATE`:

```csharp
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
```

The script has `ENUM`, `ENGINE` and a procedure between `DELIMITER` lines. An error from `SIGNAL` arrives with its `SqlState`:

```csharp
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
```

**With EF Core.** MySQL finds names in any case, so `ShopContext` works with these tables as it is:

```csharp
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
```

[More about MySQL](dialects.md#mysql)

## Oracle

**Without EF Core.** The application calls a PL/SQL package, once as a stored procedure and once within a query:

```csharp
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
```

The script is one for SQL*Plus, with `/` after each program:

```csharp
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
```

**With EF Core.** Oracle's names without quotes are in capitals:

```csharp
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
```

```csharp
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
```

Remember that Oracle saves an empty string as `NULL`, and DnPDB does the same.

[More about Oracle](dialects.md#oracle)

## Db2

**Without EF Core.** `FINAL TABLE` gives the new key, and dates count with `DAYS`:

```csharp
public sealed class Db2Orders(DbConnection db)
{
    public int Add(string customer, decimal total) =>
        (int)db.Command("SELECT id FROM FINAL TABLE (INSERT INTO shop.orders (customer, total) VALUES (@customer, @total))", ("customer", customer), ("total", total)).ExecuteScalar()!;

    public int DueWithin(int days) =>
        (int)db.Command("SELECT COUNT(*) FROM shop.orders WHERE due <= CURRENT DATE + @days DAYS WITH UR", ("days", days)).ExecuteScalar()!;
}
```

Tablespaces and other storage options in the script are accepted, and have no effect:

```csharp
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
```

**With EF Core:**

```csharp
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
```

```csharp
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
```

There is no SQL PL, so test stored procedures and triggers on Db2 itself.

[More about Db2](dialects.md#db2)

## DuckDB

**Without EF Core.** A report that reads a CSV file:

```csharp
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
```

The file is read once, and each test has its own copy of the result:

```csharp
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
```

**With EF Core.** A table without a key can be read, but not changed through `SaveChanges`:

```csharp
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
```

```csharp
[TestMethod]
public void EntityFramework_ReadsWhatCameFromTheFile()
{
    using var database = Sales.Value.Clone();
    using var shop = new DuckDbShop(new DbContextOptionsBuilder<DuckDbShop>().UseDnPDB(database.ConnectionString).Options);

    Assert.AreEqual(14, shop.Sales.Where(s => s.Item == "plain").Sum(s => s.Qty));
    Assert.AreEqual("jam", shop.Sales.FromSql($"SELECT * FROM sales QUALIFY row_number() OVER (ORDER BY qty DESC) = 1").Single().Item);
}
```

CSV and JSON files work. Parquet does not.

[More about DuckDB](dialects.md#duckdb)

## Firebird

**Without EF Core.** `RETURNING` and `UPDATE OR INSERT`:

```csharp
public sealed class FirebirdOrders(DbConnection db)
{
    public int Add(string customer, decimal total) =>
        (int)db.Command("INSERT INTO orders (customer, total) VALUES (@customer, @total) RETURNING id", ("customer", customer), ("total", total)).ExecuteScalar()!;

    public void SetPrice(string item, decimal price) =>
        db.Command("UPDATE OR INSERT INTO prices (item, price) VALUES (@item, @price) MATCHING (item)", ("item", item), ("price", price)).ExecuteNonQuery();
}
```

The script has a domain, and a procedure in PSQL between `SET TERM` lines:

```csharp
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
```

**With EF Core:**

```csharp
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
```

A procedure with `SUSPEND` can be the source of entities:

```csharp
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
```

[More about Firebird](dialects.md#firebird)

## Test a whole application

**In the same process.** Take the services of your application, and replace the database. With `WebApplicationFactory`, do this in `ConfigureTestServices`:

```csharp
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
```

Both `RemoveAll` lines are needed: without the second one, EF Core finds two providers and refuses to start.

**In another process or container.** Share the database through a server that runs in your test:

```csharp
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
```

The application needs the DnPDB package as well, to open this connection. From a container, also set `Address` and `Password` in `DnpServerOptions`. The [README](../README.md#server) has more about the server.

## What to test on the real database

A dialect accepts the other database's SQL, and does as it does where results depend on it. It is still another program. Keep a few tests against the real one for:

- **Speed, locks and plans.** One transaction writes at a time here, and hints have no effect.
- **Users and permissions.** There are none.
- **What the dialect does not have.** [dialects.md](dialects.md) ends each database with the differences that remain.
- **SQL that only works here.** A dialect adds to ISO SQL, so it can accept a statement that your database would refuse.
- **Your production provider for EF Core.** It writes its own SQL from LINQ, and DnPDB's provider writes other SQL with the same meaning.

A good division: run everything on DnPDB with each build, and the few tests above on the real database before a release.

## When something does not work

| What you see | Why, and what to do |
|---|---|
| `There is no table ...`, though the script made it | A name in quotes must be written as the database keeps it: `ORDERS` for Oracle, Db2 and Firebird, `orders` for PostgreSQL. EF Core always uses quotes, so give it the name with `ToTable` and `HasColumnName` |
| Each context or connection finds an empty database | `Database=:memory:` belongs to one connection. Use `new DnpDatabase(...)` and its `ConnectionString` |
| The database is gone between two connections | `Database=name` ends with its last connection. Use `DnpDatabase`, or add `Keep Alive=true` |
| An error that the database has another dialect | The first connection decides the dialect. Give the same one, or leave it out |
| `FromSql` says that the SQL cannot be composed over | EF Core puts your SQL into a larger query, which needs it to start with `SELECT`. Otherwise add `AsEnumerable()` after `FromSql` |
| An error with `SqlState` `0A000` | DnPDB does not support this. [dialects.md](dialects.md) lists what is missing |

An error is a `DnpDbException`, with `SqlState`, and with the line and column where they are known. For SQL Server, MySQL, Oracle and Firebird, `Number` is that of the real database for the usual errors.

Something missing that you need? [Open an issue](https://github.com/cccsdh/DoughnutsPublishing.DnPDB/issues) with the statement.
