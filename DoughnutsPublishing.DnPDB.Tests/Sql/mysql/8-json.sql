## Reading JSON
SET @j = '{"a": 1, "b": [1, 2, {"c": "x"}], "d": null, "e": "text", "f": 1.50, "g": true}'

SELECT JSON_EXTRACT(@j, '$.a'), JSON_EXTRACT(@j, '$.b[2].c'), JSON_EXTRACT(@j, '$.b[*]'), JSON_EXTRACT(@j, '$.nope'), JSON_EXTRACT(@j, '$.a', '$.e'), JSON_EXTRACT(@j, '$**.c')
--> 1 | "x" | [1, 2, {"c": "x"}] | NULL | [1, "text"] | ["x"]

SELECT JSON_UNQUOTE(JSON_EXTRACT(@j, '$.e')), JSON_UNQUOTE('"a\\nb"'), JSON_VALUE(@j, '$.e'), JSON_VALUE(@j, '$.a' RETURNING SIGNED), JSON_VALUE(@j, '$.nope' DEFAULT 'none' ON EMPTY)
--> text | a
--> b | text | 1 | none

SELECT JSON_EXTRACT(@j, '$.b[last]'), JSON_EXTRACT(@j, '$.b[0 to 1]'), JSON_EXTRACT(@j, '$.b[last-1]'), JSON_EXTRACT(@j, '$."a"')
--> {"c": "x"} | [1, 2] | 2 | 1

SELECT JSON_TYPE(@j), JSON_TYPE('[1]'), JSON_TYPE('1'), JSON_TYPE('1.5'), JSON_TYPE('"a"'), JSON_TYPE('true'), JSON_TYPE('null'), JSON_TYPE(NULL)
--> OBJECT | ARRAY | INTEGER | DOUBLE | STRING | BOOLEAN | NULL | NULL

SELECT JSON_LENGTH(@j), JSON_LENGTH(@j, '$.b'), JSON_LENGTH('1'), JSON_DEPTH(@j), JSON_DEPTH('[]'), JSON_KEYS(@j), JSON_KEYS('[1]'), JSON_VALID('{'), JSON_VALID('1')
--> 6 | 3 | 1 | 4 | 1 | ["a", "b", "d", "e", "f", "g"] | NULL | 0 | 1

SELECT JSON_CONTAINS(@j, '1', '$.a'), JSON_CONTAINS('[1, 2, 3]', '[1, 3]'), JSON_CONTAINS('{"a": 1, "b": 2}', '{"a": 1}'), JSON_CONTAINS('[1]', '2'), JSON_CONTAINS_PATH(@j, 'one', '$.a', '$.zz'), JSON_CONTAINS_PATH(@j, 'all', '$.a', '$.zz')
--> 1 | 1 | 1 | 0 | 1 | 0

SELECT JSON_SEARCH('["abc", {"x": "abc"}, "de"]', 'one', 'abc'), JSON_SEARCH('["abc", {"x": "abc"}, "de"]', 'all', 'a%'), JSON_SEARCH('["abc"]', 'one', 'z'), JSON_OVERLAPS('[1, 2]', '[2, 3]'), JSON_OVERLAPS('[1]', '[2]')
--> "$[0]" | ["$[0]", "$[1].x"] | NULL | 1 | 0

SELECT 2 MEMBER OF ('[1, 2, 3]'), 'x' MEMBER OF ('["y"]')
--> 1 | 0

SELECT JSON_EXTRACT('{"a": 1}', '$.')
--> error 42000 3143

SELECT JSON_EXTRACT('{', '$')
--> error 22032 3141

## Making JSON
SELECT JSON_OBJECT('a', 1, 'b', 'x', 'c', NULL, 'd', TRUE, 'e', 1.50), JSON_ARRAY(1, 'a', NULL, TRUE, 1.5e0), JSON_OBJECT(), JSON_ARRAY()
--> {"a": 1, "b": "x", "c": null, "d": true, "e": 1.50} | [1, "a", null, true, 1.5] | {} | []

SELECT JSON_OBJECT('bb', 1, 'a', 2, 'a', 3), JSON_ARRAY(JSON_OBJECT('x', 1), JSON_ARRAY(2)), JSON_ARRAY(CAST('[1]' AS JSON), '[1]'), JSON_QUOTE('a"b')
--> {"a": 3, "bb": 1} | [{"x": 1}, [2]] | [[1], "[1]"] | "a\"b"

SELECT JSON_ARRAY(DATE '2024-01-02', TIMESTAMP '2024-01-02 03:04:05', TIME '01:02:03'), JSON_OBJECT('x', 1 = 1, 'y', 2 > 3)
--> ["2024-01-02", "2024-01-02 03:04:05.000000", "01:02:03.000000"] | {"x": true, "y": false}

