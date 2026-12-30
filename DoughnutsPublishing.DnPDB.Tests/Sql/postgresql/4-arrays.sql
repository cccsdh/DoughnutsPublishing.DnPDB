## Arrays
SELECT ARRAY[1, 2, 3], '{4,5,NULL}'::int[], ARRAY['a', 'b c', NULL], ARRAY[1, 2.5], ARRAY[]::text[], ARRAY[1, 2]::text[]
--> {1,2,3} | {4,5,NULL} | {a,b c,NULL} | {1,2.5} | {} | {1,2}

SELECT ARRAY[1,2,3]::text, ARRAY['a', 'b c', NULL, 'null', '', 'x"y', 'c\d', 'e,f', '{g}']::text, ARRAY[true, false]::text, '{}'::int[]::text, ARRAY[DATE '2024-01-02']::text, ARRAY[TIMESTAMP '2024-01-02 03:04']::text, ARRAY[1.50, 2]::text
--> {1,2,3} | {a,"b c",NULL,"null","","x\"y","c\\d","e,f","{g}"} | {t,f} | {} | {2024-01-02} | {"2024-01-02 03:04:00"} | {1.50,2}

SELECT '{"a b", c , "d\"e", NULL, "NULL", f g}'::text[]
--> {a b,c,d"e,NULL,NULL,f g}

SELECT '{1,2'::int[]
--> error 22P02

SELECT '{1,x}'::int[]
--> error 22P02

SELECT '1,2'::int[]
--> error 22P02

SELECT ARRAY[]
--> error 42P18

SELECT ARRAY[1, 'x']
--> error 22P02

SELECT ARRAY[1, true]
--> error 42804

SELECT (ARRAY[10, 20, 30])[2], (ARRAY[10, 20, 30])[5], (ARRAY[10, 20, 30])[0], (ARRAY[10, 20, 30, 40])[2:3], (ARRAY[10, 20, 30])[2:], (ARRAY[10, 20, 30])[:2], (ARRAY[10, 20, 30])[3:2]
--> 20 | NULL | NULL | {20,30} | {20,30} | {10,20} | {}

SELECT ARRAY[1, 2] || ARRAY[3], ARRAY[1, 2] || 3, 0 || ARRAY[1, 2], ARRAY[1, 2] || '{3,4}', ARRAY[1] || NULL::int[], ARRAY['a'] || 'b'::text
--> {1,2,3} | {1,2,3} | {0,1,2} | {1,2,3,4} | {1} | {a,b}

SELECT ARRAY[1, 2] = ARRAY[1, 2], ARRAY[1, 2] < ARRAY[1, 3], ARRAY[1, 2] < ARRAY[1, 2, 0], ARRAY[1, NULL] = ARRAY[1, NULL], ARRAY[2] > ARRAY[1, 5], ARRAY[1, 2] <> '{1,2}'
--> TRUE | TRUE | TRUE | TRUE | TRUE | FALSE

SELECT ARRAY[1, 2, 3] @> ARRAY[2], ARRAY[2] <@ ARRAY[1, 2], ARRAY[1, 2] && ARRAY[2, 3], ARRAY[1] && ARRAY[2], ARRAY[1, 2] @> ARRAY[]::int[], ARRAY[1, NULL] @> ARRAY[NULL]::int[]
--> TRUE | TRUE | TRUE | FALSE | TRUE | FALSE

SELECT 2 = ANY(ARRAY[1, 2]), 3 = ANY(ARRAY[1, 2]), 3 = ANY(ARRAY[1, NULL]), 3 <> ALL(ARRAY[1, 2]), 5 > ALL('{1,2}'), 1 = ANY('{}'::int[]), 1 = ALL('{}'::int[]), 'a' = ANY('{a,b}'), 'abc' LIKE ANY(ARRAY['x%', 'a%'])
--> TRUE | FALSE | NULL | TRUE | TRUE | FALSE | TRUE | TRUE | TRUE

SELECT 1 = ANY(NULL::int[])
--> NULL

SELECT array_length(ARRAY[1, 2, 3], 1), array_length('{}'::int[], 1), array_length(ARRAY[1], 2), cardinality(ARRAY[1, 2]), cardinality('{}'::int[]), array_upper(ARRAY[1, 2], 1), array_lower(ARRAY[1, 2], 1), array_ndims(ARRAY[1, 2])
--> 3 | NULL | NULL | 2 | 0 | 2 | 1 | 1

SELECT array_append(ARRAY[1], 2), array_prepend(0, ARRAY[1]), array_cat(ARRAY[1], ARRAY[2, 3]), array_remove(ARRAY[1, 2, 1], 1), array_replace(ARRAY[1, 2, 1], 1, 9), array_position(ARRAY['a', 'b', 'a'], 'b'), array_position(ARRAY[1], 5), array_positions(ARRAY[1, 2, 1], 1), array_append(NULL, 1)
--> {1,2} | {0,1} | {1,2,3} | {2} | {9,2,9} | 2 | NULL | {1,3} | {1}

SELECT array_to_string(ARRAY[1, NULL, 3], ','), array_to_string(ARRAY[1, NULL, 3], ',', '*'), string_to_array('a,b,,c', ','), string_to_array('a,b,,c', ',', ''), string_to_array('abc', NULL), string_to_array('', ','), array_fill(7, ARRAY[3])
--> 1,3 | 1,*,3 | {a,b,,c} | {a,b,NULL,c} | {a,b,c} | {} | {7,7,7}

SELECT array_reverse(ARRAY[1, 2, 3]), array_sort(ARRAY[3, 1, 2]), trim_array(ARRAY[1, 2, 3], 1)
--> {3,2,1} | {1,2,3} | {1,2}

SELECT * FROM unnest(ARRAY[1, 2, NULL]) AS x
--> 1
--> 2
--> NULL

SELECT * FROM unnest(ARRAY[1, 2], ARRAY['a', 'b', 'c']) AS x(n, s)
--> 1 | a
--> 2 | b
--> NULL | c

SELECT unnest(ARRAY[3, 4]) AS n, 'x'
--> 3 | x
--> 4 | x

SELECT n, i FROM unnest(ARRAY['a', 'b']) WITH ORDINALITY AS u(n, i)
--> a | 1
--> b | 2

CREATE TABLE t(id INTEGER PRIMARY KEY, tags TEXT[] NOT NULL DEFAULT '{}', nums INTEGER[], m NUMERIC(5,1) ARRAY, v VARCHAR(3)[4])

INSERT INTO t VALUES (1, ARRAY['x', 'y'], '{1,2,3}', '{1.25,2}', '{abc}'), (2, DEFAULT, NULL, NULL, NULL), (3, '{y,z}', ARRAY[5], NULL, NULL)

SELECT * FROM t ORDER BY id
--> 1 | {x,y} | {1,2,3} | {1.3,2.0} | {abc}
--> 2 | {} | NULL | NULL | NULL
--> 3 | {y,z} | {5} | NULL | NULL

INSERT INTO t(id, v) VALUES (4, '{abcd}')
--> error 22001

INSERT INTO t(id, nums) VALUES (4, ARRAY['a'])
--> error 42804

INSERT INTO t(id, nums) VALUES (4, 5)
--> error 42804

INSERT INTO t(id, nums) VALUES (4, ARRAY[1.6, 2])

SELECT nums FROM t WHERE id = 4
--> {2,2}

SELECT id FROM t WHERE 'y' = ANY(tags) ORDER BY id
--> 1
--> 3

SELECT id FROM t WHERE tags @> ARRAY['x'] ORDER BY id
--> 1

SELECT id FROM t WHERE tags && '{z,q}' ORDER BY id
--> 3

SELECT id FROM t WHERE tags = '{}' ORDER BY id
--> 2
--> 4

SELECT id, tag FROM t, unnest(tags) AS tag ORDER BY id, tag
--> 1 | x
--> 1 | y
--> 3 | y
--> 3 | z

SELECT id, tag FROM t CROSS JOIN LATERAL unnest(t.tags) AS u(tag) WHERE id = 1 ORDER BY tag
--> 1 | x
--> 1 | y

UPDATE t SET tags = array_append(tags, 'new'), nums[2] = 99 WHERE id = 1
--> count 1

SELECT tags, nums FROM t WHERE id = 1
--> {x,y,new} | {1,99,3}

SELECT array_agg(id ORDER BY id DESC), array_agg(nums[1] ORDER BY id) FROM t
--> {4,3,2,1} | {1,NULL,5,2}

SELECT array_agg(id) FROM t WHERE id > 100
--> NULL

SELECT ARRAY(SELECT id FROM t ORDER BY id), ARRAY(SELECT id FROM t WHERE id > 100)
--> {1,2,3,4} | {}

SELECT tags[1], count(*) FROM t GROUP BY tags[1] ORDER BY 1
--> x | 1
--> y | 1
--> NULL | 2

SELECT id FROM t WHERE id = ANY(ARRAY[1, 3]) ORDER BY id
--> 1
--> 3

SELECT id FROM t WHERE id = ANY('{2,3}') ORDER BY id
--> 2
--> 3

SELECT id FROM t ORDER BY tags, id
--> 2
--> 4
--> 1
--> 3

SELECT DISTINCT tags FROM t ORDER BY tags
--> {}
--> {x,y,new}
--> {y,z}

SELECT pg_typeof(ARRAY[1, 2])::text, pg_typeof(ARRAY['a'])::text, pg_typeof('{1}'::bigint[])::text
--> integer[] | text[] | bigint[]

SELECT s FROM generate_subscripts(ARRAY['a', 'b'], 1) AS s
--> 1
--> 2

SELECT ARRAY[1, 2, 3][2]
--> error 42601

SELECT 'a' || ARRAY['b'], ARRAY[1.5]::int[], ARRAY['1', '2']::int[]
--> error 22P02
