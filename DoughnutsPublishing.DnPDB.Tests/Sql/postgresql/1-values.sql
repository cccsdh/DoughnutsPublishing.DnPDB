## Names without quotes are in lower case
CREATE TABLE Orders(Id INTEGER PRIMARY KEY, "Customer Name" VARCHAR(20), TOTAL numeric(8,2))

INSERT INTO ORDERS VALUES (1, 'Ann', 12.5), (2, 'Bob', NULL)

SELECT ID, "Customer Name", o."total" FROM "orders" AS O ORDER BY o.id
--> 1 | Ann | 12.50
--> 2 | Bob | NULL

SELECT "Id" FROM orders
--> error 42703

SELECT * FROM "Orders"
--> error 42P01

CREATE TABLE "Orders"("Id" INTEGER)

SELECT count(*) FROM "Orders"
--> 0

SELECT id FROM public.orders WHERE "Customer Name" = 'Ann'
--> 1

SELECT id AS "Total", Total AS sum FROM orders AS t(id, n, total) WHERE t.total > 5
--> 1 | 12.50

CREATE TABLE orders(x INT)
--> error 42P07

DROP TABLE missing
--> error 42P01

CREATE SCHEMA Sales

CREATE TABLE sales.Items(a int)

SELECT a FROM SALES.ITEMS
--> none

## Strings are equal only when they are the same, but sort by language
CREATE TABLE t(s VARCHAR(20))

INSERT INTO t VALUES ('b'), ('B'), ('a'), ('A'), ('é'), ('e'), ('f'), ('Z'), ('ab'), ('a b'), ('a-b'), ('10'), ('9'), (''), (NULL)

SELECT s FROM t ORDER BY s
-->
--> 10
--> 9
--> a
--> A
--> a b
--> a-b
--> ab
--> b
--> B
--> e
--> é
--> f
--> Z
--> NULL

SELECT s FROM t ORDER BY s DESC
--> NULL
--> Z
--> f
--> é
--> e
--> B
--> b
--> ab
--> a-b
--> a b
--> A
--> a
--> 9
--> 10
-->

SELECT s FROM t WHERE s = 'A'
--> A

SELECT 'a' = 'A', 'a' < 'B', 'B' < 'a', 'a ' = 'a', 'a' < 'A'
--> FALSE | TRUE | FALSE | FALSE | TRUE

SELECT count(DISTINCT s), min(s), max(s) FROM t
--> 14 |  | Z

SELECT s FROM t WHERE s > 'a' AND s < 'c' ORDER BY s
--> A
--> a b
--> a-b
--> ab
--> b
--> B

CREATE INDEX i ON t(s)

SELECT s FROM t WHERE s = 'B'
--> B

SELECT s FROM t WHERE s >= 'b' ORDER BY s
--> b
--> B
--> e
--> é
--> f
--> Z

SELECT s FROM t WHERE s LIKE 'a%' ORDER BY s
--> a
--> a b
--> a-b
--> ab

SELECT s FROM t WHERE s < 'b' ORDER BY s COLLATE "C"
-->
--> 10
--> 9
--> A
--> a
--> a b
--> a-b
--> ab

SELECT 'a' < 'B' COLLATE "C"
--> FALSE

## Characters of a fixed length
CREATE TABLE t(c CHAR(5) PRIMARY KEY, v VARCHAR(5))

INSERT INTO t VALUES ('a', 'a'), ('b', 'b '), ('abcde', 'abcde')

SELECT c, c || '|', length(c), v || '|' FROM t ORDER BY c
--> a     | a| | 1 | a|
--> abcde | abcde| | 5 | abcde|
--> b     | b| | 1 | b |

SELECT c FROM t WHERE c = 'a'
--> a    

SELECT c FROM t WHERE c = 'a      '
--> a    

SELECT c FROM t WHERE c = v ORDER BY 1
--> a    
--> abcde
--> b    

SELECT c FROM t WHERE c IN ('b', 'x')
--> b    

INSERT INTO t VALUES ('a ', NULL)
--> error 23505

INSERT INTO t VALUES ('abcdef', NULL)
--> error 22001

INSERT INTO t VALUES ('abc    ', 'abc    ')

SELECT v || '|' FROM t WHERE c = 'abc'
--> abc  |

SELECT CAST('abcdef' AS CHAR(3)), CAST('abcdef' AS VARCHAR(3)), CAST('abc' AS CHAR(5)) || 'x', CAST('abc  ' AS CHAR(5)) = 'abc'
--> abc | abc | abcx | TRUE

