## Structs, maps, unions and enums
SET TimeZone = 'UTC'

SELECT {'a': 1, 'b': 'x'} AS s, typeof({'a': 1, 'b': 'x'}), {'a': 1, 'b': NULL}::VARCHAR
--> {a=1,b=x} | STRUCT(a INTEGER, b VARCHAR) | {'a': 1, 'b': NULL}

SELECT {'a': 1, 'b c': 'x y'}::VARCHAR, {a: 1, "B": 2}::VARCHAR
--> {'a': 1, 'b c': x y} | {'a': 1, 'B': 2}

SELECT {'a': 1}
--> {a=1}

SELECT struct_pack(a := 1, b := 'x')::VARCHAR, struct_pack(a := 1)
--> {'a': 1, 'b': x} | {a=1}

SELECT row(1, 'x')::VARCHAR, typeof(row(1, 'x')), (1, 'x')::VARCHAR, typeof((1, 'x'))
--> (1, x) | TUPLE(INTEGER, VARCHAR) | (1, x) | TUPLE(INTEGER, VARCHAR)

SELECT ({'a': 1, 'b': 2}).a, {'a': 1}.a, ({'a': 1})['a'], ({'a': 1, 'b': 5})[2]
--> error 42703 Binder Error: struct_extract with an integer key can only be used on unnamed structs, use a string key instead

SELECT s.a, s.b.c, s['a'], s.* FROM (SELECT {'a': 1, 'b': {'c': 2}} AS s)
--> 1 | 2 | 1 | 1 | {c=2}

SELECT t.s.a, s.nope FROM (SELECT {'a': 1} AS s) t
--> error 42703 Binder Error: Could not find key "nope" in struct

SELECT struct_extract({'a': 1, 'b': 2}, 'b'), struct_extract({'a': 1}, 'nope')
--> error 42703 Binder Error: Could not find key "nope" in struct

SELECT struct_insert({'a': 1}, b := 2)::VARCHAR, struct_update({'a': 1, 'b': 2}, a := 5)::VARCHAR, struct_concat({'a': 1}, {'b': 2})::VARCHAR, struct_keys({'a': 1, 'b': 2})
--> {'a': 1, 'b': 2} | {'a': 5, 'b': 2} | {'a': 1, 'b': 2} | {a,b}

SELECT struct_values({'a': 1, 'b': 'x'})::VARCHAR, struct_contains(row(1,2), 2), struct_position(row(1,2), 2)
--> (1, x) | TRUE | 2

SELECT unnest({'a': 1, 'b': 2})
--> 1 | 2

SELECT unnest([{'a': 1, 'b': 2}, {'a': 3, 'b': 4}], recursive := true)
--> 1 | 2
--> 3 | 4

SELECT unnest([[1,2],[3]], max_depth := 2)
--> 1
--> 2
--> 3

SELECT unnest([1,2]), unnest([3,4,5])
--> 1 | 3
--> 2 | 4
--> NULL | 5

SELECT unnest([]::INTEGER[]), 1
--> none

SELECT unnest(NULL::INTEGER[])
--> none

SELECT unnest([1,2]) + 1 AS n
--> 2
--> 3

SELECT MAP {'k': 1, 'j': 2} AS m, typeof(MAP {'k': 1}), MAP {'k': 1}['k'], MAP {'k': 1}['z'], (MAP {})::VARCHAR
--> {k=1,j=2} | MAP(VARCHAR, INTEGER) | 1 | NULL | {}

SELECT MAP {'k': 1, 'j': NULL}::VARCHAR, MAP([1,2], ['a','b'])::VARCHAR, map_from_entries([(1,'a'),(2,'b')])::VARCHAR
--> {k=1, j=NULL} | {1=a, 2=b} | {1=a, 2=b}

SELECT map_keys(MAP {'k': 1, 'j': 2}), map_values(MAP {'k': 1}), map_entries(MAP {'k': 1})::VARCHAR, cardinality(MAP {'k': 1}), map_contains(MAP {'k': 1}, 'k'), element_at(MAP {'k': 1}, 'k')
--> {k,j} | {1} | [{'key': k, 'value': 1}] | 1 | TRUE | {1}

SELECT map_concat(MAP {'k': 1}, MAP {'k': 2, 'j': 3})::VARCHAR, map_extract(MAP {'k': 1}, 'k'), map_extract_value(MAP {'k': 1}, 'z')
--> {k=2, j=3} | {1} | NULL

SELECT MAP {'k': 1, 'k': 2}
--> error 22023 Invalid Input Error: Map keys must be unique.

SELECT MAP {NULL: 1}
--> error 22004 Invalid Input Error: Map keys can not be NULL.

SELECT MAP([1], [1,2])
--> error 22023 Invalid Input Error: The map key list does not align with the map value list.