SELECT CAST('{"b":1,"a":[1,2]}' AS JSON), CAST(5 AS JSON), CAST('"x"' AS JSON), CAST('nope' AS JSON)
--> error 22032 3141

SELECT JSON_SET('{"a": 1}', '$.a', 2, '$.b', 'x'), JSON_INSERT('{"a": 1}', '$.a', 2, '$.b', 3), JSON_REPLACE('{"a": 1}', '$.a', 2, '$.b', 3), JSON_REMOVE('{"a": 1, "b": [1, 2]}', '$.a', '$.b[0]')
--> {"a": 2, "b": "x"} | {"a": 1, "b": 3} | {"a": 2} | {"b": [2]}

SELECT JSON_ARRAY_APPEND('[1, [2]]', '$', 3), JSON_ARRAY_APPEND('{"a": 1}', '$.a', 2), JSON_ARRAY_INSERT('[1, 3]', '$[1]', 2), JSON_ARRAY_APPEND('[1, [2]]', '$[1]', 'x')
--> [1, [2], 3] | {"a": [1, 2]} | [1, 2, 3] | [1, [2, "x"]]

SELECT JSON_SET('[1]', '$[3]', 2), JSON_SET('{"a": {}}', '$.a.b', JSON_ARRAY(1)), JSON_SET('{}', '$.x', CAST('[1]' AS JSON)), JSON_SET(NULL, '$.a', 1), JSON_SET('{}', '$.x.y', 1)
--> [1, 2] | {"a": {"b": [1]}} | {"x": [1]} | NULL | {}

SELECT JSON_MERGE_PATCH('{"a": 1, "b": 2}', '{"b": null, "c": 3}'), JSON_MERGE_PRESERVE('{"a": 1}', '{"a": 2}'), JSON_MERGE_PRESERVE('[1]', '[2]', '3')
--> {"a": 1, "c": 3} | {"a": [1, 2]} | [1, 2, 3]

SELECT JSON_PRETTY('{"a": [1, 2], "b": {}}')
--> {
-->   "a": [
-->     1,
-->     2
-->   ],
-->   "b": {}
--> }

SELECT JSON_ARRAY(1 IS NULL, NOT 1, 1 AND 0, 5 IN (5), TRUE, 1)
--> [false, false, false, true, true, 1]

## Stored JSON
CREATE TABLE t (id INT PRIMARY KEY, j JSON, name VARCHAR(20) GENERATED ALWAYS AS (j->>'$.name'), INDEX (name))

INSERT INTO t (id, j) VALUES (1, '{"name": "Ann", "tags": ["x", "y"], "n": 5}'), (2, '{"name":"bob","n":10,"o":{"k":1}}'), (3, NULL), (4, '[]')

INSERT INTO t (id, j) VALUES (9, 'nope')
--> error 22032 3140

INSERT INTO t (id, j) VALUES (9, '')
--> error 22032 3140

SELECT * FROM t ORDER BY id
--> 1 | {"n": 5, "name": "Ann", "tags": ["x", "y"]} | Ann
--> 2 | {"n": 10, "o": {"k": 1}, "name": "bob"} | bob
--> 3 | NULL | NULL
--> 4 | [] | NULL

SELECT j->'$.name', j->>'$.name', j->'$.n', j->>'$.n' + 1, j->>'$.tags[0]' FROM t ORDER BY id
--> "Ann" | Ann | 5 | 6 | x
--> "bob" | bob | 10 | 11 | NULL
--> NULL | NULL | NULL | NULL | NULL
--> NULL | NULL | NULL | NULL | NULL

SELECT id FROM t WHERE j->'$.n' > 5
--> 2

SELECT id FROM t WHERE j->>'$.x' = 'ANN'
--> none

SELECT id FROM t WHERE j->'$.name' = 'Ann'
--> 1

SELECT id FROM t WHERE name = 'BOB'
--> 2

SELECT id FROM t WHERE JSON_CONTAINS(j, '"x"', '$.tags')
--> 1

SELECT id FROM t WHERE 'y' MEMBER OF (j->'$.tags')
--> 1

UPDATE t SET j = JSON_SET(j, '$.n', j->'$.n' + 1, '$.new', JSON_ARRAY(1)) WHERE id IN (1, 2)
--> count 2

SELECT j FROM t ORDER BY id
--> {"n": 6.0, "new": [1], "name": "Ann", "tags": ["x", "y"]}
--> {"n": 11.0, "o": {"k": 1}, "new": [1], "name": "bob"}
--> NULL
--> []

SELECT id FROM t ORDER BY j->'$.n' DESC, id
--> 2
--> 1
--> 3
--> 4

SELECT JSON_ARRAYAGG(id), JSON_OBJECTAGG(id, name) FROM t WHERE id < 3
--> [1, 2] | {"1": "Ann", "2": "bob"}

