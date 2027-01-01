## Limits and names
CREATE TABLE t (id INT PRIMARY KEY, g VARCHAR(5), n INT, INDEX (g))

INSERT INTO t VALUES (1, 'a', 10), (2, 'A', 20), (3, 'b', 30), (4, NULL, 40), (5, 'b', NULL)

SELECT id FROM t ORDER BY id LIMIT 2
--> 1
--> 2

SELECT id FROM t ORDER BY id LIMIT 1, 2
--> 2
--> 3

SELECT id FROM t ORDER BY id LIMIT 2 OFFSET 3
--> 4
--> 5

SELECT id FROM t ORDER BY id DESC LIMIT 0
--> none

SELECT `id` AS `the id`, t.`g` FROM `t` WHERE t.ID = 1
--> 1 | a

SELECT ID, G FROM t WHERE Id = 1
--> 1 | a

SELECT id AS x, n * 2 AS y FROM t HAVING y > 40 ORDER BY y DESC
--> 4 | 80
--> 3 | 60

SELECT id AS x FROM t WHERE x = 1
--> error 42S22 1054

SELECT g, COUNT(*) AS c, SUM(n) AS s FROM t GROUP BY g HAVING c > 1 ORDER BY s
--> a | 2 | 30
--> b | 2 | 30

SELECT UPPER(g) AS big, COUNT(*) FROM t GROUP BY big ORDER BY big
--> NULL | 1
--> A | 2
--> B | 2

SELECT g, COUNT(*) FROM t GROUP BY 1 ORDER BY 1
--> NULL | 1
--> a | 2
--> b | 2

SELECT g, COUNT(*) FROM t GROUP BY g WITH ROLLUP
--> NULL | 1
--> a | 2
--> b | 2
--> NULL | 5

SELECT g, n, COUNT(*), GROUPING(g) FROM t WHERE n < 40 AND id > 1 GROUP BY g, n WITH ROLLUP
--> A | 20 | 1 | 0
--> A | NULL | 1 | 0
--> b | 30 | 1 | 0
--> b | NULL | 1 | 0
--> NULL | NULL | 2 | 1

SELECT g, n FROM t GROUP BY g
--> error 42000 1055

SELECT id, g, COUNT(*) FROM t GROUP BY id ORDER BY id LIMIT 1
--> 1 | a | 1

SELECT COUNT(*), id FROM t
--> error 42000 1140

SELECT DISTINCT g FROM t ORDER BY g
--> NULL
--> a
--> b

SELECT DISTINCT g FROM t ORDER BY id
--> error HY000 3065

SELECT ANY_VALUE(id) > 0 FROM t GROUP BY g ORDER BY g
--> 1
--> 1
--> 1

SET sql_mode = 'STRICT_TRANS_TABLES'

SELECT g, id FROM t GROUP BY g ORDER BY g
--> NULL | 4
--> a | 1
--> b | 3

SET sql_mode = DEFAULT

SELECT id FROM t ORDER BY g, id
--> 4
--> 1
--> 2
--> 3
--> 5

SELECT id FROM t ORDER BY g DESC, id
--> 3
--> 5
--> 1
--> 2
--> 4

SELECT id FROM t ORDER BY n IS NULL, n
--> 1
--> 2
--> 3
--> 4
--> 5

SELECT id FROM t ORDER BY 2
--> error 42S22 1054

SELECT nope FROM t
--> error 42S22 1054

SELECT id FROM t, t AS u
--> error 23000 1052

SELECT id FROM nope
--> error 42S02 1146

SELECT x.id FROM t
--> error 42S22 1054

SELECT id FROM t WHERE n > 15 AND g = 'B'
--> 3

SELECT id FROM t WHERE (g, n) = ('a', 10)
--> 1

SELECT id FROM t WHERE (id, n) IN ((1, 10), (3, 30)) ORDER BY id
--> 1
--> 3

SELECT id FROM t USE INDEX (g) FORCE INDEX FOR ORDER BY (PRIMARY) WHERE g = 'a' ORDER BY id
--> error HY000 1221

SELECT id FROM t WHERE g LIKE 'A' ORDER BY id
--> 1
--> 2

SELECT id FROM t WHERE n ORDER BY id LIMIT 1 FOR UPDATE
--> 1

SELECT id FROM t WHERE id = 1 LOCK IN SHARE MODE
--> 1

SELECT SQL_CALC_FOUND_ROWS id FROM t ORDER BY id LIMIT 1
--> 1

SELECT 'x' AS "quoted alias", 1 'text alias'
--> x | 1

SELECT * FROM t WHERE id = 1 INTO OUTFILE 'x'
--> error HY000 1290

SELECT id INTO @v FROM t WHERE id = 2

SELECT @v
--> 2

SELECT id, g FROM t WHERE id = 1 INTO @v, @w

SELECT @v, @w
--> 1 | a

SELECT id INTO @v FROM t
--> error 42000 1172

## Joins and sets
CREATE TABLE a (id INT, x INT)

CREATE TABLE b (id INT, y INT)

INSERT INTO a VALUES (1, 1), (2, 2), (3, 3)

INSERT INTO b VALUES (2, 20), (3, 30), (4, 40)

