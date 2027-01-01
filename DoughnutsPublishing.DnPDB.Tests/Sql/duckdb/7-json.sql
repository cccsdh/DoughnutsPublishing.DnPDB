## Documents, paths and rows
SET TimeZone = 'UTC'

SELECT '{"a": [1, 2, {"b": "x"}], "n": null}'::JSON->'a', '{"a": {"b": "x"}}'::JSON->>'$.a.b', '{"a": 1}'->'a', '{"a": "q"}'->>'a', '[1,2]'->0, '[1,2]'::JSON->>-1, '{"a": {"b": "x"}}'::JSON->'/a/b'
--> [1,2,{"b":"x"}] | x | 1 | q | 1 | 2 | "x"

SELECT json_extract('{"a": {"b": 5}}', '$.a.b'), json_extract_string('{"a": "x"}', 'a'), json_extract_path_text('{"a": "x"}', '$.a'), json_extract('{"a": 1, "b": 2}', ['a', 'b'])::VARCHAR, json_value('{"a": 1}', '$.a'), json_value('{"a": [1]}', '$.a'), json_exists('{"a": 1}', '$.a'), json_extract('{"a": [1,2,3]}', '$.a[*]')::VARCHAR, json_extract('{"a": [1,2,3]}', '$.a[#-1]'), json_extract('{"a": 1}', '$.z')
--> 5 | x | x | [1, 2] | 1 | NULL | TRUE | [1, 2, 3] | 3 | NULL

SELECT json_array_length('[1,2,3]'), json_array_length('{"a": [1]}', '$.a'), json_type('{"a": 1}'), json_type('[1]'), json_type('1'), json_type('-1'), json_type('1.5'), json_type('"x"'), json_type('true'), json_type('null'), json_type('{"a": 1}', '$.a'), json_keys('{"a": 1, "b": 2}')::VARCHAR, json_valid('{'), json_valid('{}'), json_structure('{"a": 1, "b": ["x"]}'), json_contains('{"a": [1,2]}', '{"a": [1]}'), json_contains('[1,2]', '1')
--> 3 | 1 | OBJECT | ARRAY | UBIGINT | BIGINT | DOUBLE | VARCHAR | BOOLEAN | NULL | UBIGINT | [a, b] | FALSE | TRUE | {"a":"UBIGINT","b":["VARCHAR"]} | TRUE | TRUE

SELECT to_json('x'), to_json(1.5), to_json(NULL), to_json(DATE '2024-01-01'), to_json(true), to_json({'a': NULL}), json_quote('x'), array_to_json([1,2]), row_to_json({'a': 1}), json_array(1, 'a', NULL, [2]), json_object('a', 1, 'b', NULL), json_merge_patch('{"a": 1, "b": 2}', '{"b": null, "c": 3}')
--> "x" | 1.5 | NULL | "2024-01-01" | true | {"a":null} | "x" | [1,2] | {"a":1} | [1,"a",null,[2]] | {"a":1,"b":null} | {"a":1,"c":3}

SELECT json_group_array(x), json_group_object(k, x), json_group_structure(j) FROM (VALUES ('a', 1, '{"q": 1}'::JSON), ('b', NULL, '{"q": 2}'::JSON)) t(k, x, j)
--> [1,null] | {"a":1,"b":null} | {"q":"UBIGINT"}

SELECT json_transform('{"a": "5", "b": [1]}', '{"a": "INTEGER", "b": ["DOUBLE"]}')::VARCHAR, from_json('{"a": "x"}', '{"a": "INTEGER"}')::VARCHAR, json_transform_strict('{"a": 5}', '{"a": "INTEGER"}')::VARCHAR, from_json('[1,2]', '["INTEGER"]')::VARCHAR
--> {'a': 5, 'b': [1.0]} | {'a': NULL} | {'a': 5} | [1, 2]

SELECT json_transform_strict('{"a": "x"}', '{"a": "INTEGER"}')
--> error 22018 Invalid Input Error: Failed to cast value to numerical: "x"

SELECT key, value, type, atom, id, parent, fullkey, path FROM json_each('{"a": 1, "b": [2, "x"]}')
--> a | 1 | UBIGINT | 1 | 2 | NULL | $.a | $
--> b | [2,"x"] | ARRAY | NULL | 4 | NULL | $.b | $

