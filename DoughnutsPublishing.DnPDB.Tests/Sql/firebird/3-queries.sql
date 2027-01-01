## Queries
CREATE TABLE q (i INTEGER NOT NULL PRIMARY KEY, g INTEGER, v VARCHAR(10), n NUMERIC(9,2), d DATE, c CHAR(4))

INSERT INTO q VALUES (1, 1, 'one', 1.5, '2024-01-31', 'aa')
--> count 1

INSERT INTO q VALUES (2, 1, 'two', 2.25, '2024-02-29', 'bb')
--> count 1

INSERT INTO q VALUES (3, 2, 'three', NULL, NULL, NULL)
--> count 1

INSERT INTO q VALUES (4, 2, NULL, 4, '2023-12-31', 'dd')
--> count 1

SELECT FIRST 2 i FROM q ORDER BY i DESC
--> 4
--> 3

SELECT FIRST 2 SKIP 1 i FROM q ORDER BY i
--> 2
--> 3

SELECT SKIP 3 i FROM q ORDER BY i
--> 4

SELECT FIRST (1+1) DISTINCT g FROM q ORDER BY g
--> 1
--> 2

SELECT DISTINCT FIRST 1 g FROM q ORDER BY g
--> error 42000 335544569

SELECT FIRST 0 i FROM q
--> none

SELECT FIRST -1 i FROM q
--> error 42000 335544569

SELECT i FROM q ORDER BY i ROWS 2
--> 1
--> 2

SELECT i FROM q ORDER BY i ROWS 2 TO 3
--> 2
--> 3

SELECT i FROM q ORDER BY i ROWS 3 TO 2
--> none

SELECT i FROM q ORDER BY i ROWS 0
--> none

SELECT i FROM q ORDER BY i OFFSET 1 ROWS FETCH NEXT 2 ROWS ONLY
--> 2
--> 3

SELECT i FROM q ORDER BY i OFFSET 1 ROW
--> 2
--> 3
--> 4

SELECT i FROM q ORDER BY i FETCH FIRST ROW ONLY
--> 1

SELECT i FROM q ORDER BY i FETCH FIRST 2 ROWS WITH TIES
--> error 42000 335544569

SELECT i FROM q ORDER BY i LIMIT 2
--> error 42000 335544569

SELECT i, n FROM q ORDER BY n
--> 3 | NULL
--> 1 | 1.5
--> 2 | 2.25
--> 4 | 4

SELECT i, n FROM q ORDER BY n DESC
--> 4 | 4
--> 2 | 2.25
--> 1 | 1.5
--> 3 | NULL

SELECT i, n FROM q ORDER BY n NULLS LAST
--> 1 | 1.5
--> 2 | 2.25
--> 4 | 4
--> 3 | NULL

SELECT i, n FROM q ORDER BY 2 DESC NULLS LAST, 1
--> 4 | 4
--> 2 | 2.25
--> 1 | 1.5
--> 3 | NULL

SELECT i, v FROM q ORDER BY v COLLATE UNICODE_CI
--> 4 | NULL
--> 1 | one
--> 3 | three
--> 2 | two

SELECT g, COUNT(*), SUM(n), AVG(n), LIST(v), LIST(v, '-'), LIST(DISTINCT g) FROM q GROUP BY g
--> 1 | 2 | 3.75 | 1.87 | one,two | one-two | 1
--> 2 | 2 | 4 | 4 | three | three | 2

SELECT g AS x, COUNT(*) FROM q GROUP BY x
--> 1 | 2
--> 2 | 2

SELECT g+1, COUNT(*) FROM q GROUP BY 1
--> 2 | 2
--> 3 | 2

SELECT g, i FROM q GROUP BY g
--> error 42000 335544569

SELECT COUNT(*) FROM q GROUP BY ()
--> error 42000 335544569

SELECT g, COUNT(*) FROM q GROUP BY ROLLUP (g)
--> error 42000 335544569

SELECT g, COUNT(*) FILTER (WHERE n > 2) FROM q GROUP BY g HAVING COUNT(*) > 1 ORDER BY g
--> 1 | 1
--> 2 | 1

SELECT STDDEV_POP(n), STDDEV_SAMP(n), VAR_POP(n), VAR_SAMP(n), CORR(i, n), COVAR_POP(i, n), COVAR_SAMP(i, n), REGR_SLOPE(i, n), REGR_COUNT(i, n) FROM q
--> 1.0474837574980447 | 1.2829003598617212 | 1.0972222222222225 | 1.645833333333334 | 0.9993216505720216 | 1.305555555555556 | 1.958333333333334 | 1.189873417721519 | 3

