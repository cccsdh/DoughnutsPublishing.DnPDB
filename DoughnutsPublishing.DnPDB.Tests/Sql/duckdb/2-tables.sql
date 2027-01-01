## Columns and changes
CREATE TABLE T1(Id INTEGER PRIMARY KEY, "Name" VARCHAR(3), p DECIMAL(5,2) DEFAULT 1.5, b BOOLEAN, d DATE, l INTEGER[], big HUGEINT, u UTINYINT)

INSERT INTO t1 VALUES (1, 'abcdef', 2.555, 'yes', '2024-01-31', [1, 2], 5, 200), (2, NULL, DEFAULT, 0, NULL, '[3]', NULL, NULL)
--> count 2

SELECT * FROM t1 ORDER BY id
--> 1 | abcdef | 2.56 | TRUE | 2024-01-31 | {1,2} | 5 | 200
--> 2 | NULL | 1.50 | FALSE | NULL | {3} | NULL | NULL

SELECT ID, t1.NAME, "name" FROM T1 WHERE Id = 1
--> 1 | abcdef | abcdef

INSERT INTO t1(id) VALUES (1)
--> error 23505 Constraint Error: Duplicate key "Id: 1" violates primary key constraint.

INSERT INTO t1(nope) VALUES (1)
--> error 42703 Binder Error: Table "T1" does not have a column with name "nope"

INSERT INTO t1(id) VALUES (1, 2)
--> error 42601 Binder Error: Column name/value mismatch for insert on "T1": expected 1 columns but 2 values were supplied

INSERT INTO t1 VALUES (1)
--> error 42601 Binder Error: table "T1" has 8 columns but 1 values were supplied

INSERT INTO t1(id) VALUES (NULL)
--> error 23502 Constraint Error: NOT NULL constraint failed: T1.Id

INSERT INTO t1(id, p) VALUES (3, 99999)
--> error 22003 Conversion Error: Could not cast value 99999 to DECIMAL(5,2)

INSERT INTO t1(id, p) VALUES (3, 'abc')
--> error 22018 Conversion Error: Could not convert string "abc" to DECIMAL(5,2)

INSERT INTO t1(id, u) VALUES (3, 300)
--> error 22003 Conversion Error: Type INT32 with value 300 can't be cast because the value is out of range for the destination type UINT8

INSERT INTO t1(id, p) SELECT 3, '4.5'
--> count 1

UPDATE t1 SET p = p + 1, "Name" = id WHERE id > 1
--> count 2

SELECT id, name, p FROM t1 ORDER BY id
--> 1 | abcdef | 2.56
--> 2 | 2 | 2.50
--> 3 | 3 | 5.50

DELETE FROM t1 WHERE id = 2
--> count 1

SELECT count(*) FROM t1
--> 2

CREATE TABLE ck(a INTEGER CHECK (a > 0), b INTEGER UNIQUE, c INTEGER NOT NULL)

INSERT INTO ck VALUES (0, 1, 1)
--> error 23513 Constraint Error: CHECK constraint failed on table "ck" with expression CHECK((a > 0))

INSERT INTO ck VALUES (1, 1, NULL)
--> error 23502 Constraint Error: NOT NULL constraint failed: ck.c

INSERT INTO ck VALUES (1, 1, 1)
--> count 1

INSERT INTO ck VALUES (1, 1, 1)
--> error 23505 Constraint Error: Duplicate key "b: 1" violates unique constraint.

INSERT INTO ck VALUES (2, NULL, 1), (2, NULL, 1)
--> count 2

## Queries
CREATE TABLE a(id INTEGER, v INTEGER, s VARCHAR)

CREATE TABLE b(id INTEGER, w DOUBLE)

INSERT INTO a VALUES (1, 10, 'x'), (2, 20, 'y'), (3, NULL, NULL), (4, 20, 'B')
--> count 4

INSERT INTO b VALUES (1, 1.5), (3, 2.5)
--> count 2

SELECT v FROM a ORDER BY v
--> 10
--> 20
--> 20
--> NULL

SELECT v FROM a ORDER BY v DESC
--> 20
--> 20
--> 10
--> NULL

SELECT v FROM a ORDER BY v NULLS FIRST
--> NULL
--> 10
--> 20
--> 20