SELECT union_value(num := 1)::VARCHAR, typeof(union_value(num := 1)), union_tag(union_value(num := 1)), union_extract(union_value(num := 1), 'num')
--> 1 | UNION(num INTEGER) | num | 1

CREATE TABLE u(x UNION(num INTEGER, str VARCHAR))

INSERT INTO u VALUES (1), ('two'), (union_value(str := 'three')), (NULL)
--> count 4

SELECT x::VARCHAR, union_tag(x), x.num, x.str, typeof(x) FROM u
--> 1 | num | 1 | NULL | UNION(num INTEGER, str VARCHAR)
--> two | str | NULL | two | UNION(num INTEGER, str VARCHAR)
--> three | str | NULL | three | UNION(num INTEGER, str VARCHAR)
--> NULL | NULL | NULL | NULL | UNION(num INTEGER, str VARCHAR)

CREATE TABLE n(id INTEGER, s STRUCT(a INTEGER, b VARCHAR), m MAP(VARCHAR, INTEGER), l INTEGER[], f INTEGER[3], ll INTEGER[][], sl STRUCT(x INTEGER)[])

INSERT INTO n VALUES (1, {'a': 1, 'b': 'x'}, MAP {'k': 1}, [1,2], [1,2,3], [[1],[2,3]], [{'x': 1}]), (2, row(5, 'y'), NULL, [], NULL, NULL, NULL)
--> count 2

INSERT INTO n(id, s) VALUES (3, {'b': 'only', 'a': 7}), (4, '{''a'': 9, ''b'': zz}'), (5, NULL)
--> count 3

SELECT id, s::VARCHAR, m::VARCHAR, l::VARCHAR, f::VARCHAR, ll::VARCHAR, sl::VARCHAR FROM n ORDER BY id
--> 1 | {'a': 1, 'b': x} | {k=1} | [1, 2] | [1, 2, 3] | [[1], [2, 3]] | [{'x': 1}]
--> 2 | {'a': 5, 'b': y} | NULL | [] | NULL | NULL | NULL
--> 3 | {'a': 7, 'b': only} | NULL | NULL | NULL | NULL | NULL
--> 4 | {'a': 9, 'b': zz} | NULL | NULL | NULL | NULL | NULL
--> 5 | NULL | NULL | NULL | NULL | NULL | NULL

SELECT id, s, m, l, f FROM n WHERE id = 1
--> 1 | {a=1,b=x} | {k=1} | {1,2} | {1,2,3}

SELECT typeof(s), typeof(m), typeof(l), typeof(f), typeof(ll), typeof(sl) FROM n LIMIT 1
--> STRUCT(a INTEGER, b VARCHAR) | MAP(VARCHAR, INTEGER) | INTEGER[] | INTEGER[3] | INTEGER[][] | STRUCT(x INTEGER)[]

SELECT id FROM n WHERE s.a > 1 ORDER BY s.a DESC
--> 4
--> 3
--> 2

SELECT id FROM n ORDER BY s DESC, id
--> 4
--> 3
--> 2
--> 1
--> 5

SELECT id FROM n WHERE s = {'a': 1, 'b': 'x'}
--> 1

SELECT {'a': 1} < {'a': 2}, [1,2] < [1,3], [1] = [1], (1,2) < (1,3), {'a': 1, 'b': NULL} = {'a': 1, 'b': NULL}
--> TRUE | TRUE | TRUE | TRUE | TRUE

UPDATE n SET s = {'a': 100, 'b': 'u'} WHERE id = 1
--> count 1

UPDATE n SET s.a = 1 WHERE id = 1
--> error 42601 Parser Error: Qualified column names in UPDATE .. SET not supported

INSERT INTO n(id, s) VALUES (9, {'nope': 1})
--> error 42846 Binder Error: STRUCT to STRUCT cast must have at least one matching member, inputs are (STRUCT(nope INTEGER)) and (STRUCT(a INTEGER, b VARCHAR))

INSERT INTO n(id, f) VALUES (9, [1,2])
--> error 22018 Conversion Error: Cannot cast list with length 2 to array with length 3

INSERT INTO n(id, s) VALUES (9, {'a': 'zz', 'b': 'x'})
--> error 22018 Conversion Error: Could not convert string 'zz' to INT32

SELECT {'a': 1, 'b': 2}::STRUCT(a VARCHAR, b DOUBLE)::VARCHAR, {'a': 1}::STRUCT(z INTEGER)::VARCHAR
--> error 42846 Binder Error: STRUCT to STRUCT cast must have at least one matching member, inputs are (STRUCT(a INTEGER)) and (STRUCT(z INTEGER))

