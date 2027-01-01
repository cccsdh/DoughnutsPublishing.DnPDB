## Names in programs
CREATE TABLE t (id INT PRIMARY KEY, v INT, name VARCHAR(20), d DATE)

INSERT INTO t VALUES (1, 10, 'a', '2024-01-01'), (2, 20, 'b', '2024-02-01'), (3, 30, 'c', '2024-03-01')

CREATE PROCEDURE a (v INT) BEGIN INSERT INTO t (id, v) VALUES (v, v) ON DUPLICATE KEY UPDATE v = VALUES(v) + v; UPDATE t SET v = v + 1 WHERE id = 1; SELECT v AS v, t.v FROM t ORDER BY t.id; END

CALL a(3)
--> 3 | 4
--> 3 | 20
--> 3 | 6

CALL a(4)
--> 4 | 5
--> 4 | 20
--> 4 | 6
--> 4 | 4

CREATE PROCEDURE b (id INT) BEGIN SELECT COUNT(*) FROM t WHERE id = id; SELECT COUNT(*) FROM t WHERE t.id = id; SELECT COUNT(*) FROM t AS x WHERE x.id > id; DELETE FROM t WHERE t.id = id; END

CALL b(4)
--> 4
--> 1
--> 0

SELECT id FROM t ORDER BY id
--> 1
--> 2
--> 3

CREATE PROCEDURE c () BEGIN DECLARE count, day, `value`, status, date INT DEFAULT 2; SET count = count + 1; SELECT COUNT(*), count, day, value, status, date, DATE('2024-05-06 01:02:03'), DAY('2024-05-06') FROM t; SELECT d + INTERVAL count DAY, d + INTERVAL day MONTH FROM t ORDER BY t.id LIMIT count; END

CALL c()
--> 3 | 3 | 2 | 2 | 2 | 2 | 2024-05-06 | 6
--> 2024-01-04 | 2024-03-01
--> 2024-02-04 | 2024-04-01
--> 2024-03-04 | 2024-05-01

CREATE PROCEDURE d (n INT, m INT) BEGIN SELECT id FROM t ORDER BY id LIMIT n; SELECT id FROM t ORDER BY id LIMIT m OFFSET n; SELECT id FROM t WHERE id IN (n, m) ORDER BY id; SELECT x.id FROM t x JOIN t y USING (id) WHERE x.id BETWEEN n AND m ORDER BY 1; END

CALL d(1, 2)
--> 1
--> 2
--> 3
--> 1
--> 2
--> 1
--> 2

CREATE PROCEDURE e () BEGIN DECLARE name VARCHAR(20) DEFAULT 'b'; DECLARE n INT; IF EXISTS (SELECT * FROM t WHERE t.name = name) THEN SELECT 'found'; END IF; IF NOT EXISTS (SELECT 1 FROM t WHERE t.name = 'zz') THEN SELECT 'not found'; END IF; IF (n IS NULL) THEN SELECT 'null'; END IF; IF n THEN SELECT 1; ELSEIF NOT n THEN SELECT 2; ELSE SELECT 3; END IF; END

CALL e()
--> found
--> not found
--> null
--> 3

CREATE PROCEDURE f (v INT) SELECT v, SUM(t.v), IF(v > 1, 'many', 'one'), CASE v WHEN 1 THEN 'x' ELSE 'y' END, (SELECT MAX(t.v) FROM t WHERE t.v > v) FROM t

CALL f(1)
--> 1 | 31 | one | x | 20

CREATE PROCEDURE g (x INT) SELECT x AS y, id FROM t GROUP BY id HAVING y > 1 ORDER BY id

CALL g(2)
--> 2 | 1
--> 2 | 2
--> 2 | 3

CREATE PROCEDURE h (tab VARCHAR(20), lo INT) BEGIN SET @lo = lo; SET @sql = CONCAT('SELECT id FROM ', tab, ' WHERE id > ? ORDER BY id'); PREPARE s FROM @sql; EXECUTE s USING @lo; DEALLOCATE PREPARE s; END

CALL h('t', 1)
--> 2
--> 3

EXECUTE s
--> error HY000 1243

SELECT @lo, @sql
--> 1 | SELECT id FROM t WHERE id > ? ORDER BY id

CREATE PROCEDURE i () BEGIN DECLARE x INT DEFAULT 1; WITH q AS (SELECT id, x AS k FROM t) SELECT SUM(id + k) FROM q; SELECT x + s FROM (SELECT SUM(id) + x AS s FROM t) z; INSERT INTO t (id, v) SELECT id + 10 * x, x FROM t; SELECT ROW_COUNT(); DELETE FROM t WHERE id > 10 * x; SELECT ROW_COUNT(); END