SELECT MAX(v), MIN(v), MAX(d), MIN(c), COUNT(v), COUNT(DISTINCT g) FROM q
--> two | one | 2024-02-29 00:00:00 | aa   | 3 | 2

SELECT i, ROW_NUMBER() OVER (ORDER BY i DESC), RANK() OVER (ORDER BY g), DENSE_RANK() OVER (ORDER BY g), SUM(i) OVER (PARTITION BY g ORDER BY i), LAG(i) OVER (ORDER BY i), LEAD(i, 1, 0) OVER (ORDER BY i), FIRST_VALUE(i) OVER (ORDER BY i), NTILE(2) OVER (ORDER BY i) FROM q ORDER BY i
--> 1 | 4 | 1 | 1 | 1 | NULL | 2 | 1 | 1
--> 2 | 3 | 1 | 1 | 3 | 1 | 3 | 1 | 1
--> 3 | 2 | 3 | 2 | 3 | 2 | 4 | 1 | 2
--> 4 | 1 | 3 | 2 | 7 | 3 | 0 | 1 | 2

SELECT i, LAST_VALUE(i) OVER (ORDER BY i ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING), NTH_VALUE(i, 2) OVER (ORDER BY i), PERCENT_RANK() OVER (ORDER BY g), CUME_DIST() OVER (ORDER BY g) FROM q ORDER BY i
--> 1 | 4 | NULL | 0 | 0.5
--> 2 | 4 | 2 | 0 | 0.5
--> 3 | 4 | 2 | 0.6666666666666666 | 1
--> 4 | 4 | 2 | 0.6666666666666666 | 1

SELECT i, SUM(i) OVER w FROM q WINDOW w AS (ORDER BY i) ORDER BY i
--> 1 | 1
--> 2 | 3
--> 3 | 6
--> 4 | 10

SELECT a.i, b.i FROM q a JOIN q b ON a.i = b.i + 1 ORDER BY 1
--> 2 | 1
--> 3 | 2
--> 4 | 3

SELECT a.i, b.i FROM q a LEFT JOIN q b ON a.i = b.i + 1 ORDER BY 1
--> 1 | NULL
--> 2 | 1
--> 3 | 2
--> 4 | 3

SELECT a.i, b.v FROM q a, q b WHERE a.i = b.i ORDER BY 1
--> 1 | one
--> 2 | two
--> 3 | three
--> 4 | NULL

SELECT * FROM q a NATURAL JOIN q b ORDER BY i
--> 1 | 1 | one | 1.5 | 2024-01-31 00:00:00 | aa  
--> 2 | 1 | two | 2.25 | 2024-02-29 00:00:00 | bb  

SELECT i, a.v FROM q a JOIN q b USING (i) ORDER BY i
--> 1 | one
--> 2 | two
--> 3 | three
--> 4 | NULL

SELECT COUNT(*) FROM q a CROSS JOIN q b
--> 16

SELECT a.i, x.m FROM q a CROSS JOIN LATERAL (SELECT MAX(b.i) AS m FROM q b WHERE b.g = a.g) x ORDER BY 1
--> 1 | 2
--> 2 | 2
--> 3 | 4
--> 4 | 4

SELECT a.i, x.m FROM q a LEFT JOIN LATERAL (SELECT b.i AS m FROM q b WHERE b.i = a.i + 1) AS x ON TRUE ORDER BY 1
--> 1 | 2
--> 2 | 3
--> 3 | 4
--> 4 | NULL

WITH RECURSIVE r AS (SELECT 1 AS n FROM RDB$DATABASE UNION ALL SELECT n + 1 FROM r WHERE n < 5) SELECT * FROM r
--> 1
--> 2
--> 3
--> 4
--> 5

WITH a AS (SELECT i FROM q), b AS (SELECT i + 1 AS j FROM a) SELECT * FROM b ORDER BY j
--> 2
--> 3
--> 4
--> 5

SELECT i FROM q UNION ALL SELECT g FROM q ORDER BY 1
--> 1
--> 1
--> 1
--> 2
--> 2
--> 2
--> 3
--> 4

SELECT i FROM q INTERSECT SELECT g FROM q
--> error 42000 335544569

SELECT i FROM q EXCEPT SELECT g FROM q
--> error 42000 335544569

