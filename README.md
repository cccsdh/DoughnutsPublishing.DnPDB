# DoughnutsPublishing.DnPDB

A small SQL database for local development and tests, written entirely in .NET. It runs inside your process, with no native library and no Java. Several processes can use one database file at the same time, and a server is included for other computers. The SQL is ISO SQL:2023, and an Entity Framework Core provider is included.

**[Website: what you can use it for, with examples](https://cccsdh.github.io/DoughnutsPublishing.DnPDB/)**

| Package | Use it to |
|---|---|
| `DoughnutsPublishing.DnPDB` | Run SQL through ADO.NET. Contains the engine. No dependencies. |
| `DoughnutsPublishing.DnPDB.EntityFrameworkCore` | Use it with Entity Framework Core 10: `options.UseDnPDB(...)`. |
| `DoughnutsPublishing.DnPDB.Server` | Share databases between processes: the command `dnpdb`. |

All need .NET 10.

**[User guide](https://github.com/cccsdh/DoughnutsPublishing.DnPDB/blob/main/docs/guide.md)**: tests for SQL Server, PostgreSQL, MySQL, Oracle, Db2, DuckDB and Firebird, with and without Entity Framework Core

## ADO.NET

```csharp
using DoughnutsPublishing.DnPDB;

using var db = new DnpDbConnection("Database=demo");
db.Open();

using var command = db.CreateCommand();
command.CommandText = """
    CREATE TABLE person (id INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name VARCHAR(50) NOT NULL);
    INSERT INTO person (name) VALUES ('Ada'), ('Grace');
    SELECT id, name FROM person WHERE id > @id ORDER BY name FETCH FIRST 10 ROWS ONLY
    """;
command.Parameters.AddWithValue("@id", 0);

using var reader = command.ExecuteReader();
while (reader.Read())
    Console.WriteLine($"{reader.GetInt32(0)}: {reader.GetString(1)}");
```

## Where the data is

| Connection string | Data |
|---|---|
| `Database=name` | In memory. Every connection in the process that uses the name shares it. It goes when the last one closes, unless `Keep Alive=true`. |
| `Database=:memory:` | In memory, for this connection only |
| `File=path` | In memory while open, and saved in a file. [Several processes](#several-processes) can use it at the same time. |
| `Server=host;Database=name` | On a [server](#server) |

A commit to a file survives the end of the process, however it ends. To survive a power failure too, add `Sync=true`, which makes each commit wait for the disk.

| Other settings | Default | |
|---|---|---|
| `Lock Timeout` | 15 | Seconds to wait for another writer; -1 is without end |
| `Command Timeout` | 30 | Seconds; 0 is none |
| `Create` | true | Whether opening may create a file |
| `Close Delay` | 2 | Seconds that a file stays open after its last connection closes, so that opening it again is fast |
| `Strict` | false | Reject what is not ISO SQL |
| `Dialect` | ISO | `DB2`, `SQLSERVER`, `POSTGRESQL`, `MYSQL`, `ORACLE`, `DUCKDB` or `FIREBIRD`, to stand in for [another database](#other-databases-sql) |
| `Port`, `Password`, `Connect Timeout` | 9193, none, 15 | For a server |

## Several processes

Two or more processes can open the same `File=path`, and all can read and write. There is nothing to start or to set.

- What one commits, the others see with their next statement. Sequences and identity columns never give a value twice.
- Reading never waits. Writers take turns, as within one process, and wait at most `Lock Timeout`.
- A process that ends in the middle of its work, or is killed, holds nobody up. Its open transaction is gone; what it committed stays.
- Each process has all data in its own memory. After a change of definitions, such as `CREATE TABLE`, the others read the whole file again.
- While it is open there are more files next to it: `.log`, `.shared` and `.lock`. The last process to close it removes them. If they are still there after all have ended, keep `.log` with the database: it has the latest commits, and the next opening takes them in.
- Deleting a database that another process has open empties it.
- Only for processes on one computer, on a local disk. Containers count as other computers; opening from a second one is an error. Use a server for those.

If several processes create the tables when they start, use EF Core migrations, which take turns. `EnsureCreated` does not.

## Server

For databases in memory that processes share, and for other computers and containers.

```
dotnet tool install --global DoughnutsPublishing.DnPDB.Server
dnpdb --directory ./data
```

Each `Database=name` is then the file `name.db` in that directory. Without `--directory`, databases are in memory until the server stops. Clients connect with `Server=localhost;Database=name`; everything else stays the same, in ADO.NET and in Entity Framework Core.

A process can also share its own databases in memory:

```csharp
using var server = DnpServer.Start(new DnpServerOptions { Port = 0 }); // 0 takes a free port
var text = server.ConnectionString("demo"); // the same data as Database=demo in this process
```

- Only this computer can connect. `--listen 0.0.0.0` opens it to others, and needs a password.
- Set the password in the environment variable `DNPDB_PASSWORD`. Without one, every program on this computer can use the server.
- The password is never sent, but **the data is not encrypted**. Between computers, use a network that you trust, or a tunnel such as SSH.
- Everyone who can connect can do everything, including deleting a database.
- Files that statements name, such as `COPY` in the DuckDB dialect, are refused, since they would be files of the server's computer. `--files`, or `AllowFiles = true` in code, allows them.
- Client and server need the same version of DnPDB.
- `Database=:memory:` ends when the connection closes.

## Entity Framework Core

```csharp
var options = new DbContextOptionsBuilder<LibraryContext>().UseDnPDB("File=library.db").Options;
```

Supported: queries including `APPLY`, `SaveChanges` with generated keys and concurrency tokens, `ExecuteUpdate` and `ExecuteDelete`, transactions and savepoints, `EnsureCreated`, migrations, and scaffolding with `dotnet ef`.

Not supported; each fails with a message that says so:

- Idempotent migration scripts
- `ToJson()`, `rowversion`, filtered indexes and collations
- `System.Transactions` (`TransactionScope`)

Good to know:

- `SaveChanges` sends one command per row. In your own process this costs little; through a server, each row adds about 0.4 ms.
- With `UseTpcMappingStrategy()`, integer keys are not generated. Use `Guid` keys, or `HasDefaultValueSql` with a sequence.
- Names are quoted, so they keep their case. In your own SQL write `"Books"`, not `Books`, which ISO SQL reads as `BOOKS`.
- With `Database=:memory:` in the connection string, every context has its own empty database. Pass an open connection to share one.

### Scaffolding

```
dotnet ef dbcontext scaffold "File=C:\data\shop.db" DoughnutsPublishing.DnPDB.EntityFrameworkCore
```

This makes classes for tables and views, with keys, indexes, foreign keys, sequences, defaults, and identity and generated columns. `--table` and `--schema` choose some of them. It does not carry over:

- `CHECK` constraints, the start and step of identity columns, and `NULLS NOT DISTINCT`
- Columns of type `INTERVAL YEAR TO MONTH`, which have no .NET type
- What a foreign key does `ON UPDATE`

A database in memory belongs to its process, so to scaffold one, share it with a server.

## Tests

Fill a database once and give each test a copy. A copy takes the same short time however much data there is, because it shares the data until one side changes it.

```csharp
using var seeded = new DnpDatabase();
// ... create tables and rows through seeded.ConnectionString ...

using var mine = seeded.Clone();
var options = new DbContextOptionsBuilder<LibraryContext>().UseDnPDB(mine.ConnectionString).Options;
```

## SQL

Joins, `LATERAL`, `WITH RECURSIVE`, window functions, `GROUPING SETS`, `MERGE`, SQL/JSON, sequences, identity and generated columns, foreign keys with actions, `INFORMATION_SCHEMA`, and `SELECT ... FROM FINAL TABLE (INSERT ...)` to get generated values. [docs/conformance.md](https://github.com/cccsdh/DoughnutsPublishing.DnPDB/blob/main/docs/conformance.md) lists each ISO feature, what is missing, and the extensions.

Without a dialect, other databases' syntax is an error that names the ISO form: `FETCH FIRST n ROWS ONLY` rather than `LIMIT` or `TOP`, `LOCALTIMESTAMP` rather than `GETDATE()`. Errors are `DnpDbException`, with the ISO `SqlState` and the line and column.

`EXPLAIN SELECT ...` shows how a query runs.

### Other databases' SQL

If your application runs on another database, a dialect lets DnPDB stand in for it in tests. So far there are `DB2` for IBM Db2 (LUW), `SQLSERVER` for Microsoft SQL Server, `POSTGRESQL`, `MYSQL`, `ORACLE`, `DUCKDB` and `FIREBIRD`:

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=SQLSERVER");
```

The database then takes the other one's syntax, functions and schema scripts, and does as it does where results depend on it:

- **Db2:** `CURRENT DATE + 1 MONTH`, `WITH UR` and `NOT NULL WITH DEFAULT`; `NULL` sorts last, and `'a' = 'a  '`.
- **SQL Server:** `TOP`, `[names]`, `OUTPUT`, `MERGE`, `CONVERT` with styles, temporary tables, batches with `TRY` and `CATCH`, and stored procedures with output parameters; `'a' = 'A'`, and `GO` separates batches.
- **PostgreSQL:** `ON CONFLICT`, `RETURNING`, `DISTINCT ON`, arrays, `jsonb`, enums, scripts from `pg_dump`, and functions, procedures and triggers in PL/pgSQL; an error in a transaction stops it until `ROLLBACK`.
- **MySQL:** `` `names` ``, `ON DUPLICATE KEY UPDATE`, `ENUM`, JSON, strings that ignore case and accents, `sql_mode`, scripts from `mysqldump`, and procedures, functions and triggers; error numbers are those of MySQL.
- **Oracle:** `ROWNUM`, `CONNECT BY`, `(+)`, `MERGE`, `TO_CHAR` with formats, scripts for SQL*Plus, and PL/SQL with procedures, functions, packages and triggers; `''` is `NULL`, and error numbers are those of Oracle.
- **DuckDB:** `FROM` first, `SELECT * EXCLUDE`, `GROUP BY ALL`, `PIVOT`, lists, structs and maps with lambdas, macros, and CSV and JSON files in queries, `COPY` and `EXPORT DATABASE`; `NULL` sorts last, and the messages are those of DuckDB.
- **Firebird:** `FIRST` and `SKIP`, `RETURNING`, `UPDATE OR INSERT`, domains, all of PSQL with procedures, functions, packages and triggers, `EXECUTE BLOCK`, `SET TERM`, and the `RDB$` tables.

Your code still opens a `DnpDbConnection`. [docs/dialects.md](https://github.com/cccsdh/DoughnutsPublishing.DnPDB/blob/main/docs/dialects.md) has the details and the limits, and the [user guide](https://github.com/cccsdh/DoughnutsPublishing.DnPDB/blob/main/docs/guide.md) a worked example for each.

## Limits

- All data must fit in memory, also with `File=`.
- One transaction writes at a time, for the whole database, whichever process it is in. Readers never wait. If your code holds a write transaction and writes through a second connection, the second one waits and then fails with a lock timeout, even for other rows.
- `NUMERIC` and `DECFLOAT` have at most 28 digits. Larger values are an error.
- No users. Stored procedures only with the dialects of SQL Server, PostgreSQL, MySQL, Oracle and Firebird, triggers and functions of your own only with the last four and DuckDB, whose functions are macros.

## Speed

Compared with SQLite (`Microsoft.Data.Sqlite` 10.0.16), both in memory, Release build, on an AMD Threadripper 2970WX. Medians of five runs, December 2026:

| | DnPDB | SQLite |
|---|---|---|
| Find a row by primary key | 1.1 µs | 2.2 µs |
| Find 20 rows by an index | 7.2 µs | 24.1 µs |
| Insert a row, one transaction each | 2.9 µs | 3.7 µs |
| Insert 1000 rows, one transaction | 2.9 ms | 1.8 ms |
| Update a row by primary key | 3.7 µs | 2.1 µs |
| Read 20,000 rows | 2.7 ms | 17.0 ms |
| Group 20,000 rows | 3.0 ms | 3.0 ms |
| Join 20,000 rows with 1,000, and sum | 6.5 ms | 8.8 ms |
| Sort 20,000 rows, take 10 | 1.7 ms | 2.1 ms |
| First connection and table in a new process | 111 ms | 71 ms |

The first use in a process is slower than the 50 ms that was the aim. Nearly all of it is .NET compiling the engine's code, so it happens once
per process. An application published with `PublishReadyToRun` was about a quarter faster at this.

The engine is one assembly of 2.1 MB.

Through a server on the same computer, each command takes about 0.4 ms more, and opening a connection about 0.5 ms.

## Development

```
dotnet test DoughnutsPublishing.DnPDB.Tests
dotnet test DoughnutsPublishing.DnPDB.EFSpecTests
dotnet run -c Release --project DoughnutsPublishing.DnPDB.Benchmarks
```

`EFSpecTests` runs Microsoft's conformance tests for EF Core providers. `docs/conformance.md` has the result.

## Roadmap

- ~~Support additional SQL dialects: Oracle, DB2, SQL Server, MySQL, DuckDB, and Firebird.~~
- ~~Improve benchmarks and performance measurement.~~