SELECT '{"a": 1}'::STRUCT(a INTEGER)::VARCHAR, '{a: 1, b: hello world}'::STRUCT(a INTEGER, b VARCHAR)::VARCHAR, '{k=1, j=2}'::MAP(VARCHAR, INTEGER)::VARCHAR, '[[1,2],[3]]'::INTEGER[][]::VARCHAR
--> {'a': 1} | {'a': 1, 'b': hello world} | {k=1, j=2} | [[1, 2], [3]]

SELECT [{'a': 1}, {'a': 2, 'b': 3}]::VARCHAR, typeof([{'a': 1}, {'a': 2, 'b': 3}])
--> [{'a': 1, 'b': NULL}, {'a': 2, 'b': 3}] | STRUCT(a INTEGER, b INTEGER)[]

SELECT [1, 'a']
--> error 22018 Conversion Error: Could not convert string 'a' to INT32

SELECT [1, [2]]
--> error 42804 Binder Error: Cannot deduce template type 'T' in function: 'list_value(T, T) -> T[]'

SELECT ['a b', 'c,d', 'it''s', '', NULL, 'NULL', ' x ', '[']::VARCHAR, {'a': 'it''s', 'b': ''}::VARCHAR, MAP {'a b': 'c=d'}::VARCHAR
--> [a b, 'c,d', 'it\'s', '', NULL, 'NULL', ' x ', '['] | {'a': 'it\'s', 'b': ''} | {a b='c=d'}

SELECT [DATE '2024-01-01']::VARCHAR, [1.5, 2]::VARCHAR, [true]::VARCHAR, ['\x00'::BLOB]::VARCHAR, [INTERVAL 1 DAY]::VARCHAR, [TIMESTAMP '2024-01-01 01:02:03']::VARCHAR, [1e10]::VARCHAR
--> [2024-01-01] | [1.5, 2.0] | [true] | ['\\x00'] | [1 day] | ['2024-01-01 01:02:03'] | [10000000000.0]

SELECT {'a': 1, 'b': [1,2], 'c': {'d': 'x'}}::JSON, to_json({'a': 1}), to_json([1,2]), MAP {'a': 1}::JSON, to_json((1, 'x'))
--> {"a":1,"b":[1,2],"c":{"d":"x"}} | {"a":1} | [1,2] | {"a":1} | [1,"x"]

SELECT '{"a": 1, "b": [1,2]}'::JSON::STRUCT(a INTEGER, b INTEGER[])::VARCHAR
--> {'a': 1, 'b': [1, 2]}

SELECT a FROM (VALUES ({'x': 1}), ({'x': 2})) t(a)
--> {x=1}
--> {x=2}

SELECT t FROM (VALUES (1, 'a')) t(x, y)
--> {x=1,y=a}

SELECT t.* FROM (SELECT {'a': 1, 'b': 2} AS t)
--> 1 | 2

SELECT n.s.a, n.s FROM n WHERE id = 2
--> 5 | {a=5,b=y}

SELECT array_value(1, 2, 3)::VARCHAR, typeof(array_value(1,2)), [1,2,3]::INTEGER[3]::VARCHAR, [1,2]::INTEGER[3]
--> error 22018 Conversion Error: Cannot cast list with length 2 to array with length 3

SELECT CASE WHEN true THEN [1] ELSE [2.5] END::VARCHAR, coalesce(NULL, {'a': 1})::VARCHAR
--> [1.0] | {'a': 1}

SELECT DISTINCT s.b FROM n ORDER BY 1
--> only
--> u
--> y
--> zz
--> NULL

SELECT s, count(*) FROM n GROUP BY s ORDER BY 1 NULLS FIRST LIMIT 2
--> NULL | 1
--> {a=5,b=y} | 1

SELECT struct_pack(1, 2)
--> error 42883 Binder Error: No function matches the given name and argument types 'struct_pack(INTEGER_LITERAL, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT {'a': 1, 'a': 2}
--> error 42701 Binder Error: Duplicate named argument "a" in function call to "struct_pack"

SELECT {'a': 1}.b
--> error 42703 Binder Error: Could not find key "b" in struct

SELECT hash(1) = hash(1)
--> TRUE

SELECT [x + 1 FOR x IN [1,2,3] IF x > 1]::VARCHAR, [x FOR x IN [3,4]]::VARCHAR, [x + i FOR x, i IN [10,20]]::VARCHAR
--> [3, 4] | [3, 4] | [11, 22]

SELECT x.a FROM (SELECT unnest([{'a': 1}, {'a': 2}]) AS x)
--> 1
--> 2

## Lists and lambdas
SET TimeZone = 'UTC'

SELECT list_value(1, 2, 3)::VARCHAR, list_value()::VARCHAR, typeof([])
--> [1, 2, 3] | [] | "NULL"[]

