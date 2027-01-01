# SQL conformance

DnPDB follows SQL:2023 (ISO/IEC 9075:2023). No database implements all of it. This table was made by running a statement for each
feature, not by a certified test. "Partial" says what is missing. A feature that is not listed has not been checked.

Unsupported syntax fails with an `SQLSTATE` and a message, usually `0A000`; it is never ignored. Databases with another [dialect](dialects.md) are the exception: they skip a list of clauses about storage and rights.

## Core

| Feature | | Status |
|---|---|---|
| E011 | Numeric types | Yes. `NUMERIC` and `DECFLOAT` have at most 28 digits, and larger values are an error |
| E021 | Character types | Yes |
| E031 | Identifiers | Yes. Unquoted names become upper case |
| E051 | Basic queries | Yes |
| E061 | Predicates and search conditions | Yes |
| E071 | Set operations | Yes |
| E081 | Privileges | No. There are no users |
| E091 | Aggregate functions | Yes |
| E101 | Data manipulation | Yes, without `WHERE CURRENT OF` |
| E111, E121 | Single row `SELECT INTO`, cursors | No. ADO.NET reads the rows |
| E131 | NULL | Yes |
| E141 | Integrity constraints | Yes, checked at the end of each statement |
| E151, E152 | Transactions, `SET TRANSACTION` | Partial: no `READ ONLY` |
| E153 | Updatable views | No |
| E161 | Comments with `--` | Yes |
| F021 | `INFORMATION_SCHEMA` | Partial: see below |
| F031 | Schema manipulation | Yes, except `GRANT` |
| F041 | Joined tables | Yes |
| F051 | Dates and times | Partial: no `TIME WITH TIME ZONE` and no `CURRENT_TIME`. `LOCALTIME` works |
| F081 | `UNION` in views | Yes |
| F131 | Grouped views | Yes |
| F181 | Several modules | No |
| F201, F261 | `CAST`, `CASE` | Yes |
| F221 | Explicit defaults | Yes |
| F311 | Schema definition | Partial: `CREATE SCHEMA` cannot contain other statements |
| F471, F481 | Scalar subqueries, `NULL` predicate | Yes |
| F501 | `SQL_FEATURES` view | No. This document instead |
| F812 | Basic flagging | Partial: `Strict=true` rejects extensions |
| S011 | Distinct types | No |
| T321 | Functions and procedures | No; only with a [dialect](dialects.md): procedures with that of SQL Server, both with those of PostgreSQL, MySQL, Oracle and Firebird, and macros with that of DuckDB |
| T631 | `IN` with one value | Yes |

`INFORMATION_SCHEMA` has `SCHEMATA`, `TABLES`, `VIEWS`, `COLUMNS`, `TABLE_CONSTRAINTS`, `KEY_COLUMN_USAGE`, `REFERENTIAL_CONSTRAINTS`,
`CHECK_CONSTRAINTS` and `SEQUENCES`, and as extensions `INDEXES`, `INDEX_COLUMNS`, `FOREIGN_KEY_COLUMNS` and the column `COLUMNS.COLUMN_TYPE`,
which has the whole type, such as `VARCHAR(50)`.

## Optional features that work

