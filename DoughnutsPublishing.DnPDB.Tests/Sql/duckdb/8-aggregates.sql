## Aggregates and windows
SET TimeZone = 'UTC'

CREATE TABLE t(g INTEGER, v INTEGER, s VARCHAR, d DOUBLE, dt DATE)

INSERT INTO t VALUES (1, 10, 'a', 1.5, '2024-01-01'), (1, 20, 'b', 2.5, '2024-01-03'), (2, 30, 'c', NULL, '2024-01-02'), (2, NULL, 'd', 4.5, NULL), (2, 30, 'c', 0.5, '2024-01-05')
--> count 5

SELECT arg_max(s, v), argmax(s, v), max_by(s, v), arg_min(s, v), min_by(s, d), arg_max(s, v, 2)::VARCHAR, max(v, 2)::VARCHAR, min(v, 2)::VARCHAR, arg_max_null(s, v) FROM t
--> c | c | c | a | c | [c, c] | [30, 30] | [10, 20] | c

SELECT first(v), last(s), any_value(d), arbitrary(v), first(v ORDER BY v DESC), last(d ORDER BY d), list(v)::VARCHAR, array_agg(s ORDER BY s DESC)::VARCHAR, list(DISTINCT v ORDER BY v)::VARCHAR, string_agg(s, '-' ORDER BY s), string_agg(DISTINCT s), group_concat(s, ';'), listagg(s, ',') FROM t
--> 10 | c | 1.5 | 10 | 30 | NULL | [10, 20, 30, NULL, 30] | [d, c, c, b, a] | [10, 20, 30, NULL] | a-b-c-c-d | a,b,c,d | a;b;c;d;c | a,b,c,d,c

SELECT median(v), median(d), quantile_cont(d, 0.5), quantile_disc(v, 0.5), quantile_cont(v, [0.25, 0.75])::VARCHAR, quantile(v, 0.9), percentile_cont(0.5) WITHIN GROUP (ORDER BY v), percentile_disc(0.5) WITHIN GROUP (ORDER BY v), mode(v), mode(s), mad(v), approx_quantile(v, 0.5), approx_count_distinct(v), median(dt), quantile_disc(s, 0.5) FROM t
--> 25 | 2 | 2 | 20 | [17.5, 30.0] | 30 | 25 | 20 | 30 | c | 5 | 25 | 3 | 2024-01-02 12:00:00 | c

SELECT regr_slope(v, d), regr_intercept(v, d), regr_r2(v, d), regr_count(v, d), regr_avgx(v, d), regr_avgy(v, d), regr_sxx(v, d), regr_syy(v, d), regr_sxy(v, d) FROM t
--> -5.000000000000001 | 27.5 | 0.25 | 3 | 1.5 | 20 | 2 | 200 | -10

SELECT g, sum(v) FILTER (WHERE s <> 'a'), count(*) FILTER (v > 10), count(DISTINCT s), sum(DISTINCT v), count(v) FROM t GROUP BY g ORDER BY g
--> 1 | 20 | 1 | 2 | 30 | 2
--> 2 | 60 | 2 | 2 | 30 | 2

SELECT sum(v) , avg(v), min(s), max(dt), sum(d), count() FROM t WHERE false
--> NULL | NULL | NULL | NULL | NULL | 0

SELECT list(v), arg_max(s, v), first(v), count_if(v > 1), string_agg(s), histogram(v), median(v), bool_and(true) FROM t WHERE false
--> NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL

SELECT map(list(s), list(v))::VARCHAR FROM t WHERE v < 30
--> {a=10, b=20}

SELECT bitstring_agg(v, 10, 30)::VARCHAR, weighted_avg(v, d), wavg(v, d), histogram_exact(v, [10, 20])::VARCHAR, histogram(v, [15, 25])::VARCHAR FROM t
--> 100000000010000000001 | 17.77777777777778 | 17.77777777777778 | {10=1, 20=1, 2147483647=2} | {15=1, 25=1, 2147483647=2}

SELECT list({'s': s, 'v': v})::VARCHAR FROM t WHERE g = 1
--> [{'s': a, 'v': 10}, {'s': b, 'v': 20}]

SELECT sum(x), typeof(sum(x)), typeof(avg(x)), typeof(median(x)), typeof(quantile_disc(x, 0.5)) FROM (VALUES (1.5), (2.25)) t(x)
--> 3.75 | DECIMAL(38,2) | DOUBLE | DECIMAL(3,2) | DECIMAL(3,2)

