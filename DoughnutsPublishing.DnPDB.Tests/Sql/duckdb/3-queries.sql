## FROM first, and stars
CREATE TABLE a(id INTEGER, g INTEGER, v INTEGER, s VARCHAR)

INSERT INTO a VALUES (1, 1, 10, 'x'), (2, 1, 20, 'y'), (3, 2, NULL, NULL), (4, 2, 5, 'B')
--> count 4

CREATE TABLE b(id INTEGER, w DOUBLE)

INSERT INTO b VALUES (1, 1.5), (1, 2.5), (5, 9)
--> count 3

FROM a ORDER BY id
--> 1 | 1 | 10 | x
--> 2 | 1 | 20 | y
--> 3 | 2 | NULL | NULL
--> 4 | 2 | 5 | B

FROM a SELECT id, v WHERE v > 5 ORDER BY id
--> 1 | 10
--> 2 | 20

SELECT * EXCLUDE (g, s) FROM a ORDER BY id
--> 1 | 10
--> 2 | 20
--> 3 | NULL
--> 4 | 5

SELECT * EXCLUDE g REPLACE (v + 1 AS v) RENAME (s AS t) FROM a ORDER BY id
--> 1 | 11 | x
--> 2 | 21 | y
--> 3 | NULL | NULL
--> 4 | 6 | B

SELECT a.* EXCLUDE (v), b.w FROM a, b WHERE a.id = b.id ORDER BY w
--> 1 | 1 | x | 1.5
--> 1 | 1 | x | 2.5

SELECT * EXCLUDE (nope) FROM a
--> error 42703 Binder Error: Column "nope" in EXCLUDE list not found in FROM clause

SELECT * REPLACE (1 AS nope) FROM a
--> error 42703 Binder Error: Column "nope" in REPLACE list not found in FROM clause

SELECT * EXCLUDE (id, id) FROM a
--> error 42601 Parser Error: Duplicate entry "id" in EXCLUDE list

SELECT * EXCLUDE (id) REPLACE (1 AS id) FROM a
--> error 42601 Parser Error: Column "id" cannot occur in both EXCLUDE and REPLACE list

SELECT * EXCLUDE (id, w) FROM b
--> error 42601 Binder Error: SELECT list is empty after resolving * expressions!

SELECT *
--> error 42601 Binder Error: * expression without FROM clause!

SELECT z.* FROM a
--> error 42P01 Binder Error: Referenced table "z" not found!

SELECT * FROM a JOIN b USING (id) ORDER BY w
--> 1 | 1 | 10 | x | 1.5
--> 1 | 1 | 10 | x | 2.5

SELECT * LIKE '%i%' FROM a ORDER BY ALL
--> 1
--> 2
--> 3
--> 4

SELECT * NOT LIKE '%i%' FROM a WHERE id = 1
--> 1 | 10 | x

CREATE VIEW va AS SELECT * EXCLUDE (s) REPLACE (v * 2 AS v) FROM a

SELECT * FROM va ORDER BY ALL
--> 1 | 1 | 20
--> 2 | 1 | 40
--> 3 | 2 | NULL
--> 4 | 2 | 10

## COLUMNS
CREATE TABLE a(id INTEGER, g INTEGER, v INTEGER, s VARCHAR)

INSERT INTO a VALUES (1, 1, 10, 'x'), (2, 1, 20, 'y'), (3, 2, NULL, NULL), (4, 2, 5, 'B')
--> count 4

SELECT COLUMNS('^[ig]') FROM a ORDER BY id
--> 1 | 1
--> 2 | 1
--> 3 | 2
--> 4 | 2

SELECT max(COLUMNS(* EXCLUDE s)) FROM a
--> 4 | 2 | 20

SELECT min(COLUMNS('id|v')) + 1, max(COLUMNS('id|v')) FROM a
--> 2 | 6 | 4 | 20

SELECT COLUMNS(['v', 'id']) FROM a ORDER BY id
--> 1 | 10
--> 2 | 20
--> 3 | NULL
--> 4 | 5

SELECT COLUMNS(lambda c: c > 'i') FROM a ORDER BY id
--> 1 | 10 | x
--> 2 | 20 | y
--> 3 | NULL | NULL
--> 4 | 5 | B