CALL i()
--> 9
--> 8
--> 3
--> 3

## Settings and tables in programs
CREATE TABLE t (id INT AUTO_INCREMENT PRIMARY KEY, v VARCHAR(3))

CREATE PROCEDURE a () BEGIN DECLARE i INT DEFAULT 3; DROP TEMPORARY TABLE IF EXISTS tmp; CREATE TEMPORARY TABLE tmp (n INT); WHILE i > 0 DO INSERT INTO tmp VALUES (i); SET i = i - 1; END WHILE; SELECT SUM(n) FROM tmp; END

CALL a()
--> 6

CALL a()
--> 6

SELECT COUNT(*) FROM tmp
--> 3

CREATE PROCEDURE b (k INT) BEGIN CREATE TEMPORARY TABLE tmp2 AS SELECT n, k AS k FROM tmp WHERE n > 1; SELECT * FROM tmp2 ORDER BY n; DROP TEMPORARY TABLE tmp2; END

CALL b(7)
--> 2 | 7
--> 3 | 7

CREATE FUNCTION f () RETURNS INT BEGIN CREATE TEMPORARY TABLE IF NOT EXISTS seen (n INT); INSERT INTO seen VALUES (1); RETURN (SELECT COUNT(*) FROM seen); END

SELECT f()
--> 1

SELECT f()
--> 2

SELECT COUNT(*) FROM seen
--> 2

CREATE PROCEDURE c () BEGIN SET autocommit = 0; INSERT INTO t (v) VALUES ('a'); END

CALL c()

SELECT @@autocommit
--> 0

ROLLBACK

SET autocommit = 1

SELECT COUNT(*) FROM t
--> 0

CREATE PROCEDURE d () BEGIN SET SESSION sql_mode = ''; INSERT INTO t (v) VALUES ('abcdef'); SELECT v FROM t; END

CALL d()
--> abc

SELECT @@sql_mode
--> ONLY_FULL_GROUP_BY,STRICT_TRANS_TABLES,NO_ZERO_IN_DATE,NO_ZERO_DATE,ERROR_FOR_DIVISION_BY_ZERO,NO_ENGINE_SUBSTITUTION

CREATE PROCEDURE e () BEGIN SET @a = 1, @b = @a + 1; SELECT @a, @b; SELECT @a := @a + 5; SELECT id, @c := COALESCE(@c, 0) + id FROM t; SET @c = NULL; SELECT 3, 4 INTO @a, @b; END

CALL e()
--> 1 | 2
--> 6
--> 2 | 2

SELECT @a, @b, @c
--> 3 | 4 | NULL

CREATE PROCEDURE r (n INT, OUT f BIGINT) BEGIN IF n <= 1 THEN SET f = 1; ELSE CALL r(n - 1, f); SET f = f * n; END IF; END

SET max_sp_recursion_depth = 10

CALL r(10, @f)

SELECT @f
--> 3628800

CALL r(20, @f)
--> error HY000 1456

SET max_sp_recursion_depth = 0

CREATE PROCEDURE o (INOUT s VARCHAR(5), k INT) BEGIN SET k = k + 1; SET s = CONCAT(s, k); END

SET @s = 'abcd', @k = 5

CALL o(@s, @k)

SELECT @s, @k
--> abcd6 | 5

CALL o(@s, @k)
--> error 22001 1406

SELECT @s, @k
--> abcd6 | 5

CREATE PROCEDURE same (OUT a INT, OUT b INT) SET a = 1, b = 2

CALL same(@z, @z)

SELECT @z
--> 2

## Functions in queries
CREATE TABLE t (id INT PRIMARY KEY, v INT)

INSERT INTO t VALUES (1, 10), (2, 20), (3, 30)

CREATE FUNCTION twice (x INT) RETURNS INT DETERMINISTIC RETURN x * 2

CREATE FUNCTION total () RETURNS INT READS SQL DATA RETURN (SELECT SUM(v) FROM t)

SELECT SUM(twice(v)), MAX(twice(id)) FROM t
--> 120 | 6

SELECT twice(v), COUNT(*) FROM t GROUP BY twice(v) ORDER BY twice(v) DESC
--> 60 | 1
--> 40 | 1
--> 20 | 1

SELECT id FROM t WHERE v = total() / 6 OR twice(id) = 6
--> 1
--> 3

INSERT INTO t SELECT id + 10, total() FROM t

SELECT * FROM t ORDER BY id
--> 1 | 10
--> 2 | 20
--> 3 | 30
--> 11 | 60
--> 12 | 60
--> 13 | 60