## A literal has no type until it meets one
CREATE TABLE t(id INTEGER, n NUMERIC(6,2), d DATE, ts TIMESTAMP, tz TIMESTAMP WITH TIME ZONE, b BOOLEAN, s VARCHAR(20), u UUID, f DOUBLE PRECISION, t TIME)

INSERT INTO t VALUES ('1', '2.345', '2024-12-31', '2024-12-31 10:20:30.5', '2024-12-31 10:00:00+02', 'yes', 'x', 'a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a11', '1.5', '10:20')

SELECT * FROM t
--> 1 | 2.35 | 2024-12-31 | 2024-12-31 10:20:30.5 | 2024-12-31 08:00:00+00:00 | TRUE | x | a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a11 | 1.5 | 10:20:00

SELECT id FROM t WHERE id = '1' AND d = '2024-12-31' AND ts > '2024-12-31' AND b = 'on' AND u = 'A0EEBC99-9C0B-4EF8-BB6D-6BB9BD380A11' AND n < '3'
--> 1

SELECT id FROM t WHERE d BETWEEN '2024-01-01' AND '2024-12-31' AND id IN ('1', '2') AND t = '10:20:00'
--> 1

SELECT id + '2', '3' * 2, '10' / 4, 10 / 4 FROM t
--> 3 | 6 | 2 | 2

SELECT -'5' + 1
--> error 42725

SELECT id FROM t WHERE s = 5
--> error 42883

SELECT id FROM t WHERE id = 'x'
--> error 22P02

SELECT id FROM t WHERE d = 'x'
--> error 22007

SELECT id FROM t WHERE d = '2024-02-30'
--> error 22008

SELECT id FROM t WHERE id = s
--> error 42883

SELECT id FROM t WHERE ts = 1
--> error 42883

INSERT INTO t(id) VALUES ('1' || '2')
--> error 42804

INSERT INTO t(s) VALUES (5)

INSERT INTO t(id) VALUES (2.5), (3.5), (-2.5)

SELECT id FROM t WHERE id IS NOT NULL ORDER BY id
--> -3
--> 1
--> 3
--> 4

INSERT INTO t(b) VALUES (1)
--> error 42804

INSERT INTO t(d) VALUES (TIMESTAMP '2024-05-06 07:08:09')

UPDATE t SET d = '2025-01-02', s = 'long' WHERE id = '1'
--> count 1

SELECT d, s FROM t WHERE id = 1
--> 2025-01-02 | long

SELECT CASE WHEN true THEN '1' ELSE 2 END, COALESCE('3', 4), NULLIF(5, '5')
--> 1 | 3 | NULL

SELECT CASE WHEN true THEN 'a' ELSE 2 END
--> error 22P02

SELECT COALESCE('a', 'b'), COALESCE(NULL, 'b')
--> a | b

SELECT 'a' UNION SELECT 'b' ORDER BY 1
--> a
--> b

SELECT 1 UNION SELECT '2' ORDER BY 1
--> 1
--> 2

SELECT 1 UNION SELECT 'x'
--> error 22P02

SELECT 1 WHERE 'true'
--> 1

SELECT 1 WHERE 1
--> error 42804

SELECT 'a' + 'b'
--> error 42725

SELECT 'a' || 1, 1 || 'a', 'a' || NULL, 'a' || true, 'x' || DATE '2024-01-02'
--> a1 | 1a | NULL | atrue | x2024-01-02

SELECT 1 || 2
--> error 42883

SELECT true = 1
--> error 42883

## Text of values
SELECT CAST(true AS VARCHAR), CAST(false AS CHAR(1)), CAST(1.50 AS VARCHAR), CAST(1.5e0 AS VARCHAR), CAST(DATE '2024-01-02' AS VARCHAR), CAST(TIMESTAMP '2024-01-02 03:04:05.600' AS VARCHAR), CAST(TIME '03:04' AS VARCHAR)
--> true | f | 1.50 | 1.5 | 2024-01-02 | 2024-01-02 03:04:05.6 | 03:04:00

SELECT CAST(CAST('1.5' AS DOUBLE PRECISION) AS VARCHAR), CAST(CAST('1e100' AS DOUBLE PRECISION) AS VARCHAR), CAST(CAST(0.1 AS REAL) AS VARCHAR), CAST(CAST(100000 AS DOUBLE PRECISION) AS VARCHAR), CAST(CAST('1e15' AS DOUBLE PRECISION) AS VARCHAR), CAST(CAST('0.0001' AS DOUBLE PRECISION) AS VARCHAR), CAST(CAST('0.00001' AS DOUBLE PRECISION) AS VARCHAR)
--> 1.5 | 1e+100 | 0.1 | 100000 | 1e+15 | 0.0001 | 1e-05