SELECT q.* FROM q WHERE i = 1
--> 1 | 1 | one | 1.5 | 2024-01-31 00:00:00 | aa  

SELECT q.*, 1 AS one FROM q WHERE i = 1
--> 1 | 1 | one | 1.5 | 2024-01-31 00:00:00 | aa   | 1

SELECT Q.I, q.i AS "Lower", i iii FROM q WHERE i = 1
--> 1 | 1 | 1

SELECT i FROM q AS t WHERE q.i = 1
--> error 42000 335544569

SELECT i FROM q WHERE v CONTAINING 'O' ORDER BY i
--> 1
--> 2

SELECT i FROM q WHERE v STARTING WITH 't' ORDER BY i
--> 2
--> 3

SELECT i FROM q WHERE v IS NOT DISTINCT FROM NULL
--> 4

SELECT i FROM q WHERE EXISTS (SELECT 1 FROM q b WHERE b.g = q.i) ORDER BY i
--> 1
--> 2

SELECT i FROM q WHERE SINGULAR (SELECT * FROM q b WHERE b.g = q.i)
--> none

SELECT i FROM q WHERE i > ALL (SELECT g FROM q)
--> 3
--> 4

SELECT (SELECT i FROM q) FROM RDB$DATABASE
--> error 21000 335544652

SELECT i FROM q FOR UPDATE WITH LOCK
--> 1
--> 2
--> 3
--> 4

SELECT i FROM q WITH LOCK
--> 1
--> 2
--> 3
--> 4

SELECT i FROM q WHERE i = 1 FOR UPDATE OF i
--> 1

SELECT i FROM q PLAN (q NATURAL)
--> 1
--> 2
--> 3
--> 4

SELECT i FROM q ORDER BY i OPTIMIZE FOR FIRST ROWS
--> 1
--> 2
--> 3
--> 4

SELECT i FROM q WHERE RDB$DB_KEY = (SELECT RDB$DB_KEY FROM q WHERE i = 2)
--> 2

SELECT i FROM q WHERE i IN (SELECT FIRST 2 i FROM q ORDER BY i)
--> 1
--> 2

SELECT DECODE(g, 1, 'a', 2, 'b', 'c'), DECODE(i, 1, 'x') FROM q ORDER BY i
--> a | x
--> a | NULL
--> b | NULL
--> b | NULL

SELECT COUNT(*) OVER () FROM q
--> 4
--> 4
--> 4
--> 4

SELECT MAXVALUE(1, i, 2), MINVALUE(1, i, 2) FROM q ORDER BY i
--> 2 | 1
--> 2 | 1
--> 3 | 1
--> 4 | 1

SELECT ANY_VALUE(g) FROM q
--> error 42000 335544569

SELECT BIN_AND(i, 3), BIN_OR(i, 8), BIN_XOR(i, 1), BIN_NOT(i), BIN_SHL(i, 2), BIN_SHR(i, 1) FROM q ORDER BY i
--> 1 | 9 | 0 | -2 | 4 | 0
--> 2 | 10 | 3 | -3 | 8 | 1
--> 3 | 11 | 2 | -4 | 12 | 1
--> 0 | 12 | 5 | -5 | 16 | 2

SELECT i FROM (SELECT i FROM q ORDER BY i DESC ROWS 2) ORDER BY i
--> 3
--> 4

SELECT 1 FROM q HAVING COUNT(*) > 0
--> 1

## More queries
CREATE TABLE q (i INTEGER NOT NULL PRIMARY KEY, g INTEGER, v VARCHAR(10), n NUMERIC(9,2), d DATE, c CHAR(4))

INSERT INTO q VALUES (1, 1, 'one', 1.5, '2024-01-31', 'aa')
--> count 1

INSERT INTO q VALUES (2, 1, 'two', 2.25, '2024-02-29', 'bb')
--> count 1

INSERT INTO q VALUES (3, 2, 'three', NULL, NULL, NULL)
--> count 1

INSERT INTO q VALUES (4, 2, NULL, 4, '2023-12-31', 'dd')
--> count 1

MERGE INTO q t USING (SELECT 1 AS k, 2 AS i FROM RDB$DATABASE) s ON t.i = s.k WHEN MATCHED THEN UPDATE SET v = 'm' RETURNING *
--> error 42000 335544569

MERGE INTO q t USING (SELECT 1 AS k, 2 AS i FROM RDB$DATABASE) s ON t.i = s.k WHEN MATCHED THEN UPDATE SET v = 'm' RETURNING t.i, s.i, old.v, new.v
--> 1 | 2 | one | m