UPDATE t SET v = total() WHERE id = 1
--> count 1

SELECT v FROM t WHERE id = 1
--> 240

CREATE VIEW w AS SELECT id, twice(v) AS d FROM t

SELECT * FROM w WHERE id = 1
--> 1 | 480

DROP FUNCTION twice

SELECT * FROM w
--> error HY000 1356

CREATE FUNCTION twice (x VARCHAR(10)) RETURNS VARCHAR(20) DETERMINISTIC RETURN CONCAT(x, x)

SELECT * FROM w WHERE id = 1
--> 1 | 240240

CREATE TABLE g (a INT, b INT AS (twice(a)))
--> error HY000 3763

CREATE TABLE g (a INT DEFAULT (total()))
--> error HY000 3770

CREATE TABLE g (a INT CHECK (twice(a) > 1))
--> error HY000 3814

SELECT twice('a') = 'AA', LENGTH(twice(NULL)), twice(12), CONCAT(twice('b'), 1)
--> 1 | NULL | 1212 | bb1

SELECT x.id FROM t x JOIN t y ON x.id = y.id AND twice(x.id) = '1111'
--> 11

CREATE FUNCTION early (n INT) RETURNS VARCHAR(10) BEGIN IF n < 0 THEN RETURN 'minus'; END IF; l: LOOP IF n > 3 THEN RETURN 'big'; END IF; SET n = n + 1; LEAVE l; END LOOP; CASE WHEN n = 1 THEN RETURN 'one'; ELSE BEGIN END; END CASE; RETURN NULL; END

SELECT early(-1), early(0), early(1), early(4)
--> minus | one | NULL | big

CREATE FUNCTION js (o JSON) RETURNS JSON DETERMINISTIC RETURN JSON_SET(o, '$.n', 1)

SELECT js('{"a": 2}'), JSON_EXTRACT(js('{}'), '$.n')
--> {"a": 2, "n": 1} | 1

SELECT js('nonsense')
--> error 22032 3140

CREATE FUNCTION cur () RETURNS TEXT BEGIN DECLARE done BOOL DEFAULT FALSE; DECLARE s TEXT DEFAULT ''; DECLARE i INT; DECLARE c CURSOR FOR SELECT id FROM t WHERE id < 10 ORDER BY id DESC; DECLARE CONTINUE HANDLER FOR NOT FOUND SET done = TRUE; OPEN c; r: LOOP FETCH c INTO i; IF done THEN LEAVE r; END IF; SET s = CONCAT(s, i, ';'); END LOOP; CLOSE c; RETURN s; END

SELECT cur(), id FROM t WHERE id < 3 ORDER BY id
--> 3;2;1; | 1
--> 3;2;1; | 2

DO total()

SET @x = total()

SELECT @x = total()
--> 1

## Triggers that keep totals
CREATE TABLE orders (id INT AUTO_INCREMENT PRIMARY KEY, total DECIMAL(10,2) NOT NULL DEFAULT 0)

CREATE TABLE line (id INT AUTO_INCREMENT PRIMARY KEY, order_id INT, price DECIMAL(10,2), qty INT, FOREIGN KEY (order_id) REFERENCES orders (id) ON DELETE CASCADE)

CREATE TABLE audit (id INT AUTO_INCREMENT PRIMARY KEY, who VARCHAR(20), row_old JSON, row_new JSON)

CREATE TRIGGER li AFTER INSERT ON line FOR EACH ROW UPDATE orders SET total = total + NEW.price * NEW.qty WHERE id = NEW.order_id

CREATE TRIGGER ld AFTER DELETE ON line FOR EACH ROW UPDATE orders SET total = total - OLD.price * OLD.qty WHERE id = OLD.order_id

CREATE TRIGGER lu AFTER UPDATE ON line FOR EACH ROW BEGIN IF NOT (OLD.qty <=> NEW.qty) THEN UPDATE orders o SET o.total = (SELECT SUM(l.price * l.qty) FROM line l WHERE l.order_id = o.id) WHERE o.id = NEW.order_id; END IF; END

CREATE TRIGGER ou AFTER UPDATE ON orders FOR EACH ROW INSERT INTO audit (who, row_old, row_new) VALUES ('orders', JSON_OBJECT('id', OLD.id, 'total', OLD.total), JSON_OBJECT('id', NEW.id, 'total', NEW.total))

INSERT INTO orders () VALUES (), ()

INSERT INTO line (order_id, price, qty) VALUES (1, 2.5, 2), (1, 1, 1), (2, 4, 4)

SELECT * FROM orders ORDER BY id
--> 1 | 6.00
--> 2 | 16.00

UPDATE line SET qty = qty + 1 WHERE order_id = 1
--> count 2