SELECT key, value, type, fullkey, path FROM json_tree('{"a": 1, "b": [2, "x"]}')
--> NULL | {"a":1,"b":[2,"x"]} | OBJECT | $ | $
--> a | 1 | UBIGINT | $.a | $
--> b | [2,"x"] | ARRAY | $.b | $
--> 0 | 2 | UBIGINT | $.b[0] | $.b
--> 1 | "x" | VARCHAR | $.b[1] | $.b

SELECT * FROM json_each('[10, 20]')
--> 0 | 10 | UBIGINT | 10 | 1 | NULL | $[0] | $
--> 1 | 20 | UBIGINT | 20 | 2 | NULL | $[1] | $

SELECT j.a, j.a.b FROM (SELECT '{"a": {"b": 1}}'::JSON AS j)
--> {"b":1} | 1

SELECT '{"a": 1}'::JSON = '{"a":1}'::JSON, '{"a": 1}'::JSON::VARCHAR, typeof('{}'::JSON), ('{"a": 1}'::JSON)['a'], ('[5,6]'::JSON)[1], ('[5,6]'::JSON)[0]
--> FALSE | {"a": 1} | JSON | 1 | 6 | 5

SELECT '[1,2]'::JSON::INTEGER[]::VARCHAR, '5'::JSON::INTEGER, '"x"'::JSON::VARCHAR, '{"a":1}'::JSON::MAP(VARCHAR, INTEGER)::VARCHAR, 'null'::JSON::INTEGER, '"5"'::JSON::INTEGER
--> [1, 2] | 5 | "x" | {a=1} | NULL | 5

SELECT '{"a": 1'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 7 of input: unexpected end of data.  Input: "{"a": 1"

SELECT json_extract('{"a": 1}', '$.')
--> error 2203F Binder Error: JSON path error near '.'

SELECT json_set('{"a": 1}', '$.b', 2), json_insert('{"a": 1}', '$.a', 5), json_replace('{"a": 1}', '$.a', 5), json_remove('{"a": 1, "b": 2}', '$.a')
--> error 42883 Binder Error: No function matches the given name and argument types 'json_set(STRING_LITERAL, STRING_LITERAL, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT '{"a b": 1}'::JSON->'$."a b"', '{"a.b": 1}'::JSON->'a.b', '{"a": [{"x": 1}, {"x": 2}]}'::JSON->'$.a[*].x', '{"a": [{"x": 1}, {"x": 2}]}'::JSON->'$..x'
--> 1 | 1 | {1,2} | {1,2}

SELECT 1::VARIANT::VARCHAR, typeof(1::VARIANT), variant_typeof({'a': 1}::VARIANT), ({'a': 1}::VARIANT).a::INTEGER, variant_extract({'a': 1}::VARIANT, 'a')::VARCHAR
--> 1 | VARIANT | OBJECT(a) | 1 | 1

## Casts, structures and faults
SET TimeZone = 'UTC'

SELECT 1 FROM (SELECT '{"n": 5}'::JSON AS j) WHERE (j->'n') > 1
--> 1

SELECT (j->'n') > 1, (j->>'n') > 1, (j->'n')::INTEGER > 1 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type INTEGER_LITERAL - an explicit cast is required

SELECT (j->>'n') = '5', (j->'n') = '5', (j->'n') = 5 FROM (SELECT '{"n": 5}'::JSON AS j)
--> TRUE | TRUE | TRUE

SELECT j->'n' = 5 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT j->>'n' = '5' FROM (SELECT '{"n": 5}'::JSON AS j)
--> TRUE

SELECT j->>'n' || 'x' FROM (SELECT '{"n": 5}'::JSON AS j)
--> 5x

SELECT j->>'n' IS NULL FROM (SELECT '{"n": 5}'::JSON AS j)
--> FALSE

SELECT j->>'n' IN ('5') FROM (SELECT '{"n": 5}'::JSON AS j)
--> TRUE

SELECT j->>'n' LIKE '5' FROM (SELECT '{"n": 5}'::JSON AS j)
--> TRUE