| Feature | |
|---|---|
| F032, F033 | `DROP ... CASCADE`, `ALTER TABLE ... DROP COLUMN` |
| F052, F053, F411, F555 | Intervals and date arithmetic, `OVERLAPS`, `AT TIME ZONE`, fractions of a second (7 digits) |
| F111 | Isolation levels |
| F171 | Several schemas |
| F200, F202 | `TRUNCATE TABLE`, `RESTART IDENTITY` |
| F222 | `INSERT ... DEFAULT VALUES` |
| F302, F304 | `INTERSECT`, `EXCEPT ALL` |
| F312, F313, F314 | `MERGE`, with conditions and `DELETE` |
| F381 to F385 | `ALTER TABLE ... ALTER COLUMN`: default, type, `NOT NULL`, generated |
| F401 | `NATURAL`, `FULL` and `CROSS JOIN` |
| F441, F442 | `FILTER`, aggregates of an outer query |
| F491 | Named constraints |
| F571, F591, F641, F661 | Truth tests, derived tables, row values, `VALUES` as a table |
| F701, T191 | Actions of foreign keys, `RESTRICT` |
| F801 | `DISTINCT` in aggregates |
| F841 | `LIKE_REGEX`, with .NET's regular expressions |
| F850 to F868 | `ORDER BY`, `OFFSET` and `FETCH` everywhere, `PERCENT`, `WITH TIES` |
| T021, T041, T061, T071, T076, T081 | Binary, large object, `BIGINT` and `DECFLOAT` types, `VARCHAR` without a length |
| T031 | `BOOLEAN` |
| T054, T055, T056 | `GREATEST`, `LEAST`, `LPAD`, `RPAD`, `BTRIM`, `LTRIM`, `RTRIM` |
| T121, T122, T131 | `WITH`, `WITH RECURSIVE` |
| T151, T152 | `IS [NOT] DISTINCT FROM` |
| T172 | `CREATE TABLE AS` |
| T174, T175, T176, T178 | Identity and generated columns, sequences |
| T241, T271 | `START TRANSACTION`, savepoints |
| T301 | Columns that depend on the primary key in `GROUP BY` |
| T312, T441, T461 | `OVERLAY`, `ABS`, `MOD`, symmetric `BETWEEN` |
| T431, T432, T433 | `ROLLUP`, `CUBE`, `GROUPING SETS`, `GROUPING` |
| T491 | `LATERAL` |
| T611, T612, T614, T615, T616, T619, T620 | Window functions, frames, `EXCLUDE`, `GROUPS` |
| T622, T623, T624 | Trigonometry, logarithms |
| T626 | `ANY_VALUE` |
| T661, T662 | Hexadecimal, octal and binary numbers, `1_000` |
| T811, T812, T813, T821, T825, T828, T829 | SQL/JSON: construction, aggregates, `JSON_VALUE`, `JSON_QUERY`, `JSON_EXISTS`, `IS JSON` |
| | `SELECT ... FROM FINAL TABLE`, `NEW TABLE`, `OLD TABLE` |

## Partly supported

| Feature | Missing |
|---|---|
| F404 | An alias for `USING` |
| T618 | `FROM FIRST` and `FROM LAST` in `NTH_VALUE` |
| T621 | The `REGR_` functions. `PERCENTILE_CONT` and `PERCENTILE_DISC` work, `RANK(x) WITHIN GROUP` does not |
| T625 | `ON OVERFLOW TRUNCATE` in `LISTAGG`; there is no overflow |
| T801 | JSON values cannot be compared; compare what `JSON_VALUE` finds |
| T822 | `IS JSON WITH UNIQUE KEYS` |
| T851 | `PASSING`, arithmetic and most methods in JSON paths |

## Not supported

`UNIQUE` predicate (F291), `CORRESPONDING` (F301), partitioned joins (F403), character sets (F451), assertions (F521), temporary tables
(F531; use a private database), subqueries in `CHECK` (F671), collations (F690, F692; comparison is ordinal), deferrable constraints
(F721), `MATCH` predicate (F741), `WITH CHECK OPTION` (F751), `OCCURRENCES_REGEX` and the like (F842 to F847), arrays and multisets
(S091 onwards), `SEARCH` and `CYCLE` (T133), `SIMILAR TO` (T141), `CREATE TABLE (LIKE ...)` (T171), system versioning (T180), triggers
(T211), roles (T331), `GROUP BY DISTINCT` (T434), extended `CASE` (F262), `JSON_TABLE` (T821 part), dot access to JSON (T881), stored
procedures (SQL/PSM), XML (SQL/XML), property graphs (SQL/PGQ), row pattern matching (R010).

## Where the result differs from the standard

- Adding months or years to a date gives the last day of a shorter month: 31 January plus one month is 28 or 29 February. The standard
  asks for an error (`22008`).
- `NULL` counts as the lowest value in `ORDER BY`. The standard leaves this to the implementation. `NULLS FIRST` and `NULLS LAST` work.
- `NEXT VALUE FOR` used twice in one row gives two numbers. The standard gives the same one.
- An aggregate of an outer query needs that query to have `GROUP BY`, `HAVING` or an aggregate of its own.