SELECT j = CAST('[]' AS JSON) FROM t WHERE id = 4
--> 1

SELECT JSON_TYPE(j->'$.o'), JSON_LENGTH(j) FROM t ORDER BY id
--> NULL | 4
--> OBJECT | 4
--> NULL | NULL
--> NULL | 0

## JSON as a table
SELECT * FROM JSON_TABLE('[{"a": 1, "b": "x"}, {"a": 2}]', '$[*]' COLUMNS (n FOR ORDINALITY, a INT PATH '$.a', b VARCHAR(10) PATH '$.b')) AS x
--> 1 | 1 | x
--> 2 | 2 | NULL

SELECT * FROM JSON_TABLE('[{"a": 1}, {}]', '$[*]' COLUMNS (a INT PATH '$.a' DEFAULT '9' ON EMPTY, h INT EXISTS PATH '$.a')) AS x
--> 1 | 1
--> 9 | 0

SELECT * FROM JSON_TABLE('[{"a": 1, "b": [1, 2]}, {"a": 2, "b": [3]}, {"a": 3}]', '$[*]' COLUMNS (a INT PATH '$.a', NESTED PATH '$.b[*]' COLUMNS (b INT PATH '$'))) AS x
--> 1 | 1
--> 1 | 2
--> 2 | 3
--> 3 | NULL

SELECT * FROM JSON_TABLE('[1, "a"]', '$[*]' COLUMNS (v JSON PATH '$')) AS x
--> 1
--> "a"

CREATE TABLE t (id INT, j JSON)

INSERT INTO t VALUES (1, '["a", "b"]'), (2, '["c"]'), (3, '[]')

SELECT t.id, x.v FROM t, JSON_TABLE(t.j, '$[*]' COLUMNS (v VARCHAR(5) PATH '$')) AS x ORDER BY t.id, x.v
--> 1 | a
--> 1 | b
--> 2 | c

SELECT t.id, x.v FROM t LEFT JOIN JSON_TABLE(t.j, '$[*]' COLUMNS (v VARCHAR(5) PATH '$')) AS x ON TRUE ORDER BY t.id, x.v
--> 1 | a
--> 1 | b
--> 2 | c
--> 3 | NULL

SELECT * FROM JSON_TABLE('[{"a": "abc"}]', '$[*]' COLUMNS (a INT PATH '$.a' NULL ON ERROR)) AS x
--> NULL

SELECT * FROM JSON_TABLE('[{"a": "abc"}]', '$[*]' COLUMNS (a INT PATH '$.a' ERROR ON ERROR)) AS x
--> error 22018 3156

SELECT * FROM JSON_TABLE('{"a":[1,2]}', '$.a[*]' COLUMNS (v INT PATH '$', w VARCHAR(1) PATH '$')) x
--> 1 | 1
--> 2 | 2

SELECT * FROM JSON_TABLE('["abc", [1]]', '$[*]' COLUMNS (w VARCHAR(2) PATH '$')) x
--> NULL
--> NULL

SELECT * FROM JSON_TABLE('[{"a":[1]}]', '$[*]' COLUMNS (w INT PATH '$.b' ERROR ON EMPTY)) x
--> error 22035 3665

SELECT * FROM JSON_TABLE('[{"a":null}]', '$[*]' COLUMNS (w INT PATH '$.a', e INT EXISTS PATH '$.a')) x
--> NULL | 1

SELECT * FROM JSON_TABLE('[{"a":1,"b":[1,2],"c":[3,4]}]', '$[*]' COLUMNS (a INT PATH '$.a', NESTED PATH '$.b[*]' COLUMNS (n FOR ORDINALITY, b INT PATH '$'), NESTED PATH '$.c[*]' COLUMNS (c INT PATH '$'))) x
--> 1 | 1 | 1 | NULL
--> 1 | 2 | 2 | NULL
--> 1 | NULL | NULL | 3
--> 1 | NULL | NULL | 4

SELECT * FROM JSON_TABLE('[true,"2024-01-02",1.5]', '$[*]' COLUMNS (w VARCHAR(20) PATH '$', d DATE PATH '$', n DECIMAL(5,2) PATH '$')) x
--> true | NULL | 1.00
--> 2024-01-02 | 2024-01-02 | NULL
--> 1.5 | NULL | 1.50

SELECT * FROM JSON_TABLE('[1]', '$[*]' COLUMNS (w INT PATH '$'))
--> error 42000 3667

SELECT * FROM JSON_TABLE(NULL, '$[*]' COLUMNS (w INT PATH '$')) x
--> none

SELECT * FROM JSON_TABLE('{', '$[*]' COLUMNS (w INT PATH '$')) x
--> error 22032 3141
