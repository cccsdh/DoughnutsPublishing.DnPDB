## Literals
SELECT 1, 2147483648, 9223372036854775808, 1.5, .5, 5., 1e2, 1_000, 0.1e-3, -5
--> 1 | 2147483648 | 9223372036854775808 | 1.5 | 0.5 | 5 | 100 | 1000 | 0.0001 | -5

SELECT typeof(1), typeof(2147483648), typeof(9223372036854775808), typeof(-9223372036854775808), typeof(1.5), typeof(00.5), typeof(1e2), typeof('a'), typeof(NULL), typeof(true)
--> INTEGER | BIGINT | HUGEINT | BIGINT | DECIMAL(2,1) | DECIMAL(3,1) | DOUBLE | VARCHAR | "NULL" | BOOLEAN

SELECT 'it''s', $$a'b$$, $x$a$$b$x$, E'a\tb\n', 'a' || NULL
--> it's | a'b | a$$b | a	b
-->  | NULL

SELECT X'00ff', '\x41b'::BLOB, B'101', typeof(X'00'), typeof(B'1')
--> X'00FF' | X'4162' | 101 | BLOB | BIT

SELECT DATE '2024-01-31', TIMESTAMP '2024-01-31 10:11:12.5', TIME '10:11:12', TIMESTAMPTZ '2024-01-31 10:11:12+02'
--> 2024-01-31 | 2024-01-31 10:11:12.5 | 10:11:12 | 2024-01-31 08:11:12+00:00

SELECT 'abc
--> error 42601 Parser Error: unterminated string literal

SELECT [1, 2, NULL]::VARCHAR, ['a'], []::VARCHAR, [1, 2.5], typeof([]), typeof([1, 2.5])
--> [1, 2, NULL] | {a} | [] | {1.0,2.5} | "NULL"[] | DECIMAL(11,1)[]

SELECT [1, 'a']
--> error 22018 Conversion Error: Could not convert string 'a' to INT32

## Numbers
SELECT typeof(1::TINYINT + 1::TINYINT), typeof(1 + 1), typeof(1::UINTEGER + 1), typeof(1::UBIGINT + 1::BIGINT), typeof(1::HUGEINT + 1), typeof(1::TINYINT + 100), typeof(1::TINYINT + 200)
--> TINYINT | INTEGER | UINTEGER | HUGEINT | HUGEINT | TINYINT | INTEGER