SELECT CAST('t' AS BOOLEAN), CAST('f' AS BOOLEAN), CAST('yes' AS BOOLEAN), CAST(' no ' AS BOOLEAN), CAST('off' AS BOOLEAN), CAST('1' AS BOOLEAN), CAST(0 AS BOOLEAN), CAST(true AS INTEGER)
--> TRUE | FALSE | TRUE | FALSE | FALSE | TRUE | FALSE | 1

SELECT CAST('x' AS BOOLEAN)
--> error 22P02

SELECT CAST(TIMESTAMP WITH TIME ZONE '2024-01-02 03:04:05+02' AS VARCHAR)
--> 2024-01-02 01:04:05+00

SELECT CAST('20240102' AS DATE), CAST('Jan 2, 2024' AS DATE), CAST('2 January 2024' AS DATE), CAST('2024/1/2' AS DATE), CAST('01/02/2024' AS DATE), CAST('2024-01-02T03:04:05' AS TIMESTAMP), CAST('2024-01-02 03:04 PM' AS TIMESTAMP)
--> 2024-01-02 | 2024-01-02 | 2024-01-02 | 2024-01-02 | 2024-01-02 | 2024-01-02 03:04:05 | 2024-01-02 15:04:00

SELECT CAST('epoch' AS TIMESTAMP), CAST('today' AS DATE) = CURRENT_DATE, CAST('tomorrow' AS DATE) - CURRENT_DATE
--> 1970-01-01 00:00:00 | TRUE | 1

SELECT CAST(' 12 ' AS INTEGER), CAST('1.5' AS NUMERIC(5,2)), CAST('1e3' AS NUMERIC)
--> 12 | 1.50 | 1000

SELECT CAST('1.5' AS INTEGER)
--> error 22P02

SELECT CAST('99999999999' AS INTEGER)
--> error 22003

SELECT CAST('2024-01-02' AS INTEGER)
--> error 22P02

SELECT CAST(DATE '2024-01-02' AS INTEGER)
--> error 42846

SELECT CAST('2024-13-01' AS DATE)
--> error 22008

SELECT CAST('25:00' AS TIME)
--> error 22008

## Numbers
SELECT 1 / 3.0, 2 / 3.0, 10.0 / 3, 1.0 / 7, 100 / 7.0, 100000.0 / 7, 1 / 3000.0, 1.5 / 0.5, 12345678.9 / 3
--> 0.33333333333333333333 | 0.66666666666666666667 | 3.3333333333333333 | 0.14285714285714285714 | 14.2857142857142857 | 14285.714285714286 | 0.00033333333333333333 | 3.0000000000000000 | 4115226.300000000000

SELECT 7 / 2, -7 / 2, 7 % 3, -7 % 3, 7.5 % 2, 2 ^ 3, 2 ^ 0.5, 2.0 ^ 3, 2 ^ -1
--> 3 | -3 | 1 | -1 | 1.5 | 8 | 1.4142135623730950 | 8.0000000000000000 | 0.5

SELECT 1e3, 1.5e-3, 1.10 + 1.1, 1.10 * 1.10, 1.5 - 1.5, 0.5, .5, 5.
--> 1000 | 0.0015 | 2.20 | 1.2100 | 0.0 | 0.5 | 0.5 | 5

SELECT 1 / 0
--> error 22012

SELECT 1.0 / 0
--> error 22012

SELECT 1 % 0
--> error 22012

SELECT 2147483647 + 1
--> error 22003

SELECT 2147483647 * 2
--> error 22003

SELECT 2147483648 + 1, 9223372036854775807
--> 2147483649 | 9223372036854775807

SELECT 9223372036854775807 + 1
--> error 22003

SELECT CAST(32767 AS SMALLINT) + CAST(1 AS SMALLINT)
--> error 22003

SELECT CAST(40000 AS SMALLINT)
--> error 22003

SELECT CAST(2.5 AS INTEGER), CAST(3.5 AS INTEGER), CAST(-2.5 AS INTEGER), CAST(CAST(2.5 AS DOUBLE PRECISION) AS INTEGER), CAST(CAST(3.5 AS DOUBLE PRECISION) AS INTEGER)
--> 3 | 4 | -3 | 2 | 4