SELECT * FROM orders ORDER BY id
--> 1 | 9.50
--> 2 | 16.00

UPDATE line l JOIN orders o ON o.id = l.order_id SET l.qty = 10 WHERE o.id = 2
--> error HY000 1442

UPDATE line l SET l.qty = 10 WHERE l.order_id = 2
--> count 1

DELETE FROM line WHERE order_id = 1 ORDER BY id LIMIT 1
--> count 1

SELECT * FROM orders ORDER BY id
--> 1 | 2.00
--> 2 | 40.00

DELETE FROM orders WHERE id = 2
--> count 1

SELECT COUNT(*) FROM line
--> 1

SELECT who, row_old, row_new FROM audit ORDER BY id
--> orders | {"id": 1, "total": 0.00} | {"id": 1, "total": 5.00}
--> orders | {"id": 1, "total": 5.00} | {"id": 1, "total": 6.00}
--> orders | {"id": 2, "total": 0.00} | {"id": 2, "total": 16.00}
--> orders | {"id": 1, "total": 6.00} | {"id": 1, "total": 8.50}
--> orders | {"id": 1, "total": 8.50} | {"id": 1, "total": 9.50}
--> orders | {"id": 2, "total": 16.00} | {"id": 2, "total": 40.00}
--> orders | {"id": 1, "total": 9.50} | {"id": 1, "total": 2.00}

INSERT INTO line (order_id, price, qty) VALUES (9, 1, 1)
--> error 23000 1452

INSERT IGNORE INTO line (order_id, price, qty) VALUES (9, 1, 1), (1, 1, 1)

SELECT order_id, qty FROM line ORDER BY id
--> 1 | 2
--> 1 | 1

DELETE FROM orders WHERE id = 1
--> count 1

SELECT COUNT(*) FROM audit
--> 8

CREATE TRIGGER x BEFORE INSERT ON audit FOR EACH ROW BEGIN DECLARE n INT; SELECT COUNT(*) INTO n FROM audit; IF n >= 3 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'full'; END IF; END

INSERT INTO orders VALUES (5, 1)

UPDATE orders SET total = 3 WHERE id = 5
--> error 45000 1644

SELECT * FROM orders
--> 5 | 1.00

ALTER TABLE orders ADD COLUMN note VARCHAR(10) FIRST, DROP COLUMN total

UPDATE orders SET note = 'x' WHERE id = 5
--> error 42S22 1054

ALTER TABLE line RENAME COLUMN qty TO amount

## Views on what is gone
CREATE TABLE t (id INT, v INT)

CREATE VIEW w AS SELECT id, v FROM t

CREATE VIEW x AS SELECT v FROM w

ALTER TABLE t DROP COLUMN v

SELECT * FROM w
--> error HY000 1356

SELECT * FROM x
--> error HY000 1356

DROP TABLE t

SELECT * FROM w
--> error HY000 1356

DROP VIEW w

SELECT * FROM x
--> error HY000 1356

DROP VIEW x

## Triggers of copied and moved tables
CREATE TABLE t (id INT PRIMARY KEY, v INT)

CREATE TRIGGER g BEFORE INSERT ON t FOR EACH ROW SET NEW.v = 1

CREATE TABLE l LIKE t

CREATE TABLE a AS SELECT * FROM t

INSERT INTO l VALUES (1, 5)

SELECT * FROM l
--> 1 | 5

DROP TRIGGER g

CREATE TRIGGER g BEFORE INSERT ON t FOR EACH ROW SET NEW.v = 1

ALTER TABLE t DROP COLUMN v

INSERT INTO t VALUES (1)
--> error 42S22 1054

ALTER TABLE t ADD COLUMN v INT

INSERT INTO t VALUES (1, 3)

SELECT * FROM t
--> 1 | 1

CREATE DATABASE c1x

RENAME TABLE t TO c1x.t
--> error HY000 1435

DROP DATABASE c1x

CREATE VIEW w AS SELECT 1

CREATE TRIGGER z BEFORE INSERT ON w FOR EACH ROW SET @x = 1
--> error HY000 1347

CREATE TEMPORARY TABLE tt (id INT)

CREATE TRIGGER z BEFORE INSERT ON tt FOR EACH ROW SET @x = 1
--> error HY000 1361

INSERT INTO l VALUES (2, 1), (1, 1), (3, 1)
--> error 23000 1062

CREATE TRIGGER z AFTER INSERT ON l FOR EACH ROW SET @n = COALESCE(@n, 0) + 1

INSERT IGNORE INTO l VALUES (2, 1), (1, 1), (3, 1)

SELECT @n
--> 2