SELECT typeof(1.5 + 1), typeof(1.5 + 1.25), typeof(1.5 * 1.25), typeof(1::DECIMAL(18,2) * 1::DECIMAL(18,2)), typeof(1::DECIMAL(9,2) + 1::BIGINT), typeof(1 / 2), typeof(1::REAL / 2), typeof(5 // 2)
--> DECIMAL(12,1) | DECIMAL(4,2) | DECIMAL(5,3) | DECIMAL(18,4) | DECIMAL(22,2) | DOUBLE | FLOAT | INTEGER

SELECT 1 / 2, 7 // 2, -7 // 2, 7 % 3, -7 % 3, 2 ** 3, 2 ^ 3 ^ 2, 5!, 1.5 + 1, 1.25 * 2, 10 / 4, 7.5 // 2
--> 0.5 | 3 | -3 | 1 | -1 | 8 | 64 | 120 | 2.5 | 2.50 | 2.5 | 3.75

SELECT 5 & 3, 5 | 3, 1 << 4, 16 >> 2, ~5, xor(5, 3)
--> 1 | 7 | 16 | 4 | -6 | 6

SELECT 1 / 0, 0 / 0, 5e0 % 0
--> Infinity | NaN | NaN

SELECT 5 % 0
--> error 22012 Invalid Input Error: Division by zero in expression (5 % 0). Use TRY(...) to return NULL for this expression, or SET error_on_division_by_zero=false to return NULL for all divisions by zero.

SELECT 1 // 0
--> error 22012 Invalid Input Error: Division by zero in expression (1 // 0). Use TRY(...) to return NULL for this expression, or SET error_on_division_by_zero=false to return NULL for all divisions by zero.

SET error_on_division_by_zero = false

SELECT 5 % 0, 1 // 0
--> NULL | NULL

SELECT 2147483647 + 1
--> error 22003 Out of Range Error: Overflow in addition of INT32 (2147483647 + 1)!

SELECT 2147483647::INTEGER + 1::INTEGER
--> error 22003 Out of Range Error: Overflow in addition of INT32 (2147483647 + 1)!

SELECT 1::UTINYINT - 5::UTINYINT
--> error 22003 Out of Range Error: Overflow in subtraction of UINT8 (1 - 5)!

SELECT -(5::UTINYINT)
--> error 22003 Out of Range Error: Overflow in negation of numeric value!

SELECT '5' + 1
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "+(STRING_LITERAL, INTEGER_LITERAL)". In order to select one, please add explicit type casts.

SELECT true + 1
--> error 42883 Binder Error: No function matches the given name and argument types '+(BOOLEAN, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT 'a'::VARCHAR + 1
--> error 42883 Binder Error: No function matches the given name and argument types '+(VARCHAR, INTEGER_LITERAL)'. You might need to add explicit type casts.

-- DuckDB differs: HUGEINT has up to 38 digits there, and a decimal of .NET 28
SELECT 170141183460469231731687303715884105727::HUGEINT > 0
--> error 22003

## Casts
SELECT 2.5::INTEGER, 3.5::INTEGER, -2.5::INTEGER, 2.5e0::INTEGER, 3.5e0::INTEGER, ' 5 '::INTEGER, '5.7'::INTEGER, '1e3'::INTEGER
--> 3 | 4 | -3 | 2 | 4 | 5 | 6 | 1000

SELECT ''::INTEGER
--> error 22018 Conversion Error: Could not convert string '' to INT32

SELECT 200::TINYINT
--> error 22003 Conversion Error: Type INT32 with value 200 can't be cast because the value is out of range for the destination type INT8

SELECT 99999.5::DECIMAL(5,1)
--> error 22003 Conversion Error: Casting value "99999.5" to type DECIMAL(5,1) failed: value is out of range!

SELECT 'x'::INTEGER
--> error 22018 Conversion Error: Could not convert string 'x' to INT32

SELECT TRY_CAST('x' AS INTEGER), TRY_CAST(200 AS TINYINT), TRY_CAST('2024-02-30' AS DATE)
--> NULL | NULL | NULL

SELECT 'yes'::BOOLEAN, 't'::BOOLEAN, 0::BOOLEAN, 2::BOOLEAN, true::INTEGER
--> TRUE | TRUE | FALSE | TRUE | 1

SELECT 'on'::BOOLEAN
--> error 22018 Conversion Error: Could not convert string 'on' to BOOL

SELECT 1e0::VARCHAR, 1e20::VARCHAR, 1.5e-7::VARCHAR, 1e15::VARCHAR, 0.1::REAL::VARCHAR, 'nan'::DOUBLE::VARCHAR, '-inf'::DOUBLE::VARCHAR
--> 1.0 | 1e+20 | 1.5e-07 | 1000000000000000.0 | 0.1 | nan | -inf

SELECT '2024-01-31'::DATE, '2024-01-31'::TIMESTAMP, '10:11'::TIME, '2024-01-31 10:11:12.123456'::TIMESTAMP::VARCHAR, DATE '2024-01-31'::VARCHAR
--> 2024-01-31 | 2024-01-31 00:00:00 | 10:11:00 | 2024-01-31 10:11:12.123456 | 2024-01-31

SELECT '20240102'::DATE
--> error 22007 Conversion Error: invalid date field format: "20240102", expected format is (YYYY-MM-DD)

SELECT '2024-13-01'::DATE
--> error 22007 Conversion Error: date field value out of range: "2024-13-01"

SELECT DATE '2024-01-01'::INTEGER
--> error 42846 Conversion Error: Unimplemented type for cast (DATE -> INTEGER)

SELECT 1::NOTYPE
--> error 42704 Catalog Error: Type with name NOTYPE does not exist!

SELECT [1, 2]::VARCHAR, '[1, 2]'::INTEGER[], [1, 2]::BIGINT[]
--> [1, 2] | {1,2} | {1,2}

SELECT '{"a": 1}'::JSON::VARCHAR, '1'::JSON::INTEGER
--> {"a": 1} | 1

SELECT '{'::JSON
--> error 22032 Conversion Error: Malformed JSON at byte 1 of input: unexpected end of data.  Input: "{"

SELECT '5'::INTEGER::VARCHAR || 'a', 1 || 2, 1.50::VARCHAR
--> 5a | 12 | 1.50

## Comparisons and conditions
SELECT 1 = '1', '1.0' = 1, 1 <> 2, 1 != 2, 1 == 1, 'a' < 'b', 'a' = 'A', 'a ' = 'a', NULL = NULL, NULL IS NOT DISTINCT FROM NULL
--> TRUE | TRUE | TRUE | TRUE | TRUE | TRUE | FALSE | FALSE | NULL | TRUE

SELECT 1 < 2 < 3
--> error 42601 Parser Error: Chained comparisons are not supported, use AND to combine comparisons

SELECT 0.1::REAL = 0.1, 0.1::REAL = 0.1e0, 'nan'::DOUBLE = 'nan'::DOUBLE, 'nan'::DOUBLE > 'inf'::DOUBLE
--> TRUE | FALSE | TRUE | TRUE

SELECT 1 IN (1, 2), 3 IN (1, NULL), 'a' IN ['a', 'b'], 2 NOT IN (1, 3), 3 = ANY([1, 3]), 1 < ALL([2, 3]), 1 IN (SELECT 1)
--> TRUE | NULL | TRUE | TRUE | TRUE | TRUE | TRUE

SELECT 1 IN (SELECT '1')
--> error 42804 Binder Error: Cannot compare values of type INTEGER_LITERAL and VARCHAR in IN/ANY/ALL clause - an explicit cast is required

SELECT 5 BETWEEN 1 AND 10, 5 NOT BETWEEN 1 AND 3, 1 IS NULL, NULL IS NULL, 1 IS NOT NULL, true IS TRUE, NULL IS UNKNOWN, 0 IS FALSE
--> TRUE | TRUE | FALSE | TRUE | TRUE | TRUE | TRUE | TRUE

SELECT 1 WHERE 1
--> 1

SELECT 1 WHERE 'true'
--> 1

SELECT 1 WHERE 'abc'
--> error 22018 Conversion Error: Could not convert string 'abc' to BOOL

SELECT NOT 0, 1 AND 0, NULL OR true, NULL AND false
--> TRUE | FALSE | TRUE | FALSE

SELECT CASE WHEN 1 THEN 'a' ELSE 'b' END, CASE 2 WHEN 1 THEN 1 WHEN 2 THEN 2.5 END, CASE WHEN false THEN 1 END
--> a | 2.5 | NULL

SELECT CASE WHEN true THEN DATE '2024-01-01' ELSE 1 END
--> error 42804 Binder Error: Cannot mix values of type INTEGER_LITERAL and DATE in CASE expression - an explicit cast is required

SELECT coalesce(NULL, 2, 3.5), ifnull(NULL, 'a'), nullif(1, 1), nullif(1, 2), greatest(1, NULL, 3), least('b', 'a')
--> 2.0 | a | NULL | 1 | 3 | a

SELECT 'abc' LIKE 'a%', 'abc' LIKE 'A%', 'abc' ILIKE 'A%', 'abc' NOT LIKE 'b%', 'a%c' LIKE 'a$%c' ESCAPE '$', 'abc' GLOB 'a*', 'abc' GLOB '[a-b]?c', 'abc' SIMILAR TO 'a.c', 'abc' ~ 'b', 'abc' !~ 'x', 'abc' ^@ 'ab'
--> TRUE | FALSE | TRUE | TRUE | TRUE | TRUE | TRUE | TRUE | TRUE | TRUE | TRUE

SELECT 'a' LIKE 1
--> error 42883 Binder Error: No function matches the given name and argument types '~~(STRING_LITERAL, INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT 'a' COLLATE NOCASE = 'A'
--> TRUE

## Strings and lists
SELECT lower('ABC'), upper('abc'), length('abc'), trim('  a '), ltrim('xxa', 'x'), rtrim('axx', 'x'), TRIM(LEADING 'x' FROM 'xxa')
--> abc | ABC | 3 | a | a | a | a

SELECT substring('hello', 2, 3), substring('hello' FROM 2 FOR 3), substring('hello', -3), left('hello', 2), left('hello', -1), right('hello', 2), right('hello', -1)
--> ell | ell | llo | he | hell | lo | ello

SELECT position('l' IN 'hello'), strpos('hello', 'z'), replace('aaa', 'a', 'b'), concat('a', NULL, 1, true), starts_with('abc', 'ab')
--> 3 | 0 | bbb | a1true | TRUE

SELECT 'hello'[1], 'hello'[-1], 'hello'[2:3], 'hello'[:2], 'hello'[4:], [1, 2, 3][1], [1, 2, 3][-1], [1, 2, 3][5], [1, 2, 3][2:3]
--> h | o | el | he | lo | 1 | 3 | NULL | {2,3}

SELECT [1, 2] || [3], [1, 2] = [1, 2], [1, 2] < [1, 3]
--> {1,2,3} | TRUE | TRUE

SELECT 'a' || [1]
--> error 42804 Binder Error: Cannot concatenate types VARCHAR and INTEGER[] - an explicit cast is required

SELECT nofunc(1)
--> error 42883 Catalog Error: Scalar Function with name nofunc does not exist!

SELECT upper(1)
--> error 42883 Binder Error: No function matches the given name and argument types 'upper(INTEGER_LITERAL)'. You might need to add explicit type casts.

SELECT abs(-5), abs(-5.5), round(2.567, 2), round(2.5), round(-2.5), round(2.5e0), floor(2.7), ceil(2.1), trunc(2.7), sqrt(16), sign(-3), round(1234, -2)
--> 5 | 5.5 | 2.57 | 3 | -3 | 3 | 2 | 3 | 2 | 4 | -1 | 1200

## Dates and intervals
SET TimeZone = 'UTC'

SELECT DATE '2024-01-31' + 1, DATE '2024-01-31' - 1, DATE '2024-03-01' - DATE '2024-02-01', DATE '2024-01-31' + INTERVAL 1 MONTH, DATE '2024-01-31' + TIME '10:00'
--> 2024-02-01 | 2024-01-30 | 29 | 2024-02-29 00:00:00 | 2024-01-31 10:00:00

SELECT TIMESTAMP '2024-01-31 10:00' - INTERVAL '1 day 2 hours', (TIMESTAMP '2024-01-31 10:00' - TIMESTAMP '2024-01-30 08:00')::VARCHAR, TIME '23:00' + INTERVAL 2 HOUR
--> 2024-01-30 08:00:00 | 1 day 02:00:00 | 01:00:00

SELECT (INTERVAL 1 YEAR)::VARCHAR, (INTERVAL '1 year 2 months 3 days 04:05:06.7')::VARCHAR, (INTERVAL 1 DAY * 1.5)::VARCHAR, (INTERVAL 1 MONTH / 2)::VARCHAR, (-INTERVAL 1 DAY)::VARCHAR, (INTERVAL '90' MINUTE)::VARCHAR
--> 1 year | 1 year 2 months 3 days 04:05:06.7 | 1 day 12:00:00 | 15 days | -1 day | 01:30:00

SELECT INTERVAL 30 DAY = INTERVAL 1 MONTH, INTERVAL 24 HOUR = INTERVAL 1 DAY, INTERVAL 1 MONTH > INTERVAL 29 DAY
--> TRUE | TRUE | TRUE

SELECT DATE '2024-01-01' = '2024-01-01', DATE '2024-01-01' < TIMESTAMP '2024-01-01 01:00', TIMESTAMPTZ '2024-01-01 00:00+00' = TIMESTAMP '2024-01-01'
--> TRUE | TRUE | TRUE

SELECT DATE '2024-01-01' = 1
--> error 42846 Conversion Error: Unimplemented type for cast (INTEGER -> DATE)

SELECT '2024-01-01' + INTERVAL 1 DAY
--> error 42725 Binder Error: Could not choose a best candidate function for the function call "+(STRING_LITERAL, INTERVAL)". In order to select one, please add explicit type casts.

SELECT TIMESTAMP '2024-01-01' + 1
--> error 42883 Binder Error: No function matches the given name and argument types '+(TIMESTAMP, INTEGER_LITERAL)'. You might need to add explicit type casts.

SET TimeZone = 'America/New_York'

SELECT (TIMESTAMPTZ '2024-07-01 12:00:00+00')::VARCHAR, TIMESTAMPTZ '2024-07-01 12:00:00+00'::DATE, (TIMESTAMP '2024-07-01 12:00' AT TIME ZONE 'Europe/Berlin')::VARCHAR, TIMESTAMPTZ '2024-07-01 12:00+00' AT TIME ZONE 'Asia/Tokyo'
--> 2024-07-01 08:00:00-04 | 2024-07-01 | 2024-07-01 06:00:00-04 | 2024-07-01 21:00:00

SET TimeZone = 'nowhere'
--> error 22023 Not implemented Error: Unknown TimeZone 'nowhere'!

SELECT current_date = today(), now() = current_timestamp, typeof(now()), typeof(current_date)
--> TRUE | TRUE | TIMESTAMP WITH TIME ZONE | DATE

