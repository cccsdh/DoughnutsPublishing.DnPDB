## Reading JSON
SELECT '{"a": 1, "b": [1, 2, {"c": "x"}]}'::json, '{"b": 1, "a": 2, "b": 3}'::jsonb, '{"b": 1, "a":  2}'::json
--> {"a": 1, "b": [1, 2, {"c": "x"}]} | {"a": 2, "b": 3} | {"b": 1, "a":  2}

SELECT '{"a": {"b": "x"}}'::jsonb -> 'a', '{"a": {"b": "x"}}'::jsonb -> 'a' ->> 'b', '[1, 2, 3]'::json -> 1, '[1, 2, 3]'::jsonb ->> -1, '{"a": null}'::jsonb -> 'a', '{"a": null}'::jsonb ->> 'a', '{"a": 1}'::jsonb -> 'z', '[1]'::jsonb -> 'a'
--> {"b": "x"} | x | 2 | 3 | null | NULL | NULL | NULL

SELECT '{"a": {"b": [10, 20]}}'::jsonb #> '{a,b,1}', '{"a": {"b": [10, 20]}}'::json #>> '{a,b,0}', '{"a": {"b": [10, 20]}}'::jsonb #> ARRAY['a', 'c'], jsonb_extract_path('{"a": {"b": 1}}', 'a', 'b'), json_extract_path_text('{"a": {"b": "q"}}', 'a', 'b')
--> 20 | 10 | NULL | 1 | q

SELECT ('{"a": 5}'::jsonb ->> 'a')::int + 1, ('{"a": 5}'::jsonb -> 'a')::int, ('{"a": [1, 2]}'::jsonb)['a'][1]
--> 6 | 5 | 2

SELECT '{bad'::json
--> error 22P02

SELECT '{"a": 1}'::jsonb @> '{"a": 1}', '{"a": 1, "b": 2}'::jsonb @> '{"a": 1}', '{"a": [1, 2, 3]}'::jsonb @> '{"a": [2]}', '[1, 2]'::jsonb <@ '[1, 2, 3]', '["a", "b"]'::jsonb ? 'a', '{"a": 1}'::jsonb ? 'b', '{"a": 1}'::jsonb ?| ARRAY['a', 'z'], '{"a": 1}'::jsonb ?& ARRAY['a', 'z']
--> TRUE | TRUE | TRUE | TRUE | TRUE | FALSE | TRUE | FALSE

SELECT '{"a": 1, "b": 2}'::jsonb = '{"b": 2, "a": 1}', '{"a": 1}'::jsonb < '{"a": 2}', '{"a": 1.0}'::jsonb, '{"a": 1e2}'::jsonb, '"\u00e9"'::jsonb, '" \" "'::json
--> TRUE | TRUE | {"a": 1.0} | {"a": 100} | "é" | " \" "

SELECT '{"a": 1}'::json = '{"a": 1}'
--> error 42883

SELECT json_typeof('[1]'), jsonb_typeof('null'), jsonb_typeof('1.5'), jsonb_typeof('"a"'), jsonb_typeof('true'), jsonb_typeof('{}'), json_array_length('[1, 2]'), jsonb_array_length('[]')
--> array | null | number | string | boolean | object | 2 | 0

SELECT jsonb_array_length('{}')
--> error 22023

## Making JSON
SELECT to_json('a "b"'::text), to_jsonb(1.50), to_json(ARRAY[1, 2]), to_jsonb(ARRAY['a', NULL]), to_json(true), to_json(DATE '2024-01-02'), to_jsonb(TIMESTAMP '2024-01-02 03:04:05'), to_json(TIMESTAMPTZ '2024-01-02 03:04:05+00'), to_jsonb('{"a":1}'::json), to_json(NULL::text)
--> "a \"b\"" | 1.50 | [1,2] | ["a", null] | true | "2024-01-02" | "2024-01-02T03:04:05" | "2024-01-02T03:04:05+00:00" | {"a": 1} | NULL

SELECT json_build_object('a', 1, 'b', 'x', 'c', NULL, 'd', ARRAY[1, 2], 'e', true), jsonb_build_object('b', 1, 'a', '{"q": 1}'::jsonb), json_build_array(1, 'a', NULL, 2.5), jsonb_build_array(), json_build_object()
--> {"a" : 1, "b" : "x", "c" : null, "d" : [1,2], "e" : true} | {"a": {"q": 1}, "b": 1} | [1, "a", null, 2.5] | [] | {}

SELECT json_build_object('a')
--> error 22023

SELECT json_build_object(NULL, 1)
--> error 22004

SELECT json_object('{a, 1, b, x}'), json_object('{a, b}', '{1, NULL}'), jsonb_object(ARRAY['b', '2', 'a', '1'])
--> {"a" : "1", "b" : "x"} | {"a" : "1", "b" : null} | {"a": "1", "b": "2"}

SELECT row_to_json(q) FROM (SELECT 1 AS id, 'x' AS name, ARRAY[1] AS list, NULL AS nothing) q
--> {"id":1,"name":"x","list":[1],"nothing":null}

SELECT json_agg(x), json_object_agg('k' || x, x), jsonb_object_agg(x, NULL) FROM generate_series(1, 2) x
--> [1, 2] | { "k1" : 1, "k2" : 2 } | {"1": null, "2": null}

SELECT json_agg(x) FROM generate_series(1, 0) x
--> NULL