SELECT len([1,2]), length([1,2]), array_length([1,2]), array_length([[1,2]], 1), list_contains([1,2], 2), list_has([1], 1), array_contains(['a'], 'a'), contains([1,2], 3)
--> 2 | 2 | 2 | 1 | TRUE | TRUE | TRUE | FALSE

SELECT list_position([5,6], 6), list_indexof([5,6], 7), array_position([1], 1), list_position([1, NULL], NULL)
--> 2 | NULL | 1 | 2

SELECT list_append([1], 2)::VARCHAR, array_append([1], 2)::VARCHAR, array_push_back([1], 2)::VARCHAR, list_prepend(0, [1])::VARCHAR, array_prepend(0, [1])::VARCHAR, array_push_front([1], 0)::VARCHAR
--> [1, 2] | [1, 2] | [1, 2] | [0, 1] | [0, 1] | [0, 1]

SELECT list_concat([1], [2], [3])::VARCHAR, list_cat([1], [2])::VARCHAR, array_cat([1], NULL)::VARCHAR, [1] || [2]
--> [1, 2, 3] | [1, 2] | [1] | {1,2}

SELECT list_distinct([1,1,2,NULL]), list_unique([1,1,2,NULL]), list_any_value([NULL, 3]), list_sort([3,1,NULL,2])::VARCHAR, list_sort([3,1,NULL,2], 'DESC')::VARCHAR, list_sort([3,1,NULL,2], 'DESC', 'NULLS FIRST')::VARCHAR, list_reverse_sort([3,1,NULL])::VARCHAR, array_sort([2,1])::VARCHAR, list_grade_up([3,1,2])::VARCHAR
--> {1,2} | 2 | 3 | [1, 2, 3, NULL] | [3, 2, 1, NULL] | [NULL, 3, 2, 1] | [3, 1, NULL] | [1, 2] | [2, 3, 1]

SELECT list_reverse([1,2,3])::VARCHAR, array_reverse([1,2])::VARCHAR, list_slice([1,2,3,4], 2, 3)::VARCHAR, array_slice([1,2,3,4], -2, -1)::VARCHAR, list_slice([1,2,3,4,5], 1, 5, 2)::VARCHAR, [1,2,3,4,5][1:5:2]::VARCHAR, [1,2,3][-2:]::VARCHAR, [1,2,3][:-:-1]::VARCHAR
--> [3, 2, 1] | [2, 1] | [2, 3] | [3, 4] | [1, 3, 5] | [1, 3, 5] | [2, 3] | [3, 2, 1]

SELECT list_extract([1,2], 2), list_element([1,2], 1), array_extract([1,2], 1), [1,2][5], list_resize([1,2], 4)::VARCHAR, list_resize([1,2], 4, 0)::VARCHAR, array_resize([1,2,3], 1)::VARCHAR
--> 2 | 1 | 1 | NULL | [1, 2, NULL, NULL] | [1, 2, 0, 0] | [1]

SELECT list_sum([1,2,3]), list_avg([1,2]), list_min([3,1]), list_max([3,1]), list_count([1,NULL]), list_product([2,3]), list_first([1,2]), list_last([1,2]), list_string_agg(['a','b']), list_median([1,2]), list_stddev_samp([1,2,3]), list_mode([1,1,2]), list_bool_and([true,false]), list_aggregate([1,2,3], 'sum'), list_aggr(['a','b'], 'string_agg', '-'), array_aggregate([1,2], 'max')
--> 6 | 1.5 | 1 | 3 | 1 | 6 | 1 | 2 | a,b | 1.5 | 1 | 1 | FALSE | 6 | a-b | 2

SELECT list_transform([1,2,3], lambda x: x + 1)::VARCHAR, list_apply([1,2], lambda x: x * 2)::VARCHAR, array_transform([1,2], lambda x, i: x * i)::VARCHAR, apply([1], lambda x: 'a')::VARCHAR, list_transform([1], lambda x: x)
--> [2, 3, 4] | [2, 4] | [1, 4] | [a] | {1}

SELECT list_filter([1,2,3], lambda x: x > 1)::VARCHAR, filter([1,2,3], lambda x, i: i > 1)::VARCHAR, array_filter([1], lambda x: false)::VARCHAR
--> [2, 3] | [2, 3] | []

SELECT list_reduce([1,2,3], lambda a, b: a + b), reduce([1,2,3], lambda a, b: a * b, 10), list_reduce([1,2,3], lambda a, b, i: a + b * i), array_reduce(['a','b'], lambda a, b: concat(a, b))
--> 6 | 60 | 14 | ab

SELECT list_reduce([]::INTEGER[], lambda a, b: a + b)
--> error 22023 Parameter Not Allowed Error: Cannot perform list_reduce on an empty input list

SELECT list_transform([1,2], x -> x + 1)
--> error 42601 Binder Error: Deprecated lambda arrow (->) detected. Please transition to the new lambda syntax, i.e.., lambda x, i: x + i, before DuckDB's next release.