SELECT COLUMNS('(i)(d)') AS '\2\1' FROM a ORDER BY ALL
--> 1
--> 2
--> 3
--> 4

SELECT coalesce(*COLUMNS(* EXCLUDE s)) AS c FROM a ORDER BY c
--> 1
--> 2
--> 3
--> 4

SELECT id FROM a WHERE COLUMNS(* EXCLUDE s) > 1 ORDER BY id
--> 4

SELECT id FROM a ORDER BY COLUMNS('[gi]') DESC
--> 4
--> 3
--> 2
--> 1

SELECT COLUMNS('zzz') FROM a
--> error 42703 Binder Error: No matching columns found that match regex "zzz"

SELECT COLUMNS(['nope']) FROM a
--> error 42703 Binder Error: Column "nope" was selected but was not found in the FROM clause

SELECT COLUMNS('i') + COLUMNS('g') FROM a
--> error 42601 Binder Error: Multiple different STAR/COLUMNS in the same expression are not supported

SELECT COLUMNS(c -> c LIKE 'i%') FROM a
--> error 42601 Binder Error: Deprecated lambda arrow (->) detected. Please transition to the new lambda syntax, i.e.., lambda x, i: x + i, before DuckDB's next release.

## Names of selected values
CREATE TABLE k(id INTEGER PRIMARY KEY, v INTEGER, s VARCHAR)

INSERT INTO k VALUES (1, 1, 'a'), (2, 2, 'b'), (3, 3, 'b')
--> count 3

SELECT v + 1 AS v2, v2 * 2 AS v4 FROM k WHERE v4 > 4 ORDER BY v4 DESC
--> 4 | 8
--> 3 | 6

SELECT upper(s) AS u, sum(v) AS t, t + 1 AS n FROM k GROUP BY u HAVING t > 1 ORDER BY n + 1
--> B | 5 | 6

SELECT sum(v) AS s FROM k HAVING s > 1
--> 6

SELECT x + 1 AS x FROM (VALUES (1), (2)) t(x) WHERE x > 1
--> 3

SELECT 1 AS q, (SELECT max(v) + q FROM k) AS m
--> 1 | 4

SELECT y + 1 AS z, 1 AS y
--> error 42703 Binder Error: Column "y" referenced that exists in the SELECT clause - but this column cannot be referenced before it is defined

SELECT nope AS nope FROM k
--> error 42703 Binder Error: Column "nope" referenced that exists in the SELECT clause - but this column cannot be referenced before it is defined

SELECT random() AS r, r + 1
--> error 0A000 Binder Error: Alias "r" referenced - but the expression has side effects. This is not yet supported.

SELECT count(*) AS n FROM k WHERE n > 1
--> error 42803 Binder Error: WHERE clause cannot contain aggregates!

SELECT id, row_number() OVER (ORDER BY id) AS rn FROM k WHERE rn = 1
--> error 42P20 Binder Error: WHERE clause cannot contain window functions!

SELECT * FROM (SELECT 1 AS x, 2 AS x, 3 AS X)
--> 1 | 2 | 3

SELECT x_1 FROM (SELECT 1 AS x, 2 AS x)
--> 2

WITH q(a, b, c) AS (SELECT 1, 2) SELECT b FROM q
--> 2

SELECT * FROM k t(a, b, c, d)
--> error 42811 Binder Error: table "k" has 3 columns available but 4 columns specified

SELECT a, b, s FROM k t(a, b) WHERE a = 1
--> 1 | 1 | a

SELECT k.id, main.k.v, memory.main.k.s FROM memory.main.k ORDER BY id LIMIT 1
--> 1 | 1 | a

SELECT * FROM nope.k
--> error 42P01 Catalog Error: Table with name "nope.k" does not exist because schema "nope" does not exist.

SELECT * FROM nope.main.k
--> error 42P01 Catalog Error: Table with name "nope.main.k" does not exist because schema "nope.main" does not exist.

SELECT nope.main.k.id FROM k
--> error 42P01 Binder Error: Referenced table "nope.main.k" not found!