SELECT list(x), typeof(list(x)), typeof(mode(x)), typeof(arg_max(x, x)), typeof(histogram(x)), typeof(max(x, 1)) FROM (VALUES (1), (2)) t(x)
--> {1,2} | INTEGER[] | INTEGER | INTEGER | MAP(INTEGER, UBIGINT) | INTEGER[]

SELECT quantile_cont(v, 2) FROM t
--> error 22003 Binder Error: QUANTILE can only take parameters in the range [-1, 1]

SELECT nope(v) FROM t
--> error 42883 Catalog Error: Scalar Function with name nope does not exist!

SELECT sum(s) FROM t
--> error 42883 Binder Error: No function matches the given name and argument types 'sum(VARCHAR)'. You might need to add explicit type casts.

SELECT median(s) FROM t
--> c

SELECT any_value(v), first(v) FROM (VALUES (NULL::INTEGER), (5)) t(v)
--> 5 | NULL

SELECT sum(v) AS "Total", count(*) n FROM t HAVING count(*) > 1
--> 90 | 5

## Single questions
SET TimeZone = 'UTC'

SELECT [1,2,3,4,5][5:1:-2]::VARCHAR, [1,2,3,4,5][1:5:-2]::VARCHAR, [1,2,3,4,5][:-:-2]::VARCHAR, [1,2,3,4,5][4:-:-1]::VARCHAR, [1,2,3,4,5][2:4:-1]::VARCHAR, [1,2,3,4,5][:3:-1]::VARCHAR
--> [5, 3, 1] | [] | [5, 3, 1] | [4, 3, 2, 1] | [] | [5, 4, 3]

SELECT [1,2,3][1:2:0]::VARCHAR
--> error 22023 Invalid Input Error: Slice step cannot be zero

SELECT 'abcde'[1:4:2]
--> error 0A000 Not implemented Error: Slice with steps has not been implemented for string types, you can consider rewriting your query as follows:

SELECT substring('hello', 2, 3), substring('hello', -3), substring('hello' FROM 2 FOR 2), array_extract('abc', 2), 'abc'[2], bit_length('abc'), octet_length('a'::BLOB), left_grapheme('abc', 1), right_grapheme('abc', 1), length_grapheme('abc'), substring_grapheme('abc', 2, 1)
--> ell | llo | el | b | b | 24 | 1 | a | c | 3 | b

SELECT trim(BOTH 'x' FROM 'xax'), trim('xax', 'x'), trim(LEADING 'x' FROM 'xax')
--> a | a | ax

SELECT concat_ws('-', 'a', NULL, 'b', 1), concat_ws(NULL, 'a'), repeat('ab', 3), reverse('abc'), lpad('a', 3, '-'), rpad('abcd', 2, '-'), lpad('7', 3, '0'), repeat('a', -1)
--> a-b-1 | NULL | ababab | cba | --a | ab | 007 | 

SELECT repeat([1,2], 2)::VARCHAR, list_histogram([1,1,2])::VARCHAR, list_entropy([1,2]), list_any_value([1]), array_slice('hello', 2, 3), list_grade_up([30,10,20])::VARCHAR, list_cosine_distance([1,0],[0,1]), array_cross_product([1.0,0,0]::DOUBLE[3],[0,1.0,0]::DOUBLE[3])::VARCHAR, list_negative_inner_product([1,2],[3,4])
--> [1, 2, 1, 2] | {1=2, 2=1} | 1 | 1 | el | [2, 3, 1] | 1 | [0.0, 0.0, 1.0] | -11

SELECT list_intersect([1,2,3], [2,3,4])::VARCHAR, list_has_any([1,2],[2]), list_has_all([1,2],[2]), [1,2] && [2], [1,2] @> [2], [1] <@ [1,2]
--> [2, 3] | TRUE | TRUE | TRUE | TRUE | TRUE

SELECT e(), equi_width_bins(0, 10, 2, true)::VARCHAR, equi_width_bins(0, 10, 3, false)::VARCHAR, isfinite(1.0), nvl(NULL, 2), if(true, 1, 2)
--> error 42883 Catalog Error: Scalar Function with name e does not exist!

SELECT if(false, 1, 'x'), ifnull(NULL, 3), coalesce(NULL, 1), nullif(1, 2)
--> error 22018 Conversion Error: Could not convert string 'x' to INT32