SELECT j->'a'->'b' FROM (SELECT '{"a": {"b": 1}}'::JSON AS j)
--> 1

SELECT j->>'n' AND true FROM (SELECT '{"n": true}'::JSON AS j)
--> TRUE

SELECT NOT j->>'n' FROM (SELECT '{"n": true}'::JSON AS j)
--> FALSE

SELECT * FROM json_each('{"a": {"c": 5, "d": [1,2]}, "b": 2}')
--> a | {"c":5,"d":[1,2]} | OBJECT | NULL | 2 | NULL | $.a | $
--> b | 2 | UBIGINT | 2 | 10 | NULL | $.b | $

SELECT * FROM json_each('[10, {"x": 1}, 20]')
--> 0 | 10 | UBIGINT | 10 | 1 | NULL | $[0] | $
--> 1 | {"x":1} | OBJECT | NULL | 2 | NULL | $[1] | $
--> 2 | 20 | UBIGINT | 20 | 5 | NULL | $[2] | $

SELECT * FROM json_each('{"z": 1, "a": {"c": 5}}', '$.a')
--> c | 5 | UBIGINT | 5 | 6 | NULL | $.a.c | $.a

SELECT json_structure('[1, "x"]'), json_structure('["x", true]'), json_structure('[1, 2.5]'), json_structure('[1, [2]]'), json_structure('[{"a": {}}, {"a": 1}]'), json_structure('-1'), json_structure('[-1, -2]'), json_structure('[-1, 2.5]'), json_structure('[{}, {"a": 1}]')
--> ["JSON"] | ["JSON"] | ["DOUBLE"] | ["JSON"] | [{"a":"JSON"}] | "BIGINT" | ["BIGINT"] | ["DOUBLE"] | [{"a":"UBIGINT"}]

SELECT '{"a": 1, "b": null}'::JSON::STRUCT(a INTEGER, b INTEGER)::VARCHAR
--> {'a': 1, 'b': NULL}

SELECT '{"a": 1, "c": 2}'::JSON::STRUCT(a INTEGER)::VARCHAR
--> error 22018 Conversion Error: Object {"a":1,"c":2} has unknown key "c"

SELECT TRY_CAST('{"a": 1}'::JSON AS STRUCT(a INTEGER, b INTEGER))::VARCHAR
--> {'a': 1, 'b': NULL}

SELECT json_transform('{"a": 1, "c": 2}', '{"a": "INTEGER", "b": "INTEGER"}')::VARCHAR
--> {'a': 1, 'b': NULL}

SELECT json_transform_strict('{"a": 1}', '{"a": "INTEGER", "b": "INTEGER"}')::VARCHAR
--> error 22018 Invalid Input Error: Object {"a":1} does not have key "b"

SELECT json_transform_strict('{"a": "x"}', '{"a": "INTEGER"}')::VARCHAR
--> error 22018 Invalid Input Error: Failed to cast value to numerical: "x"

SELECT json_transform('{"a": "x"}', '{"a": "INTEGER"}')::VARCHAR
--> {'a': NULL}

SELECT '"x"'::JSON::INTEGER
--> error 22018 Conversion Error: Failed to cast value to numerical: "x"

SELECT '{"a": "x"}'::JSON::STRUCT(a INTEGER)
--> error 22018 Conversion Error: Failed to cast value to numerical: "x"

SELECT '{"a": [1,'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 9 of input: unexpected end of data.  Input: "{"a": [1,"

SELECT '{a: 1}'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 1 of input: unexpected character.  Input: "{a: 1}"

SELECT ''::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 0 of input: input length is 0.  Input: ""

SELECT '[1 2]'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 3 of input: unexpected character.  Input: "[1 2]"

SELECT '{"a" 1}'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 5 of input: unexpected character.  Input: "{"a" 1}"

SELECT '{"a": tru}'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 6 of input: invalid literal.  Input: "{"a": tru}"

SELECT '[1]x'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 3 of input: unexpected content after document.  Input: "[1]x"

SELECT json_extract('{"a": 1,}', '$.a')
--> 1