## Extensions

`Strict=true` in the connection string rejects these functions and most of the syntax.

- `CREATE INDEX`, `DROP INDEX`, `IF EXISTS`, `IF NOT EXISTS`, `OR REPLACE`, `RENAME`, `EXPLAIN`
- Types `TINYINT` and `UUID`
- `@name` parameters, beside `?` and `:name`
- `BITAND`, `BITOR`, `BITXOR`, `BITNOT`, `REPLACE`, `LEFT`, `RIGHT`, `ROUND`, `ROUND_HALF_EVEN`, `TRUNC`, `SIGN`, `ATAN2`, `RAND`, `RANDOM_UUID`
- `EXTRACT(DAY_OF_YEAR ...)` and `EXTRACT(ISO_DAY_OF_WEEK ...)`

# Entity Framework Core conformance

`DoughnutsPublishing.DnPDB.EFSpecTests` runs 51 classes of Microsoft's test suite for providers, version 10.0.16: Northwind, Gears of War,
complex navigations, inheritance, many-to-many, translations, null semantics, `FromSql`, bulk updates, `SaveChanges` and transactions.
8,554 tests pass, 42 are skipped and none fail. It does not contain all of Microsoft's classes; JSON documents, which DnPDB does not support, are left out, and so is scaffolding, which has tests
of its own.

A passing test does not always mean that DnPDB does what the original test wants. `Differences.cs` replaces some of them:

| Tests | Now expect | Why |
|---|---|---|
| Comparing constructed objects or tuples, client methods in a query, and similar | An exception | EF cannot translate them for any provider; SQLite's fails in the same way |
| `Contains_with_local_enumerable_inline`, `..._closure_mix` | An exception | **Works with SQLite.** EF finds `VARCHAR(5)` and `VARCHAR` for the values, and gives up. Put the values in a variable |
| `Math.Acosh`, `Asinh`, `Atanh` | An exception | Not in ISO SQL |
| `Contains`, `First` and `[index]` of a `byte[]` column | An exception | ISO SQL cannot turn a byte into a number |
| `Convert_ToString` | An exception | Includes `DateTime`, whose text depends on the culture. Numbers, `Guid` and `bool` work |
| `Concat_and_json_scalar` | An exception | JSON documents are not supported |
| `SaveChanges_uses_ambient_transaction`, `..._enlisted_transaction` | An exception | No `System.Transactions` |
| `StoreValueGeneration` | One command for each row | `SaveChanges` does not combine commands |

On the Firebird dialect (`DNPDB_DIALECT=FIREBIRD`), 8,338 pass and 216 fail. Of those, 202 need more than the 4 decimals that Firebird's times have, and 8 send a `SELECT` without `FROM`, which is an error in Firebird. The other 6 need a `TimeSpan` that is a duration, `string.Join` in an order, a check of unique indexes at the end of several statements, or a `float` that is rounded when it becomes a `decimal`.

These are skipped. Microsoft's suite skips the others itself.

| Test | Why |
|---|---|
| `Take_on_top_level_and_on_collection_projection_with_outer_apply` | Takes the first row without an order, and DnPDB finds another one |
| `Delete_Where_predicate_with_GroupBy_aggregate` | The same, for a group |
| `FromSqlRaw_queryable_simple_different_cased_columns_and_not_enough_columns_throws` | Expects EF's exception; DnPDB's comes first and names the missing column |
| `FromSqlRaw_queryable_simple_projection_composed` | Needs data that the model of the suite does not have |
| `Bad_data_error_handling_invalid_cast`, `..._projection` | DnPDB reads an `INTEGER` as `decimal`, so there is no error |
| `Multiple_occurrences_of_FromSql_with_db_parameter_adds_two_parameters` | Expects a string longer than `DbParameter.Size` to be cut off silently |
| `Can_query_all_animal_views` | Writes a table name without quotes, which ISO SQL reads as `ANIMALS` |
| `KeylessEntity_with_nav_defining_query` | Reads a table that the suite does not fill |
