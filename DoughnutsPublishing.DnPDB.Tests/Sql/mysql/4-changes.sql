## Transactions
CREATE TABLE t (id INT PRIMARY KEY, n INT)

START TRANSACTION

INSERT INTO t VALUES (1, 1)

INSERT INTO t VALUES (2, 2), (1, 1)
--> error 23000 1062

SELECT * FROM t
--> 1 | 1

SAVEPOINT s1

INSERT INTO t VALUES (3, 3)

ROLLBACK TO S1

ROLLBACK TO SAVEPOINT nope
--> error 42000 1305

RELEASE SAVEPOINT s1

SELECT * FROM t
--> 1 | 1

ROLLBACK

SELECT * FROM t
--> none

BEGIN

INSERT INTO t VALUES (1, 1)

BEGIN

ROLLBACK

SELECT * FROM t
--> 1 | 1

START TRANSACTION

INSERT INTO t VALUES (2, 2)

CREATE TABLE other (a INT)

ROLLBACK

SELECT * FROM t
--> 1 | 1
--> 2 | 2

SET autocommit = 0

INSERT INTO t VALUES (3, 3)

ROLLBACK

SELECT * FROM t
--> 1 | 1
--> 2 | 2

INSERT INTO t VALUES (3, 3)

SET autocommit = 1

ROLLBACK

SELECT * FROM t
--> 1 | 1
--> 2 | 2
--> 3 | 3

START TRANSACTION READ ONLY

INSERT INTO t VALUES (4, 4)
--> error 25006 1792

COMMIT AND CHAIN

COMMIT

SELECT @@autocommit, @@transaction_isolation
--> 1 | REPEATABLE-READ

SET SESSION TRANSACTION ISOLATION LEVEL READ COMMITTED

SELECT @@session.transaction_isolation
--> READ-COMMITTED

SELECT @@nope
--> error HY000 1193

SET nope = 1
--> error HY000 1193

SET @@session.sql_mode = 'NOPE'
--> error 42000 1231

## Variables
SELECT @a
--> NULL

SET @a = 5, @b = 'x', @c := 1.50

SELECT @a, @b, @c, @A + 1
--> 5 | x | 1.50 | 6

SET @a = @a + 1, @d = @a * 2

SELECT @a, @d
--> 6 | 10

SELECT @n := 7, @n + 1
--> 7 | 8

CREATE TABLE t (id INT, v VARCHAR(5))

INSERT INTO t VALUES (3, 'c'), (1, 'a'), (2, 'b')

SET @r = 0

SELECT @r := @r + 1 AS rn, id FROM (SELECT id FROM t ORDER BY id) x
--> 1 | 1
--> 2 | 2
--> 3 | 3

SELECT * FROM t WHERE id = @a - 4
--> 2 | b

SET @s = (SELECT MAX(id) FROM t)

SELECT @s
--> 3

SET @l = 1

SELECT @l IS NULL, @nope IS NULL, @l = '1'
--> 0 | 1 | 1

SET NAMES utf8mb4

SET SESSION sql_mode = 'ANSI_QUOTES,PIPES_AS_CONCAT'

SELECT "id", 'a' || 'b' FROM t WHERE "id" = 1
--> 1 | ab

SELECT @@sql_mode
--> PIPES_AS_CONCAT,ANSI_QUOTES

INSERT INTO t VALUES (1, 'too long')

SELECT v FROM t WHERE id = 1 ORDER BY v
--> a
--> too l

SET sql_mode = DEFAULT

SELECT "id", 'a' || 'b'
--> id | 0

INSERT INTO t VALUES (1, 'too long')
--> error 22001 1406

## Changes
CREATE TABLE t (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(10) UNIQUE, n INT NOT NULL DEFAULT 1, u TIMESTAMP(6) NULL ON UPDATE CURRENT_TIMESTAMP(6))

INSERT INTO t SET name = 'a', n = 5

INSERT INTO t () VALUES ()

INSERT t VALUES (NULL, 'c', DEFAULT, NULL)

INSERT IGNORE INTO t (name, n) VALUES ('a', 1), ('d', NULL), ('e', 'x'), ('too long for it', 2)

SELECT id, name, n FROM t ORDER BY id
--> 1 | a | 5
--> 2 | NULL | 1
--> 3 | c | 1
--> 4 | d | 0
--> 5 | e | 0
--> 6 | too long f | 2

INSERT INTO t (name, n) VALUES ('a', 10) ON DUPLICATE KEY UPDATE n = n + VALUES(n)

SELECT ROW_COUNT()
--> 2

SELECT id, name, n, u IS NULL FROM t WHERE name = 'a'
--> 1 | a | 15 | 0

INSERT INTO t (name, n) VALUES ('a', 100), ('new', 3) AS new ON DUPLICATE KEY UPDATE n = new.n + t.n, name = CONCAT(new.name, '!')

SELECT id, name, n FROM t ORDER BY id
--> 1 | a! | 115
--> 2 | NULL | 1
--> 3 | c | 1
--> 4 | d | 0
--> 5 | e | 0
--> 6 | too long f | 2
--> 9 | new | 3

