## Limits and distinct
CREATE TABLE t (id integer, g text, n integer)

INSERT INTO t VALUES (1, 'a', 5), (2, 'a', 3), (3, 'b', 9), (4, 'b', 9), (5, 'c', NULL)

SELECT id FROM t ORDER BY id LIMIT 2
--> 1
--> 2

SELECT id FROM t ORDER BY id LIMIT 2 OFFSET 1
--> 2
--> 3

SELECT id FROM t ORDER BY id OFFSET 3
--> 4
--> 5

SELECT id FROM t ORDER BY id OFFSET 1 LIMIT 1
--> 2

SELECT id FROM t ORDER BY id LIMIT ALL OFFSET 4
--> 5

SELECT id FROM t ORDER BY id LIMIT NULL
--> 1
--> 2
--> 3
--> 4
--> 5

SELECT id FROM t ORDER BY id LIMIT 0
--> none

SELECT id FROM t ORDER BY id LIMIT -1
--> error 2201W

SELECT id FROM t ORDER BY id OFFSET -1
--> error 2201X

SELECT id FROM t ORDER BY id LIMIT '2'
--> 1
--> 2

SELECT id FROM t ORDER BY id LIMIT 1 + 1
--> 1
--> 2

SELECT id FROM t ORDER BY id LIMIT 1.5
--> 1
--> 2

SELECT id FROM t ORDER BY id FETCH FIRST ROW ONLY
--> 1

SELECT id, n FROM t ORDER BY n DESC NULLS LAST FETCH FIRST 1 ROW WITH TIES
--> 3 | 9
--> 4 | 9

SELECT DISTINCT ON (g) g, id FROM t ORDER BY g, id DESC
--> a | 2
--> b | 4
--> c | 5

SELECT DISTINCT ON (g) g, n FROM t ORDER BY g, n LIMIT 2
--> a | 3
--> b | 9

SELECT DISTINCT ON (g) g, id FROM t ORDER BY id
--> error 42P10

SELECT DISTINCT ON (1) g FROM t ORDER BY 1
--> a
--> b
--> c

SELECT DISTINCT g, n FROM t ORDER BY 1, 2
--> a | 3
--> a | 5
--> b | 9
--> c | NULL

SELECT DISTINCT g FROM t ORDER BY n
--> error 42P10

SELECT id FROM t ORDER BY id FOR UPDATE SKIP LOCKED LIMIT 1
--> 1

SELECT id FROM t WHERE id = 1 FOR UPDATE OF t NOWAIT
--> 1

SELECT id FROM t WHERE id < 3 ORDER BY 1 FOR SHARE
--> 1
--> 2

## Grouping
CREATE TABLE t (id integer PRIMARY KEY, g text, n integer)

INSERT INTO t VALUES (1, 'a', 5), (2, 'a', 3), (3, 'b', 9), (4, 'b', 9), (5, 'c', NULL)

SELECT g, sum(n), avg(n), count(*), count(n) FROM t GROUP BY 1 ORDER BY 1
--> a | 8 | 4.0000000000000000 | 2 | 2
--> b | 18 | 9.0000000000000000 | 2 | 2
--> c | NULL | NULL | 1 | 0

SELECT upper(g) AS big, max(n) FROM t GROUP BY big ORDER BY big
--> A | 5
--> B | 9
--> C | NULL

SELECT n AS g, count(*) FROM t GROUP BY g ORDER BY 2, 1
--> error 42803

SELECT id, g FROM t GROUP BY id ORDER BY id LIMIT 1
--> 1 | a

SELECT g, n FROM t GROUP BY g
--> error 42803

SELECT g, count(*) FILTER (WHERE n > 4) FROM t GROUP BY g HAVING count(*) > 1 ORDER BY g
--> a | 1
--> b | 2

SELECT g, sum(n) AS total FROM t GROUP BY g HAVING total > 1
--> error 42703

SELECT g, sum(n) FROM t GROUP BY ROLLUP (g) ORDER BY g
--> a | 8
--> b | 18
--> c | NULL
--> NULL | 26