SELECT a.id, y FROM a JOIN b USING (id) ORDER BY id
--> 2 | 20
--> 3 | 30

SELECT * FROM a NATURAL JOIN b ORDER BY id
--> 2 | 2 | 20
--> 3 | 3 | 30

SELECT * FROM a LEFT JOIN b ON a.id = b.id ORDER BY a.id
--> 1 | 1 | NULL | NULL
--> 2 | 2 | 2 | 20
--> 3 | 3 | 3 | 30

SELECT * FROM a RIGHT JOIN b ON a.id = b.id ORDER BY b.id
--> 2 | 2 | 2 | 20
--> 3 | 3 | 3 | 30
--> NULL | NULL | 4 | 40

SELECT * FROM a RIGHT JOIN b USING (id) ORDER BY b.id
--> 2 | 20 | 2
--> 3 | 30 | 3
--> 4 | 40 | NULL

SELECT * FROM a STRAIGHT_JOIN b ON a.id = b.id ORDER BY a.id
--> 2 | 2 | 2 | 20
--> 3 | 3 | 3 | 30

SELECT COUNT(*) FROM a JOIN b
--> 9

SELECT COUNT(*) FROM a CROSS JOIN b ON a.id = b.id
--> 2

SELECT COUNT(*) FROM a INNER JOIN b INNER JOIN a AS c ON c.id = b.id ON a.id = b.id
--> 2

SELECT id FROM a UNION SELECT id FROM b ORDER BY id DESC LIMIT 3
--> 4
--> 3
--> 2

(SELECT id FROM a ORDER BY id DESC LIMIT 1) UNION ALL (SELECT id FROM b ORDER BY id LIMIT 1)
--> 3
--> 2

SELECT id FROM a INTERSECT SELECT id FROM b ORDER BY id
--> 2
--> 3

SELECT id FROM a EXCEPT SELECT id FROM b
--> 1

SELECT 1 UNION SELECT 1, 2
--> error 21000 1222

VALUES ROW(1, 'a'), ROW(2, 'b')
--> 1 | a
--> 2 | b

SELECT column_0 + 1 FROM (VALUES ROW(1, 'a'), ROW(2, 'b')) AS v
--> 2
--> 3

SELECT * FROM (VALUES ROW(1, 'a')) AS v (n, s)
--> 1 | a

TABLE a ORDER BY id LIMIT 1
--> 1 | 1

WITH RECURSIVE c (n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM c WHERE n < 4) SELECT SUM(n) FROM c
--> 10

WITH RECURSIVE c AS (SELECT 1 AS n, CAST('a' AS CHAR(10)) AS s UNION ALL SELECT n + 1, CONCAT(s, 'b') FROM c WHERE n < 3) SELECT * FROM c
--> 1 | a
--> 2 | ab
--> 3 | abb

SELECT a.id, l.y FROM a, LATERAL (SELECT y FROM b WHERE b.id = a.id) AS l ORDER BY a.id
--> 2 | 20
--> 3 | 30

SELECT a.id, l.y FROM a LEFT JOIN LATERAL (SELECT y FROM b WHERE b.id = a.id) AS l ON TRUE ORDER BY a.id
--> 1 | NULL
--> 2 | 20
--> 3 | 30

SELECT * FROM (SELECT 1 AS q) x
--> 1

SELECT * FROM (SELECT 1 AS q)
--> error 42000 1248

SELECT id, EXISTS (SELECT 1 FROM b WHERE b.id = a.id) FROM a ORDER BY id
--> 1 | 0
--> 2 | 1
--> 3 | 1

SELECT id FROM a WHERE id > ALL (SELECT id FROM b WHERE id < 3)
--> 3

SELECT id FROM a WHERE id = ANY (SELECT id FROM b) ORDER BY id
--> 2
--> 3

SELECT (SELECT id FROM a)
--> error 21000 1242

SELECT (SELECT id, x FROM a)
--> error 21000 1241

SELECT id FROM a WHERE x <=> NULL
--> none

SELECT id, ROW_NUMBER() OVER (ORDER BY id DESC) AS r, SUM(x) OVER (ORDER BY id), LAG(x, 1, 0) OVER w FROM a WINDOW w AS (ORDER BY id) ORDER BY id
--> 1 | 3 | 1 | 0
--> 2 | 2 | 3 | 1
--> 3 | 1 | 6 | 2

SELECT id, NTILE(2) OVER (ORDER BY id), FIRST_VALUE(x) OVER (ORDER BY id DESC), RANK() OVER (ORDER BY x DIV 2), CUME_DIST() OVER (ORDER BY id) FROM a ORDER BY id
--> 1 | 1 | 3 | 1 | 0.3333333333333333
--> 2 | 1 | 3 | 2 | 0.6666666666666666
--> 3 | 2 | 3 | 2 | 1

SELECT 1 FROM DUAL WHERE 2 > 1
--> 1

SELECT 1 WHERE FALSE
--> none

SELECT IF(COUNT(*) > 2, 'many', 'few') FROM a
--> many

DO 1 + 1

SELECT ALL id FROM a WHERE id = 1
--> 1

SELECT id FROM a ORDER BY FIELD(id, 3, 1, 2)
--> 3
--> 1
--> 2