SELECT list_transform(NULL::INTEGER[], lambda x: x + 1)::VARCHAR, list_transform([[1,2],[3]], lambda l: list_transform(l, lambda y: y + len(l)))::VARCHAR
--> NULL | [[3, 4], [4]]

SELECT id, list_transform(l, lambda x: x + id)::VARCHAR FROM (VALUES (10, [1,2]), (20, [3])) t(id, l)
--> 10 | [11, 12]
--> 20 | [23]

SELECT list_zip([1,2], ['a','b'])::VARCHAR, list_zip([1,2], [3])::VARCHAR, list_zip([1,2],[3],true)::VARCHAR, typeof(list_zip([1], ['a'])), array_zip([1],[2])::VARCHAR
--> [(1, a), (2, b)] | [(1, 3), (2, NULL)] | [(1, 3)] | TUPLE(INTEGER, VARCHAR)[] | [(1, 2)]

SELECT list_intersect([1,2,3], [2,3,4])::VARCHAR, array_intersect([1],[1])::VARCHAR, list_has_any([1,2],[2]), list_has_all([1,2],[2]), array_has_any([1],[2]), [1,2] && [2], [1,2] @> [2], [1] <@ [1,2], list_overlap([1],[1])
--> error 42883 Catalog Error: Scalar Function with name list_overlap does not exist!

SELECT flatten([[1,2],[3]])::VARCHAR, flatten([[[1]],[[2]]])::VARCHAR, list_where([1,2,3],[true,false,true])::VARCHAR, list_select([10,20,30],[3,1])::VARCHAR
--> [1, 2, 3] | [[1], [2]] | [1, 3] | [30, 10]

SELECT range(3)::VARCHAR, range(1,5)::VARCHAR, range(0,10,3)::VARCHAR, generate_series(1,3)::VARCHAR, range(5,1,-2)::VARCHAR, typeof(range(3))
--> [0, 1, 2] | [1, 2, 3, 4] | [0, 3, 6, 9] | [1, 2, 3] | [5, 3] | BIGINT[]

SELECT range(DATE '2024-01-01', DATE '2024-01-04', INTERVAL 1 DAY)::VARCHAR, generate_series(TIMESTAMP '2024-01-01', TIMESTAMP '2024-01-02', INTERVAL 12 HOUR)::VARCHAR
--> ['2024-01-01 00:00:00', '2024-01-02 00:00:00', '2024-01-03 00:00:00'] | ['2024-01-01 00:00:00', '2024-01-01 12:00:00', '2024-01-02 00:00:00']

SELECT * FROM range(3)
--> 0
--> 1
--> 2

SELECT * FROM range(1, 10, 3) t(i)
--> 1
--> 4
--> 7

SELECT i FROM generate_series(1, 3) AS g(i)
--> 1
--> 2
--> 3

SELECT * FROM range(DATE '2024-01-01', DATE '2024-01-03', INTERVAL 1 DAY)
--> 2024-01-01 00:00:00
--> 2024-01-02 00:00:00

SELECT * FROM generate_series(DATE '2024-01-01', DATE '2024-01-03', INTERVAL 1 DAY) d(d)
--> 2024-01-01 00:00:00
--> 2024-01-02 00:00:00
--> 2024-01-03 00:00:00

SELECT * FROM range(2) WITH ORDINALITY
--> 0 | 1
--> 1 | 2

SELECT * FROM unnest([5,6]) WITH ORDINALITY AS t(x, n)
--> 5 | 1
--> 6 | 2

SELECT * FROM unnest([1,2], [3]) AS u(x, y)
--> error 42883 Binder Error: No function matches the given name and argument types 'unnest(INTEGER[], INTEGER[])'. You might need to add explicit type casts.

SELECT * FROM unnest([{'a': 1, 'b': 2}])
--> {a=1,b=2}

SELECT * FROM unnest([1,2,3]) AS u
--> 1
--> 2
--> 3

SELECT u FROM unnest([1,2]) AS u
--> 1
--> 2

SELECT t.id, u.x FROM (VALUES (1, [1,2]), (2, [])) t(id, l), unnest(t.l) u(x)
--> 1 | 1
--> 1 | 2

SELECT t.id, x FROM (VALUES (1, [1,2]), (2, [])) t(id, l) LEFT JOIN unnest(t.l) u(x) ON true ORDER BY ALL
--> 1 | 1
--> 1 | 2
--> 2 | NULL

SELECT id, unnest(l) AS x FROM (VALUES (1, [1,2]), (2, []), (3, NULL)) t(id, l)
--> 1 | 1
--> 1 | 2

SELECT unnest(l) AS x, count(*) FROM (VALUES ([1,2]), ([2])) t(l) GROUP BY x ORDER BY x
--> 1 | 1
--> 2 | 2