SELECT s FROM a ORDER BY s
--> B
--> x
--> y
--> NULL

SET default_null_order = 'nulls_first'

SELECT v FROM a ORDER BY v
--> NULL
--> 10
--> 20
--> 20

SET default_order = 'desc'

SELECT v FROM a ORDER BY v
--> NULL
--> 20
--> 20
--> 10

SELECT v FROM a ORDER BY v ASC
--> NULL
--> 10
--> 20
--> 20

RESET default_order

RESET default_null_order

SELECT id FROM a ORDER BY id LIMIT 2 OFFSET 1
--> 2
--> 3

SELECT id FROM a ORDER BY id LIMIT '1'
--> 1

SELECT id FROM a LIMIT -1
--> error 2201W Binder Error: LIMIT/OFFSET cannot be negative

SELECT id FROM a ORDER BY 2
--> error 42P10 Binder Error: ORDER term out of range - should be between 1 and 1

SELECT id FROM a ORDER BY 'x'
--> error 42P10 Binder Error: ORDER BY non-integer literal has no effect.

SELECT a.id, w FROM a JOIN b ON a.id = b.id ORDER BY a.id
--> 1 | 1.5
--> 3 | 2.5

SELECT a.id, w FROM a LEFT JOIN b USING (id) ORDER BY id
--> 1 | 1.5
--> 2 | NULL
--> 3 | 2.5
--> 4 | NULL

SELECT id FROM a, b
--> error 42702 Binder Error: Ambiguous reference to column name "id" (use: 'a.id' or 'b.id')

SELECT nope FROM a
--> error 42703 Binder Error: Referenced column "nope" not found in FROM clause!

SELECT x.id FROM a
--> error 42P01 Binder Error: Referenced table "x" not found!

SELECT a.nope FROM a
--> error 42703 Binder Error: Table "a" does not have a column named "nope"

SELECT nope
--> error 42703 Binder Error: Referenced column "nope" was not found because the FROM clause is missing

SELECT * FROM nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

SELECT * FROM s.nope
--> error 42P01 Catalog Error: Table with name "s.nope" does not exist because schema "s" does not exist.

SELECT 1 UNION SELECT 'a' ORDER BY 1
--> 1
--> a

SELECT 1 UNION ALL SELECT 2.5
--> 1.0
--> 2.5

SELECT 1, 2 UNION SELECT 1
--> error 42826 Binder Error: Set operations can only apply to expressions with the same number of result columns

VALUES (1, 'a'), (2.5, NULL)
--> 1.0 | a
--> 2.5 | NULL

VALUES (1), (2, 3)
--> error 42601 Parser Error: VALUES lists must all be the same length, expected 1 entry but found a list with 2 entries

SELECT * FROM (VALUES (1, 'a')) AS q(x, y)
--> 1 | a

SELECT (SELECT id FROM a)
--> error 21000 Invalid Input Error: More than one row returned by a subquery used as an expression - scalar subqueries can only return a single row.

SELECT (SELECT 1, 2)
--> error 42826 Binder Error: Subquery returns 2 columns - expected 1

SELECT FROM a
--> error 42601 Parser Error: SELECT clause without selection list

SELECT DISTINCT v FROM a ORDER BY v
--> 10
--> 20
--> NULL

WITH q AS (SELECT id FROM a WHERE id > 2) SELECT * FROM q ORDER BY id
--> 3
--> 4

WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 3) SELECT n FROM r ORDER BY n
--> 1
--> 2
--> 3

SELECT EXISTS (SELECT 1 FROM a WHERE id = 1), (SELECT max(id) FROM a) + 1
--> TRUE | 5

## Aggregates
CREATE TABLE a(g INTEGER, v INTEGER, s VARCHAR, d DECIMAL(5,2), f DOUBLE)

INSERT INTO a VALUES (1, 10, 'x', 1.25, 1.5), (1, 20, 'y', 2.5, 2.5), (2, NULL, NULL, NULL, NULL), (2, 5, 'z', 1, 1)
--> count 4

SELECT count(*), count(v), count(DISTINCT g), sum(v), sum(d), sum(f), avg(v), avg(d), min(s), max(v) FROM a
--> 4 | 3 | 2 | 35 | 4.75 | 5 | 11.666666666666666 | 1.5833333333333333 | x | 20