SELECT g, n, grouping(g, n), count(*) FROM t GROUP BY GROUPING SETS ((g), (n), ()) ORDER BY 1, 2, 3
--> a | NULL | 1 | 2
--> b | NULL | 1 | 2
--> c | NULL | 1 | 1
--> NULL | 3 | 2 | 1
--> NULL | 5 | 2 | 1
--> NULL | 9 | 2 | 2
--> NULL | NULL | 2 | 1
--> NULL | NULL | 3 | 5

SELECT string_agg(g, ',' ORDER BY id DESC), string_agg(DISTINCT g, '-'), string_agg(n::text, ',' ORDER BY id) FROM t
--> c,b,b,a,a | a-b-c | 5,3,9,9

SELECT array_agg(n ORDER BY n), array_agg(id ORDER BY id) FILTER (WHERE n = 9) FROM t
--> {3,5,9,9,NULL} | {3,4}

SELECT bool_and(n > 1), bool_or(n > 5), every(n IS NULL), bit_and(n), bit_or(n), bit_xor(n) FROM t
--> TRUE | TRUE | FALSE | 1 | 15 | 6

SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY n), percentile_disc(0.5) WITHIN GROUP (ORDER BY n), mode() WITHIN GROUP (ORDER BY n), percentile_cont(ARRAY[0, 0.25, 1]) WITHIN GROUP (ORDER BY n) FROM t
--> 7 | 5 | 9 | {3,4.5,9}

SELECT sum(n), max(n), count(*), string_agg(g, ','), array_agg(n), bool_and(true) FROM t WHERE false
--> NULL | NULL | 0 | NULL | NULL | NULL

SELECT stddev(n), variance(n), stddev_pop(n), var_pop(n), corr(n, id), covar_pop(n, id) FROM t
--> 3.0000000000000000 | 9.0000000000000000 | 2.5980762113533159 | 6.7500000000000000 | 0.7745966692414834 | 2.25

SELECT stddev(n::float8), var_pop(n::float8), sum(n::real), avg(n::real), sum(n::float8) FROM t
--> 3 | 6.75 | 26 | 6.5 | 26

SELECT 5 GROUP BY 7
--> error 42P10

## Windows
CREATE TABLE t (id integer, g text, n integer)

INSERT INTO t VALUES (1, 'a', 5), (2, 'a', 3), (3, 'b', 9), (4, 'b', 9), (5, 'c', NULL)

SELECT id, row_number() OVER (ORDER BY n), rank() OVER (ORDER BY n), dense_rank() OVER (ORDER BY n DESC), ntile(2) OVER (ORDER BY id) FROM t ORDER BY id
--> 1 | 2 | 2 | 3 | 1
--> 2 | 1 | 1 | 4 | 1
--> 3 | 3 | 3 | 2 | 1
--> 4 | 4 | 3 | 2 | 2
--> 5 | 5 | 5 | 1 | 2

SELECT id, sum(n) OVER (PARTITION BY g ORDER BY id), avg(n) OVER w, count(*) OVER w FROM t WINDOW w AS (PARTITION BY g) ORDER BY id
--> 1 | 5 | 4.0000000000000000 | 2
--> 2 | 8 | 4.0000000000000000 | 2
--> 3 | 9 | 9.0000000000000000 | 2
--> 4 | 18 | 9.0000000000000000 | 2
--> 5 | NULL | NULL | 1

SELECT id, lag(n) OVER (ORDER BY id), lead(n, 1, 0) OVER (ORDER BY id), first_value(id) OVER (PARTITION BY g ORDER BY id), last_value(id) OVER (PARTITION BY g ORDER BY id ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING), nth_value(id, 2) OVER (ORDER BY id) FROM t ORDER BY id
--> 1 | NULL | 3 | 1 | 2 | NULL
--> 2 | 5 | 9 | 1 | 2 | 2
--> 3 | 3 | 9 | 3 | 4 | 2
--> 4 | 9 | NULL | 3 | 4 | 2
--> 5 | 9 | 0 | 5 | 5 | 2