SELECT * FROM (SELECT unnest([3,1,2]) AS x) WHERE x > 1 ORDER BY x
--> 2
--> 3

SELECT unnest([3,1,2]) AS x ORDER BY x
--> 1
--> 2
--> 3

SELECT unnest([1,2]) AS x WHERE x > 1
--> error 0A000 Binder Error: UNNEST not supported here

SELECT max(unnest([1,2]))
--> error 0A000 Binder Error: UNNEST not supported here

SELECT unnest(5)
--> error 42804 Binder Error: UNNEST() can only be applied to lists, structs and NULL, not INTEGER

SELECT array_to_string([1,2,NULL], ','), array_to_string(['a','b'], '-'), string_to_array('a,b', ',')::VARCHAR, list_contains(NULL, 1), list_contains([1], NULL)
--> 1,2 | a-b | [a, b] | NULL | NULL

SELECT array_agg(x)::VARCHAR, list(x ORDER BY x DESC)::VARCHAR FROM (VALUES (1),(2),(NULL)) t(x)
--> [1, 2, NULL] | [2, 1, NULL]

SELECT list_pack(1,2)::VARCHAR, array_indexof([1],1), list_inner_product([1,2],[3,4]), array_distance([1.0,2.0]::DOUBLE[2],[1.0,3.0]::DOUBLE[2]), list_cosine_similarity([1,2],[1,2]), list_distance([1,2],[1,4])
--> [1, 2] | 1 | 11 | 1 | 1 | 2

SELECT list_transform([1,2], lambda x: nope)
--> error 42703 Binder Error: Referenced column "nope" was not found because the FROM clause is missing

SELECT list_nope([1])
--> error 42883 Catalog Error: Scalar Function with name list_nope does not exist!

SELECT list_contains([1,2], 'a')
--> error 22018 Conversion Error: Could not convert string 'a' to INT32

SELECT list_contains([1,2], '2')
--> TRUE

SELECT list_sort([1,2], 'zz')
--> error 0A000 Not implemented Error: Enum value: unrecognized value "ZZ" for enum "OrderType"

SELECT list_contains(5, 1)
--> error 42883 Binder Error: No function matches the given name and argument types 'list_contains(INTEGER_LITERAL, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT [3,1,2].list_sort().list_reverse()::VARCHAR, ('abc').upper(), 'a'.concat('b')
--> [3, 2, 1] | ABC | ab

SELECT 1 IN [1,2], 3 IN (SELECT unnest([1,2])), 1 = ANY([1,2]), 2 = ALL([2,2])
--> TRUE | FALSE | TRUE | TRUE

SELECT list_filter([1,2,3], lambda x: x > (SELECT 1))::VARCHAR
--> error 0A000 Binder Error: subqueries in lambda expressions are not supported

SELECT repeat([1,2], 2)::VARCHAR, list_histogram([1,1,2])::VARCHAR, list_entropy([1,2]), list_arg_max([1,2],[3,4])
--> error 42883 Catalog Error: Scalar Function with name list_arg_max does not exist!

SELECT apply(['a b', 'c'], lambda s: upper(s))::VARCHAR, list_transform([1,2,3], lambda x: CASE WHEN x > 1 THEN 'big' ELSE 'small' END)::VARCHAR
--> [A B, C] | [small, big, big]

## Nested values in tables
SET TimeZone = 'UTC'

SELECT concat([1], [2])::VARCHAR, concat([1], NULL)::VARCHAR
--> [1, 2] | [1]

SELECT concat('a', [1])
--> error 42804 Binder Error: Cannot concatenate types VARCHAR and INTEGER[] - an explicit cast is required

SELECT date(TIMESTAMP '2024-01-01 05:00:00')
--> 2024-01-01

SELECT date('2024-01-01')
--> 2024-01-01

SELECT equi_width_bins(0, 10, 2, true)::VARCHAR, equi_width_bins(0, 10, 3, false)::VARCHAR, equi_width_bins(0, 100, 7, true)::VARCHAR, equi_width_bins(0.0, 1.0, 4, true)::VARCHAR, equi_width_bins(0, 10, 3, true)::VARCHAR
--> [5, 10] | [3, 6, 10] | [10, 20, 30, 40, 50, 60, 70, 80, 90, 100] | [0.2, 0.4, 0.6, 0.8, 1.0] | [5, 10]

SELECT to_json(1e21), to_json(1e-7::DOUBLE), to_json(0.000001::DOUBLE), to_json(123456789.5::DOUBLE), to_json(1::DOUBLE), to_json(1.0::FLOAT), to_json(1.10), to_json(10::HUGEINT)
--> 1e21 | 1e-7 | 0.000001 | 123456789.5 | 1.0 | 1.0 | 1.1 | 10