MERGE INTO q t USING (SELECT 1 AS k, 2 AS i FROM RDB$DATABASE) s ON t.i = s.k WHEN MATCHED THEN UPDATE SET v = 'm' RETURNING i
--> error 42000 335544569

MERGE INTO q t USING (SELECT 1 AS k FROM RDB$DATABASE) s ON t.i = s.k WHEN MATCHED THEN UPDATE SET v = 'm' RETURNING i, v, old.v
--> 1 | m | m

DELETE FROM q WHERE i = 4 RETURNING old.v, i
--> error 42000 335544569

DELETE FROM q WHERE i = 3 RETURNING new.v
--> error 42000 335544569

INSERT INTO q (i, v) VALUES (9, 'x') RETURNING new.i, old.i
--> error 42000 335544569

UPDATE q t SET v = 'z' WHERE i = 9 RETURNING t.v, q.v
--> error 42000 335544569

UPDATE q t SET v = 'z' WHERE i = 9 RETURNING t.v, t.*
--> none

UPDATE q SET v = 'z' WHERE i = 9 RETURNING i AS k, v || '!' AS w, (SELECT COUNT(*) FROM q)
--> none

UPDATE q SET v = 'z' WHERE i = 9 RETURNING (SELECT 1 FROM RDB$DATABASE)
--> none

UPDATE q SET v = 'z' RETURNING COUNT(*)
--> error 42000 335544569

UPDATE OR INSERT INTO q (i, v) VALUES (9, 'zz')
--> count 1

UPDATE OR INSERT INTO q (i, v) VALUES (10, DEFAULT) RETURNING *
--> 10 | NULL | NULL | NULL | NULL | NULL

UPDATE OR INSERT INTO q (i, v) VALUES (11, NULL) MATCHING (v) RETURNING i, v
--> error 23000 335544665

UPDATE OR INSERT INTO q (i, v) VALUES (12, 'n') MATCHING (nope)
--> error 42000 335544569

UPDATE OR INSERT INTO q VALUES (9, 1, 'all', 1, '2024-01-01', 'c')
--> count 1

UPDATE OR INSERT INTO q (i, v) SELECT 1, 'a' FROM RDB$DATABASE
--> error 42000 335544569

SELECT i, v FROM q ORDER BY i
--> 1 | m
--> 2 | two
--> 3 | three
--> 4 | NULL
--> 9 | all
--> 10 | NULL

INSERT INTO q (i, v) SELECT 20, 'a' FROM RDB$DATABASE UNION ALL SELECT 21, 'b' FROM RDB$DATABASE
--> count 2

INSERT INTO q (i, v) VALUES ((SELECT MAX(i) + 1 FROM q), 'sub')
--> count 1

INSERT INTO q (i, v) VALUES (30, UPPER('x') || 1) RETURNING v
--> X1

UPDATE q SET v = (SELECT MAX(b.v) FROM q b WHERE b.i < q.i) WHERE i = 30 RETURNING v
--> two

UPDATE q SET v = 'k' ORDER BY i DESC ROWS 2
--> count 2

UPDATE q SET v = 'k' ROWS 1 TO 2
--> count 2

DELETE FROM q ORDER BY i DESC ROWS 1 RETURNING i
--> 30

DELETE FROM q PLAN (q NATURAL) ROWS 1
--> count 1

SELECT i, v FROM q ORDER BY i
--> 2 | k
--> 3 | three
--> 4 | NULL
--> 9 | all
--> 10 | NULL
--> 20 | a
--> 21 | b
--> 22 | k

SELECT FIRST 1 i FROM q UNION ALL SELECT FIRST 1 g FROM q
--> 2
--> 1

SELECT i FROM q UNION SELECT g FROM q ORDER BY 1 ROWS 2
--> NULL
--> 1

SELECT i FROM q UNION ALL SELECT g FROM q ROWS 1
--> 2

SELECT (SELECT FIRST 1 i FROM q ORDER BY i DESC) FROM RDB$DATABASE
--> 22

SELECT FIRST (SELECT 1 FROM RDB$DATABASE) i FROM q ORDER BY i
--> error 42000 335544569

SELECT FIRST 1+1 i FROM q ORDER BY i
--> 1

SELECT i AS first FROM q ROWS 1
--> 2

SELECT first.i FROM q first ORDER BY i ROWS 1
--> 2

SELECT skip FROM (SELECT i AS skip FROM q) ROWS 1
--> 2