SELECT id, sum(id) OVER (ORDER BY id ROWS 1 PRECEDING), sum(id) OVER (ORDER BY id RANGE BETWEEN 1 PRECEDING AND 1 FOLLOWING), array_agg(id) OVER (ORDER BY id), string_agg(g, '') OVER (ORDER BY id) FROM t ORDER BY id
--> 1 | 1 | 3 | {1} | a
--> 2 | 3 | 6 | {1,2} | aa
--> 3 | 5 | 9 | {1,2,3} | aab
--> 4 | 7 | 12 | {1,2,3,4} | aabb
--> 5 | 9 | 9 | {1,2,3,4,5} | aabbc

SELECT id, percent_rank() OVER (ORDER BY id), cume_dist() OVER (ORDER BY id) FROM t ORDER BY id
--> 1 | 0 | 0.2
--> 2 | 0.25 | 0.4
--> 3 | 0.5 | 0.6
--> 4 | 0.75 | 0.8
--> 5 | 1 | 1

## Functions as tables
SELECT * FROM generate_series(1, 3)
--> 1
--> 2
--> 3

SELECT * FROM generate_series(1, 10, 4) AS g
--> 1
--> 5
--> 9

SELECT g, n FROM generate_series(3, 1, -1) WITH ORDINALITY AS x(g, n)
--> 3 | 1
--> 2 | 2
--> 1 | 3

SELECT * FROM generate_series(1.5, 3) x(v)
--> 1.5
--> 2.5

SELECT d::date FROM generate_series('2024-01-30', '2024-02-02'::date, '1 day') d
--> 2024-01-30
--> 2024-01-31
--> 2024-02-01
--> 2024-02-02

SELECT * FROM generate_series('2024-01-31'::timestamp, '2024-05-01', '1 month') d
--> 2024-01-31 00:00:00
--> 2024-02-29 00:00:00
--> 2024-03-29 00:00:00
--> 2024-04-29 00:00:00

SELECT * FROM generate_series(1, 0)
--> none

SELECT * FROM generate_series(1, 3, 0)
--> error 22023

SELECT generate_series(1, 3), generate_series(1, 2)
--> 1 | 1
--> 2 | 2
--> 3 | NULL

SELECT id, unnest(a) FROM (VALUES (1, ARRAY['x', 'y']), (2, ARRAY[]::text[]), (3, ARRAY['z'])) v(id, a)
--> 1 | x
--> 1 | y
--> 3 | z

SELECT * FROM unnest(ARRAY[1, 2], ARRAY['a', 'b', 'c']) AS t(a, b)
--> 1 | a
--> 2 | b
--> NULL | c

SELECT v.id, e FROM (VALUES (1, ARRAY['x', 'y']), (2, NULL)) v(id, a), unnest(v.a) e
--> 1 | x
--> 1 | y

SELECT v.id, e.x, e.ordinality FROM (VALUES (1, ARRAY['x', 'y']), (2, NULL)) v(id, a) LEFT JOIN LATERAL unnest(v.a) WITH ORDINALITY e(x) ON true ORDER BY 1, 3
--> 1 | x | 1
--> 1 | y | 2
--> 2 | NULL | NULL

SELECT count(*) FROM generate_series(1, 5) a JOIN generate_series(3, 8) b ON a = b
--> 3

SELECT * FROM lower('ABC')
--> abc

SELECT * FROM lower('ABC') AS x(y)
--> abc

SELECT unnest(ARRAY[3, 1, 2]) AS n ORDER BY n DESC LIMIT 2
--> 3
--> 2

SELECT unnest(ARRAY[1, 2]) + 10
--> 11
--> 12

SELECT * FROM (SELECT id, unnest(ARRAY[1, 2]) AS u FROM generate_series(1, 2) id) q WHERE u = 2
--> 1 | 2
--> 2 | 2

SELECT 1 WHERE generate_series(1, 2) = 1
--> error 0A000

SELECT string_to_table('a,b', ','), regexp_split_to_table('1  2 3', '\s+')
--> a | 1
--> b | 2
--> NULL | 3

SELECT i, ARRAY[7, 8, 9]::int[] FROM generate_subscripts(ARRAY[7, 8], 1) i
--> 1 | {7,8,9}
--> 2 | {7,8,9}

SELECT * FROM nothing(1)
--> error 42883

## Names of columns, and rows
CREATE TABLE t (id integer, "Name" text)