SELECT 1.5 + CAST(1 AS DOUBLE PRECISION), CAST(1 AS REAL) / 3, CAST(1 AS DOUBLE PRECISION) / 3
--> 2.5 | 0.3333333333333333 | 0.3333333333333333

SELECT -5, - 5 + 3, +5, 2 - -3
--> -5 | -2 | 5 | 5

SELECT CAST(1234.567 AS NUMERIC(6,2)), CAST(12345.67 AS NUMERIC(6,2))
--> error 22003

SELECT @ -5, |/ 16, 5 & 3, 5 | 3, 5 # 3, ~5, 1 << 4, 16 >> 2
--> 5 | 4 | 1 | 7 | 6 | -6 | 16 | 4

SELECT 0x1F, 0b101, 1_000
--> 31 | 5 | 1000

## Sums and averages
CREATE TABLE t(i INTEGER, b BIGINT, n NUMERIC(8,2), f DOUBLE PRECISION, r REAL, s SMALLINT)

SELECT count(*), sum(i), avg(i), min(i) FROM t
--> 0 | NULL | NULL | NULL

INSERT INTO t VALUES (1, 1, 1.10, 1.5, 1.5, 1), (2, 2, 2.25, 2.5, 2.5, 2), (2, 2, NULL, 2, 2, 2)

SELECT sum(i), sum(b), sum(n), sum(f), sum(r), sum(s) FROM t
--> 5 | 5 | 3.35 | 6 | 6 | 5

SELECT avg(i), avg(b), avg(n), avg(f), avg(r), avg(s) FROM t
--> 1.6666666666666667 | 1.6666666666666667 | 1.6750000000000000 | 2 | 2 | 1.6666666666666667

SELECT sum(i) / 2, sum(b) / 2, avg(i) * 2, count(*) / 2 FROM t
--> 2 | 2.5000000000000000 | 3.3333333333333334 | 1

SELECT stddev(i), variance(i), stddev_pop(i), var_pop(n), stddev(f) FROM t
--> 0.57735026918962576451 | 0.33333333333333333333 | 0.47140452079103168293 | 0.33062500000000000000 | 0.5

SELECT bool_and(i > 0), bool_or(i > 1), every(i > 1) FROM t
--> TRUE | TRUE | FALSE

SELECT sum(s) FROM t WHERE s IS NOT NULL HAVING sum(i) > '1'
--> 5

SELECT sum('1')
--> error 42725

SELECT sum(i || 'a') FROM t
--> error 42883

## NULL sorts last
CREATE TABLE t(a INTEGER, b INTEGER UNIQUE)

INSERT INTO t VALUES (1, NULL), (NULL, NULL), (3, 1)

SELECT a FROM t ORDER BY a
--> 1
--> 3
--> NULL

SELECT a FROM t ORDER BY a DESC
--> NULL
--> 3
--> 1

SELECT a FROM t ORDER BY a NULLS FIRST
--> NULL
--> 1
--> 3

SELECT a, rank() OVER (ORDER BY a DESC) FROM t ORDER BY 2
--> NULL | 1
--> 3 | 2
--> 1 | 3

## Constraints
CREATE TABLE p(id INTEGER PRIMARY KEY)

CREATE TABLE c(id INTEGER NOT NULL, p INTEGER REFERENCES p, s VARCHAR(3) CHECK (s <> 'no'), UNIQUE (s))

INSERT INTO c VALUES (1, 5, 'a')
--> error 23503

INSERT INTO c VALUES (NULL, NULL, 'a')
--> error 23502

INSERT INTO c VALUES (1, NULL, 'no')
--> error 23514

INSERT INTO c VALUES (1, NULL, 'abcd')
--> error 22001

INSERT INTO c VALUES (1, NULL, 'a'), (2, NULL, 'a')
--> error 23505

INSERT INTO c VALUES (1, NULL)

SELECT count(*) FROM c
--> 1

INSERT INTO c VALUES (1, 2, 3, 4)
--> error 42601

INSERT INTO c(id, x) VALUES (1, 2)
--> error 42703

INSERT INTO c(id, id) VALUES (1, 2)
--> error 42701

DROP TABLE p
--> error 2BP01

SELECT id FROM p, c
--> error 42702

SELECT id, count(*) FROM p
--> error 42803

SELECT id FROM p WHERE count(*) > 1
--> error 42803

SELECT (SELECT id FROM (VALUES (1), (2)) AS v(id))
--> error 21000

SELECT 1, FROM p
--> error 42601

SELECT nosuch(1)
--> error 42883
