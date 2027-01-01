## Strings and numbers
SET TimeZone = 'UTC'

SELECT concat_ws('-', 'a', NULL, 'b', 1), concat_ws(NULL, 'a'), concat('a', [1], 2), repeat('ab', 3), reverse('abc'), lpad('a', 3, '-'), rpad('abcd', 2, '-'), lpad('7', 3, '0')
--> error 42804 Binder Error: Cannot concatenate types VARCHAR, INTEGER[] and INTEGER - an explicit cast is required

SELECT split('a-b-c', '-')::VARCHAR, string_split('a b', ' ')::VARCHAR, str_split('abc', '')::VARCHAR, split_part('a-b-c', '-', 2), split_part('a-b', '-', -1), split_part('a', '-', 5), string_split_regex('a1b22c', '[0-9]+')::VARCHAR, regexp_split_to_array('a b', ' ')::VARCHAR, str_split_regex('a,b', ',')::VARCHAR
--> [a, b, c] | [a, b] | [a, b, c] | b | b |  | [a, b, c] | [a, b] | [a, b]

SELECT regexp_replace('hello', 'l', 'L'), regexp_replace('hello', 'l', 'L', 'g'), regexp_replace('abc', '(b)', '[\1]'), regexp_extract('abc123', '[0-9]+'), regexp_extract('abc123', '([a-z]+)([0-9]+)', 2), regexp_extract('abc', 'z'), regexp_extract('ab12', '([a-z]+)([0-9]+)', ['l', 'd'])::VARCHAR, regexp_extract_all('a1b2', '[0-9]')::VARCHAR, regexp_extract_all('a1b2', '([a-z])([0-9])', 2)::VARCHAR, regexp_escape('a.b')
--> heLlo | heLLo | a[b]c | 123 | 123 |  | {'l': ab, 'd': 12} | [1, 2] | [1, 2] | a\.b

SELECT contains('abc', 'b'), prefix('abc', 'a'), suffix('abc', 'c'), ends_with('abc', 'c'), starts_with('abc', 'b'), instr('abc', 'c'), position('b' IN 'abc'), strpos('a', 'z')
--> TRUE | TRUE | TRUE | TRUE | FALSE | 3 | 2 | 0

SELECT ascii('A'), chr(65), unicode('é'), ord('a'), hex('abc'), hex(255), unhex('616263'), to_hex(10), from_hex('41'), bin(5), to_binary(5), unbin('101'), to_base(255, 16), to_base(5, 2, 8), md5('a'), sha256('a'), sha1('a')
--> 65 | A | 233 | 97 | 616263 | FF | X'616263' | A | X'41' | 101 | 101 | X'05' | FF | 00000101 | 0cc175b9c0f1b6a831c399e269772661 | ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb | 86f7e437faa5a7fce15d1ddcb9eaeaea377667b8

SELECT base64('abc'::BLOB), to_base64('abc'::BLOB), from_base64('YWJj'), encode('é'), decode('\xC3\xA9'::BLOB), url_encode('a b&c'), url_decode('a%20b')
--> YWJj | YWJj | X'616263' | X'C3A9' | é | a%20b%26c | a b

SELECT format('{} {}', 'a', 1), format('{:.2f}', 3.14159), format('{1} {0}', 'a', 'b'), format('{:05d}', 42), format('{:,}', 1234567), format('{:>5}|{:<5}|{:^5}', 'a', 'b', 'c'), format('{:x}', 255), printf('%d %s %.1f', 1, 'a', 2.55), printf('%05d|%-5s|%x', 42, 'a', 255), printf('%,d', 1234567), format('{{}}')
--> a 1 | 3.14 | b a | 00042 | 1,234,567 |     a|b    |  c   | ff | 1 a 2.5 | 00042|a    |ff | 1,234,567 | {}

SELECT strip_accents('héllo'), translate('abc', 'ab', 'xy'), levenshtein('kitten', 'sitting'), editdist3('a', 'b'), damerau_levenshtein('ab', 'ba'), hamming('abc', 'abd'), mismatches('abc', 'abd'), jaccard('ab', 'bc'), jaro_similarity('abc', 'abd'), jaro_winkler_similarity('abc', 'abd')
--> hello | xyc | 3 | 1 | 1 | 1 | 1 | 0.3333333333333333 | 0.7777777777777777 | 0.8222222222222222

SELECT left('hello', 2), right('hello', 2), left('hello', -1), right('hello', -1), left_grapheme('abc', 1), length_grapheme('é'), substring_grapheme('abc', 2, 1), substring('hello', 2, 3), substring('hello', -3), substring('hello' FROM 2 FOR 2), array_extract('abc', 2), 'abc'[2], bit_length('abc'), octet_length('é'::BLOB)
--> error 22018 Conversion Error: Invalid byte encountered in STRING -> BLOB conversion of string "é". All non-ascii characters must be escaped with hex codes (e.g. \xAA)

SELECT trim('  a '), trim('xax', 'x'), ltrim('xxa', 'x'), rtrim('axx', 'x'), trim(BOTH 'x' FROM 'xax'), lower('ABC'), upper('é'), initcap('hello world')
--> error 42883 Catalog Error: Scalar Function with name initcap does not exist!

SELECT bar(5, 0, 10, 10), nfc_normalize('é'), format_bytes(1234567), formatReadableSize(1234567), formatReadableDecimalSize(1234567), parse_path('/a/b.csv')::VARCHAR, parse_filename('/a/b.csv'), parse_filename('/a/b.csv', true), parse_dirname('/a/b.csv'), parse_dirpath('/a/b.csv'), like_escape('a%', 'a$%', '$'), 'a' ~~ 'a', overlay('abcdef' PLACING 'zz' FROM 2 FOR 3)
--> █████      | é | 1.1 MiB | 1.1 MiB | 1.2 MB | [/, a, b.csv] | b.csv | b | / | /a | TRUE | TRUE | azzef

SELECT overlay('abcdef', 'zz', 2, 3), insert('abc', 1, 1, 'z')
--> error 42883 Catalog Error: Scalar Function with name insert does not exist!

SELECT even(3), even(-1.5), ceil(1.2), floor(-1.2), trunc(1.9), round(2.567, 2), round(1234, -2), sign(-3), abs(-5), gcd(12, 18), lcm(4, 6), greatest(1,2), least(1,2), gamma(5), lgamma(5), nextafter(1::DOUBLE, 2::DOUBLE), signbit(-1.0), xor(5, 3), bit_count(7), setseed(0.5), exp(1), pow(2,10), 2**3, 2^3, @(-3), factorial(5), 5!, cot(1.0), ln(2), log(100), log2(8), mod(7,3), add(1,2), multiply(2,3), subtract(5,1), divide(7,2)
--> 4 | -2 | 2 | -2 | 1 | 2.57 | 1200 | -1 | 5 | 6 | 12 | 2 | 1 | 24 | 3.1780538303479458 | 1.0000000000000002 | TRUE | 6 | 3 | NULL | 2.718281828459045 | 1024 | 8 | 8 | 3 | 120 | 120 | 0.6420926159343306 | 0.6931471805599453 | 2 | 3 | 1 | 3 | 6 | 4 | 3