INSERT INTO t VALUES (1, 'x')

SELECT * FROM (SELECT 1, 'a'::text, now() IS NULL, count(*), max(2)) q WHERE "?column?" = 1
--> error 42702

SELECT text FROM (SELECT 5::text) q
--> 5

SELECT "case" FROM (SELECT CASE WHEN true THEN 1 END) q
--> 1

SELECT coalesce FROM (SELECT coalesce(NULL, 3)) q
--> 3

SELECT column1, column2 FROM (VALUES (1, 'a'), (2, 'b')) q
--> 1 | a
--> 2 | b

SELECT name FROM t
--> error 42703

SELECT "Name", T.ID FROM T
--> x | 1

SELECT (t).id, (t).* FROM t
--> 1 | 1 | x

SELECT row_to_json(t) FROM t
--> {"id":1,"Name":"x"}

SELECT json_agg(q) FROM (SELECT 1 AS a, 'x' AS b UNION ALL SELECT 2, NULL ORDER BY a) q
--> [{"a":1,"b":"x"}, 
-->  {"a":2,"b":null}]

SELECT to_jsonb(t) ->> 'Name' FROM t
--> x

SELECT count(t), count(t.*) FROM t
--> 1 | 1

SELECT EXISTS (SELECT FROM t), EXISTS (SELECT FROM t WHERE id = 2)
--> TRUE | FALSE

## Set operations and subqueries
SELECT 1 UNION SELECT 2 UNION ALL SELECT 2 ORDER BY 1
--> 1
--> 2
--> 2

SELECT '1' UNION SELECT 2
--> 1
--> 2

SELECT 'a' UNION SELECT 2
--> error 22P02

SELECT NULL UNION SELECT 1 ORDER BY 1
--> 1
--> NULL

SELECT 1 UNION SELECT 2.5 ORDER BY 1
--> 1
--> 2.5

(SELECT 1 ORDER BY 1 LIMIT 1) UNION ALL (SELECT 2) ORDER BY 1 DESC
--> 2
--> 1

SELECT * FROM (VALUES (1, 'a'), (2, 'b')) v(x, y) WHERE (x, y) IN ((1, 'a'), (3, 'c'))
--> 1 | a

SELECT (SELECT 1 WHERE false), 3 IN (1, 2, NULL), 1 = ANY (SELECT 1), 5 > ALL (SELECT generate_series(1, 4))
--> NULL | NULL | TRUE | TRUE

SELECT (SELECT generate_series(1, 2))
--> error 21000

WITH RECURSIVE r(n) AS (VALUES (1) UNION ALL SELECT n + 1 FROM r WHERE n < 4) SELECT n FROM r
--> 1
--> 2
--> 3
--> 4

WITH RECURSIVE r(n, path) AS (SELECT 1, ARRAY[1] UNION ALL SELECT n + 1, path || (n + 1) FROM r WHERE n < 3) SELECT * FROM r
--> 1 | {1}
--> 2 | {1,2}
--> 3 | {1,2,3}

WITH RECURSIVE r(s) AS (SELECT 'a'::text UNION ALL SELECT s || 'b' FROM r WHERE length(s) < 3) SELECT * FROM r
--> a
--> ab
--> abb

SELECT a.x, b.y FROM (SELECT 1 AS x) a CROSS JOIN LATERAL (SELECT a.x + 1 AS y) b
--> 1 | 2

SELECT * FROM (SELECT 1 AS id, 2 AS a) x JOIN (SELECT 1 AS id, 3 AS b) y USING (id)
--> 1 | 2 | 3

SELECT * FROM (SELECT 1 AS id, 2 AS a) x NATURAL FULL JOIN (SELECT 5 AS id, 3 AS b) y ORDER BY id
--> 1 | 2 | NULL
--> 5 | NULL | 3

SELECT 1 WHERE NULL
--> none

SELECT 1 WHERE 'true'
--> 1

SELECT ROW(1, 2) = ROW(1, 2), (1, 2) < (1, 3), ROW(1, NULL) IS NULL, ROW(NULL, NULL) IS NULL, (1, 2) IS DISTINCT FROM (1, 3)
--> TRUE | TRUE | FALSE | TRUE | TRUE