SELECT jsonb_agg(q) FROM (VALUES (1, 'a'), (2, 'b')) q(id, name)
--> [{"id": 1, "name": "a"}, {"id": 2, "name": "b"}]

SELECT array_to_json(ARRAY[1, 2]), json_strip_nulls('{"a": null, "b": [null, {"c": null}]}'), jsonb_strip_nulls('{"a": null, "b": 1}'), jsonb_pretty('{"a": [1, 2], "b": {}}')
--> [1,2] | {"b":[null,{}]} | {"b": 1} | {
-->     "a": [
-->         1,
-->         2
-->     ],
-->     "b": {
-->     }
--> }

## Changing JSON
SELECT '{"a": 1}'::jsonb || '{"b": 2, "a": 3}', '[1]'::jsonb || '[2]', '[1]'::jsonb || '2', '{"a": 1, "b": 2}'::jsonb - 'a', '["a", "b"]'::jsonb - 'a', '[1, 2, 3]'::jsonb - 1, '{"a": 1, "b": 2}'::jsonb - ARRAY['a', 'b'], '{"a": {"b": 1, "c": 2}}'::jsonb #- '{a,b}'
--> {"a": 3, "b": 2} | [1, 2] | [1, 2] | {"b": 2} | ["b"] | [1, 3] | {} | {"a": {"c": 2}}

SELECT jsonb_set('{"a": [1, 2]}', '{a,0}', '9'), jsonb_set('{"a": 1}', '{b}', '"x"'), jsonb_set('{"a": 1}', '{b}', '"x"', false), jsonb_set('{"a": 1}', '{b,c}', '1'), jsonb_insert('{"a": [0, 1]}', '{a,1}', '"n"'), jsonb_insert('{"a": [0, 1]}', '{a,1}', '"n"', true)
--> {"a": [9, 2]} | {"a": 1, "b": "x"} | {"a": 1} | {"a": 1} | {"a": [0, "n", 1]} | {"a": [0, 1, "n"]}

## JSON as rows
SELECT * FROM json_array_elements('[1, "a", null, {"b": 2}]')
--> 1
--> "a"
--> null
--> {"b": 2}

SELECT * FROM jsonb_array_elements_text('[1, "a", null]')
--> 1
--> a
--> NULL

SELECT * FROM jsonb_each('{"b": 1, "a": "x"}')
--> a | "x"
--> b | 1

SELECT * FROM json_each_text('{"b": 1, "a": "x", "c": null}')
--> b | 1
--> a | x
--> c | NULL

SELECT * FROM jsonb_object_keys('{"b": 1, "a": 2}')
--> a
--> b

SELECT * FROM jsonb_to_recordset('[{"id": 1, "name": "a"}, {"id": 2, "tags": ["x"]}]') AS t(id int, name text, tags text[])
--> 1 | a | NULL
--> 2 | NULL | {x}

SELECT * FROM json_to_record('{"id": 1, "d": "2024-01-02", "o": {"a": 1}}') AS t(id bigint, d date, o jsonb)
--> 1 | 2024-01-02 | {"a": 1}

SELECT v.id, e ->> 'n' FROM (VALUES (1, '[{"n": "x"}, {"n": "y"}]'::jsonb)) v(id, j) CROSS JOIN LATERAL jsonb_array_elements(v.j) e
--> 1 | x
--> 1 | y

SELECT json_array_elements('{}')
--> error 22023

SELECT * FROM jsonb_array_elements('[1, 2]') WITH ORDINALITY AS t(e, n)
--> 1 | 1
--> 2 | 2

## Paths
SELECT jsonb_path_query('{"a": [1, 2, 3]}', '$.a[*] ? (@ > 1)')
--> 2
--> 3

SELECT jsonb_path_exists('{"a": [1, 2]}', '$.a[*] ? (@ == 2)'), jsonb_path_query_array('{"a": [1, 2]}', '$.a[*]'), jsonb_path_query_first('{"a": [1, 2]}', '$.a[1]'), '{"a": 5}'::jsonb @? '$.a', '{"a": 5}'::jsonb @@ '$.a > 3', jsonb_path_match('{"a": 5}', '$.a == 4')
--> TRUE | [1, 2] | 2 | TRUE | TRUE | FALSE

## A column of JSON
CREATE TABLE t (id integer PRIMARY KEY, j jsonb NOT NULL DEFAULT '{}', k json)

INSERT INTO t VALUES (1, '{"b": 1, "a": [1,2]}', '{"b": 1,  "a": 2}'), (2, DEFAULT, NULL), (3, '{"b": 2}', '[]')

SELECT * FROM t ORDER BY id
--> 1 | {"a": [1, 2], "b": 1} | {"b": 1,  "a": 2}
--> 2 | {} | NULL
--> 3 | {"b": 2} | []

UPDATE t SET j = jsonb_set(j, '{b}', to_jsonb((j ->> 'b')::int + 1)) WHERE j ? 'b'
--> count 2

SELECT id, j -> 'b' FROM t ORDER BY id
--> 1 | 2
--> 2 | NULL
--> 3 | 3

SELECT j ->> 'b' AS b, count(*) FROM t GROUP BY 1 ORDER BY 1
--> 2 | 1
--> 3 | 1
--> NULL | 1

SELECT id FROM t WHERE j @> '{"b": 2}' ORDER BY id
--> 1

SELECT DISTINCT j -> 'z' FROM t
--> NULL

INSERT INTO t VALUES (4, 'nope')
--> error 22P02