SELECT i FROM q ORDER BY i ROWS 1+1
--> 2
--> 3

SELECT i FROM q ORDER BY i OFFSET 1+1 ROWS
--> error 42000 335544569

SELECT FIRST 1 i FROM q ORDER BY i ROWS 1
--> error 42000 335544569

SELECT FIRST 1 i FROM q ORDER BY i OFFSET 1 ROWS
--> error 42000 335544569

SELECT FIRST 3 i FROM q ORDER BY i FETCH FIRST 1 ROW ONLY
--> error 42000 335544569

SELECT COUNT(*) FROM q WHERE i IN (1, 2) AND v NOT CONTAINING 'x' OR v NOT STARTING WITH 'y'
--> 6

SELECT v, COUNT(*) AS n FROM q GROUP BY v ORDER BY n DESC, v
--> NULL | 2
--> k | 2
--> a | 1
--> all | 1
--> b | 1
--> three | 1

SELECT v FROM q GROUP BY v HAVING n > 1
--> error 42000 335544569

SELECT i FROM q ORDER BY i + 0 DESC ROWS 1
--> 22

SELECT i, i * 2 AS dbl FROM q WHERE dbl > 2
--> error 42000 335544569

SELECT LIST(v, ', ') FROM (SELECT v FROM q ORDER BY i)
--> k, three, all, a, b, k

SELECT LIST(v) OVER () FROM q
--> k,three,all,a,b,k
--> k,three,all,a,b,k
--> k,three,all,a,b,k
--> k,three,all,a,b,k
--> k,three,all,a,b,k
--> k,three,all,a,b,k
--> k,three,all,a,b,k
--> k,three,all,a,b,k

SELECT LIST(ALL v) FROM q WHERE i < 0
--> NULL

SELECT SUM(v) FROM q
--> error 42000 335544569

SELECT AVG(i * 1e0), SUM(n * 2), MAX(i) - MIN(i), COUNT(*) * 2 FROM q
--> 11.375 | 14.5 | 20 | 16

SELECT i FROM q WHERE SUM(i) > 1
--> error 42000 335544569

SELECT SUM(SUM(i)) FROM q
--> error 42000 335544569

SELECT g, SUM(i) OVER (ORDER BY i ROWS BETWEEN 1 PRECEDING AND CURRENT ROW EXCLUDE CURRENT ROW) FROM q ORDER BY i
--> error HY000 335544343

SELECT SUM(i) OVER (ORDER BY i RANGE BETWEEN 1 PRECEDING AND 1 FOLLOWING) FROM q ORDER BY i
--> 5
--> 9
--> 7
--> 19
--> 19
--> 41
--> 63
--> 43

SELECT SUM(i) OVER (ORDER BY i GROUPS 1 PRECEDING) FROM q ORDER BY i
--> error 42000 335544569

SELECT REGR_AVGX(i, n), REGR_AVGY(i, n), REGR_INTERCEPT(i, n), REGR_R2(i, n), REGR_SXX(i, n), REGR_SXY(i, n), REGR_SYY(i, n) FROM q
--> 2.4166666666666665 | 5 | 8.591743119266054 | 0.3858503881439661 | 4.541666666666668 | -6.75 | 26

SELECT VAR_SAMP(i), STDDEV_SAMP(i), STDDEV_POP(i) FROM q WHERE i = 1
--> NULL | NULL | NULL

SELECT DISTINCT g, v FROM q ORDER BY g, v
--> NULL | NULL
--> NULL | a
--> NULL | b
--> NULL | k
--> 1 | all
--> 1 | k
--> 2 | NULL
--> 2 | three

SELECT a.i FROM q a LEFT OUTER JOIN q b ON a.i = b.g WHERE b.i IS NULL ORDER BY a.i
--> 3
--> 4
--> 9
--> 10
--> 20
--> 21
--> 22

SELECT a.i FROM q a FULL JOIN (SELECT 99 AS i FROM RDB$DATABASE) b ON a.i = b.i ORDER BY 1
--> NULL
--> 2
--> 3
--> 4
--> 9
--> 10
--> 20
--> 21
--> 22

SELECT CASE i WHEN 1 THEN 'a' WHEN 2 THEN 'b' END AS c, CASE WHEN i > 1 THEN i ELSE 0 END FROM q ORDER BY i
--> b | 2
--> NULL | 3
--> NULL | 4
--> NULL | 9
--> NULL | 10
--> NULL | 20
--> NULL | 21
--> NULL | 22