SELECT isnan('nan'::DOUBLE), isinf('inf'::DOUBLE), isfinite(1.0), width_bucket(5, 0, 10, 5), equi_width_bins(0, 10, 2, true)::VARCHAR, random() < 1, floor(random()) , pi(), e()
--> error 42883 Catalog Error: Scalar Function with name width_bucket does not exist!

SELECT if(true, 1, 2), iff(false, 1, 2), ifnull(NULL, 3), nullif(1,1), nvl(NULL, 2), coalesce(NULL, 1), error('boom')
--> error 42883 Catalog Error: Scalar Function with name iff does not exist!

SELECT error('boom')
--> error 22023 Invalid Input Error: boom

SELECT bitstring('101', 6)::VARCHAR, get_bit('101'::BIT, 0), set_bit('101'::BIT, 1, 1)::VARCHAR, bit_position('1'::BIT, '001'::BIT), bit_count('101'::BIT), '101'::BIT & '110'::BIT, ~('101'::BIT), '101'::BIT || '1'::BIT, '101'::BIT << 1, '101'::BIT | '010'::BIT, xor('101'::BIT, '111'::BIT)
--> 000101 | 1 | 111 | 3 | 2 | 100 | 010 | 1011 | 010 | 111 | 010

SELECT uuid_extract_version('0190b0f5-0000-7000-8000-000000000000'::UUID), uuid_extract_timestamp('0190b0f5-0000-7000-8000-000000000000'::UUID) IS NOT NULL, sha512('a')
--> error 42883 Catalog Error: Scalar Function with name sha512 does not exist!

