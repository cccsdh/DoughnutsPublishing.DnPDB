# Dialects

A DnPDB database understands ISO SQL. With a dialect, it also understands the SQL of another database, and behaves as that one does where the difference changes results. So it can stand in for that database in tests.

| `Dialect` | Stands in for |
|---|---|
| `ISO` | Nothing else; this is the default |
| `DB2` | [IBM Db2](#db2) for Linux, UNIX and Windows (LUW) |
| `SQLSERVER` | [Microsoft SQL Server](#sql-server) |
| `POSTGRESQL` | [PostgreSQL](#postgresql) |
| `MYSQL` | [MySQL](#mysql) |
| `ORACLE` | [Oracle Database](#oracle) |
| `DUCKDB` | [DuckDB](#duckdb) |
| `FIREBIRD` | [Firebird](#firebird) 5, with its SQL dialect 3 |

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=DB2");
db.Open();
db.Execute("""
    CREATE TABLE APP.ORDERS (ID INTEGER NOT NULL GENERATED ALWAYS AS IDENTITY, DUE DATE NOT NULL WITH DEFAULT) IN USERSPACE1;
    INSERT INTO APP.ORDERS (DUE) VALUES ('2024-12-31');
    SELECT ID, DUE + 1 MONTH FROM APP.ORDERS WHERE DUE < CURRENT DATE FETCH FIRST 10 ROWS ONLY WITH UR
    """);
```

- The dialect belongs to the database. The connection that creates it decides, and it stays so, also in a file. Other connections can leave `Dialect` out; naming a different one is an error.
- In code: `new DnpDatabase("test", DnpDialect.Db2)`. `Clone()` keeps the dialect.
- `Strict=true` allows only ISO SQL, so it does not go together with a dialect.
- Entity Framework Core works with `UseDnPDB("...;Dialect=DB2")`. It sends ISO SQL, or that of the dialect for [MySQL](#entity-framework-core), [Oracle](#entity-framework-core-on-oracle), [DuckDB](#entity-framework-core-on-duckdb) and [Firebird](#entity-framework-core-on-firebird); what you write yourself can be that of the dialect.

## What it is not

- **Not a server of the other kind.** Your code opens a `DnpDbConnection`. IBM's driver, `SqlConnection`, `NpgsqlConnection`, `MySqlConnection`, `OracleConnection`, `DuckDBConnection` and `FbConnection` cannot connect to it.
- **Not a judge of what the other database accepts.** A dialect adds to ISO SQL. A statement that works here can still be an error there.
- **Not the same errors.** Messages are DnPDB's own. With the dialects of PostgreSQL and MySQL, `SqlState` is the same as there; with that of Oracle, `Number` is; with that of Firebird, both are. With that of DuckDB, the messages are.

The scripts for each dialect were compared with the real database. [Below](#comparing-with-the-real-database) is how to repeat that.

## Db2

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/db2` were compared with Db2 12.1.5. Where it answers differently, a line `-- Db2 differs` in the script says why.

### Queries

- `LIMIT n OFFSET m`, `LIMIT m, n`, `WITH UR`, `CS`, `RS` and `RR`, `FOR READ ONLY`, `FOR FETCH ONLY`, `FOR UPDATE`, `OPTIMIZE FOR n ROWS`. The last ones have no effect: reading never waits here, and always sees what is committed.
- `!=`, `CONCAT` between two strings, `MINUS`, `TABLE(SELECT ...)` for `LATERAL`, and `WITH` that refers to itself without `RECURSIVE`
- `SYSIBM.SYSDUMMY1`
- `CURRENT DATE`, `TIME`, `TIMESTAMP`, `SCHEMA`, `USER` and `SERVER`, also with an underscore, and `SYSDATE`. They have no time zone
- `DUE + 3 MONTHS`, `CURRENT TIMESTAMP - 90 MINUTES`, from `YEARS` to `MICROSECONDS`. `DUE + 1` adds a day

### Functions

| | |
|---|---|
| Choices | `VALUE`, `NVL`, `IFNULL`, `NVL2`, `DECODE`, `MIN` and `MAX` with several arguments |
| Strings | `SUBSTR`, `LEFT`, `RIGHT`, `LENGTH`, `LOCATE`, `LOCATE_IN_STRING`, `INSTR`, `POSSTR`, `STRIP`, `UCASE`, `LCASE`, `CONCAT`, `REPEAT`, `SPACE`, `INSERT`, `TRANSLATE`, `INITCAP`, `ASCII`, `CHR`, `HEX`, `DIGITS` |
| Regular expressions | `REGEXP_LIKE`, `REGEXP_REPLACE`, `REGEXP_SUBSTR`, `REGEXP_INSTR`, `REGEXP_COUNT`. The patterns are .NET's, which differ from Db2's in rare cases |
| Aggregates | `COUNT_BIG`, `MEDIAN`, `STDDEV`, `VARIANCE`, `RATIO_TO_REPORT` |
| Numbers | `ROUND`, `TRUNC`, `POWER`, `LOG`, `ATAN2`, `DEGREES`, `RADIANS` |
| Types | `INTEGER(x)`, `DECIMAL(x, p, s)`, `CHAR(x)`, `VARCHAR(x)`, `DATE(x)`, `TIMESTAMP(x)` and so on |
| Dates | `YEAR` to `MICROSECOND`, `DAYS`, `DAYOFWEEK`, `DAYOFYEAR`, `WEEK`, `WEEK_ISO`, `QUARTER`, `DAYNAME`, `MONTHNAME`, `LAST_DAY`, `NEXT_DAY`, `ADD_MONTHS` and the like, `MONTHS_BETWEEN` and the like, `TIMESTAMPDIFF`, `DATE_PART`, `DATE_TRUNC`, `JULIAN_DAY`, `MIDNIGHT_SECONDS` |
| Formats | `VARCHAR_FORMAT`, `TO_CHAR`, `TIMESTAMP_FORMAT`, `TO_DATE`, `TO_NUMBER`. For dates the format must be there, because Db2 would take it from the locale. A format element that is not known is an error |
| Session | `IDENTITY_VAL_LOCAL`, `NEXTVAL FOR s`, `PREVIOUS VALUE FOR s`, `s.NEXTVAL`, `s.CURRVAL` |

### Behaviour

| | ISO databases | Db2 databases |
|---|---|---|
| Where `NULL` sorts | Lowest | Highest |
| `'a' = 'a  '` | Only for `CHAR` | Always, also in unique indexes, joins and `GROUP BY` |
| Strings, where a number or date is needed | An error | Converted, also in `INSERT`: `DUE = '2024-12-31'`, `ID = '7'` |
| Dates as strings | `2024-12-31` | Also `12/31/2024` and `31.12.2024` |
| A decimal that does not fit | Rounded | Cut off |
| `date - date` | An interval | A number: `10203` is 1 year, 2 months and 3 days |
| `COUNT`, and `SUM` and `AVG` of `INTEGER` | `BIGINT`, and `NUMERIC` for `AVG` | `INTEGER`; `AVG` cuts off |
| `NULL` in a unique index | Many | One |
| A value of your own in an identity column | Later numbers start after it | Later numbers go on as before |
| `CAST` of a number or date to a string that is too short | An error | Cut off |
| `NEXT VALUE` twice in one row | Two numbers | The same number |
| `DROP TABLE` when foreign keys refer to it | An error | The foreign keys go too |
| A schema that does not exist | An error | Created when something is created in it |

### Schema scripts

Scripts from `db2look` run, with `CONNECT`, `TERMINATE`, and `@` or another character that `--#SET TERMINATOR` names at the end of statements.

- Types: also `GRAPHIC`, `VARGRAPHIC`, `DBCLOB`, `LONG VARCHAR`, `DOUBLE`, and `FOR BIT DATA`, which gives binary strings
- `NOT NULL WITH DEFAULT`, identity options with or without commas, `ALTER TABLE` with several actions, `RENAME TABLE`
- `SYSCAT.SCHEMATA`, `TABLES`, `COLUMNS`, `INDEXES`, `INDEXCOLUSE`, `TABCONST`, `KEYCOLUSE`, `REFERENCES`, `CHECKS`, `SEQUENCES` and `VIEWS`, with the most used columns

These are accepted and have no effect, because they say nothing about results. Everything else that is not known is an error.

- Storage: `IN` and `INDEX IN` with a tablespace, `ORGANIZE BY`, `PARTITION BY`, `DISTRIBUTE BY`, `COMPRESS`, `DATA CAPTURE`, `PCTFREE`, `APPEND`, `LOCKSIZE`, `CCSID`, `LOGGED`, `INLINE LENGTH`
- Indexes: `DESC`, `INCLUDE`, `CLUSTER`, `ALLOW REVERSE SCANS`, `COLLECT STATISTICS`
- `COMMENT ON`, `LABEL ON`, `GRANT`, `REVOKE`, `LOCK TABLE`, `SET CURRENT PATH`, `SET CURRENT ISOLATION`, `SET CURRENT LOCK TIMEOUT`

### Differences from Db2 that remain

- `DECIMAL(29)` to `DECIMAL(31)` are accepted, but hold 28 digits. `DECFLOAT` has 28 digits too. Divisions and `AVG` can have another number of decimals: `5.0/2` is `2.5`, not `2.500000`.
- Timestamps have at most 7 decimals.
- Strings sort by character code, as in a Db2 database with the collation `IDENTITY`.
- `VARCHAR(n)` counts characters, not bytes. `LENGTH` counts bytes, `SUBSTR` characters; this only matters outside of ASCII.
- A `UNIQUE` constraint can have columns that allow `NULL`, which Db2 refuses.
- Without `SET SCHEMA`, the schema is `PUBLIC`, not the name of the user.
- `CURRENT SCHEMA` and `SYSCAT.SCHEMATA` have no blanks after short names, which Db2 fills up to 8 characters.
- Db2 wants a `REORG` after some `ALTER TABLE`s before the table can be used, and gives an error without. Here nothing needs one.
- `DROP TABLE` is an error while a view uses the table. Db2 drops it, and the view stops working.
- `PREVVAL` next to `NEXTVAL` in the same row gives the new number, not the one before.
- A generated column needs its type: `G INTEGER GENERATED ALWAYS AS (N * 2)`.
- Not supported: SQL PL, stored procedures, triggers, temporary tables, `XML`, `(+)` for outer joins, `SUBSTR2`, `SUBSTRING(..., OCTETS)`, `SOUNDEX`.
- `ROUND` of a `DOUBLE` can differ in the last digit.
- Native error numbers (`SQL0803N`) are not there, and `SqlState` differs for some errors: a table that does not exist is `42P01` here and `42704` in Db2. For duplicate keys (`23505`), missing references (`23503`) and checks (`23513`) it is the same, but a delete or update that `RESTRICT` stops is `23503` here and `23001` there.
- The names of days and months are always English.

## SQL Server

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=SQLSERVER");
db.Open();
db.Execute("""
    CREATE TABLE [dbo].[Orders] ([Id] INT IDENTITY(1,1) PRIMARY KEY CLUSTERED, [Due] DATETIME NOT NULL CONSTRAINT [DF_Due] DEFAULT (GETDATE())) ON [PRIMARY]
    GO
    CREATE PROCEDURE dbo.Late @days INT = 30 AS
        SELECT TOP (10) Id FROM dbo.Orders WITH (NOLOCK) WHERE Due < DATEADD(DAY, -@days, GETDATE())
    GO
    EXEC dbo.Late @days = 5
    """);
```

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/sqlserver` were compared with SQL Server 2022.

### Queries and changes

- `[name]`, `N'text'`, `0xFF`, `%`, `&`, `|`, `^`, `~`, `!=`, `+` for strings, and statements without semicolons. The database in `db.dbo.t` is ignored
- `TOP (n) PERCENT WITH TIES`, `CROSS APPLY` and `OUTER APPLY`, `PIVOT` and `UNPIVOT`, `SELECT ... INTO`, `FOR JSON PATH` and `AUTO`, `FOR XML PATH` as it is used to join strings, `OPENJSON`, `STRING_SPLIT`, `GENERATE_SERIES`
- `OUTPUT` with `INTO`, `UPDATE` and `DELETE` with `FROM` and `TOP`, `MERGE` with `$action` and `NOT MATCHED BY SOURCE`
- `COLLATE` in expressions, for names with `_CI_`, `_CS_` and `_BIN`
- Table hints and `OPTION (...)` have no effect

### Functions and types

| | |
|---|---|
| Choices | `ISNULL`, `IIF`, `CHOOSE`, `ISNUMERIC`, `ISDATE` |
| Strings | `LEN`, `DATALENGTH`, `CHARINDEX`, `PATINDEX`, `STUFF`, `REPLICATE`, `CONCAT_WS`, `STRING_AGG`, `QUOTENAME`, `FORMAT`, `STRING_ESCAPE`, `FORMATMESSAGE` |
| Dates | `GETDATE`, `SYSUTCDATETIME`, `DATEADD`, `DATEDIFF`, `DATEPART`, `DATENAME`, `EOMONTH`, `DATEFROMPARTS` |
| Conversions | `CONVERT` with styles, `TRY_CAST`, `TRY_CONVERT`, `PARSE`, `TRY_PARSE` |
| Others | `NEWID`, `HASHBYTES`, `CHECKSUM`, `JSON_VALUE`, `JSON_QUERY`, `SCOPE_IDENTITY`, `IDENT_CURRENT`, `NEXT VALUE FOR` |
| Types | `BIT`, `TINYINT` from 0 to 255, `MONEY`, `DATETIME` in steps of 1/300 s, `SMALLDATETIME`, `DATETIME2`, `DATETIMEOFFSET`, `UNIQUEIDENTIFIER` with its own order, `VARCHAR(MAX)`, `ROWVERSION`, `SYSNAME` |

### Batches and procedures

- `DECLARE`, `SET @x`, `SELECT @x = c`, `IF`, `WHILE`, `BREAK`, `CONTINUE`, `RETURN`, `WAITFOR DELAY`, `PRINT`, `THROW`, `RAISERROR`, `TRY` and `CATCH`, and `GO`, also with a number
- `CREATE`, `CREATE OR ALTER`, `ALTER` and `DROP PROCEDURE`, with defaults and `OUTPUT`; `EXEC`, `EXEC (@sql)`, `sp_executesql` and `INSERT ... EXEC`
- `#temporary` tables and `@table` variables. They belong to the connection, need no lock and are not in the file
- `@@ROWCOUNT`, `@@ERROR`, `@@TRANCOUNT`, `XACT_STATE()`, `ERROR_NUMBER()` and the like, `NOCOUNT`, `XACT_ABORT`, nested `BEGIN TRAN` and `SAVE TRAN`

In ADO.NET, `CommandType.StoredProcedure` and all values of `ParameterDirection` work with this dialect. `DnpDbConnection.InfoMessage` has what `PRINT` says.

```csharp
using var c = new DnpDbCommand("dbo.AddOrder", db) { CommandType = CommandType.StoredProcedure };
c.Parameters.AddWithValue("@customer", "Ann");
c.Parameters.Add(new DnpDbParameter { ParameterName = "@id", DbType = DbType.Int32, Direction = ParameterDirection.Output });
c.ExecuteNonQuery();
var id = (int)c.Parameters["@id"].Value!;
```

As in SQL Server, most errors do not end a batch: the statements after the one that failed still run, and then the command throws. `DnpDbException.Number` is SQL Server's number for common errors, such as 2627 for a duplicate key and 547 for a foreign key or check. Others have 50000. Messages are DnPDB's own.

### Behaviour

| | ISO databases | SQL Server databases |
|---|---|---|
| Names | Upper case without quotes | As written, and found in any case |
| Default schema | `PUBLIC` | `dbo` |
| `'a' = 'A '` | False | True, also in `LIKE`, joins, `GROUP BY` and unique indexes |
| Strings, where a number or date is needed | An error | Converted, also in `+` |
| `1/3.0` | As many digits as fit | `0.333333`: the number of decimals follows SQL Server's rules |
| `SUM` and `AVG` of `INT` | `BIGINT`, and `NUMERIC` for `AVG` | `INT`; `AVG` cuts off |
| `NULL` in a unique index | Many | One, unless the index has `WHERE x IS NOT NULL` |
| `CAST` to a string that is too short | An error | Cut off |
| `TRUNCATE TABLE` | Identity numbers go on | They start again |

### Schema scripts

Scripts that SSMS or EF Core generate run.

- `IDENTITY`, `SET IDENTITY_INSERT`, computed columns, named defaults, `WITH CHECK` and `NOCHECK`, `sp_rename`, `ALTER SCHEMA ... TRANSFER`, `DBCC CHECKIDENT`
- In `sys`: `schemas`, `databases`, `objects`, `tables`, `views`, `procedures`, `parameters`, `sequences`, `columns`, `identity_columns`, `computed_columns`, `types`, `indexes`, `index_columns`, `foreign_keys`, `foreign_key_columns`, `key_constraints`, `check_constraints`, `default_constraints`, `partitions` and `sql_modules`, with the most used columns. `extended_properties` and `triggers` are empty
- `OBJECT_ID`, `OBJECT_NAME`, `COL_LENGTH`, `SCHEMA_ID`, `DB_NAME`, `OBJECTPROPERTY`, `COLUMNPROPERTY`

Accepted without an effect: `USE`, `ON [PRIMARY]`, `CLUSTERED`, `INCLUDE`, `ASC` and `DESC` in indexes, `WITH (PAD_INDEX = ...)`, `SET ANSI_NULLS ON` and the like, `CHECKPOINT`, `GRANT`, `DENY`, `REVOKE`, `sp_addextendedproperty`.

### Differences from SQL Server that remain

- **Not supported:** triggers, `CREATE FUNCTION`, cursors, `CREATE TYPE` and tables as parameters, `XML` columns, `hierarchyid`, `geography`, `sql_variant` in tables, full-text search, temporal tables, linked servers, `sp_getapplock`. Also `MERGE` with `TOP`, `FOR JSON AUTO` with several tables, `ALTER INDEX ... DISABLE`, renaming a view or procedure, and `SET` options other than the usual ones.
- `DECIMAL` holds 28 digits, not 38.
- `TIMESTAMP` without brackets is ISO's type with date and time, because the EF Core provider sends it. `[timestamp]` and `ROWVERSION` are SQL Server's.
- `VARCHAR` without a length is unlimited in a table, and one character in a variable or parameter.
- `DATE` and `TIME` come as `DateOnly` and `TimeOnly`, where SqlClient gives `DateTime` and `TimeSpan`. `GetFieldValue<DateTime>` works too.
- A batch runs to its end before its first rows come, so all its results are in memory for a moment. While it waits for another writer, it blocks a thread, also with `ExecuteReaderAsync`.
- A batch is not checked as a whole first. A mistake in the last statement shows after the others ran, and a column that `ALTER TABLE` added can be used in the same batch.
- Several mistakes that SQL Server refuses are accepted: a `BIT` column alone as a condition, several cascading paths to one table, dropping a column that has a default.
- `SELECT INTO` does not make an identity column. `IDENTITY` needs a whole-number type.
- Rows in `VALUES` convert column by column to the type of the table, where SQL Server first finds one type for all rows.
- `sbyte` below zero cannot be stored in `TINYINT`.
- Object ids are made from names, so they are other numbers. Dates in `sys` are 2000-01-01. `CHECKSUM` and `RAND(n)` give other numbers.
- `VARCHAR` sorts `-` and `_` as `NVARCHAR` does. Only collations that ignore case can stand on a column.
- `CONVERT` has no Hijri styles.

## PostgreSQL

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=POSTGRESQL");
db.Open();
db.Execute("""
    CREATE TYPE status AS ENUM ('open', 'done');
    CREATE TABLE orders (id serial PRIMARY KEY, tags text[] NOT NULL DEFAULT '{}', state status DEFAULT 'open', data jsonb, due timestamptz DEFAULT now() + interval '1 month');
    CREATE UNIQUE INDEX ON orders (lower(data->>'code')) WHERE state = 'open';
    INSERT INTO orders (tags, data) VALUES ('{new,big}', '{"code": "A1"}') ON CONFLICT DO NOTHING RETURNING id;
    SELECT DISTINCT ON (state) id, data->>'code' FROM orders WHERE 'new' = ANY(tags) ORDER BY state, due DESC LIMIT 10
    """);
```

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/postgresql` were compared with PostgreSQL 18, with its default collation `en_US.utf8`.

### Queries and changes

- `x::type`, `$$text$$`, `E'a\n'`, `$1`, `LIMIT` and `OFFSET`, `DISTINCT ON`, `ILIKE`, `~`, `~*`, `SIMILAR TO`, `USING`, `COLLATE "C"`
- Functions as tables, with `WITH ORDINALITY`: `generate_series`, `unnest`, `jsonb_array_elements`, `jsonb_to_recordset` and so on
- `RETURNING`, `INSERT ... ON CONFLICT`, `UPDATE ... FROM`, `DELETE ... USING`, `MERGE`, and changes in `WITH`
- Changes to simple views go to their table
- `FOR UPDATE`, `SKIP LOCKED` and `NOWAIT` have no effect. The functions for advisory locks always succeed, and lock nothing

### Functions and types

| | |
|---|---|
| Strings | `format`, `concat_ws`, `split_part`, `string_agg`, `string_to_array`, `regexp_replace`, `regexp_match`, `regexp_split_to_array`, `translate`, `initcap`, `encode`, `decode`, `md5`, `sha256`, `quote_ident` and the like |
| Dates | `now`, `clock_timestamp`, `date_trunc`, `date_part`, `extract`, `age`, `make_date` and the like, `to_char`, `to_date`, `to_timestamp`, `justify_interval`, `AT TIME ZONE` |
| JSON | `->`, `->>`, `#>`, `#>>`, `@>`, `?`, `-`, `jsonb_set`, `jsonb_insert`, `jsonb_build_object`, `jsonb_agg`, `jsonb_path_query`, `to_jsonb`, `row_to_json` |
| Arrays | `ARRAY[...]`, `a[1]`, `a[1:2]`, `= ANY(a)`, `&&`, `@>`, <code>&#124;&#124;</code>, `array_agg`, `array_length`, `array_position`, `array_remove` and the like |
| Others | `percentile_cont`, `width_bucket`, `gen_random_uuid`, `uuidv7`, `num_nulls`, `current_setting`, `set_config` |
| Types | `text`, `bytea`, `serial`, `uuid`, `timestamptz`, `interval`, `json`, `jsonb`, `citext`, `money` and `inet` as text, arrays, enums and domains |

In .NET:

- Arrays are `T[]` and `T?[]`. `List<T>` works as a parameter and with `GetFieldValue`, so `WHERE id = ANY(@ids)` takes a list.
- An `interval` is a `TimeSpan` if it has no months, and always a `DnpDbInterval`.
- An enum is a string, or a .NET enum. A string parameter needs a cast to be compared with one: `state = @s::status`.

### Functions, procedures and triggers

- `CREATE FUNCTION` and `CREATE PROCEDURE` in `sql` and `plpgsql`, with defaults, `OUT`, `VARIADIC`, overloads, `SETOF` and `RETURNS TABLE`; `CALL` and `DO`
- PL/pgSQL with `IF`, `CASE`, loops, `FOR` over numbers, queries and arrays, `RETURN NEXT`, `RETURN QUERY`, `EXECUTE ... USING`, `SELECT INTO STRICT`, `PERFORM`, `GET DIAGNOSTICS`, `RAISE`, `EXCEPTION`, `%TYPE`, `%ROWTYPE`, records and simple cursors. `COMMIT` and `ROLLBACK` work in procedures
- Triggers before, after and instead of; for each row and statement; `WHEN`, `UPDATE OF`, `NEW`, `OLD`, `TG_OP` and the like, `REFERENCING`, and constraint triggers that can be deferred
- Temporary tables, with `ON COMMIT`. They belong to the connection and are not in the file

`CommandType.StoredProcedure` calls a procedure, and output parameters get their values, as with [SQL Server](#batches-and-procedures). `DnpDbConnection.InfoMessage` has what `RAISE NOTICE` says. `DnpDbException` has `SqlState`, `Detail` and `Hint`, and where they are known `SchemaName`, `TableName`, `ColumnName` and `ConstraintName`.

### Behaviour

| | ISO databases | PostgreSQL databases |
|---|---|---|
| Names | Upper case without quotes | Lower case without quotes |
| Default schema | `PUBLIC` | `public`, and `search_path` |
| Where `NULL` sorts | Lowest | Highest |
| Strings sort | By character code | By language: `a`, `B`, `c`. `'a' = 'A'` is still false |
| `due = '2024-12-31'` | An error | Works, since a literal takes the type it is compared with. `textcolumn = 5` is an error |
| `1/3.0` | As many digits as fit | `0.33333333333333333333` |
| `date - date` | An interval | A number of days |
| `CAST` to a string that is too short | An error | Cut off |
| An error in a transaction | The transaction goes on | Everything until `ROLLBACK` fails with `25P02` |
| Several statements in one command | Each on its own | One transaction, if none is open |
| `now()` | | The same in the whole transaction |

### Schema scripts

Scripts from `pg_dump` run, also with data as `COPY ... FROM stdin`, and migration scripts with `DO $EF$` blocks. `DnPDB` does not know the commands of `psql`, except for those that `pg_dump` writes.

- `serial` and sequences, enums, domains, partial indexes, indexes on expressions, materialized views, deferred constraints, `INCLUDE`, `NULLS NOT DISTINCT`
- `CREATE EXTENSION` for `uuid-ossp`, `pgcrypto`, `citext`, `pg_trgm`, `btree_gin`, `btree_gist`, `pg_stat_statements`, `unaccent`, `fuzzystrmatch`, `intarray` and `tablefunc`. Only the first three bring something: `uuid_generate_v4`, `gen_random_uuid` and the type `citext`. Functions such as `similarity` or `crypt` are missing
- In `pg_catalog`: `pg_class`, `pg_attribute`, `pg_attrdef`, `pg_type`, `pg_index`, `pg_constraint`, `pg_enum`, `pg_proc`, `pg_trigger`, `pg_namespace`, `pg_tables`, `pg_indexes`, `pg_views`, `pg_sequences` and others, with the most used columns; `to_regclass`, `format_type`, `pg_get_constraintdef` and the like; and `information_schema`

Accepted without an effect: `COMMENT ON`, `GRANT`, `REVOKE`, `OWNER TO`, `LOCK`, `VACUUM`, `ANALYZE`, `REINDEX`, `UNLOGGED`, tablespaces, storage options, the method of an index, and anything about roles.

### Differences from PostgreSQL that remain

- **Not supported:** full-text search, ranges and exclusion constraints, composite types, arrays with several dimensions, bit strings, geometric types, `XML`, `hstore`, PostGIS, inheritance and partitions, `TABLESAMPLE`, `ROWS FROM`, `CREATE RULE`, `OPERATOR` and `AGGREGATE`, `WITH CHECK OPTION`, row-level security, event triggers, `LISTEN` and `NOTIFY`, `PREPARE` and `DECLARE` outside of functions, `COPY ... TO`, other languages than SQL and PL/pgSQL.
- `numeric` holds 28 digits and no `NaN`. Dates have no `infinity`, and no years before 1.
- A table has at most one identity column. `serial` can be there several times.
- A domain cannot be based on another domain.
- Punctuation can sort differently.
- Rows without `ORDER BY` can come in another order, above all after an `UPDATE`.
- Regular expressions are .NET's, which differ in rare cases.
- `jsonb` takes `1` and `1.0` as different values.
- Definitions come back as they were written: `DEFAULT 'x'`, not `'x'::text`. Comments are not kept.
- `SQLERRM` has DnPDB's text. `SQLSTATE` is the same.
- ISO forms that PostgreSQL does not have are accepted, because the EF Core provider sends them.

## MySQL

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=MYSQL");
db.Open();
db.Execute("""
    CREATE TABLE orders (id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY, code VARCHAR(20) NOT NULL UNIQUE, state ENUM('open', 'done') DEFAULT 'open', data JSON, due DATETIME, KEY (due)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
    INSERT INTO orders (code, data, due) VALUES ('A1', '{"qty": 2}', NOW() + INTERVAL 1 MONTH) ON DUPLICATE KEY UPDATE data = VALUES(data);
    SELECT id, data->>'$.qty' FROM `orders` WHERE code = 'a1' ORDER BY due DESC LIMIT 0, 10
    """);
```

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/mysql` were compared with MySQL 9.7. MariaDB is a different database, and not the aim.

### Queries and changes

- `` `name` ``, `"text"`, `#` comments, `LIMIT m, n`, `<=>`, `DIV`, `XOR`, `REGEXP`, `STRAIGHT_JOIN`, `WITH ROLLUP`, aliases in `GROUP BY` and `HAVING`, and `JSON_TABLE`
- `INSERT IGNORE`, `INSERT ... SET`, `ON DUPLICATE KEY UPDATE`, `REPLACE`, and `UPDATE` and `DELETE` with joins, `ORDER BY` and `LIMIT`
- `@x` and `?` are parameters. Without a parameter of that name, `@x` is a variable of the session, as in `SELECT @x := 1`
- `PREPARE`, `EXECUTE ... USING` and `DEALLOCATE PREPARE`
- `GET_LOCK` and `RELEASE_LOCK` lock between sessions. `FOR UPDATE`, `SKIP LOCKED` and hints have no effect

### Functions and types

| | |
|---|---|
| Strings | `CONCAT`, `CONCAT_WS`, `GROUP_CONCAT`, `SUBSTRING_INDEX`, `FIND_IN_SET`, `FIELD`, `ELT`, `FORMAT`, `LPAD`, `REGEXP_REPLACE`, `HEX`, `TO_BASE64`, `MD5`, `SHA2` and the like |
| Dates | `NOW`, `DATE_ADD`, `+ INTERVAL 1 DAY`, `DATEDIFF`, `TIMESTAMPDIFF`, `DATE_FORMAT`, `STR_TO_DATE`, `LAST_DAY`, `UNIX_TIMESTAMP`, `FROM_UNIXTIME`, `CONVERT_TZ` and the like |
| JSON | `->`, `->>`, `JSON_EXTRACT`, `JSON_SET`, `JSON_CONTAINS`, `JSON_OBJECT`, `JSON_ARRAYAGG`, `JSON_OBJECTAGG`, `MEMBER OF` and the like |
| Others | `IF`, `IFNULL`, `UUID`, `INET_ATON`, `LAST_INSERT_ID`, `ROW_COUNT`, `FOUND_ROWS`, `DATABASE` |
| Types | All numbers, also `UNSIGNED`; `BIT`, `YEAR`, `ENUM`, `SET`, `JSON`, `DATETIME`, `TIMESTAMP`, `TIME` beyond 24 hours, and the sizes of `TEXT` and `BLOB` |

.NET gets the same types as from MySqlConnector, except that `DATE` is a `DateOnly` and `CHAR(36)` a string. `TINYINT(1)` is a `bool`, `BIGINT UNSIGNED` a `ulong` and `TIME` a `TimeSpan`.

### Procedures, functions and triggers

- `CREATE PROCEDURE`, `FUNCTION` and `TRIGGER`, with `BEGIN`, `DECLARE`, `IF`, `CASE`, `WHILE`, `REPEAT`, `LOOP`, `LEAVE`, `ITERATE` and cursors
- Handlers for numbers, states, named conditions, `NOT FOUND`, `SQLWARNING` and `SQLEXCEPTION`; `SIGNAL`, `RESIGNAL` and `GET DIAGNOSTICS`
- Triggers fire for each row, in the order of `FOLLOWS` and `PRECEDES`. What foreign keys do fires none, as in MySQL
- A program keeps the `sql_mode` that it was made with

`CommandType.StoredProcedure` calls a procedure. Parameters go by their names, and those with `Output` or `InputOutput` get their values once all results are read. A function gives its value to a parameter with `ReturnValue`.

```csharp
using var c = db.CreateCommand();
(c.CommandText, c.CommandType) = ("add_order", CommandType.StoredProcedure);
c.Parameters.Add(new DnpDbParameter("customer", 7));
var id = new DnpDbParameter("id", null) { Direction = ParameterDirection.Output };
c.Parameters.Add(id);
using (var r = c.ExecuteReader())
    do while (r.Read()) { /* the rows of each SELECT in the procedure */ } while (r.NextResult());
```

### Behaviour

| | ISO databases | MySQL databases |
|---|---|---|
| `"text"` | A name | A string, unless `sql_mode` has `ANSI_QUOTES` |
| <code>a &#124;&#124; b</code> | Joins strings | Means `OR`, unless `sql_mode` has `PIPES_AS_CONCAT` |
| Names | Upper case without quotes | Kept as written, and found in any case |
| Schemas | `PUBLIC` | A schema is a database: `CREATE DATABASE`, `USE`, `shop.orders` |
| `'a' = 'A'` | False | True, and so is `'a' = 'á'`. Columns can have another collation, such as `utf8mb4_bin` |
| `'abc' = 0`, `'5' + 1` | Errors | True, and `6` |
| `1 = 1` | A `BOOLEAN` | The number `1` |
| `1/3`, `1/0` | An integer, and an error | `0.3333`, and `NULL` in a query |
| `UPDATE t SET a = a + 1, b = a` | `b` gets the old `a` | `b` gets the new `a` |
| `0` or `NULL` in an `AUTO_INCREMENT` column | | Takes the next number |
| `CREATE TABLE` and the like in a transaction | Part of it | Commit it |
| A value that does not fit | An error | An error, or cut to fit if `sql_mode` is not strict |

A change of `sql_mode` that affects how text is read counts from the next command on, not within the same command text.

`DnpDbException.Number` is MySQL's number, such as 1062 for a duplicate key, and `SqlState` is MySQL's too. Rare errors have 1105 and `HY000`.

### Schema scripts

Scripts from `mysqldump` run, with their data, triggers and routines. `/*!40101 ... */` counts as SQL, and `DELIMITER` works in any script. Dump binary columns with `--hex-blob`.

- `AUTO_INCREMENT`, `KEY` in a table, indexes on expressions and on `name(10)`, generated columns, `ON UPDATE CURRENT_TIMESTAMP`, `CREATE TABLE ... LIKE` and `AS`, `ALTER TABLE` with `MODIFY`, `CHANGE`, `FIRST` and `AFTER`, `RENAME TABLE`, and temporary tables
- `SHOW` for tables, columns, indexes, databases, variables, warnings, triggers, procedures, functions and their `CREATE` statements; `DESCRIBE`; and `information_schema` with MySQL's columns

Accepted without an effect: `ENGINE`, partitions, `LOCK TABLES`, `GRANT`, `REVOKE`, users and roles, `ANALYZE TABLE`, `FLUSH` and most settings.

### Entity Framework Core

`UseDnPDB("...;Dialect=MYSQL")` writes backticks and `CONCAT` for this dialect. It has to know the dialect before it connects, so **`Dialect=MYSQL` must be in the connection string**, also for a file that has the dialect already.

- MySQL has no sequences, and migrations commit as they go.
- `string.Join` over a group needs a constant separator, and its result ends at `group_concat_max_len`.
- Times keep 6 decimals, and a `DateTimeOffset` no offset.
- The SQL can contain `DNPDB_DIFFERENCE`, `DNPDB_SPAN`, `DNPDB_SECONDS`, `DNPDB_CLOCK` and `DNPDB_ROUND`, which exist only here.

### Differences from MySQL that remain

- **Not supported:** full-text search (`FULLTEXT` indexes are accepted), spatial types, `VECTOR`, events, `LOAD DATA`, `INTO OUTFILE`, `HANDLER`, XA transactions, functions in C, programs in JavaScript, JSON duality views, tables of `mysql` and `performance_schema`, `JSON_SCHEMA_VALID`, `JSON_STORAGE_SIZE` and `COERCIBILITY`.
- `DECIMAL` holds 28 digits. There are no dates such as `0000-00-00`.
- Names of tables and their aliases are found in any case. MySQL on Linux is strict about them.
- There are no warnings, so a `SQLWARNING` handler only sees what `SIGNAL` raises.
- Functions work without `DETERMINISTIC` or `READS SQL DATA`. A MySQL server with a binary log can refuse them.
- `SQL SECURITY` is kept, but there are no rights to check. The definer is always `root`.
- `MD5` and `SHA1` work, though MySQL 9.7 has dropped them.
- Foreign keys are always checked. MySQL misses some, when an index has more columns than the key.
- Changes with joins can fire triggers in another order.
- Rows without `ORDER BY` can come in another order.
- Moments of creation in the catalog are not known, and show 2000-01-01.

## Oracle

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=ORACLE");
db.Open();
db.Execute("""
    CREATE TABLE orders (id NUMBER(10) GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, code VARCHAR2(20) NOT NULL UNIQUE, due DATE DEFAULT SYSDATE);
    CREATE OR REPLACE PROCEDURE add_order(p_code IN VARCHAR2, p_id OUT NUMBER) IS
    BEGIN
      INSERT INTO orders (code, due) VALUES (p_code, ADD_MONTHS(TRUNC(SYSDATE), 1)) RETURNING id INTO p_id;
    END;
    /
    DECLARE n NUMBER; BEGIN add_order('A1', n); DBMS_OUTPUT.PUT_LINE('Order ' || n); END;
    /
    SELECT id, NVL(code, '?'), TO_CHAR(due, 'YYYY-MM-DD') FROM orders WHERE ROWNUM <= 10 ORDER BY due
    """);
```

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/oracle` were compared with Oracle AI Database 26ai Free. Where it answers differently, a line `-- Oracle differs` in the script says why.

### Queries and changes

- `DUAL`, `ROWNUM`, `ROWID`, `MINUS`, `(+)`, `CONNECT BY` with `LEVEL`, `PRIOR` and `SYS_CONNECT_BY_PATH`, `PIVOT` and `UNPIVOT`, `KEEP (DENSE_RANK ...)`, `CROSS APPLY`, functions in `WITH`, and `JSON_TABLE`
- `INSERT ALL` and `FIRST`, `MERGE` with `DELETE WHERE`, `UPDATE t SET (a, b) = (SELECT ...)`, and `RETURNING ... INTO`
- `:x` is a parameter. For `RETURNING ... INTO :x`, give a parameter with `Output`
- `seq.NEXTVAL` and `seq.CURRVAL`. `FOR UPDATE` and hints have no effect

### Functions and types

| | |
|---|---|
| Strings | `SUBSTR`, `INSTR`, `LPAD`, `TRANSLATE`, `INITCAP`, `REGEXP_REPLACE`, `REGEXP_SUBSTR`, `LISTAGG`, `STANDARD_HASH` and the like |
| Numbers | `MOD`, `REMAINDER`, `TRUNC`, `BITAND`, `WIDTH_BUCKET`, `MEDIAN`, `PERCENTILE_CONT`, `RATIO_TO_REPORT` and the like |
| Dates | `SYSDATE`, `ADD_MONTHS`, `MONTHS_BETWEEN`, `LAST_DAY`, `NEXT_DAY`, `TRUNC` and `ROUND` with formats, `NUMTODSINTERVAL`, `FROM_TZ` and the like |
| Conversion | `TO_CHAR`, `TO_DATE`, `TO_TIMESTAMP` and `TO_NUMBER` with formats, following `NLS_DATE_FORMAT` and the other settings of the session |
| JSON | `JSON_VALUE`, `JSON_QUERY`, `JSON_EXISTS`, `JSON_OBJECT`, `JSON_ARRAYAGG`, `JSON_TRANSFORM`, and names into it, as in `o.data.qty` |
| Others | `NVL`, `NVL2`, `DECODE`, `COALESCE`, `SYS_GUID`, `SYS_CONTEXT` |
| Types | `NUMBER`, `BINARY_DOUBLE`, `VARCHAR2`, `NVARCHAR2`, `CHAR`, `CLOB`, `RAW`, `BLOB`, `DATE`, `TIMESTAMP`, both intervals, `BOOLEAN` and `JSON` |

### PL/SQL

- Blocks, procedures, functions and packages, with overloading, defaults, `OUT` and `IN OUT`, `%TYPE` and `%ROWTYPE`, cursors and `REF CURSOR`, loops, labels, exceptions with `EXCEPTION_INIT` and `RAISE_APPLICATION_ERROR`, `EXECUTE IMMEDIATE`, and `PRAGMA AUTONOMOUS_TRANSACTION`
- Records, associative arrays, nested tables and varrays, `BULK COLLECT`, `FORALL` with `SAVE EXCEPTIONS`, object types without methods, and pipelined functions
- Triggers before, after and instead of a change, for statements and rows, and compound ones
- Variables of a package belong to the session
- `DBMS_OUTPUT`, `DBMS_LOB`, `DBMS_RANDOM`, `DBMS_UTILITY`, `DBMS_LOCK`, `DBMS_SESSION`, `DBMS_ASSERT`, `DBMS_SQL.RETURN_RESULT`, `UTL_RAW` and `UTL_MATCH`, with the parts that programs mostly use

What `DBMS_OUTPUT` prints comes with the event `InfoMessage`.

`CommandType.StoredProcedure` calls a procedure or a function, also one in a package. Parameters go by their names, and those with `Output` or `InputOutput` get their values. If none has a name, they go by their order. A `REF CURSOR` comes as a result of the reader. A function gives its value to a parameter with `ReturnValue`.

```csharp
using var c = db.CreateCommand();
(c.CommandText, c.CommandType) = ("add_order", CommandType.StoredProcedure);
c.Parameters.Add(new DnpDbParameter("p_code", "A2"));
var id = new DnpDbParameter("p_id", null) { DbType = DbType.Decimal, Direction = ParameterDirection.Output };
c.Parameters.Add(id);
c.ExecuteNonQuery();
```

### Behaviour

| | ISO databases | Oracle databases |
|---|---|---|
| `''` | An empty string | `NULL`, everywhere. So `x = ''` is never true |
| `NULL` in order | First | Last; first with `DESC` |
| <code>'a' &#124;&#124; NULL</code> | `NULL` | `'a'` |
| `1/3`, `1/0` | An integer, and an error | `0.333...`, and an error |
| `'5' + 1`, `id = '5'` | Errors | `6`, and compares numbers |
| `DATE` | A day | A day with a time, to the second. `d + 1` is a day later |
| `d1 - d2` | An interval | A number of days |
| `DATE '2024-01-31' + INTERVAL '1' MONTH` | The last day of February | An error |
| Unique keys | Take `NULL` many times | The same, but `(1, NULL)` only once |
| `CREATE TABLE` and the like in a transaction | Part of it | Commit it |
| A program with an error | Is not made | Is made, and is invalid. `USER_ERRORS` says why, and a call fails |

`DnpDbException.Number` is Oracle's number, such as 1 for a duplicate key (`ORA-00001`). `SqlState` stays that of ISO SQL, since Oracle has none.

### Schema scripts

Scripts for SQL*Plus and from `DBMS_METADATA.GET_DDL` run. `/` ends a program, and commands such as `SET`, `PROMPT` and `SHOW ERRORS` are skipped.

- Identity columns, sequences, virtual columns, `DEFAULT ON NULL`, indexes on expressions, synonyms, temporary tables, materialized views, `WITH CHECK OPTION`, comments and deferred constraints
- `USER_`, `ALL_` and `DBA_` views of tables, columns, constraints, indexes, views, sequences, triggers, objects, source and errors, and `V$VERSION`

Accepted without an effect: tablespaces, storage, partitions, `GRANT`, `REVOKE`, users, roles and statistics.

### Entity Framework Core on Oracle

`UseDnPDB("...;Dialect=ORACLE")` writes SQL for this dialect. It has to know the dialect before it connects, so **`Dialect=ORACLE` must be in the connection string**, also for a file that has the dialect already.

- Types are like those of Oracle's own provider: `NUMBER(10)` for `int`, `NVARCHAR2(2000)` for a `string` without a length, `RAW(16)` for a `Guid`, and `BOOLEAN` for `bool`. For longer texts, say `HasColumnType("NCLOB")`.
- An empty string is saved as `NULL`, so a required one is refused. `x.Name == ""` finds rows with `NULL`.
- Migrations commit as they go. There are no idempotent scripts, and tables cannot move to another schema.
- Foreign keys can only cascade or set `NULL`; there is no other action.

### Differences from Oracle that remain

- **Not supported:** columns of object and collection types, methods and inheritance of object types, `XMLTYPE`, spatial types, `VECTOR`, Oracle Text, `MODEL`, `MATCH_RECOGNIZE`, flashback, `LOG ERRORS`, `INSERT` into a subquery, `MERGE` into a view, `PIVOT XML`, database links, external tables, queues, `DBMS_SCHEDULER`, `DBMS_METADATA`, cursors of `DBMS_SQL`, `UTL_FILE`, `UTL_HTTP`, Java, duality views and property graphs.
- `NUMBER` holds 28 digits, and seconds have 7 decimals. The last digits of a `BINARY_DOUBLE` or `BINARY_FLOAT` as a `NUMBER` can differ.
- Named time zones become offsets.
- There are no rights to check, and everyone can read the `DBA_` views.
- `SQLERRM` and messages do not have the lines with `ORA-06512`.
- `USER_ERRORS` can show fewer errors than Oracle, and the text of expressions in the catalog can differ.
- `DBMS_LOB` works on values, and an empty `CLOB` is `NULL`.
- `ORA_HASH`, `DBMS_UTILITY.GET_HASH_VALUE` and `DBMS_RANDOM` give other values.
- `CREATE` in an autonomous transaction is refused while the outer one has changed data.
- Rows without `ORDER BY` can come in another order.

## DuckDB

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=DUCKDB");
db.Open();
db.Execute("""
    CREATE TABLE lines (order_id INTEGER, item VARCHAR, qty INTEGER, tags VARCHAR[]);
    INSERT INTO lines VALUES (1, 'pen', 2, ['blue', 'new']), (1, 'ink', 1, []), (2, 'pen', 5, NULL);
    FROM lines SELECT item, sum(qty) AS total GROUP BY ALL ORDER BY total DESC;
    SELECT * EXCLUDE (tags), list_transform(tags, lambda t: upper(t)) AS loud FROM lines;
    COPY lines TO 'lines.csv';
    SELECT * FROM 'lines.csv' WHERE qty > 1
    """);
```

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/duckdb` were compared with DuckDB 2.0.1. Where it answers differently, a line `-- DuckDB differs` in the script says why.

### Queries and changes

- `FROM` first, `SELECT *` with `EXCLUDE`, `REPLACE` and `RENAME`, `COLUMNS(...)`, `GROUP BY ALL`, `ORDER BY ALL`, `QUALIFY`, `USING SAMPLE`, `PIVOT` and `UNPIVOT`, and names of selected values in `WHERE` and `GROUP BY`
- `ASOF`, `SEMI`, `ANTI`, `POSITIONAL` and lateral joins
- `INSERT OR REPLACE`, `ON CONFLICT`, `INSERT ... BY NAME`, `RETURNING`, `UPDATE ... FROM`, `DELETE ... USING` and `MERGE INTO`
- `PREPARE` and `EXECUTE`, `SET VARIABLE`, `DESCRIBE`, `SHOW`, `SUMMARIZE` and `PRAGMA`
- `?`, `$1` and `$name` are parameters

### Functions and types

| | |
|---|---|
| Lists, structs and maps | `[1, 2]`, `{'a': 1}`, `MAP {...}`, slices, comprehensions, `unnest`, `list_transform`, `list_filter` and `list_reduce` with lambdas, `list_aggregate`, `struct_pack`, `map_from_entries` and the like |
| Strings | `format`, `printf`, `string_split`, `regexp_extract`, `regexp_replace`, `levenshtein`, `strip_accents`, `md5`, `sha256` and the like |
| Dates | `date_trunc`, `date_diff`, `date_part`, `strftime`, `strptime`, `time_bucket`, `make_date`, `generate_series` and the like |
| JSON | `->`, `->>`, `json_extract`, `json_transform`, `json_structure`, `json_each`, `json_group_array` and the like |
| Aggregates | `arg_max`, `list`, `string_agg`, `histogram`, `quantile_cont`, `median`, `mode`, `approx_count_distinct` and the like, with `FILTER` and `ORDER BY` |
| Types | Whole numbers from `TINYINT` to `HUGEINT`, also without a sign, `DECIMAL`, `FLOAT`, `DOUBLE`, `VARCHAR`, `BLOB`, `BIT`, `DATE`, `TIME`, `TIMESTAMP` with its variants, `TIMESTAMPTZ`, `INTERVAL`, `UUID`, `JSON`, `ENUM`, `STRUCT`, `MAP`, `UNION`, lists and arrays |

In .NET, a list is a `List<T>`, a struct is a `Dictionary<string, object?>` or a class of yours with `GetFieldValue<T>`, a map is a `Dictionary<K, V>`, and a `HUGEINT` is an `Int128`.

### Files

- `read_csv`, `read_json`, `read_text`, `read_blob` and `glob`, and file names in `FROM`, also with `*` and several files. Types and separators are found as DuckDB finds them
- `COPY` to and from CSV and JSON, also compressed with gzip; `EXPORT DATABASE` and `IMPORT DATABASE`
- `ATTACH 'other.db' AS other (READ_ONLY)` reads another DnPDB file with this dialect, and `ATTACH ':memory:' AS m` adds an empty database. Both belong to the connection
- Through a [server](../README.md), files are refused, since they would be those of the server's computer. `--files`, or `AllowFiles = true` in code, allows them

### Behaviour

| | ISO databases | DuckDB databases |
|---|---|---|
| Names | In capitals, unless quoted | As written, and found whatever their case, also quoted |
| `NULL` in order | First | Last, also with `DESC` |
| `1/3` | An integer | `0.333...`; `1//3` is `0` |
| `id = '5'` | An error | Compares numbers |
| `d1 - d2` | An interval | A number of days |
| `DATE '2024-01-31' + INTERVAL 1 MONTH` | A date | A timestamp |
| An error in a transaction | Undoes its statement | Stops the transaction until `ROLLBACK` |
| `TIMESTAMPTZ` | Keeps its offset | A point in time, shown in the time zone of the session |
| Columns without a name | Numbered | Named after the expression, as in `sum(qty)` |

Messages are those of DuckDB and start with their category, such as `Catalog Error:`. `SqlState` stays that of ISO SQL, since DuckDB has none.

### Schema scripts

- Generated columns, sequences, types, macros with defaults and overloads, views, indexes on expressions, triggers, comments and temporary objects
- `duckdb_tables()`, `duckdb_columns()`, `duckdb_constraints()` and the like, with the `sql` of each object, `information_schema`, and the parts of `pg_catalog` that DuckDB has

`GENERATED ... AS IDENTITY`, `ON DELETE CASCADE` and `SET NULL`, `ALTER TABLE ... ADD FOREIGN KEY`, `ADD CHECK` and `DROP CONSTRAINT` work here, although **DuckDB refuses them**. Entity Framework Core needs them.

### Entity Framework Core on DuckDB

`UseDnPDB("...;Dialect=DUCKDB")` writes SQL for this dialect. It has to know the dialect before it connects, so **`Dialect=DUCKDB` must be in the connection string**, also for a file that has the dialect already.

- Times have 6 decimals, and a `DateTimeOffset` comes back in UTC. Its parts, such as `Hour`, are those of UTC too.
- DuckDB has no savepoints, but those that EF Core makes work here. With `AutoSavepointsEnabled = false`, an error stops the transaction until you roll it back.
- Migrations cannot make a column an identity later, move tables to another schema or restart a sequence, and a table with indexes takes few changes.

### Differences from DuckDB that remain

- **Not supported:** Parquet, files over HTTP or S3, compression other than gzip, extensions (`INSTALL` and `LOAD` do nothing), `TIME WITH TIME ZONE`, infinite dates, `COPY FROM DATABASE`, attaching a DnPDB file to write into it, `json_serialize_sql` and functions about DuckDB's storage.
- Files of DuckDB cannot be opened, and DuckDB cannot open those of DnPDB.
- `HUGEINT` and `DECIMAL` hold 28 digits, and dates go from the year 1 to 9999.
- Of the collations, only `NOCASE` has an effect.
- `EXPLAIN` shows the plan of DnPDB.
- `skewness`, `kurtosis` and `approx_quantile` can differ in the last digits, and quartiles of dates in `SUMMARIZE` by a day.
- The catalog has no descriptions of built-in functions and settings, and its object numbers differ.
- Rows without `ORDER BY` can come in another order.

## Firebird

```csharp
using var db = new DnpDbConnection("Database=test;Dialect=FIREBIRD");
db.Open();
db.Execute("""
    CREATE DOMAIN d_code AS VARCHAR(10) DEFAULT 'x' NOT NULL CHECK (VALUE <> '');
    CREATE TABLE orders (id INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, code d_code, due DATE, total COMPUTED BY (id * 10));
    SET TERM ^ ;
    CREATE TRIGGER tr_due FOR orders ACTIVE BEFORE INSERT POSITION 0 AS
    BEGIN
      NEW.due = COALESCE(NEW.due, DATEADD(1 MONTH TO CURRENT_DATE));
    END ^
    CREATE PROCEDURE p_open (n INTEGER) RETURNS (id INTEGER, code d_code) AS
    BEGIN
      FOR SELECT id, code FROM orders ORDER BY due ROWS :n INTO :id, :code DO SUSPEND;
    END ^
    SET TERM ; ^
    INSERT INTO orders (code) VALUES ('A1') RETURNING id, due;
    SELECT FIRST 10 * FROM p_open(5)
    """);
```

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/firebird` were compared with Firebird 5.0.4: 1,853 statements, with the same results, types and errors. The schema scripts of a larger application and the catalog queries of a script generator were compared as well.

### Queries and changes

- `FIRST` and `SKIP`, `ROWS m TO n`, `OFFSET` and `FETCH`, `CONTAINING`, `STARTING WITH`, `SIMILAR TO`, `q'{text}'`, `x'00FF'`, `LATERAL`, windows, `WITH RECURSIVE`, and procedures in `FROM`
- `RETURNING` with `OLD` and `NEW`, `UPDATE OR INSERT ... MATCHING`, `MERGE`, `RDB$DB_KEY`, `WITH LOCK` and `SKIP LOCKED`
- `NEXT VALUE FOR`, `GEN_ID`, `LIST`, `IIF`, `DECODE`, `DATEADD`, `DATEDIFF`, `GEN_UUID`, `HASH`, `RDB$GET_CONTEXT` and the other functions of Firebird 5
- `EXECUTE BLOCK`, also with parameters and rows; `EXECUTE PROCEDURE`; `SET TERM` between statements; `SAVEPOINT`, `COMMIT RETAIN`

### Definitions

- Domains, computed columns, identity columns, sequences, exceptions, views, temporary tables with `ON COMMIT`, indexes that are descending, on an expression or on a part of the rows
- `RECREATE`, `CREATE OR ALTER`, `COMMENT ON`. What others depend on cannot be dropped
- PSQL with all its statements: loops, cursors, `WHEN ... DO`, `EXCEPTION`, `EXECUTE STATEMENT` with parameters, `IN AUTONOMOUS TRANSACTION`, `LEAVE` and `CONTINUE` with labels, and functions and procedures within others
- Procedures, functions and packages, with private members and `SQL SECURITY` (which has no effect)
- Triggers on tables and views; on `CONNECT`, `DISCONNECT`, and the start and end of transactions; and on definitions, with `RDB$GET_CONTEXT('DDL_TRIGGER', ...)`
- The `RDB$` tables with their codes for types, flags and triggers, and some of `MON$`. Tools that read tables, keys, views, programs and their sources from there find what they look for

`CommandType.StoredProcedure` calls a procedure, and output parameters get their values.

### Behaviour

| | ISO databases | Firebird databases |
|---|---|---|
| `1/3`, `1.0/3` | `0`, `0.3333...` | `0`, `0.3`: the decimals of both numbers are added |
| `'a' = 'a  '` | False | True |
| `'5' + 1` | An error | `6` |
| `date - date` | An interval | A number of days |
| `CURRENT_TIMESTAMP` | 7 decimals | 3 decimals; columns keep 4 |
| `SELECT 1` | `VALUES (1)` | `SELECT 1 FROM RDB$DATABASE` |
| Names without quotes | Upper case | The same |
| An error | Undoes its statement | The same, and in a block the handler sees the changes before it |

### Entity Framework Core on Firebird

`UseDnPDB("...;Dialect=FIREBIRD")` writes SQL for this dialect. It has to know the dialect before it connects, so **`Dialect=FIREBIRD` must be in the connection string**, also for a file that has the dialect already.

- Types are like those of Firebird's own provider: `VARCHAR(n)` or `BLOB SUB_TYPE TEXT` for a `string`, `CHAR(16) CHARACTER SET OCTETS` for a `Guid`, `DECIMAL(18,2)` for a `decimal`.
- Times have 4 decimals. A `TimeSpan` is a time of day, so one of a day or more is refused. `(a - b).TotalDays` and the like work, and `a - b` alone does not.
- There are no schemas. Those of a model are left out, as Firebird's own provider does.
- Migrations cannot rename tables and indexes or make an existing column an identity. Index filters work.
- `string.Join` over rows cannot put them in an order.

### Differences from Firebird that remain

- **Not supported:** files of Firebird, its network protocol, `gbak` and the services; arrays; external tables and routines (UDR); `EXECUTE STATEMENT ... ON EXTERNAL`; `TIME WITH TIME ZONE`; SQL dialect 1; `EXCEPT`. `POST_EVENT` reaches nobody. Users, roles and rights are accepted and have no effect.
- Exact numbers have 28 digits, also `INT128` and `DECFLOAT`.
- A new table can be used at once. Firebird wants a `COMMIT` first, so a script that works here may need one there.
- The name of a time zone becomes its offset. All text is Unicode.
- Transactions do not fail with a conflict of updates; one waits for the other.
- Keys are checked when the statement ends, not with each row. A failed `INSERT` does not use up a number of an identity column.
- A procedure runs to its end before its first row is read, unless `FIRST` or `ROWS` stands right above it.
- What `EXECUTE STATEMENT ... WITH AUTONOMOUS TRANSACTION` defines belongs to the transaction around it.
- `MERGE` and `UPDATE OR INSERT` on a view with triggers are refused.
- `ROW_COUNT` within a statement that changes rows is 0, and does not count along.
- In the `RDB$` tables, indexes, constraints and rights of the system tables are missing, `RDB$DEPENDENCIES` has only the plain cases, and numbers in names such as `INTEG_7` or `RDB$12` can differ.
- Rows without `ORDER BY` can come in another order, also after `GROUP BY` and `UNION`.

## Comparing with the real database

`DoughnutsPublishing.DnPDB.DialectChecks` runs the same scripts on the real database in a container, and shows what differs. It is not part of the tests or the packages. **The check drops everything in its databases before each case**, so give it some of their own. Several databases, separated by commas, make it faster.

### Db2

This is IBM's Db2 Community Edition. By starting the container with `LICENSE=accept`, you accept IBM's licence.

```
docker run -d --name db2check --hostname db2check --cap-add IPC_LOCK --cap-add IPC_OWNER -e LICENSE=accept -e DB2INSTANCE=db2inst1 -e DB2INST1_PASSWORD=<password> -e ARCHIVE_LOGS=false -e AUTOCONFIG=false icr.io/db2_community/db2
docker exec db2check su - db2inst1 -c "db2 create database CHECK1 using codeset UTF-8 territory US collate using identity pagesize 32768"
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- db2 db2check CHECK1 DoughnutsPublishing.DnPDB.Tests/Sql/db2
```

Wait with the second command until `docker logs db2check` says `Setup has completed`.

### SQL Server

This is the Developer edition, which is free for development and tests. By starting the container with `ACCEPT_EULA=Y`, you accept Microsoft's licence. The check makes its databases itself.

```
docker run -d --name sqlcheck -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_SA_PASSWORD=<password> -p 127.0.0.1:14333:1433 mcr.microsoft.com/mssql/server:2022-latest
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- sqlserver "Server=127.0.0.1,14333;User ID=sa;Password=<password>" check1,check2 DoughnutsPublishing.DnPDB.Tests/Sql/sqlserver
```

### PostgreSQL

The check makes its databases itself, and drops them first if they exist.

```
docker run -d --name pgcheck -e POSTGRES_PASSWORD=<password> -p 127.0.0.1:15432:5432 postgres:18
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- postgresql "Host=127.0.0.1;Port=15432;Username=postgres;Password=<password>" check1,check2 DoughnutsPublishing.DnPDB.Tests/Sql/postgresql
```

### MySQL

This is the Community edition, which is under the GPL. The check makes its databases itself.

```
docker run -d --name mycheck -e MYSQL_ROOT_PASSWORD=<password> -p 127.0.0.1:13306:3306 mysql:9.7
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- mysql "Server=127.0.0.1;Port=13306;User ID=root;Password=<password>" check1,check2 DoughnutsPublishing.DnPDB.Tests/Sql/mysql
```

### Oracle

This is Oracle AI Database Free, in the image of [gvenzl](https://github.com/gvenzl/oci-oracle-free). By using it, you accept Oracle's licence for it. The check also uses Oracle's driver, `Oracle.ManagedDataAccess.Core`, which has a licence of its own; DnPDB's packages do not contain it. Here the names are those of users, which the check drops and makes itself.

```
docker run -d --name oracheck -e ORACLE_PASSWORD=<password> -p 127.0.0.1:11521:1521 gvenzl/oracle-free:23-slim
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- oracle "User Id=system;Password=<password>;Data Source=127.0.0.1:11521/FREEPDB1" check1,check2 DoughnutsPublishing.DnPDB.Tests/Sql/oracle
```

Wait with the second command until `docker logs oracheck` says `DATABASE IS READY TO USE!`.

### DuckDB

Nothing has to be started: the check contains DuckDB itself, through `DuckDB.NET.Data.Full`, which is under the MIT licence. DnPDB's packages do not contain it.

```
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- duckdb - x DoughnutsPublishing.DnPDB.Tests/Sql/duckdb
```

### Firebird

This is the image of the Firebird project, under its public licences (IPL and IDPL). The check also uses Firebird's driver, `FirebirdSql.Data.FirebirdClient`, which is under the IDPL; DnPDB's packages do not contain it. The check makes its databases itself.

```
docker run -d --name firecheck -e FIREBIRD_ROOT_PASSWORD=<password> -p 127.0.0.1:13050:3050 firebirdsql/firebird:5
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- firebird "Server=127.0.0.1;Port=13050;User=SYSDBA;Password=<password>" check1,check2 DoughnutsPublishing.DnPDB.Tests/Sql/firebird
```