SELECT typeof(sum(v)), typeof(sum(d)), typeof(sum(f)), typeof(avg(d)), typeof(count(*)), typeof(min(s)) FROM a
--> HUGEINT | DECIMAL(38,2) | DOUBLE | DOUBLE | BIGINT | VARCHAR

SELECT g, sum(v) AS total FROM a GROUP BY g HAVING sum(v) > 5 ORDER BY g
--> 1 | 30

SELECT g AS k, count(*) FROM a GROUP BY k ORDER BY k
--> 1 | 2
--> 2 | 2

SELECT g + 1, count(*) FROM a GROUP BY 1 ORDER BY 1
--> 2 | 2
--> 3 | 2

SELECT g, v FROM a GROUP BY g
--> error 42803 Binder Error: column "v" must appear in the GROUP BY clause or must be part of an aggregate function.

SELECT g FROM a WHERE sum(v) > 1
--> error 42803 Binder Error: WHERE clause cannot contain aggregates!

SELECT string_agg(s, ','), string_agg(s, '-' ORDER BY s DESC), sum(v) FILTER (WHERE g = 1), bool_and(v > 5), bool_or(v > 10) FROM a
--> x,y,z | z-y-x | 30 | FALSE | TRUE

SELECT stddev(v), var_pop(v), stddev_pop(v), variance(v) FROM a WHERE g = 1
--> 7.0710678118654755 | 25 | 5 | 50

SELECT sum(s) FROM a
--> error 42883 Binder Error: No function matches the given name and argument types 'sum(VARCHAR)'. You might need to add explicit type casts.

SELECT sum('1')
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "sum(STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT sum(1, 2)
--> error 42883 Binder Error: No function matches the given name and argument types 'sum(INTEGER_LITERAL, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT sum(v), count(*), min(v) FROM a WHERE false
--> NULL | 0 | NULL

SELECT g, v, sum(v) OVER (PARTITION BY g ORDER BY v), row_number() OVER (ORDER BY g, v), lag(v) OVER (ORDER BY g, v) FROM a ORDER BY g, v
--> 1 | 10 | 10 | 1 | NULL
--> 1 | 20 | 30 | 2 | 10
--> 2 | 5 | 5 | 3 | 20
--> 2 | NULL | 5 | 4 | 5

## Transactions and settings
SET TimeZone = 'UTC'

CREATE TABLE t(a INTEGER)

COMMIT
--> error 25P01 TransactionContext Error: cannot commit - no transaction is active

ROLLBACK
--> error 25P01 TransactionContext Error: cannot rollback - no transaction is active

BEGIN

INSERT INTO t VALUES (1)
--> count 1

ROLLBACK

SELECT count(*) FROM t
--> 0

BEGIN TRANSACTION

INSERT INTO t VALUES (1)
--> count 1

SELECT nope
--> error 42703 Binder Error: Referenced column "nope" was not found because the FROM clause is missing

SELECT 1
--> error 25P02 TransactionContext Error: Current transaction is aborted (please ROLLBACK)

COMMIT

SELECT count(*) FROM t
--> 0

BEGIN

BEGIN
--> error 25001 TransactionContext Error: cannot start a transaction within a transaction

ABORT

BEGIN READ ONLY

INSERT INTO t VALUES (1)
--> error 25006 TransactionContext Error: Cannot write to database "memory" - transaction is launched in read-only mode

ROLLBACK

START TRANSACTION

INSERT INTO t VALUES (7)
--> count 1

END

SELECT * FROM t
--> 7

SET nosuch = 1
--> error 42704 Catalog Error: unrecognized configuration parameter "nosuch"

SELECT current_setting('default_null_order'), current_setting('TimeZone')
--> NULLS_LAST | UTC

SET threads TO 2

SELECT current_setting('threads')
--> 2

SELECT current_schema(), current_database(), current_user, user
--> main | memory | duckdb | duckdb

PRAGMA nosuch
--> error 42704 Catalog Error: Pragma Function with name nosuch does not exist!

SELEC 1
--> error 42601 Parser Error: syntax error at or near "SELEC"

SELECT 1 +
--> error 42601 Parser Error: syntax error at or near "+"

SELECT 1; SELECT 2
--> 1
--> 2