SELECT typeof('101'::BIT || '1'::BIT), typeof(sum(NULL)), typeof(avg(NULL)), typeof(setseed(0.1))
--> VARCHAR | HUGEINT | DOUBLE | "NULL"

SELECT lag(v IGNORE NULLS) OVER (ORDER BY i), last_value(v IGNORE NULLS) OVER (ORDER BY i), first_value(v) OVER (ORDER BY i), last_value(v RESPECT NULLS) OVER (ORDER BY i) FROM (VALUES (1, 5), (2, NULL), (3, 7)) t(i, v)
--> NULL | 5 | 5 | 5
--> 5 | 5 | 5 | NULL
--> 5 | 7 | 5 | 7

SELECT list_sort([{'a': 2}, {'a': 1}])::VARCHAR, list_distinct([[1],[1],[2]])::VARCHAR, [{'a': 1}] = [{'a': 1}], {'a': 1} IN ({'a': 1}, {'a': 2}), [1,2] IN ([1,2], [3])
--> [{'a': 1}, {'a': 2}] | [[1], [2]] | TRUE | TRUE | TRUE

CREATE TABLE s(id INTEGER, p STRUCT(x INTEGER, y STRUCT(z VARCHAR)), tags VARCHAR[], m MAP(VARCHAR, INTEGER[]))

INSERT INTO s VALUES (1, {'x': 5, 'y': {'z': 'q'}}, ['a','b'], MAP {'k': [1,2]}), (2, {'x': 7, 'y': {'z': 'r'}}, ['b'], MAP {'j': [3]}), (3, NULL, NULL, NULL)
--> count 3

SELECT p.y.z, s.p.y.z, p['y']['z'], m['k'], m['k'][1], tags[1], p.y.* FROM s ORDER BY id
--> error 42601 Parser Error: Did not expect more than one column in front of a star expression

SELECT p.x, count(*) FROM s GROUP BY p.x ORDER BY p.x
--> 5 | 1
--> 7 | 1
--> NULL | 1

SELECT p.y.z || '!' AS w FROM s WHERE p.y.z = 'q' OR 'b' = ANY(tags) ORDER BY w
--> q!
--> r!

SELECT t.tag, count(*) FROM s, unnest(tags) t(tag) GROUP BY ALL ORDER BY ALL
--> a | 1
--> b | 2

SELECT unnest(tags) AS tag, count(*) AS n FROM s GROUP BY tag ORDER BY n DESC, tag
--> b | 2
--> a | 1

SELECT id, unnest(tags), unnest(m.map_keys()) FROM s ORDER BY id
--> 1 | a | k
--> 1 | b | NULL
--> 2 | b | j

SELECT unnest(p) FROM s ORDER BY id
--> 5 | {z=q}
--> 7 | {z=r}
--> NULL | NULL

SELECT unnest(p, recursive := true) FROM s
--> 5 | q
--> 7 | r
--> NULL | NULL

SELECT id, list_transform(tags, lambda x: x || id) FROM s WHERE tags IS NOT NULL
--> 1 | {a1,b1}
--> 2 | {b2}

SELECT list(p.x ORDER BY id DESC)::VARCHAR, max(p).x FROM s
--> [NULL, 7, 5] | 7

SELECT list(s)::VARCHAR FROM s WHERE id = 1
--> [{'id': 1, 'p': {'x': 5, 'y': {'z': q}}, 'tags': [a, b], 'm': {k=[1, 2]}}]

SELECT to_json(s) FROM s WHERE id = 1
--> {"id":1,"p":{"x":5,"y":{"z":"q"}},"tags":["a","b"],"m":{"k":[1,2]}}

SELECT row_to_json(s), s::VARCHAR FROM s WHERE id = 2
--> {"id":2,"p":{"x":7,"y":{"z":"r"}},"tags":["b"],"m":{"j":[3]}} | {'id': 2, 'p': {'x': 7, 'y': {'z': r}}, 'tags': [b], 'm': {j=[3]}}

UPDATE s SET tags = list_append(tags, 'z'), p = struct_update(p, x := 9) WHERE id = 1
--> count 1

SELECT tags::VARCHAR, p::VARCHAR FROM s ORDER BY id
--> [a, b, z] | {'x': 9, 'y': {'z': q}}
--> [b] | {'x': 7, 'y': {'z': r}}
--> NULL | NULL

SELECT * FROM s WHERE tags = ['b']
--> 2 | {x=7,y={z=r}} | {b} | {j={3}}

SELECT id FROM s WHERE list_contains(tags, 'b') AND len(tags) > 1
--> 1

SELECT DISTINCT tags[1:1]::VARCHAR FROM s ORDER BY 1
--> [a]
--> [b]
--> NULL