SELECT a.id FROM k a, k a
--> error 42702 Binder Error: Ambiguous reference to table "a" (duplicate alias "a", explicitly alias one of the tables using "AS my_alias")

SELECT id FROM k a, k b
--> error 42702 Binder Error: Ambiguous reference to column name "id" (use: 'a.id' or 'b.id')

## GROUP BY ALL, ORDER BY ALL and QUALIFY
CREATE TABLE a(id INTEGER, g INTEGER, v INTEGER)

INSERT INTO a VALUES (1, 1, 10), (2, 1, 20), (3, 2, NULL), (4, 2, 5)
--> count 4

SELECT g, sum(v) FROM a GROUP BY ALL ORDER BY ALL
--> 1 | 30
--> 2 | 5

SELECT g + 1, count(*), 'x' FROM a GROUP BY ALL ORDER BY ALL DESC
--> 3 | 2 | x
--> 2 | 2 | x

SELECT g, v + count(*) FROM a GROUP BY ALL
--> error 42803 Binder Error: Cannot mix aggregates with non-aggregated columns!

SELECT 5 FROM a GROUP BY ALL
--> 5
--> 5
--> 5
--> 5

SELECT g, v, grouping(g, v), count(*) FROM a GROUP BY CUBE (g, v) ORDER BY ALL
--> 1 | 10 | 0 | 1
--> 1 | 20 | 0 | 1
--> 1 | NULL | 1 | 2
--> 2 | 5 | 0 | 1
--> 2 | NULL | 0 | 1
--> 2 | NULL | 1 | 2
--> NULL | 5 | 2 | 1
--> NULL | 10 | 2 | 1
--> NULL | 20 | 2 | 1
--> NULL | NULL | 2 | 1
--> NULL | NULL | 3 | 4

SELECT v FROM a ORDER BY ALL NULLS FIRST
--> NULL
--> 5
--> 10
--> 20

SELECT id FROM a ORDER BY ALL, id
--> error 42601 Parser Error: syntax error at or near ","

SELECT id, v FROM a QUALIFY row_number() OVER (PARTITION BY g ORDER BY v DESC) = 1 ORDER BY id
--> 2 | 20
--> 4 | 5

SELECT id, rank() OVER w AS r FROM a WINDOW w AS (ORDER BY v DESC) QUALIFY r <= 2 ORDER BY r
--> 2 | 1
--> 1 | 2

SELECT g, sum(v) AS s FROM a GROUP BY g QUALIFY row_number() OVER (ORDER BY s) = 1
--> 2 | 5

SELECT id FROM a QUALIFY id = 1
--> error 42P20 Binder Error: at least one window function must appear in the SELECT column or QUALIFY clause

SELECT g, sum(v) FROM a GROUP BY ALL QUALIFY row_number() OVER () = 1
--> error 0A000 Binder Error: Combining QUALIFY with GROUP BY ALL is not supported yet

SELECT DISTINCT ON (g) g, id FROM a ORDER BY g, v DESC
--> 1 | 2
--> 2 | 4

SELECT DISTINCT ON (g) id FROM a ORDER BY id DESC
--> 4
--> 2

SELECT DISTINCT g FROM a ORDER BY g DESC
--> 2
--> 1

## Joins
CREATE TABLE t(id INTEGER, ts INTEGER, k VARCHAR)

INSERT INTO t VALUES (1, 5, 'a'), (2, 10, 'a'), (3, 1, 'a'), (4, 7, 'b'), (5, 7, 'c')
--> count 5

CREATE TABLE p(ts INTEGER, k VARCHAR, price INTEGER)

INSERT INTO p VALUES (2, 'a', 100), (5, 'a', 110), (8, 'a', 120), (6, 'b', 200), (1, 'd', 300)
--> count 5

SELECT id FROM t SEMI JOIN p USING (k) ORDER BY id
--> 1
--> 2
--> 3
--> 4

SELECT id FROM t ANTI JOIN p ON t.k = p.k ORDER BY id
--> 5

SELECT p.price FROM t SEMI JOIN p ON t.k = p.k
--> error 42P01 Binder Error: Referenced table "p" not found!