SELECT sha256('a'::BLOB), length('abc'::BLOB), ('ab'::BLOB || 'c'::BLOB)::VARCHAR, repeat('ab'::BLOB, 2)::VARCHAR, md5('a'::BLOB), uuid_extract_version('0190b0f5-0000-7000-8000-000000000000'::UUID), uuid_extract_timestamp('0190b0f5-0000-7000-8000-000000000000'::UUID)::VARCHAR
--> error 42883 Binder Error: No function matches the given name and argument types 'length(BLOB)'. You might need to add explicit type casts.

SELECT enum_first(NULL::ENUM('a','b')), enum_last(NULL::ENUM('a','b')), enum_range(NULL::ENUM('a','b'))::VARCHAR, enum_code('b'::ENUM('a','b')), typeof('a'::ENUM('a','b')), enum_range_boundary('a'::ENUM('a','b'), NULL)::VARCHAR
--> a | b | [a, b] | 1 | ENUM('a', 'b') | [a, b]

SELECT 'zz'::ENUM('a','b')
--> error 22018 Conversion Error: Could not convert string 'zz' to ENUM('a', 'b')

SELECT age(TIMESTAMP '2024-03-01', TIMESTAMP '2024-01-31')::VARCHAR, age(DATE '2024-03-01', DATE '2023-01-15')::VARCHAR, (INTERVAL '1 year 2 months 3 days 4 hours')::VARCHAR, normalized_interval(INTERVAL 40 DAY)::VARCHAR
--> 1 month 1 day | 1 year 1 month 17 days | 1 year 2 months 3 days 04:00:00 | 1 month 10 days

SELECT to_days(3)::VARCHAR, (TIMESTAMP '2024-01-02 03:00:00' - TIMESTAMP '2024-01-01')::VARCHAR, (INTERVAL 1 MONTH * 3)::VARCHAR, DATE '2024-01-05' - DATE '2024-01-01'
--> 3 days | 1 day 03:00:00 | 3 months | 4

SELECT year('2024-01-01')
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "year(STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT date_trunc('nope', DATE '2024-01-01')
--> error 22023 Conversion Error: extract specifier "nope" not recognized

SELECT date_part('year', NULL::DATE), strftime(NULL::DATE, '%Y'), last_day(NULL), age(NULL::DATE, DATE '2024-01-01')
--> NULL | NULL | NULL | NULL

SELECT format('{}', 1.5), format('{}', DATE '2024-01-01'), format('{:d}', 5), format('{:8.3f}|{:<8}|{:+d}', 3.14159, 42, 5), format('{:e}', 12345.678), format('{:_}', 1234567), format('{:s}', 'x'), format('{:b}', 5), format('{:X}', 255), format('{:,.2f}', 1234567.891), printf('%s', 1.5), printf('%5.2f%%', 12.345), printf('%x %X %o', 255, 255, 8), printf('%e', 12345.678), printf('%+d', 5), printf('%c', 65), format('{}', true), format('{:.3}', 'abcdef')
--> error 22023 Invalid Input Error: Invalid type specifier "s" for formatting a value of type float

SELECT format('{} {}', 1)
--> error 22023 Invalid Input Error: Argument index "1" out of range

SELECT format('{:d}', 'x')
--> error 22023 Invalid Input Error: Invalid type specifier "d" for formatting a value of type string

SELECT json_set('{"a": 1}'::JSON, '$.b', 2::JSON), json_remove('{"a": 1, "b": 2}', '$.a')
--> {"a":1,"b":2} | {"b":2}

SELECT json_remove('{"a": 1, "b": 2}'::JSON, '$.a')
--> {"b":2}

SELECT json_extract('{"a": 1}', NULL), json_extract(NULL, '$.a'), json_type(NULL), '{"a":1}'::JSON->'b' IS NULL, json_array(), json_object()
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT json_object('a')
--> error 42883 Binder Error: json_object() requires an even number of arguments

SELECT to_json([{'a': DATE '2024-01-01'}]), to_json(INTERVAL 1 DAY), to_json(1.5::DOUBLE), to_json(1e20), to_json('a"b'), to_json('{"x":1}'::JSON), to_json('\x01'::BLOB), to_json('b'::ENUM('a','b')), to_json(union_value(n := 1))
--> [{"a":"2024-01-01"}] | "1 day" | 1.5 | 100000000000000000000.0 | "a\"b" | {"x":1} | "\\x01" | "b" | {"n":1}

SELECT json_keys('{"a": {"c": 1}}', 'a')::VARCHAR, json_type('{"a": 1}', ['a', 'b'])::VARCHAR, json_exists('{"a":1}', 'b'), json_valid(NULL)
--> [c] | [UBIGINT, NULL] | FALSE | NULL