SELECT json_valid('{"a": 1,}'), json_valid('[1,]'), json_valid('NaN'), json_valid(''), json_valid('01')
--> TRUE | TRUE | TRUE | FALSE | FALSE

SELECT json_group_array(DISTINCT x) FROM range(2) t(x)
--> error 42809 Invalid Input Error: Function "json_group_array" is a Macro Function. "DISTINCT", "FILTER", and "ORDER BY" are only applicable to window and aggregate functions.

SELECT json_group_array(x) FILTER (x > 0) FROM range(2) t(x)
--> error 42809 Invalid Input Error: Function "json_group_array" is a Macro Function. "DISTINCT", "FILTER", and "ORDER BY" are only applicable to window and aggregate functions.

SELECT json_group_array(x) FROM range(3) t(x)
--> [0,1,2]

SELECT json_group_object(x, x + 1) FROM range(2) t(x)
--> {"0":1,"1":2}

SELECT max('{"a":1}'::JSON), count(DISTINCT j) FROM (VALUES ('1'::JSON), ('1'::JSON)) t(j)
--> {"a":1} | 1

SELECT j, count(*) FROM (VALUES ('1'::JSON), ('1'::JSON)) t(j) GROUP BY j
--> 1 | 2

SELECT '{"a":1}'::JSON = '{"a": 1}'::JSON, '{"a":1}'::JSON < '{"b":1}'::JSON
--> FALSE | TRUE

SELECT floor(5), ceil(5), trunc(5), round(5), floor(5::BIGINT), ceil(5::TINYINT), floor(5::HUGEINT), floor(5::UINTEGER)
--> 5 | 5 | 5 | 5 | 5 | 5 | 5 | 5

SELECT equi_width_bins(0.0, 1.0, 4, true)::VARCHAR, equi_width_bins(0.5::DOUBLE, 10::DOUBLE, 3, true)::VARCHAR, equi_width_bins(0::DOUBLE, 10::DOUBLE, 3, false)::VARCHAR
--> [0.2, 0.4, 0.6, 0.8, 1.0] | [5.0, 10.0] | [3.3333333333333326, 6.666666666666666, 10.0]

SELECT equi_width_bins(DATE '2024-01-01', DATE '2024-12-31', 4, false)::VARCHAR, equi_width_bins(1, 97, 5, true)::VARCHAR, equi_width_bins(0, 1000, 4, true)::VARCHAR, equi_width_bins(0, 1000, 4, false)::VARCHAR
--> [2024-04-01, 2024-07-01, 2024-09-30, 2024-12-31] | [20, 40, 60, 80, 100] | [200, 400, 600, 800, 1000] | [250, 500, 750, 1000]

SELECT equi_width_bins(5, 1, 2, true)
--> error 22023 Invalid Input Error: Invalid input for bin function - max value is smaller than min value

SELECT current_time IS NOT NULL
--> TRUE

SELECT upper('ß'), upper('ŉ'), lower('İ'), upper('ﬁ'), initcap('aB cD')
--> error 42883 Catalog Error: Scalar Function with name initcap does not exist!

SELECT regexp_matches('a', '[a'), 1
--> error 2201B Invalid Input Error: missing ]: [a

SELECT regexp_matches('a', '*a')
--> error 2201B Invalid Input Error: no argument for repetition operator: *

SELECT regexp_matches('a', '(?=a)')
--> error 2201B Invalid Input Error: invalid perl operator: (?=

SELECT regexp_matches('aa', '(a)\1')
--> error 2201B Invalid Input Error: invalid escape sequence: \1

SELECT regexp_matches('a', 'a)')
--> error 2201B Invalid Input Error: unexpected ): a)

SELECT regexp_matches('ab', '\pL+'), regexp_matches('ab', '[[:alpha:]]+'), regexp_matches('ab', '(?i)AB'), regexp_matches('a1', '\w\d'), regexp_replace('abc', '(?P<q>b)', '[\1]')
--> TRUE | TRUE | TRUE | TRUE | a[b]c

## Arrows
SET TimeZone = 'UTC'