SELECT id, price FROM t ASOF JOIN p ON t.k = p.k AND t.ts >= p.ts ORDER BY id
--> 1 | 110
--> 2 | 120
--> 4 | 200

SELECT id, price FROM t ASOF LEFT JOIN p ON t.k = p.k AND t.ts > p.ts ORDER BY id
--> 1 | 100
--> 2 | 120
--> 3 | NULL
--> 4 | 200
--> 5 | NULL

SELECT id, price FROM t ASOF LEFT JOIN p ON t.k = p.k AND t.ts <= p.ts ORDER BY id
--> 1 | 110
--> 2 | NULL
--> 3 | 100
--> 4 | NULL
--> 5 | NULL

SELECT id, price FROM t ASOF RIGHT JOIN p ON t.k = p.k AND t.ts >= p.ts ORDER BY id, price
--> 1 | 110
--> 2 | 120
--> 4 | 200
--> NULL | 100
--> NULL | 300

SELECT id, price FROM t ASOF LEFT JOIN p USING (k, ts) WHERE id < 4 ORDER BY id
--> 1 | 110
--> 2 | 120
--> 3 | NULL

SELECT * FROM t ASOF JOIN p ON t.k = p.k
--> error 42601 Binder Error: Missing ASOF JOIN inequality

SELECT * FROM t ASOF JOIN p ON t.ts > p.ts AND t.id < p.price
--> error 42601 Binder Error: Multiple ASOF JOIN inequalities

SELECT * FROM (VALUES (1), (2), (3)) a(x) POSITIONAL JOIN (VALUES ('p'), ('q')) b(y)
--> 1 | p
--> 2 | q
--> 3 | NULL

SELECT * FROM t JOIN p USING (nope)
--> error 42703 Binder Error: Column "nope" does not exist on left side of join!

SELECT * FROM t JOIN p
--> error 42601 Parser Error: syntax error at or near "p"

SELECT x, y FROM (VALUES (1), (2)) a(x), (SELECT x * 2 AS y) ORDER BY x
--> 1 | 2
--> 2 | 4

## Sets, limits and samples
SELECT * FROM (SELECT 1 AS x, 2 AS y UNION ALL BY NAME SELECT 3 AS y, 4.5 AS z) ORDER BY ALL
--> 1 | 2 | NULL
--> NULL | 3 | 4.5

SELECT 1 AS x, 2 AS x UNION BY NAME SELECT 3 AS x
--> error 42701 Binder Error: UNION (ALL) BY NAME operation doesn't support duplicate names in the SELECT list - the name "x" occurs multiple times

SELECT 1 AS x EXCEPT BY NAME SELECT 1 AS x
--> error 42601 Parser Error: Invalid combination of EXCEPT and BY NAME

CREATE TABLE n(i INTEGER)

INSERT INTO n VALUES (1), (2), (3), (4), (5)
--> count 5

SELECT i FROM n ORDER BY i LIMIT 50%
--> 1
--> 2

SELECT i FROM n ORDER BY i LIMIT 40 PERCENT OFFSET 1
--> 2
--> 3

SELECT i FROM n ORDER BY i LIMIT (SELECT 2)
--> 1
--> 2

SELECT i FROM n ORDER BY i OFFSET 3 LIMIT 1
--> 4

SELECT i FROM n LIMIT 120%
--> error 2201W Out of Range Error: Limit percent out of range, should be between 0% and 100%

SELECT i FROM n ORDER BY i LIMIT 5 % 3
--> 1
--> 2

SELECT count(*) FROM (SELECT * FROM n USING SAMPLE 2)
--> 2

SELECT count(*) FROM (SELECT * FROM n USING SAMPLE reservoir(3 ROWS) REPEATABLE (5))
--> 3

SELECT count(*) FROM n TABLESAMPLE 100%
--> 5

SELECT count(*) FROM n USING SAMPLE 2 ROWS
--> 2

SELECT * FROM n TABLESAMPLE BERNOULLI (100)
--> error 42601 Parser Error: Sample method Bernoulli cannot be used with a discrete sample count, either switch to reservoir sampling or use a sample_size

## PIVOT
CREATE TABLE p(city VARCHAR, yr INTEGER, n INTEGER)