SELECT TRY(1//0), TRY(CAST('a' AS INTEGER)), try_cast('a' AS INTEGER), 5 // 2, -5 // 2, -5 % 3
--> NULL | NULL | NULL | 2 | -2 | -2

SELECT substring('héllo', 2, 1), length('héllo'), strlen('héllo'), 'a' < 'B', 'a' COLLATE NOCASE = 'A', lower('ÀÉ'), 'abc' LIKE 'A%', 'abc' ILIKE 'A%', 'abc' SIMILAR TO 'a.*', 'abc' GLOB 'a*', 'abc' ~ 'b', 'abc' !~ 'b', 'abc' ^@ 'a'
--> é | 5 | 6 | FALSE | TRUE | àé | FALSE | TRUE | TRUE | TRUE | TRUE | FALSE | TRUE

SELECT sha256('a'::BLOB), length('abc'::BLOB), 'ab'::BLOB || 'c'::BLOB, substring('abc'::BLOB, 2), 'abc'::BLOB[1:2], repeat('ab'::BLOB, 2), ('abc'::BLOB)::VARCHAR
--> error 42601 Parser Error: Subscript/slice cannot be applied directly after a cast operator (e.g. x::TYPE[1:3] is not allowed). Wrap the cast in parentheses: (x::TYPE)[1:3]

SELECT unaccent('é')
--> error 42883 Catalog Error: Scalar Function with name unaccent does not exist!

SELECT string_split(NULL, ',') , repeat('a', -1), chr(-1)
--> error 22023 Invalid Input Error: Invalid UTF8 Codepoint -1

SELECT split_part('a-b', '', 1), lpad('abc', 2, ''), lpad('a', 5, '')
--> error 22023 Invalid Input Error: Insufficient padding in LPAD.

## Dates and times
SET TimeZone = 'UTC'

SELECT date_part('year', DATE '2024-02-29'), extract(month FROM DATE '2024-02-29'), year(DATE '2024-02-29'), month(DATE '2024-02-29'), day(DATE '2024-02-29'), dayofmonth(DATE '2024-02-29'), dayofweek(DATE '2024-03-03'), isodow(DATE '2024-03-03'), weekday(DATE '2024-03-03'), dayofyear(DATE '2024-02-29'), week(DATE '2024-12-30'), weekofyear(DATE '2024-12-30'), isoyear(DATE '2024-12-30'), yearweek(DATE '2024-12-30'), quarter(DATE '2024-05-01'), century(DATE '2024-01-01'), decade(DATE '2024-01-01'), millennium(DATE '2024-01-01'), era(DATE '2024-01-01'), julian(DATE '2024-01-01')
--> 2024 | 2 | 2024 | 2 | 29 | 29 | 0 | 7 | 0 | 60 | 1 | 1 | 2025 | 202501 | 2 | 21 | 202 | 3 | 1 | 2460311

SELECT hour(TIMESTAMP '2024-01-01 13:14:15.678901'), minute(TIMESTAMP '2024-01-01 13:14:15'), second(TIMESTAMP '2024-01-01 13:14:15.6'), millisecond(TIMESTAMP '2024-01-01 13:14:15.678901'), microsecond(TIMESTAMP '2024-01-01 13:14:15.678901'), nanosecond(TIMESTAMP '2024-01-01 13:14:15.678901'), epoch(TIMESTAMP '2024-01-01 00:00:00.5'), epoch_ms(TIMESTAMP '2024-01-01'), epoch_us(TIMESTAMP '2024-01-01'), epoch_ns(TIMESTAMP '2024-01-01'), epoch_ms(1704067200000), extract(epoch FROM TIMESTAMP '2024-01-01'), extract(dow FROM DATE '2024-01-01')
--> 13 | 14 | 15 | 15678 | 15678901 | 15678901000 | 1704067200.5 | 1704067200000 | 1704067200000000 | 1704067200000000000 | 2024-01-01 00:00:00 | 1704067200 | 1

SELECT date_part(['year', 'month'], DATE '2024-02-29')::VARCHAR, date_part('nope', DATE '2024-01-01')
--> error 22023 Conversion Error: extract specifier "nope" not recognized

SELECT date_part(['year', 'month'], DATE '2024-02-29')::VARCHAR
--> {'year': 2024, 'month': 2}

SELECT date_part('hour', INTERVAL 25 HOUR), extract(day FROM INTERVAL 3 DAY), year(INTERVAL 14 MONTH), month(INTERVAL 14 MONTH), epoch(INTERVAL 1 DAY), hour(TIME '13:14:15'), date_part('minute', TIME '13:14:15')
--> 25 | 3 | 1 | 2 | 86400 | 13 | 14

SELECT date_trunc('month', DATE '2024-02-29'), date_trunc('hour', TIMESTAMP '2024-01-01 13:14:15'), datetrunc('week', DATE '2024-02-29'), date_trunc('quarter', DATE '2024-05-15'), date_trunc('decade', DATE '2024-05-15'), date_trunc('day', INTERVAL '3 days 5 hours'), date_trunc('second', TIMESTAMP '2024-01-01 13:14:15.678'), date_trunc('month', TIMESTAMPTZ '2024-02-29 12:00:00+00')
--> 2024-02-01 00:00:00 | 2024-01-01 13:00:00 | 2024-02-26 00:00:00 | 2024-04-01 00:00:00 | 2020-01-01 00:00:00 | 3.00:00:00 | 2024-01-01 13:14:15 | 2024-02-01 00:00:00+00:00

SELECT date_diff('day', DATE '2024-01-01', DATE '2024-02-01'), datediff('month', DATE '2024-01-31', DATE '2024-02-01'), date_diff('year', DATE '2023-12-31', DATE '2024-01-01'), date_sub('month', DATE '2024-01-31', DATE '2024-02-29'), datesub('day', TIMESTAMP '2024-01-01 12:00:00', TIMESTAMP '2024-01-02 11:00:00'), date_diff('hour', TIMESTAMP '2024-01-01 00:59:00', TIMESTAMP '2024-01-01 01:01:00'), date_diff('week', DATE '2024-01-01', DATE '2024-01-15'), date_diff('minute', TIME '01:00:00', TIME '02:00:00')
--> 31 | 1 | 1 | 1 | 0 | 1 | 2 | 60

SELECT date_add(DATE '2024-01-31', INTERVAL 1 MONTH), DATE '2024-01-31' + INTERVAL 1 MONTH, DATE '2024-01-31' + 1, TIMESTAMP '2024-01-01' - INTERVAL '1 day', date_add(TIMESTAMP '2024-01-01', INTERVAL 1 HOUR)
--> 2024-02-29 00:00:00 | 2024-02-29 00:00:00 | 2024-02-01 | 2023-12-31 00:00:00 | 2024-01-01 01:00:00

SELECT strftime(TIMESTAMP '2024-02-03 04:05:06.789', '%Y-%m-%d %H:%M:%S.%f'), strftime(DATE '2024-02-03', '%a %A %b %B %d %-d %m %-m %y %Y %j %-j %U %W %V %G %u %w'), strftime(TIMESTAMP '2024-02-03 14:05:06.789', '%I %-I %p %-H %-M %-S %g %n %% %c | %x | %X'), strftime('%Y', DATE '2024-01-01')
--> 2024-02-03 04:05:06.789000 | Sat Saturday Feb February 03 3 02 2 24 2024 034 34 04 05 05 2024 6 6 | 02 2 PM 14 5 6 789 789000000 % 2024-02-03 14:05:06 | 2024-02-03 | 14:05:06 | 2024

SELECT strftime(TIMESTAMP '2024-02-03 04:05:06.789', '%z %Z|%L|%s')
--> error 22023 Invalid Input Error: Failed to parse format specifier %z %Z|%L|%s: Unrecognized format for strftime/strptime: %L

SELECT strptime('2024-02-03 04:05', '%Y-%m-%d %H:%M'), strptime('3 Feb 2024', '%d %b %Y'), strptime('02/03/24 1:05 PM', '%m/%d/%y %I:%M %p'), try_strptime('nope', '%Y'), strptime('2024-01-01', ['%d/%m/%Y', '%Y-%m-%d'])
--> 2024-02-03 04:05:00 | 2024-02-03 00:00:00 | 2024-02-03 13:05:00 | NULL | 2024-01-01 00:00:00

SELECT strptime('nope', '%Y')
--> error 22023 Invalid Input Error: Could not parse string "nope" according to format specifier "%Y"

SELECT strptime('2024-02-03 04:05:06.789+02', '%Y-%m-%d %H:%M:%S.%f%z')
--> 2024-02-03 02:05:06.789+00:00

SELECT last_day(DATE '2024-02-01'), monthname(DATE '2024-02-01'), dayname(DATE '2024-02-01'), make_date(2024, 2, 29), make_time(1, 2, 3.5), make_timestamp(2024, 2, 3, 4, 5, 6.5), make_timestamp(1704067200000000), make_timestamptz(2024, 1, 1, 0, 0, 0), to_timestamp(1704067200), make_timestamp_ms(1704067200000), make_timestamp_ns(1704067200000000000)
--> 2024-02-29 | February | Thursday | 2024-02-29 | 01:02:03.5 | 2024-02-03 04:05:06.5 | 2024-01-01 00:00:00 | 2024-01-01 00:00:00+00:00 | 2024-01-01 00:00:00+00:00 | 2024-01-01 00:00:00 | 2024-01-01 00:00:00

SELECT age(TIMESTAMP '2024-03-01', TIMESTAMP '2024-01-31')::VARCHAR, age(DATE '2024-03-01', DATE '2023-02-28')::VARCHAR, (TIMESTAMP '2024-03-01' - TIMESTAMP '2024-01-31')::VARCHAR, DATE '2024-03-01' - DATE '2024-01-31', age(TIMESTAMP '2024-01-01') IS NOT NULL
--> 1 month 1 day | 1 year 1 day | 30 days | 30 | TRUE

SELECT time_bucket(INTERVAL 15 MINUTE, TIMESTAMP '2024-01-01 13:14:15'), time_bucket(INTERVAL 1 MONTH, DATE '2024-02-29'), time_bucket(INTERVAL 1 WEEK, DATE '2024-02-29'), time_bucket(INTERVAL 2 DAY, TIMESTAMP '2024-01-02 05:00:00', INTERVAL 1 DAY), time_bucket(INTERVAL 10 DAY, DATE '2024-01-15', DATE '2024-01-01')
--> 2024-01-01 13:00:00 | 2024-02-01 | 2024-02-26 | 2024-01-02 00:00:00 | 2024-01-11

SELECT TIMESTAMP '2024-01-01 12:00:00' AT TIME ZONE 'America/New_York', TIMESTAMPTZ '2024-01-01 12:00:00+00' AT TIME ZONE 'Asia/Tokyo', timezone('UTC', TIMESTAMP '2024-01-01'), timezone('Asia/Tokyo', TIMESTAMPTZ '2024-01-01 00:00:00+00'), date_part('timezone', TIMESTAMPTZ '2024-01-01 00:00:00+00'), timezone_hour(TIMESTAMPTZ '2024-01-01 00:00:00+00')
--> 2024-01-01 17:00:00+00:00 | 2024-01-01 21:00:00 | 2024-01-01 00:00:00+00:00 | 2024-01-01 09:00:00 | 0 | 0

SELECT greatest(DATE '2024-01-01', DATE '2024-02-01'), DATE '2024-01-01' < TIMESTAMP '2024-01-01 00:00:01', isfinite(DATE '2024-01-01'), isinf(DATE '2024-01-01')
--> 2024-02-01 | TRUE | TRUE | FALSE

SELECT to_years(2), to_months(5), to_days(3), to_hours(25), to_seconds(1.5), to_milliseconds(1500), to_microseconds(5), INTERVAL '1 year 2 months 3 days 04:05:06', INTERVAL (5) DAY, INTERVAL 1 DAY * 3, INTERVAL 1 DAY + INTERVAL 2 HOUR, normalized_interval(INTERVAL 25 HOUR), justify_hours(INTERVAL 25 HOUR), justify_days(INTERVAL 35 DAY)
--> error 42883 Catalog Error: Scalar Function with name justify_hours does not exist!

SELECT today() = current_date, now() IS NOT NULL, get_current_timestamp() IS NOT NULL, current_localtime() IS NOT NULL, time_bucket('1 day'::INTERVAL, DATE '2024-01-01'), date(TIMESTAMP '2024-01-01 05:00:00'), datetime('2024-01-01')
--> error 42883 Catalog Error: Scalar Function with name datetime does not exist!

SELECT TIMESTAMPTZ '2024-01-01 12:00:00+02'::VARCHAR, hour(TIMESTAMPTZ '2024-01-01 12:00:00+02'), strftime(TIMESTAMPTZ '2024-01-01 12:00:00+02', '%H:%M %Z %z'), date_trunc('day', TIMESTAMPTZ '2024-01-01 12:00:00+02'), TIMESTAMPTZ '2024-01-01 12:00:00+02'::DATE
--> 2024-01-01 10:00:00+00 | 10 | 10:00 UTC +00 | 2024-01-01 00:00:00+00:00 | 2024-01-01

SELECT date_trunc('nope', DATE '2024-01-01')
--> error 22023 Conversion Error: extract specifier "nope" not recognized

SELECT make_date(2024, 2, 30)
--> error 22008 Conversion Error: Date out of range: 2024-2-30

## More of each
SET TimeZone = 'UTC'

SELECT j->'a'->>'b', j->>'$.l[0]', j['l'][1], j.a.b, j.l[0] FROM (SELECT '{"a": {"b": "x"}, "l": [1,2]}'::JSON AS j)
--> x | 1 | 2 | "x" | 1

SELECT j->>'a' = 'x', (j->>'n')::INTEGER + 1, j->'n' > 1 FROM (SELECT '{"a": "x", "n": 5}'::JSON AS j)
--> error 42883 Binder Error: No function matches the given name and argument types 'json_extract(JSON, BOOLEAN)'. You might need to add explicit type casts.

SELECT json_extract_string('{"a": {"b": [1, {"c": "z"}]}}', '$.a.b[1].c'), json_extract('{"a": "x"}', '$.a'), json_extract_string('{"a": null}', '$.a'), json_extract('{"a": null}', '$.a')
--> z | "x" | NULL | null

SELECT * FROM json_each('{"a": {"c": 5}}', '$.a')
--> c | 5 | UBIGINT | 5 | 4 | NULL | $.a.c | $.a

SELECT * FROM json_tree('{"a": [1, {"b": 2}]}')
--> NULL | {"a":[1,{"b":2}]} | OBJECT | NULL | 0 | NULL | $ | $
--> a | [1,{"b":2}] | ARRAY | NULL | 2 | 0 | $.a | $
--> 0 | 1 | UBIGINT | 1 | 3 | 2 | $.a[0] | $.a
--> 1 | {"b":2} | OBJECT | NULL | 4 | 2 | $.a[1] | $.a
--> b | 2 | UBIGINT | 2 | 6 | 4 | $.a[1].b | $.a[1]

SELECT json_array_length('{"a": 1}'), json_array_length('[]'), json_keys('[1]')::VARCHAR, json_type('{"a": [1]}', '$.a[0]')
--> 0 | 0 | [] | UBIGINT

SELECT json_structure('[1, 2.5, "x"]'), json_structure('[{"a": 1}, {"b": 2}]'), json_structure('[1, -2]'), json_structure('[null]'), json_structure('[]'), json_structure('{}')
--> ["JSON"] | [{"a":"UBIGINT","b":"UBIGINT"}] | ["HUGEINT"] | ["NULL"] | ["NULL"] | "JSON"

SELECT json_contains('{"a": {"b": 1}}', '{"b": 1}'), json_contains('{"a": {"b": 1}}', '{"a": {}}'), json_contains('"x"', '"x"'), json_contains('[1,[2]]', '2')
--> TRUE | TRUE | TRUE | TRUE

SELECT json_merge_patch('{"a": {"x": 1}}', '{"a": {"y": 2}}'), json_merge_patch('1', '{"a": 1}'), json_merge_patch('{"a":1}', '[1]')
--> {"a":{"x":1,"y":2}} | {"a":1} | [1]

SELECT '{"a": 1}'::JSON::STRUCT(a VARCHAR, b INTEGER)::VARCHAR, '{"a": [{"x": 1}]}'::JSON::STRUCT(a STRUCT(x INTEGER)[])::VARCHAR, '"2024-01-01"'::JSON::DATE, 'true'::JSON::BOOLEAN, '1.5'::JSON::DECIMAL(5,2)
--> error 22018 Conversion Error: Object {"a":1} does not have key "b"

SELECT '[1, "x"]'::JSON::INTEGER[]
--> error 22018 Conversion Error: Failed to cast value to numerical: "x"

SELECT '{"a":1}'::JSON::INTEGER
--> error 22018 Conversion Error: Failed to cast value to numerical: {"a":1}

SELECT json_valid('nope'), json('nope')
--> error 22032 Invalid Input Error: Malformed JSON at byte 0 of input: invalid literal.  Input: "nope"

SELECT json_extract('nope', '$.a')
--> error 22032 Invalid Input Error: Malformed JSON at byte 0 of input: invalid literal.  Input: "nope"

SELECT json_group_array(x ORDER BY x DESC), json_group_array(DISTINCT x ORDER BY x) FROM (VALUES (1),(3),(1)) t(x)
--> error 42809 Invalid Input Error: Function "json_group_array" is a Macro Function. "DISTINCT", "FILTER", and "ORDER BY" are only applicable to window and aggregate functions.

SELECT json_object('k', {'a': 1}, 'l', [1,2], 'd', DATE '2024-01-01', 'j', '{"z":1}'::JSON, 's', '{"z":1}')
--> {"k":{"a":1},"l":[1,2],"d":"2024-01-01","j":{"z":1},"s":"{\"z\":1}"}

SELECT to_json({'a': 'é"\', 'b': true, 'c': 1.5, 'd': TIMESTAMP '2024-01-01 01:02:03'})
--> {"a":"é\"\\","b":true,"c":1.5,"d":"2024-01-01 01:02:03"}

SELECT '{"a": "line\nbreak é"}'::JSON->>'a', '{"a": "\u00e9"}'::JSON->'a', '{"a": "\u00e9"}'::JSON->>'a'
--> line
--> break é | "é" | é

SELECT '{"a":1}'::JSON || 'x', length('{"a":1}'::JSON), '{"a":1}'::JSON IS NULL
--> {"a":1}x | 7 | FALSE

SELECT j FROM (VALUES ('2'::JSON), ('10'::JSON)) t(j) ORDER BY j
--> 10
--> 2

SELECT '{"a":1, "a":2}'::JSON->'a', '[1,2,3]'::JSON->'$[#-1]', '[1,2,3]'::JSON->-1, '[1,2,3]'::JSON->'$[5]', '{"1": "x"}'::JSON->'1'
--> 1 | 3 | 3 | NULL | "x"

SELECT json_transform('{"a": 1, "b": {"c": [1,2]}}', '{"a": "VARCHAR", "b": {"c": ["INTEGER"]}}'), from_json('5', '"INTEGER"')
--> {a=1,b={c={1,2}}} | 5

SELECT strftime(TIMESTAMP '2024-12-31 23:59:59', '%d.%m.%Y %H:%M'), strftime(DATE '2024-01-01', '%e')
--> error 22023 Invalid Input Error: Failed to parse format specifier %e: Unrecognized format for strftime/strptime: %e

SELECT date_trunc('month', TIMESTAMP '2024-05-17 10:00:00')::DATE, date_trunc('YEAR', DATE '2024-05-17'), date_part('isodow', DATE '2024-05-17'), datediff('day', DATE '2024-01-01', TIMESTAMP '2024-01-03 05:00:00')
--> 2024-05-01 | 2024-01-01 00:00:00 | 5 | 2

SELECT extract(year FROM TIMESTAMP '2024-05-17 10:00:00'), extract('month' FROM DATE '2024-05-17'), extract(isodow FROM DATE '2024-05-17'), extract(epoch FROM INTERVAL 1 HOUR), extract(week FROM DATE '2024-05-17'), extract(quarter FROM DATE '2024-05-17')
--> 2024 | 5 | 5 | 3600 | 20 | 2

SELECT TIMESTAMP '2024-05-17' + INTERVAL 1 MONTH, DATE '2024-05-17' + INTERVAL '2' HOUR, INTERVAL 1 DAY + INTERVAL 2 HOUR, age(DATE '2024-05-17', DATE '2024-05-10')
--> 2024-06-17 00:00:00 | 2024-05-17 02:00:00 | 1.02:00:00 | 7.00:00:00

SELECT make_date(2024, 13, 1)
--> error 22008 Conversion Error: Date out of range: 2024-13-1

SELECT make_date({'year': 2024, 'month': 1, 'day': 5})
--> 2024-01-05

SELECT epoch(TIME '01:00:00'), epoch_ms(DATE '2024-01-01'), hour(INTERVAL 30 HOUR), dayname(TIMESTAMP '2024-05-17'), monthname(DATE '2024-05-17'), century(DATE '2000-12-31')
--> 3600 | 1704067200000 | 30 | Friday | May | 20

SELECT strptime('2024-05-17T10:11:12', '%Y-%m-%dT%H:%M:%S'), strptime('17/05/2024', '%d/%m/%Y')::DATE, try_strptime('2024-02-30', '%Y-%m-%d'), strptime('12:30', '%H:%M')
--> 2024-05-17 10:11:12 | 2024-05-17 | NULL | 1900-01-01 12:30:00

SELECT time_bucket(INTERVAL 1 HOUR, TIMESTAMP '2024-05-17 10:11:12'), time_bucket(INTERVAL 1 YEAR, DATE '2024-05-17'), time_bucket(INTERVAL 5 MINUTE, TIMESTAMPTZ '2024-05-17 10:11:12+00')
--> 2024-05-17 10:00:00 | 2024-01-01 | 2024-05-17 10:10:00+00:00

SELECT date_add('2024-01-01', INTERVAL 1 DAY)
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "+(STRING_LITERAL, INTERVAL)". In order to select one, please add explicit type casts.

SELECT date_diff('day', '2024-01-01', '2024-01-02')
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "date_diff(STRING_LITERAL, STRING_LITERAL, STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT concat('a', 1, true, NULL, DATE '2024-01-01'), 'a' || 1, 'a' || NULL, concat_ws(',', 1, 2), concat_ws(',')
--> error 42883 Binder Error: No function matches the given name and argument types 'concat_ws(STRING_LITERAL)'. You might need to add explicit type casts.

SELECT format('{:>10}', 'ab'), format('{:*^9}', 'mid'), format('{:08.2f}', -3.14159), format('{:.0f}', 2.5), format('{0} {0}', 'x'), format('{:5d}|{:<5d}', 42, 42), format('{:%}', 0.5)
--> error 22023 Invalid Input Error: Invalid type specifier "%" for formatting a value of type float

SELECT printf('%s|%10s|%-10s|', 'a', 'b', 'c'), printf('%.3s', 'abcdef'), printf('%5d', 42), printf('%,.2f', 1234.5), printf('%i', 7)
--> a|         b|c         | | abc |    42 | 1,234.50 | 7

SELECT regexp_extract('2024-05-17', '(\d+)-(\d+)-(\d+)', 2), regexp_replace('a b  c', '\s+', '_', 'g'), regexp_matches('abc', '^a.c$'), regexp_full_match('abc', 'a'), regexp_extract_all('k1=v1;k2=v2', '(\w+)=(\w+)', 1), regexp_split_to_array('a1b2', '\d')
--> 05 | a_b_c | TRUE | FALSE | {k1,k2} | {a,b,}

SELECT regexp_replace('John Smith', '(\w+) (\w+)', '\2, \1'), regexp_extract('a.b', '\.', 0), regexp_extract('foo_bar', '(?P<x>[a-z]+)_(?P<y>[a-z]+)', ['x', 'y'])
--> Smith, John | . | {x=foo,y=bar}

SELECT trim('  x '), ltrim('  x '), rtrim('  x '), trim('xxyxx', 'x'), lower('É'), upper('straße'), length('😀a'), reverse('aé😀'), left('😀ab', 2), substring('😀ab', 2, 1), ascii('😀')
--> x | x  |   x | y | é | STRAẞE | 2 | 😀éa | 😀a | a | 128512

SELECT substring('hello', 0, 3), substring('hello', -10, 7), substring('hello', 2, -1), left('abc', 0), right('abc', 10), substr('abc', 10), 'abc'[0], 'abc'[-1], 'abc'[:2]
--> he | he | h |  | abc |  |  | c | ab

SELECT round(2.5), round(-2.5), round(3.5::DOUBLE), round(1234.567::DOUBLE, -2), floor(5), ceil(-1.5::DOUBLE), trunc(-1.9::DOUBLE), trunc(1.987, 2), sqrt(2), cbrt(27), 7 % -3, -7 // 2, mod(-7, 3)
--> 3 | -3 | 4 | 1200 | 5 | -1 | -1 | 1.98 | 1.4142135623730951 | 3 | 1 | -3 | -1

SELECT greatest('a', 'b', NULL), least(3, 1, 2), greatest([1],[2]), greatest(1, 2.5), least(DATE '2024-01-01', TIMESTAMP '2023-01-01')
--> b | 1 | {2} | 2.5 | 2023-01-01 00:00:00

SELECT bit_count(-1), bit_count(255::UTINYINT), xor(1::BIGINT, 2), 5 & 3, 5 | 3, ~5, 1 << 4, 16 >> 2, hex(-1::INTEGER), to_base(10, 2)
--> 32 | 8 | 3 | 1 | 7 | -6 | 16 | 4 | FFFFFFFFFFFFFFFF | 1010

SELECT typeof(1 + 1::UTINYINT), typeof(gcd(4::INTEGER, 6::INTEGER)), typeof(round(1.55::FLOAT, 1)), typeof(floor(1.5)), typeof(sign(1.5)), typeof(len('a')), typeof(strlen('a')), typeof(ascii('a')), typeof(hash('a')), typeof(random())
--> UTINYINT | BIGINT | FLOAT | DECIMAL(2,0) | TINYINT | BIGINT | BIGINT | INTEGER | UBIGINT | DOUBLE

## Strings beside numbers, and regular expressions
SET TimeZone = 'UTC'

CREATE TABLE t(s VARCHAR, i INTEGER, d DATE, b BIGINT)

INSERT INTO t VALUES ('5', 5, '2024-01-01', 7)
--> count 1

SELECT s = 5 FROM t
--> TRUE

SELECT s > 5 FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type INTEGER_LITERAL - an explicit cast is required

SELECT s = i FROM t
--> TRUE

SELECT s IN (5, 6) FROM t
--> TRUE

SELECT s BETWEEN 1 AND 9 FROM t
--> error 42804 Binder Error: Cannot mix values of type VARCHAR and INTEGER_LITERAL in BETWEEN clause - an explicit cast is required

SELECT s = 5.0 FROM t
--> TRUE

SELECT s = true FROM t
--> error 22018 Conversion Error: Could not convert string '5' to BOOL when casting from source column s

SELECT s = DATE '2024-01-01' FROM t
--> error 22007 Conversion Error: invalid date field format: "5", expected format is (YYYY-MM-DD) when casting from source column s

SELECT i = '5' FROM t
--> TRUE

SELECT d = 5 FROM t
--> error 42846 Conversion Error: Unimplemented type for cast (INTEGER -> DATE)

SELECT d = s FROM t
--> error 22007 Conversion Error: invalid date field format: "5", expected format is (YYYY-MM-DD) when casting from source column s

SELECT i = s FROM t
--> TRUE

SELECT 5 = s FROM t
--> TRUE

SELECT lower(s) = 5 FROM t
--> TRUE

SELECT '5' = 5
--> TRUE

SELECT CASE s WHEN 5 THEN 1 END FROM t
--> 1

SELECT coalesce(s, 5) FROM t
--> error 42804 Binder Error: Cannot mix values of type VARCHAR and INTEGER_LITERAL in COALESCE operator - an explicit cast is required

SELECT s + 1 FROM t
--> error 42883 Binder Error: No function matches the given name and argument types '+(VARCHAR, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT s = 5::INTEGER FROM t
--> TRUE

SELECT s IN (SELECT i FROM t) FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and INTEGER in IN/ANY/ALL clause - an explicit cast is required

SELECT s = [5] FROM t
--> error 22018 Conversion Error: Type VARCHAR with value '5' can't be cast to the destination type INTEGER[] when casting from source column s

SELECT regexp_matches(E'a\nb', 'a.b'), regexp_matches(E'a\nb', 'a.b', 's'), regexp_matches(E'a\nb', '^b'), regexp_matches(E'a\nb', '^b', 'm'), regexp_matches(E'a\n', 'a$'), regexp_matches(E'a\nb', 'a.b', 'n'), regexp_matches(E'a\nb', 'a.b', 'p'), regexp_matches('é', '\w'), regexp_matches('٣', '\d')
--> FALSE | TRUE | FALSE | FALSE | FALSE | FALSE | FALSE | FALSE | FALSE

SELECT regexp_matches('a]', '[]]'), regexp_matches('a[', '[[]'), regexp_matches('-', '[a\-z]'), regexp_matches('a b', 'a\sb'), regexp_matches('a.b', '\Qa.b\E'), regexp_replace('aaa', 'a*?', 'x', 'g'), regexp_replace('abc', 'b*', '-', 'g')
--> TRUE | TRUE | TRUE | TRUE | TRUE | xaxaxax | -a-c-

SELECT regexp_matches('x', '(?<n>x)'), regexp_matches('x', '(?:x)'), regexp_matches('αβ', '\p{Greek}+'), regexp_matches('ab', '(?s).b')
--> error 2201B Invalid Input Error: invalid perl operator: (?<

SELECT regexp_matches('a', '(?<=a)')
--> error 2201B Invalid Input Error: invalid perl operator: (?<

SELECT regexp_matches('a', 'a{2000}')
--> error 2201B Invalid Input Error: invalid repetition size: {2000}

SELECT regexp_matches('a', '[z-a]')
--> error 2201B Invalid Input Error: invalid character class range: z-a

SELECT regexp_matches('a', '\')
--> error 2201B Invalid Input Error: trailing \

SELECT regexp_matches('a', '\q')
--> error 2201B Invalid Input Error: invalid escape sequence: \q

SELECT TRY_CAST('{"a": 1, "c": 1}'::JSON AS STRUCT(a INTEGER))::VARCHAR, TRY_CAST('"x"'::JSON AS INTEGER), TRY_CAST('{"a": "x"}'::JSON AS STRUCT(a INTEGER))::VARCHAR
--> {'a': 1} | NULL | {'a': NULL}

SELECT json_transform_strict('{"a": 1, "c": 1}', '{"a": "INTEGER"}')::VARCHAR
--> {'a': 1}

SELECT equi_width_bins(0, 7, 20, true), equi_width_bins(3, 3, 2, true), equi_width_bins(-10, 10, 4, true), equi_width_bins(0, 15, 10, true), equi_width_bins(0, 29, 10, true), equi_width_bins(0, 71, 10, true), equi_width_bins(0, 69, 10, true)
--> {0,1,2,3,4,5,6,7} | {3} | {-5,0,5,10} | {2,4,6,8,10,12,14,16} | {2,4,6,8,10,12,14,16,18,20,22,24,26,28,30} | {5,10,15,20,25,30,35,40,45,50,55,60,65,70,75} | {5,10,15,20,25,30,35,40,45,50,55,60,65,70}

## What can be ordered
SET TimeZone = 'UTC'

CREATE TABLE t(s VARCHAR, i INTEGER, d DATE, b BOOLEAN, e ENUM('a','b'), f DOUBLE, j JSON)

INSERT INTO t VALUES ('5', 5, '2024-01-01', true, 'a', 1.5, '5')
--> count 1

SELECT s > i FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type INTEGER - an explicit cast is required

SELECT s < 5.5 FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type DECIMAL(2,1) - an explicit cast is required

SELECT s >= f FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type DOUBLE - an explicit cast is required

SELECT s > b FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type BOOLEAN - an explicit cast is required

SELECT s < d FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type DATE - an explicit cast is required

SELECT '5' > i FROM t
--> FALSE

SELECT s BETWEEN i AND '7' FROM t
--> error 42804 Binder Error: Cannot mix values of type VARCHAR and INTEGER in BETWEEN clause - an explicit cast is required

SELECT i BETWEEN '1' AND '9' FROM t
--> TRUE

SELECT i BETWEEN s AND 9 FROM t
--> error 42804 Binder Error: Cannot mix values of type INTEGER and VARCHAR in BETWEEN clause - an explicit cast is required

SELECT d BETWEEN s AND '2025-01-01' FROM t
--> error 42804 Binder Error: Cannot mix values of type DATE and VARCHAR in BETWEEN clause - an explicit cast is required

SELECT s > e FROM t
--> FALSE

SELECT greatest(s, 5) FROM t
--> error 42804 Binder Error: Cannot combine types of VARCHAR and INTEGER_LITERAL - an explicit cast is required

SELECT greatest('7', 5), nullif(s, 5), s <> 5 FROM t
--> 7 | NULL | FALSE

SELECT s IS DISTINCT FROM 5 FROM t
--> FALSE

SELECT j > 1, j = 5, j > '4' FROM t
--> TRUE | TRUE | TRUE

SELECT * FROM t a JOIN t b ON a.s > b.i
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type INTEGER - an explicit cast is required

SELECT 5 < s FROM t
--> error 42804 Binder Error: Cannot compare values of type INTEGER_LITERAL and type VARCHAR - an explicit cast is required

SELECT s > NULL FROM t
--> NULL

SELECT i > ALL(['1']), (SELECT s FROM t) > 5 FROM t
--> error 42804 Binder Error: Cannot compare values of type INTEGER and VARCHAR in IN/ANY/ALL clause - an explicit cast is required

## Casts of columns
SET TimeZone = 'UTC'

CREATE TABLE t(s VARCHAR, j JSON, l VARCHAR[])

INSERT INTO t VALUES ('x', '"x"', ['q'])
--> count 1

SELECT s::INTEGER FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to INT32 when casting from source column s

SELECT CAST(t.s AS DATE) AS q FROM t
--> error 22007 Conversion Error: invalid date field format: "x", expected format is (YYYY-MM-DD) when casting from source column s

SELECT lower(s)::INTEGER FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to INT32

SELECT l::INTEGER[] FROM t
--> error 22018 Conversion Error: Could not convert string 'q' to INT32

SELECT j::INTEGER FROM t
--> error 22018 Conversion Error: Failed to cast value to numerical: "x" when casting from source column j

SELECT s::INTEGER FROM (SELECT s FROM t)
--> error 22018 Conversion Error: Could not convert string 'x' to INT32 when casting from source column s

SELECT z::INTEGER FROM (SELECT s AS z FROM t)
--> error 22018 Conversion Error: Could not convert string 'x' to INT32 when casting from source column z

SELECT s::BOOLEAN, s::UUID FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to BOOL when casting from source column s

SELECT s::UUID FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to UUID when casting from source column s

SELECT s::DECIMAL(5,2) FROM t
--> error 22018 Conversion Error: Could not convert string "x" to DECIMAL(5,2) when casting from source column s

SELECT s::TIMESTAMP FROM t
--> error 22007 Conversion Error: invalid timestamp field format: "x", expected format is (YYYY-MM-DD HH:MM[:SS[.US]][±HH[:MM[:SS]]| ZONE]) when casting from source column s

SELECT s::INTERVAL FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to INTERVAL when casting from source column s

SELECT s::ENUM('a') FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to ENUM('a') when casting from source column s

SELECT x::TINYINT FROM (SELECT 1000 AS x)
--> error 22003 Conversion Error: Type INT32 with value 1000 can't be cast because the value is out of range for the destination type INT8 when casting from source column x

SELECT x::TINYINT FROM range(1000, 1001) r(x)
--> error 22003 Conversion Error: Type INT64 with value 1000 can't be cast because the value is out of range for the destination type INT8 when casting from source column x

INSERT INTO t(l) SELECT s FROM t
--> error 22018 Conversion Error: Type VARCHAR with value 'x' can't be cast to the destination type VARCHAR[] when casting from source column s

CREATE TABLE u(i INTEGER)

INSERT INTO u SELECT s FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to INT32 when casting from source column s

UPDATE u SET i = 'x'

## Parts of dates, patterns, NULL and words of numbers
SET TimeZone = 'UTC'

CREATE TABLE t(s VARCHAR, j JSON, l VARCHAR[], i INTEGER)

INSERT INTO t VALUES ('x', '"x"', ['q'], 1000)
--> count 1

SELECT 'abc' SIMILAR TO 'a.*'
--> TRUE

SELECT 'abc' GLOB 'a*'
--> TRUE

SELECT 'abc' ~ 'b', 'abc' !~ 'b'
--> TRUE | FALSE

SELECT 'abc' ^@ 'a'
--> TRUE

SELECT 'abc' ILIKE 'A%', 'a' COLLATE NOCASE = 'A'
--> TRUE | TRUE

SELECT s::INTEGER + 1 FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to INT32 when casting from source column s

SELECT i::TINYINT FROM t
--> error 22003 Conversion Error: Type INT32 with value 1000 can't be cast because the value is out of range for the destination type INT8 when casting from source column i

SELECT s::INTEGER[] FROM t
--> error 22018 Conversion Error: Type VARCHAR with value 'x' can't be cast to the destination type INTEGER[] when casting from source column s

SELECT {'a': s}::STRUCT(a INTEGER) FROM t
--> error 22018 Conversion Error: Could not convert string 'x' to INT32

SELECT date_part('year', NULL::DATE)
--> NULL

SELECT date_part('year', NULL::TIMESTAMP)
--> NULL

SELECT date_part('year', DATE '2024-01-01')
--> 2024

SELECT date_part('year', NULL)
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "date_part(STRING_LITERAL, "NULL")". In order to select one, please add explicit type casts.

SELECT year(NULL::DATE)
--> NULL

SELECT date_part('epoch', NULL::DATE)
--> NULL

SELECT extract(year FROM NULL::DATE)
--> NULL

SELECT extract('month' FROM DATE '2024-05-17')
--> 5

SELECT extract('Month' FROM DATE '2024-05-17')
--> 5

SELECT extract(month FROM DATE '2024-05-17')
--> 5

SELECT extract(Dow FROM DATE '2024-05-17')
--> 5

SELECT json_valid('NaN')
--> TRUE

SELECT json_valid('nan')
--> TRUE

SELECT json_valid('Infinity')
--> TRUE

SELECT json_valid('-Infinity')
--> TRUE

SELECT json_valid('inf')
--> TRUE

SELECT json_valid('[NaN, Infinity]')
--> TRUE

SELECT 'nan'::JSON
--> nan

SELECT 'NaN'::JSON
--> NaN

SELECT '{"a": Infinity}'::JSON
--> {"a": Infinity}

SELECT '{"a": -Infinity}'::JSON->>'a'
--> -Infinity

SELECT '/* x */ 1'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 0 of input: unexpected character.  Input: "/* x */ 1"

SELECT 'nul'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 3 of input: unexpected end of data.  Input: "nul"

SELECT json_type('NaN')
--> DOUBLE

SELECT '{"a": NaN}'::JSON->'a'
--> NaN

SELECT i > ALL(['1']) FROM t
--> error 42804 Binder Error: Cannot compare values of type INTEGER and VARCHAR in IN/ANY/ALL clause - an explicit cast is required

SELECT i = ANY(['1']) FROM t
--> error 42804 Binder Error: Cannot compare values of type INTEGER and VARCHAR in IN/ANY/ALL clause - an explicit cast is required

SELECT 5 > ALL(['1'])
--> error 42804 Binder Error: Cannot compare values of type INTEGER_LITERAL and VARCHAR in IN/ANY/ALL clause - an explicit cast is required

SELECT s < ANY([1, 2]) FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and INTEGER in IN/ANY/ALL clause - an explicit cast is required

SELECT (SELECT s FROM t) > 5 FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and type INTEGER_LITERAL - an explicit cast is required

SELECT ceil(NULL)
--> NULL

SELECT floor(NULL)
--> NULL

SELECT round(NULL)
--> NULL

SELECT trunc(NULL)
--> NULL

SELECT round_even(NULL, 1)
--> NULL

SELECT ceiling('5')
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "ceiling(STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT ceil(s) FROM t
--> error 42883 Binder Error: No function matches the given name and argument types 'ceil(VARCHAR)'. You might need to add explicit type casts.

SELECT current_query()
--> SELECT current_query()

SELECT typeof(current_query())
--> VARCHAR

## Lists beside values, and rounding of nothing
SET TimeZone = 'UTC'

CREATE TABLE t(s VARCHAR, i INTEGER)

INSERT INTO t VALUES ('5', 5)
--> count 1

SELECT '5' = ANY([5])
--> TRUE

SELECT '5' = ANY(['5'])
--> TRUE

SELECT i = ANY(SELECT '5') FROM t
--> error 42804 Binder Error: Cannot compare values of type INTEGER and VARCHAR in IN/ANY/ALL clause - an explicit cast is required

SELECT s = ANY(SELECT 5) FROM t
--> error 42804 Binder Error: Cannot compare values of type VARCHAR and INTEGER in IN/ANY/ALL clause - an explicit cast is required

SELECT s = ANY(['5']) FROM t
--> TRUE

SELECT i = ANY([5.0]) FROM t
--> TRUE

SELECT NULL = ANY([5])
--> NULL

SELECT i = ANY(NULL) FROM t
--> FALSE

SELECT i = ANY([NULL]) FROM t
--> NULL

SELECT floor(NULL::INTEGER), round(NULL::DOUBLE, 1)
--> NULL | NULL

SELECT round(NULL, 1)
--> NULL

SELECT round(2.5, NULL)
--> NULL

SELECT round_even(NULL)
--> error 42883 Binder Error: No function matches the given name and argument types 'round_even("NULL")'. You might need to add explicit type casts.

SELECT round('5')
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "round(STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT round(s) FROM t
--> error 42883 Binder Error: No function matches the given name and argument types 'round(VARCHAR)'. You might need to add explicit type casts.

SELECT trunc('5')
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "trunc(STRING_LITERAL)". In order to select one, please add explicit type casts.

SELECT round(true)
--> error 42883 Binder Error: No function matches the given name and argument types 'round(BOOLEAN)'. You might need to add explicit type casts.

SELECT '{"a": nan, "b": [INF, -inf]}'::JSON->'b'
--> [INF,-inf]

SELECT ('{"a": nan}'::JSON->>'a')::DOUBLE
--> NaN

SELECT ('{"a": inf}'::JSON->'a')::DOUBLE
--> Infinity

SELECT '[1, tru'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 7 of input: unexpected end of data.  Input: "[1, tru"

SELECT 'True'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 0 of input: unexpected character.  Input: "True"

SELECT 'nanx'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 3 of input: unexpected content after document.  Input: "nanx"

SELECT 'in'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 2 of input: unexpected end of data.  Input: "in"

SELECT json('{"a":  NaN}')
--> {"a":NaN}

SELECT json_type('{"a": Infinity}', '$.a')
--> DOUBLE

SELECT 'ab?c' GLOB 'a*[?]c', 'a$' GLOB 'a$', 'abc' GLOB 'a[!x]c', 'abc' GLOB 'AB*', 'a\nb' GLOB 'a*'
--> TRUE | TRUE | TRUE | FALSE | TRUE

SELECT 'x' GLOB 'x\*', 'a.c' GLOB 'a.c', 'abc' GLOB 'a.c', 'a]' GLOB 'a]'
--> FALSE | TRUE | FALSE | TRUE

SELECT extract("Month" FROM DATE '2024-05-17')
--> 5

SELECT extract(MONTH FROM DATE '2024-05-17'), extract(Year FROM DATE '2024-05-17'), extract('YEAR' FROM DATE '2024-05-17'), extract(DOY FROM DATE '2024-05-17'), extract(days FROM DATE '2024-05-17'), extract(epoch FROM DATE '2024-05-17')
--> 5 | 2024 | 2024 | 138 | 17 | 1715904000

SELECT date_part('epoch', NULL)
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "date_part(STRING_LITERAL, "NULL")". In order to select one, please add explicit type casts.