SELECT j->'n' AND true FROM (SELECT '{"n": true}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT j->'n' OR true FROM (SELECT '{"n": true}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT true AND j->'n' FROM (SELECT '{"n": true}'::JSON AS j)
--> TRUE

SELECT NOT j->'n' FROM (SELECT '{"n": true}'::JSON AS j)
--> FALSE

SELECT j->'n' IS NULL FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT j->'n' || 'm' FROM (SELECT '{"nm": 5}'::JSON AS j)
--> 5

SELECT 'a' || j->'n' FROM (SELECT '{"nm": 5}'::JSON AS j)
--> error 22032 Invalid Input Error: Malformed JSON at byte 0 of input: unexpected character.  Input: "a{"nm": 5}"

SELECT j->'n' IN ('5') FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT j->'n' LIKE '5' FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT j->'n' BETWEEN 1 AND 2 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT 1 = j->'n' FROM (SELECT '{"n": 5}'::JSON AS j)
--> FALSE

SELECT j->'n'::VARCHAR FROM (SELECT '{"n": 5}'::JSON AS j)
--> 5

SELECT j->'n'->>'m' FROM (SELECT '{"n": {"m": 1}}'::JSON AS j)
--> 1

SELECT j->>'n'->'m' FROM (SELECT '{"n": {"m": 1}}'::JSON AS j)
--> 1

SELECT j->'n'->>'m' = '1' FROM (SELECT '{"n": {"m": 1}}'::JSON AS j)
--> TRUE

SELECT j->'l'->1 + 1 FROM (SELECT '{"l": [1,2,3]}'::JSON AS j)
--> 3

SELECT j->'n' <> '5', 2 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT a + j->>'n' FROM (SELECT 1 AS a, '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types '+(INTEGER, JSON)'. You might need to add explicit type casts.

SELECT j->>'n' + 1 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "+(STRING_LITERAL, INTEGER_LITERAL)". In order to select one, please add explicit type casts.

SELECT j->>'n'::VARCHAR, j->>'n' || 'b' || 'c' FROM (SELECT '{"n": 5}'::JSON AS j)
--> 5 | 5bc

SELECT 'x' || j->>'n' FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 22032 Invalid Input Error: Malformed JSON at byte 0 of input: unexpected character.  Input: "x{"n": 5}"

SELECT j->>'n' < '6' AND true FROM (SELECT '{"n": 5}'::JSON AS j)
--> TRUE

SELECT 'x' = j->>'n' FROM (SELECT '{"n": 5}'::JSON AS j)
--> FALSE

SELECT j->'n' IS NOT DISTINCT FROM '5' FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT j->'n' = 1 OR true FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT NOT j->>'n' = '5' FROM (SELECT '{"n": 5}'::JSON AS j)
--> FALSE

SELECT upper(j->'n'), [j->'n', j->'m'], CASE WHEN j->'n' IS NULL THEN 1 END FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT -j->'n' FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types '-(JSON)'. You might need to add explicit type casts.

SELECT j->lower('N'), j->'n' AS q FROM (SELECT '{"n": 5}'::JSON AS j) ORDER BY j->'n'
--> 5 | 5

SELECT typeof(5::FLOAT), floor(5::FLOAT), ceil(NULL), floor('5'), floor(2.5)
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "floor(STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT (j->>'n') > 1 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type INTEGER_LITERAL - an explicit cast is required

SELECT (j->'n') > 1, (j->'n') = '5', (j->'n') + 1 FROM (SELECT '{"n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types '+(JSON, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT json_group_object(x, x ORDER BY x) FROM range(2) t(x)
--> error 42809 Invalid Input Error: Function "json_group_object" is a Macro Function. "DISTINCT", "FILTER", and "ORDER BY" are only applicable to window and aggregate functions.

SELECT json_group_structure(x ORDER BY x) FROM (VALUES ('1')) t(x)
--> error 42809 Invalid Input Error: Function "json_group_structure" is a Macro Function. "DISTINCT", "FILTER", and "ORDER BY" are only applicable to window and aggregate functions.

SELECT json_group_array(x) OVER () FROM range(2) t(x)
--> [0,1]
--> [0,1]

SELECT '[1, 2, ]'::JSON, 'nan'::JSON, '/* x */ 1'::JSON, '{"a": Infinity}'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 0 of input: unexpected character.  Input: "/* x */ 1"

