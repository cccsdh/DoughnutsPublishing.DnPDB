# Dialects

A DnPDB database understands ISO SQL. With a dialect, it also understands the SQL of another database, and behaves as that one does where the difference changes results. So it can stand in for that database in tests.

| `Dialect` | Stands in for |
|---|---|
| `ISO` | Nothing else; this is the default |
| `DB2` | IBM Db2 for Linux, UNIX and Windows (LUW) |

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
- Entity Framework Core works with `UseDnPDB("...;Dialect=DB2")`. It sends ISO SQL; what you write yourself can be Db2's.

## What it is not

- **Not a Db2 server.** Your code opens a `DnpDbConnection`. IBM's driver cannot connect to it.
- **Not a judge of what Db2 accepts.** A dialect adds to ISO SQL. A statement that works here can still be an error in Db2.
- **Not the same errors.** `SqlState` is mostly the same kind of code, but messages and native error numbers (`SQL0803N`) are not Db2's.
- **No SQL PL,** stored procedures, triggers, temporary tables or `XML`.

The scripts in `DoughnutsPublishing.DnPDB.Tests/Sql/db2` were compared with a real Db2 12.1.5. Where it answers differently, a line `-- Db2 differs` in the script says why. [Below](#comparing-with-a-real-db2) is how to repeat that.

## Db2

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
- Not supported: `(+)` for outer joins, `SUBSTR2`, `SUBSTRING(..., OCTETS)`, `SOUNDEX`.
- `ROUND` of a `DOUBLE` can differ in the last digit.
- `SqlState` differs for some errors: a table that does not exist is `42P01` here and `42704` in Db2. For duplicate keys (`23505`), missing references (`23503`) and checks (`23513`) it is the same, but a delete or update that `RESTRICT` stops is `23503` here and `23001` there.
- The names of days and months are always English.

## Comparing with a real Db2

`DoughnutsPublishing.DnPDB.DialectChecks` runs the same scripts on IBM's Db2 Community Edition in a container, and shows what differs. It is not part of the tests or the packages. By starting the container with `LICENSE=accept`, you accept IBM's licence.

```
docker run -d --name db2check --hostname db2check --cap-add IPC_LOCK --cap-add IPC_OWNER -e LICENSE=accept -e DB2INSTANCE=db2inst1 -e DB2INST1_PASSWORD=<password> -e ARCHIVE_LOGS=false -e AUTOCONFIG=false icr.io/db2_community/db2
docker exec db2check su - db2inst1 -c "db2 create database CHECK1 using codeset UTF-8 territory US collate using identity pagesize 32768"
dotnet run --project DoughnutsPublishing.DnPDB.DialectChecks -- db2check CHECK1 DoughnutsPublishing.DnPDB.Tests/Sql/db2
```

Wait with the second command until `docker logs db2check` says `Setup has completed`. **The check drops everything in its database before each case**, so give it one of its own. Several databases, separated by commas, make it faster.