SELECT a.id FROM s a JOIN s b ON a.p = b.p ORDER BY 1
--> 1
--> 2

CREATE TABLE ct AS SELECT {'a': 1, 'b': [1,2]} AS st, MAP {'x': 1} AS mp, (1, 'x') AS tp

SELECT typeof(st), typeof(mp), typeof(tp) FROM ct
--> STRUCT(a INTEGER, b INTEGER[]) | MAP(VARCHAR, INTEGER) | TUPLE(INTEGER, VARCHAR)

SELECT typeof(x) FROM (SELECT [1,2]::INTEGER[2] AS x)
--> INTEGER[2]

SELECT CAST(ROW(1, 2) AS STRUCT(a INTEGER, b INTEGER)), CAST({'a': 1, 'b': '2'} AS STRUCT(b INTEGER, a VARCHAR))::VARCHAR
--> {a=1,b=2} | {'b': 2, 'a': 1}

SELECT x.a + 1 FROM (VALUES ({'a': 1})) t(x) WHERE x.a BETWEEN 0 AND 5
--> 2

SELECT t.x.a, x FROM (VALUES ({'a': 1})) t(x) ORDER BY x.a
--> 1 | {a=1}

SELECT (SELECT list(i) FROM range(3) t(i))::VARCHAR, ARRAY(SELECT i FROM range(3) t(i))::VARCHAR
--> [0, 1, 2] | [0, 1, 2]

SELECT i, j FROM range(3) a(i), range(i) b(j) ORDER BY ALL
--> 1 | 0
--> 2 | 0
--> 2 | 1

SELECT generate_subscripts([5,6], 1)
--> 1
--> 2

SELECT * FROM (SELECT unnest(range(3)) AS n) WHERE n > 0
--> 1
--> 2

SELECT x, y FROM (SELECT unnest([1,2]) AS x, unnest(['a','b','c']) AS y)
--> 1 | a
--> 2 | b
--> NULL | c

SELECT unnest([[1,2],[3]], recursive := true)
--> 1
--> 2
--> 3

SELECT [[1,2],[3]][1][2], ([1,2,3])[2:], 'hello'[1:2], 'hello'[-3:]
--> 2 | {2,3} | he | llo

SELECT {'a': {'b': [10,20]}}.a.b[2]
--> 20

SELECT list_transform([{'a': 1}, {'a': 2}], lambda s: s.a)
--> {1,2}

SELECT list_filter([{'n': 'x', 'v': 1}, {'n': 'y', 'v': 5}], lambda e: e.v > 2)[1].n
--> y

SELECT list_reduce(['a','b','c'], lambda x, y: x || '-' || y)
--> a-b-c

SELECT [x FOR x IN [1,2,3] IF x % 2 = 1], [lower(x) FOR x IN ['A','B']]
--> {1,3} | {a,b}

SELECT list_transform(range(3), lambda i: i * 2)
--> {0,2,4}

SELECT count(*) FILTER (WHERE x > 1), list(x) FILTER (x > 1) FROM range(4) t(x)
--> 2 | {2,3}

SELECT struct_pack(x := 1, y := [1,2]) AS r, {'k': NULL} AS n, typeof({'k': NULL})
--> {x=1,y={1,2}} | {k=NULL} | STRUCT(k "NULL")

SELECT NULL::STRUCT(a INTEGER), (NULL::STRUCT(a INTEGER)).a, NULL::INTEGER[] || [1]
--> NULL | NULL | NULL

SELECT min(x), max(x) FROM (VALUES ([1,2]), ([1,3]), ([0])) t(x)
--> {0} | {1,3}

SELECT '[1, 2, 3]'::INTEGER[], '[a, b]'::VARCHAR[], '{"x": [1,2]}'::STRUCT(x INTEGER[])::VARCHAR, '(1, abc)'::STRUCT(a INTEGER, b VARCHAR)::VARCHAR
--> {1,2,3} | {a,b} | {'x': [1, 2]} | {'a': 1, 'b': abc}

SELECT 'nope'::INTEGER[]
--> error 22018 Conversion Error: Type VARCHAR with value 'nope' can't be cast to the destination type INTEGER[]

SELECT '{b: 1}'::STRUCT(a INTEGER)
--> error 22018 Conversion Error: Type VARCHAR with value '{b: 1}' can't be cast to the destination type STRUCT(a INTEGER)

SELECT {'a': 1}::INTEGER
--> error 42846 Conversion Error: Unimplemented type for cast (STRUCT(a INTEGER) -> INTEGER)

SELECT [1]::INTEGER
--> error 42846 Conversion Error: Unimplemented type for cast (INTEGER[] -> INTEGER)

SELECT [1] + 1
--> error 42883 Binder Error: No function matches the given name and argument types '+(INTEGER[], INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT {'a': 1} = {'b': 1}
--> FALSE