INSERT INTO p VALUES ('A', 2000, 1), ('A', 2010, 2), ('B', 2000, 3), ('B', 2010, 4), ('B', 2010, 5)
--> count 5

PIVOT p ON yr USING sum(n) ORDER BY city
--> A | 1 | 2
--> B | 3 | 9

PIVOT p ON yr USING sum(n) GROUP BY city ORDER BY city
--> A | 1 | 2
--> B | 3 | 9

PIVOT p ON yr IN (2000, 2020) USING sum(n) AS total, count(*) GROUP BY city ORDER BY city
--> A | 1 | 1 | NULL | 0
--> B | 3 | 1 | NULL | 0

PIVOT p ON yr, city USING sum(n)
--> 1 | 3 | 2 | 9

PIVOT p ON (city, yr) USING sum(n)
--> 1 | 2 | 3 | 9

PIVOT p ON yr GROUP BY city ORDER BY city
--> A | 1 | 1
--> B | 1 | 2

SELECT * FROM p PIVOT (sum(n) FOR yr IN (2000 AS early, 2010 AS late) GROUP BY city) AS z ORDER BY city
--> A | 1 | 2
--> B | 3 | 9

SELECT * FROM (PIVOT p ON city USING max(n) GROUP BY yr) ORDER BY yr
--> 2000 | 1 | 3
--> 2010 | 2 | 5

CREATE TABLE made AS PIVOT p ON yr USING sum(n) GROUP BY city

SELECT "2010" FROM made ORDER BY city
--> 2
--> 9

INSERT INTO p VALUES ('A', 1990, 7)
--> count 1

PIVOT p ON yr USING sum(n) GROUP BY city ORDER BY city
--> A | 7 | 1 | 2
--> B | NULL | 3 | 9

CREATE VIEW v1 AS PIVOT p ON yr USING sum(n)
--> error 0A000 Parser Error: PIVOT statements with pivot elements extracted from the data cannot be used in views.

PIVOT p ON yr USING n
--> error 42803 Binder Error: Columns can only be referenced within the aggregate of a PIVOT expression

PIVOT p ON (city, yr) IN (('A', 2000)) USING sum(n)
--> error 42601 Binder Error: PIVOT IN list - inconsistent amount of rows - expected 1 but got 2

## UNPIVOT
CREATE TABLE w(id INTEGER, jan INTEGER, feb INTEGER, note VARCHAR)

INSERT INTO w VALUES (1, 10, 20, 'x'), (2, NULL, 5, 'y')
--> count 2

UNPIVOT w ON jan, feb INTO NAME m VALUE v ORDER BY ALL
--> 1 | x | feb | 20
--> 1 | x | jan | 10
--> 2 | y | feb | 5

UNPIVOT w ON jan AS January, feb ORDER BY ALL
--> 1 | x | January | 10
--> 1 | x | feb | 20
--> 2 | y | feb | 5

UNPIVOT (SELECT * EXCLUDE note FROM w) ON COLUMNS(* EXCLUDE id) ORDER BY ALL
--> 1 | feb | 20
--> 1 | jan | 10
--> 2 | feb | 5

SELECT * FROM w UNPIVOT INCLUDE NULLS (v FOR m IN (jan, feb)) ORDER BY ALL
--> 1 | x | feb | 20
--> 1 | x | jan | 10
--> 2 | y | feb | 5
--> 2 | y | jan | NULL

SELECT * FROM w UNPIVOT (v FOR m IN (jan, feb)) AS z(a, b) ORDER BY ALL
--> 1 | x | feb | 20
--> 1 | x | jan | 10
--> 2 | y | feb | 5

UNPIVOT w ON (jan, feb) INTO NAME m VALUE a, b
--> 1 | x | jan_feb | 10 | 20

UNPIVOT w ON jan, note
--> error 42804 Binder Error: Cannot unpivot columns of types INTEGER and VARCHAR - an explicit cast is required

UNPIVOT w ON nope
--> error 42703 Binder Error: Column "nope" referenced in UNPIVOT but no matching entry was found in the table

UNPIVOT w ON jan INTO NAME m VALUE a, b
--> error 42601 Binder Error: UNPIVOT name count mismatch - got 2 names but 1 expressions