SELECT current_setting('threads') IS NOT NULL, current_query() IS NOT NULL, current_schemas(true)::VARCHAR, hash(1) <> hash(2), typeof(hash(1)), typeof(current_query())
--> TRUE | TRUE | [main, main, main, pg_catalog] | TRUE | UBIGINT | VARCHAR

SELECT union_tag(x)::VARCHAR, union_extract(x, 'nope') FROM (SELECT union_value(a := 1) AS x)
--> error 42703 Binder Error: Could not find key "nope" in union

SELECT struct_contains({'a': 1}, 1), struct_keys((1, 2))::VARCHAR
--> error 42804 Binder Error: "struct_contains" can only be used on unnamed structs

SELECT struct_keys((1, 2))::VARCHAR
--> error 22023 Invalid Input Error: struct_keys() expects a STRUCT argument

SELECT (1, 2)[3]
--> error 42703 Binder Error: Key index 3 for struct_extract out of range - expected an index between 1 and 2

SELECT struct_extract((1,2), 1), struct_extract_at({'a': 5}, 1), array_extract({'a': 5}, 'a'), element_at(MAP {'a': 1}, 'b')::VARCHAR, map_extract_value(MAP {'a': 1}, 'a')
--> 1 | 5 | 5 | [] | 1

SELECT map_contains_value(MAP {'a': 1}, 1), map_contains_entry(MAP {'a': 1}, 'a', 1), map_entries(MAP {1: 'x'})::VARCHAR, map_values(MAP {1: 'x'}), len(MAP {1: 'x'}), MAP()::VARCHAR
--> error 42883 Binder Error: No function matches the given name and argument types 'len(MAP(INTEGER, VARCHAR))'. You might need to add explicit type casts.

SELECT list_transform([1,2,3], lambda x: list_sum([x, 1]))::VARCHAR, [1,2,3].list_transform(lambda x: x + 1)::VARCHAR, list_filter(['a', NULL], lambda x: x IS NOT NULL)::VARCHAR
--> [2, 3, 4] | [2, 3, 4] | [a]

SELECT list_transform([1], lambda x, y, z: x)
--> error 42601 Binder Error: This lambda function only supports up to two lambda parameters!

SELECT list_transform(5, lambda x: x)
--> error 42804 Binder Error: Invalid LIST argument during lambda function binding!

SELECT list_aggregate([1,2], 'nope')
--> error 42883 Catalog Error: Aggregate Function with name nope does not exist!

SELECT list_aggregate([1,2,3], 'sum'), list_aggr(['a','b'], 'string_agg', '-'), array_aggregate([1,2], 'max'), list_sum(NULL), list_sum([]), list_sum([NULL]), list_count(NULL::INTEGER[])
--> 6 | a-b | 2 | NULL | NULL | NULL | NULL

SELECT list_sum(['a'])
--> error 42883 Binder Error: No matching aggregate function

SELECT upper(NULL), length(NULL), concat(NULL, 'a'), replace('aaa', 'a', NULL), contains(NULL, 'a'), hex(NULL::VARCHAR)
--> NULL | NULL | a | NULL | NULL | NULL

SELECT to_base(10, 1)
--> error 22023 Invalid Input Error: 'to_base' radix must be between 2 and 36

SELECT chr(8364), ascii(''), unicode(''), ord('€'), hex('\xFF'::BLOB), to_hex(-1), bin(-1), bin('a'), unhex('zz')
--> error 22023 Invalid Input Error: Invalid input for hex digit: z

SELECT regexp_matches('ABC', 'b', 'i'), regexp_replace('aaa', 'a', 'b', 'gi'), regexp_extract('abc', '(b)(c)?(d)?', 3), regexp_extract('abc', '(b)', 5)
--> TRUE | bbb |  | 

SELECT regexp_matches('a', '(')
--> error 2201B Invalid Input Error: missing ): (

SELECT parse_path('C:\a\b.txt', 'backslash')::VARCHAR, parse_filename('a/b.tar.gz', true), parse_dirname('b.csv'), parse_dirpath('b.csv'), parse_dirname('a/b/c.csv'), parse_filename('a\b.csv', false, 'backslash')
--> ['C:', a, b.txt] | b.tar |  |  | a | b.csv

SELECT TRY(error('x')), bar(3, 0, 10), TRY(CAST('x' AS DATE)), is_histogram_other_bin(5)
--> error 42601 Binder Error: TRY can not be used in combination with a volatile function