INSERT INTO t (name, n) VALUES ('a!', 7) AS x (a, b) ON DUPLICATE KEY UPDATE n = b

INSERT INTO t (name) SELECT 'c' FROM DUAL WHERE TRUE ON DUPLICATE KEY UPDATE n = 77

SELECT name, n FROM t WHERE n IN (7, 77) ORDER BY n
--> a! | 7
--> c | 77

REPLACE INTO t (name, n) VALUES ('c', 9)

SELECT ROW_COUNT()
--> 2

REPLACE INTO t SET name = 'fresh', n = 1

SELECT name, n FROM t WHERE name IN ('c', 'fresh') ORDER BY name
--> c | 9
--> fresh | 1

SELECT COUNT(*) FROM t
--> 8

UPDATE t SET n = n + 1, name = CONCAT('n', n) WHERE name = 'c'
--> count 1

SELECT name, n FROM t WHERE name LIKE 'n%' ORDER BY n
--> new | 3
--> n10 | 10

UPDATE t SET n = 0 ORDER BY id DESC LIMIT 2
--> count 2

SELECT COUNT(*) FROM t WHERE n = 0
--> 4

UPDATE IGNORE t SET name = 'e'
--> count 8

SELECT COUNT(*) FROM t WHERE name = 'e'
--> 1

DELETE FROM t ORDER BY id LIMIT 1
--> count 1

UPDATE t SET n = NULL
--> error 23000 1048

UPDATE t SET n = 'abc'
--> error HY000 1366

UPDATE t SET nope = 1
--> error 42S22 1054

DELETE FROM t WHERE nope = 1
--> error 42S22 1054

INSERT INTO t (nope) VALUES (1)
--> error 42S22 1054

INSERT INTO t (id, name) VALUES (1)
--> error 21S01 1136

INSERT INTO nope VALUES (1)
--> error 42S02 1146

INSERT INTO t (n, n) VALUES (1, 2)
--> error 42000 1110

INSERT INTO t (id, name) VALUES (50, 'z50')

INSERT INTO t (name) VALUES ('z51'), ('z52')

SELECT LAST_INSERT_ID()
--> 51

SELECT id FROM t WHERE name = 'z52'
--> 52

INSERT INTO t (name) VALUES ('z52') ON DUPLICATE KEY UPDATE id = LAST_INSERT_ID(id)

SELECT LAST_INSERT_ID()
--> 52

SELECT LAST_INSERT_ID(9), LAST_INSERT_ID()
--> 9 | 9

## Several tables
CREATE TABLE a (id INT PRIMARY KEY, n INT)

CREATE TABLE b (id INT PRIMARY KEY, a_id INT, m INT)

INSERT INTO a VALUES (1, 10), (2, 20), (3, 30)

INSERT INTO b VALUES (1, 1, 5), (2, 1, 6), (3, 2, 7)

UPDATE a JOIN b ON b.a_id = a.id SET a.n = a.n + b.m, b.m = 0 WHERE b.id < 3
--> count 3

SELECT * FROM a ORDER BY id
--> 1 | 15
--> 2 | 20
--> 3 | 30

SELECT * FROM b ORDER BY id
--> 1 | 1 | 0
--> 2 | 1 | 0
--> 3 | 2 | 7

UPDATE a, b SET a.n = 1 WHERE a.id = b.a_id AND b.m = 7
--> count 1

UPDATE a LEFT JOIN b ON b.a_id = a.id SET a.n = 99 WHERE b.id IS NULL
--> count 1

SELECT * FROM a ORDER BY id
--> 1 | 15
--> 2 | 1
--> 3 | 99

UPDATE a SET n = (SELECT SUM(m) FROM b WHERE b.a_id = a.id)
--> count 3

SELECT * FROM a ORDER BY id
--> 1 | 0
--> 2 | 7
--> 3 | NULL

DELETE a FROM a JOIN b ON b.a_id = a.id WHERE b.m = 7
--> count 1

DELETE FROM b USING a JOIN b ON b.a_id = a.id WHERE b.id = 1
--> count 1

DELETE a, b FROM a LEFT JOIN b ON b.a_id = a.id WHERE a.id = 1
--> count 2

SELECT (SELECT COUNT(*) FROM a), (SELECT COUNT(*) FROM b)
--> 1 | 1

DELETE x FROM a AS x WHERE x.id = 3
--> count 1

DELETE FROM a AS y WHERE y.id = 3
--> count 0

UPDATE b AS q SET q.m = 3 WHERE q.id = 3
--> count 1

SELECT * FROM b
--> 3 | 2 | 3

DELETE FROM a WHERE id IN (SELECT id FROM a)
--> error HY000 1093

UPDATE a SET n = (SELECT MAX(n) FROM a)
--> error HY000 1093

WITH c AS (SELECT 3 AS id) UPDATE b JOIN c ON c.id = b.id SET b.m = 8
--> count 1

WITH c AS (SELECT 3 AS id) DELETE FROM b WHERE id IN (SELECT id FROM c)
--> count 1

INSERT INTO b TABLE b
