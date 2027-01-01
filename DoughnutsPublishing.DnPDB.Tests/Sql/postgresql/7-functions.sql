## Functions of strings
SELECT length('héllo'), char_length('ab '), octet_length('hé'), bit_length('a'), upper('aé'), lower('AÉ'), initcap('hello wORLD-foo bar2x')
--> 5 | 3 | 3 | 8 | AÉ | aé | Hello World-Foo Bar2x

SELECT trim('  a '), trim(both 'x' from 'xxaxx'), trim(leading 'xy' from 'xyxaxy'), ltrim('zzytest', 'xyz'), rtrim('testxxzx', 'xyz'), btrim('  a'), trim('ab' from 'abcba')
--> a | a | axy | test | test | a | c

SELECT lpad('hi', 5, 'xy'), rpad('hi', 5, 'xy'), lpad('hello', 2), rpad('hello', 2), lpad('a', 3), lpad('a', 5, '')
--> xyxhi | hixyx | he | he |   a | a

SELECT substring('Thomas' from 2 for 3), substring('Thomas', 3), substr('alphabet', 3, 2), substring('Thomas' from '...$'), substring('foobar' from 'o(.)b'), substring('abc', 0, 2), substring('abc', -5, 7), substring('abc' for 2)
--> hom | omas | ph | mas | o | a | a | ab

SELECT substring('abc', 1, -1)
--> error 22011

SELECT left('abcde', 2), left('abcde', -2), right('abcde', 2), right('abcde', -2), left('ab', 5), position('om' in 'Thomas'), strpos('high', 'ig'), strpos('a', 'z'), position('' in 'abc')
--> ab | abc | de | cde | ab | 3 | 2 | 0 | 1

SELECT overlay('Txxxxas' placing 'hom' from 2 for 4), overlay('abcdef' placing 'ZZ' from 3), replace('abcdefabcdef', 'cd', 'XX'), translate('12345', '143', 'ax'), repeat('Pg', 3), reverse('abc'), repeat('a', -1)
--> Thomas | abZZef | abXXefabXXef | a2x5 | PgPgPg | cba | 

SELECT split_part('abc~@~def~@~ghi', '~@~', 2), split_part('a,b,c', ',', -1), split_part('a,b', ',', 5), starts_with('alphabet', 'alph'), 'alphabet' ^@ 'alph', ascii('x'), chr(65), to_hex(255), to_hex(-1)
--> def | c |  | TRUE | TRUE | 120 | A | ff | ffffffff

SELECT split_part('a,b', ',', 0)
--> error 22023

SELECT concat('a', 2, NULL, true, 1.50, DATE '2024-01-01'), concat_ws(',', 'a', NULL, 'b', 3), concat_ws(NULL, 'a'), concat()
--> error 42883

SELECT 'a' || 1, 1 || 'b', 'x' || true, 'n' || NULL, 'd' || DATE '2024-02-03', 1.50 || ''
--> a1 | 1b | xtrue | NULL | d2024-02-03 | 1.50

SELECT format('Hello %s', 'World'), format('%s, %1$s, %3$s', 'a', 'b', 'c'), format('%I and %L', 'My Table', 'it''s'), format('|%10s|%-10s|', 'foo', 'bar'), format('%s%%', 5), format('%L', NULL), format('%s', NULL), format('%I', 'select')
--> Hello World | a, a, c | "My Table" and 'it''s' | |       foo|bar       | | 5% | NULL |  | "select"

SELECT format('%s')
--> error 22023

SELECT format('%x', 1)
--> error 22023

SELECT format('|%*s|', 5, 'a'), quote_ident('Foo bar'), quote_ident('foo'), quote_literal('O''Reilly'), quote_literal('a\b'), quote_nullable(NULL), quote_literal(42)
--> |    a| | "Foo bar" | foo | 'O''Reilly' | E'a\\b' | NULL | '42'

SELECT md5('abc'), encode('abc'::bytea, 'hex'), encode('abc'::bytea, 'base64'), decode('YWJj', 'base64'), decode('6162', 'hex'), encode('\x00ff41'::bytea, 'escape'), sha256('abc'::bytea)
--> 900150983cd24fb0d6963f7d28e17f72 | 616263 | YWJj | X'616263' | X'6162' | \000\377A | X'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD'

SELECT encode('a', 'rot13')
--> error 22023

SELECT string_to_array('a,b,,c', ','), string_to_array('a,b', ',', 'b'), string_to_array('abc', NULL), string_to_array('', ','), array_to_string(ARRAY[1, NULL, 3], ','), array_to_string(ARRAY['a', NULL], '-', '*')
--> {a,b,,c} | {a,NULL} | {a,b,c} | {} | 1,3 | a-*

SELECT length(12)
--> error 42883

SELECT upper(NULL), length(NULL), lower(NULL) IS NULL, replace('a', NULL, 'b')
--> NULL | NULL | TRUE | NULL

## Patterns
SELECT 'abc' LIKE 'a%', 'abc' LIKE '_b_', 'a%c' LIKE 'a\%c', 'abc' NOT LIKE '%d', 'ABC' ILIKE 'abc', 'ABC' LIKE 'abc', 'a_c' LIKE 'a#_c' ESCAPE '#', 'abc' ~~ 'a%', 'ABC' ~~* 'a%', 'ABC' !~~ 'a%', '10%' LIKE '10\%'
--> TRUE | TRUE | TRUE | TRUE | TRUE | FALSE | TRUE | TRUE | TRUE | TRUE | TRUE

SELECT 'a\c' LIKE 'a\\c', 'a\c' LIKE 'a\c' ESCAPE '', 'é' ILIKE 'É'
--> TRUE | TRUE | TRUE

SELECT 'abc' LIKE 'a\'
--> error 22025

SELECT 'abc' ~ 'b', 'abc' ~ '^b', 'ABC' ~* 'b', 'abc' !~ 'z', 'ABC' !~* 'a', 'foo.bar' ~ '\.', 'a1' ~ '\d', 'x y' ~ '[[:space:]]', 'word' ~ '\mword\M', E'a\nb' ~ 'a.b', E'a\nb' ~ '^b'
--> TRUE | FALSE | TRUE | TRUE | FALSE | TRUE | TRUE | TRUE | TRUE | TRUE | FALSE

SELECT 'abc' SIMILAR TO 'abc', 'abc' SIMILAR TO 'a', 'abc' SIMILAR TO '%(b|d)%', 'abc' SIMILAR TO '(b|c)%', 'abc' NOT SIMILAR TO 'x+', 'a.c' SIMILAR TO 'a.c', 'abc' SIMILAR TO 'a.c'
--> TRUE | FALSE | TRUE | FALSE | TRUE | TRUE | FALSE

SELECT regexp_replace('Thomas', '.[mN]a.', 'M'), regexp_replace('foobarbaz', 'b..', 'X'), regexp_replace('foobarbaz', 'b..', 'X', 'g'), regexp_replace('foobarbaz', 'b(..)', 'X\1Y', 'g'), regexp_replace('ABC', 'b', '[\&]', 'i'), regexp_replace('A PostgreSQL function', 'a|e|i|o|u', 'X', 1, 3, 'i')
--> ThM | fooXbaz | fooXX | fooXarYXazY | A[B]C | A PostgrXSQL function

SELECT regexp_match('foobarbequebaz', '(bar)(beque)'), regexp_match('foobarbequebaz', 'bar.*que'), regexp_match('abc', 'z'), regexp_split_to_array('hello world', '\s+'), regexp_split_to_array('abc', ''), regexp_count('123456', '\d\d'), regexp_like('Hello', 'h', 'i'), regexp_substr('ABCDEF', 'c(.)(..)', 1, 1, 'i', 2), regexp_instr('ABCDEF', 'c(.)(..)', 1, 1, 0, 'i')
--> {bar,beque} | {barbeque} | NULL | {hello,world} | {a,b,c} | 3 | TRUE | EF | 3

SELECT regexp_matches('foobarbequebazilbarfbonk', '(b[^b]+)(b[^b]+)', 'g')
--> {bar,beque}
--> {bazil,barf}

SELECT 'a' ~ '('
--> error 2201B

SELECT substring('foobar' similar '%#"o_b#"%' escape '#'), 'x' LIKE NULL, NULL ~ 'a'
--> oob | NULL | NULL

SELECT 'abc' LIKE ANY (ARRAY['x%', 'a%']), 'abc' ILIKE ALL (ARRAY['A%', 'z%']), 'abc' NOT LIKE ALL (ARRAY['x%', 'z%']), 'abc' ~ ANY (ARRAY['x', 'c'])
--> TRUE | FALSE | TRUE | TRUE

## Functions of numbers
SELECT abs(-5), abs(-5.5), @ -3, sign(-2.5), sign(3::float8), ceil(1.2), ceiling(-1.2), floor(-1.2), floor(1.7::float8), trunc(1.79, 1), trunc(-1.7), trunc(123, -1)
--> 5 | 5.5 | 3 | -1 | 1 | 2 | -1 | -2 | 1 | 1.7 | -1 | 120

SELECT round(2.5), round(3.5), round(-2.5), round(2.5::float8), round(3.5::float8), round(1.005, 2), round(1234.5, -2), round(1.5), round(42)
--> 3 | 4 | -3 | 2 | 4 | 1.01 | 1200 | 2 | 42

SELECT mod(7, 3), mod(-7, 3), 7 % -3, mod(7.5, 2), div(7, 2), div(-7.5, 2), power(2, 10), power(2.0, 3), 2 ^ 0.5, sqrt(2), sqrt(2.0), sqrt(0.5), sqrt(0.00001), sqrt(20000.0), round(cbrt(27)), exp(1), exp(1.0), ln(10), ln(10.0), log(100), log(100.0), log(2, 64), log10(1000)
--> 1 | -1 | 1 | 1.5 | 3 | -3 | 1024 | 8.0000000000000000 | 1.4142135623730950 | 1.4142135623730951 | 1.414213562373095 | 0.70710678118654752 | 0.0031622776601683793 | 141.4213562373095 | 3 | 2.718281828459045 | 2.7182818284590452 | 2.302585092994046 | 2.3025850929940457 | 2 | 2.0000000000000000 | 6.0000000000000000 | 3

SELECT factorial(5), gcd(12, 18), lcm(4, 6), pi(), degrees(pi()), radians(180), sin(0), cos(0), atan2(1, 1), width_bucket(5.35, 0.024, 10.06, 5), scale(1.200), trim_scale(1.200), min_scale(1.200)
--> 120 | 6 | 12 | 3.141592653589793 | 180 | 3.141592653589793 | 0 | 1 | 0.7853981633974483 | 3 | 3 | 1.2 | 1

SELECT sqrt(-1)
--> error 2201F

SELECT ln(0)
--> error 2201E

SELECT 1 / 0
--> error 22012

SELECT 1 % 0
--> error 22012

SELECT 1.0 / 0
--> error 22012

SELECT 5 & 3, 5 | 3, 5 # 3, ~5, 1 << 4, 16 >> 2, |/ 25.0, round(||/ 27.0)
--> 1 | 7 | 6 | -6 | 16 | 4 | 5 | 3

SELECT greatest(1, 5, 3), least(1, NULL, 3), greatest('a', 'b'), greatest(NULL, NULL), greatest(1, 2.5), nullif(1, 1), nullif(1, 2), nullif('a', 'b'), coalesce(NULL, 'x'), coalesce(NULL, NULL)
--> 5 | 1 | b | NULL | 2.5 | NULL | 1 | a | x | NULL

SELECT 2147483647 + 1
--> error 22003

SELECT 9223372036854775807 + 1
--> error 22003

SELECT 32767::smallint + 1::smallint
--> error 22003

SELECT num_nulls(1, NULL, 'a'), num_nonnulls(1, NULL)
--> 1 | 1

SELECT 1e3, 1.5e-2, .5, 5., 1_000, 0x1F, 0b101, 0o17
--> 1000 | 0.015 | 0.5 | 5 | 1000 | 31 | 5 | 15

## to_char
SELECT to_char(TIMESTAMP '2024-03-05 14:07:09.123456', 'YYYY-MM-DD HH24:MI:SS.MS US'), to_char(DATE '2024-03-05', 'Day, DD Month YYYY'), to_char(DATE '2024-03-05', 'FMDay, FMDD FMMonth YYYY'), to_char(TIMESTAMP '2024-03-05 14:07:09', 'HH12:MI AM'), to_char(TIMESTAMP '2024-03-05 14:07:09', 'hh:mi pm')
--> 2024-03-05 14:07:09.123 123456 | Tuesday  , 05 March     2024 | Tuesday, 5 March 2024 | 02:07 PM | 02:07 pm

SELECT to_char(DATE '2024-03-05', 'DY dy Dy MON mon Mon'), to_char(DATE '2024-03-05', 'D ID DDD WW W IW IYYY Q CC J'), to_char(DATE '2024-03-02', 'DDth ddth FMDDth'), to_char(DATE '2024-03-05', 'YY Y YYY Y,YYY RM'), to_char(DATE '2024-03-05', '"Year" YYYY "MM"')
--> TUE tue Tue MAR mar Mar | 3 2 065 10 1 10 2024 1 21 2460375 | 02nd 02nd 2nd | 24 4 024 2,024 III  | Year 2024 MM

SELECT to_char(TIMESTAMPTZ '2024-07-05 14:07:09+00' AT TIME ZONE 'UTC', 'TZ OF'), to_char(TIMESTAMPTZ '2024-07-05 14:07:09+00', 'HH24 TZ OF TZH:TZM')
-->  +00 | 14 UTC +00 +00:00

SELECT to_char(INTERVAL '15 hours 2 minutes 12 seconds', 'HH24:MI:SS'), to_char(INTERVAL '3 days 26 hours', 'DD HH24')
--> 15:02:12 | 03 26

SELECT to_char(12, '999'), to_char(-12, '999'), to_char(12, '0999'), to_char(1234.567, '9,999.99'), to_char(1234567, '9,999,999'), to_char(12, '9,999'), to_char(0.1, '9.99'), to_char(0.1, '0.99'), to_char(1234, '99'), to_char(-0.5, '9.9')
-->   12 |  -12 |  0012 |  1,234.57 |  1,234,567 |     12 |   .10 |  0.10 |  ## |  -.5

SELECT to_char(12.5, 'FM999.99'), to_char(12.5, 'FM999.00'), to_char(0.1, 'FM9.9'), to_char(0, 'FM9.9'), to_char(0, 'FM999'), to_char(0, '999'), to_char(1234.5, 'FM9,999.00'), to_char(1000000, 'FM9,999,999'), to_char(5, 'FM000')
--> 12.5 | 12.50 | .1 | 0. | 0 |    0 | 1,234.50 | 1,000,000 | 005

SELECT to_char(12, 'S999'), to_char(-12, 'S999'), to_char(12, '999S'), to_char(-12, '999S'), to_char(-12, '999MI'), to_char(12, '999MI'), to_char(-12, '999PR'), to_char(12, '999PR'), to_char(12, 'SG999'), to_char(12, 'PL999')
-->  +12 |  -12 |  12+ |  12- |  12- |  12  |  <12> |   12  | + 12 | +  12

SELECT to_char(485, 'RN'), to_char(485, 'FMRN'), to_char(482, '999th'), to_char(12.45, '99V9'), to_char(1234.5, '9.99EEEE'), to_char(12, 'L999'), to_char(12, '"n: "999'), to_char(148.5::float8, '999D99')
-->         CDLXXXV | CDLXXXV |  482nd |  125 |  1.23e+03 | $  12 | n:   12 |  148.50

SELECT to_date('05 Dec 2000', 'DD Mon YYYY'), to_date('20240305', 'YYYYMMDD'), to_date('2024/3/5', 'YYYY-MM-DD'), to_timestamp('2024-03-05 14:07', 'YYYY-MM-DD HH24:MI'), to_timestamp('03/05/24 2:07 PM', 'MM/DD/YY HH12:MI PM'), to_timestamp(1709647629.5)
--> 2000-12-05 | 2024-03-05 | 2024-03-05 | 2024-03-05 14:07:00+00:00 | 2024-03-05 14:07:00+00:00 | 2024-03-05 14:07:09.5+00:00

SELECT to_date('2024-13-05', 'YYYY-MM-DD')
--> error 22008

SELECT to_date('abc', 'YYYY')
--> error 22007

SELECT to_date('2024-02-30', 'YYYY-MM-DD')
--> error 22008

SELECT to_number('12,454.8-', '99G999D9S'), to_number('$1,234.50', 'L9,999.99'), to_number('-12', 'S99'), to_number('0012', '9999')
--> -12454.8 | 1234.50 | -12 | 12

SELECT to_number('abc', '999')
--> error 22P02

## Names of months and days without padding
SELECT '[' || to_char(timestamp '2024-03-01 14:05', 'TMMonth') || '][' || to_char(timestamp '2024-03-01 14:05', 'Month') || '][' || to_char(timestamp '2024-03-01 14:05', 'TMDay, TMMON DD') || '][' || to_char(timestamp '2024-03-01 14:05', 'FMDay FMDD') || ']'
--> [March][March    ][Friday, MAR 01][Friday 1]

SELECT to_char(date '2024-05-07', 'tmmonth|tmday|TMDY|TMDD|TMfmDD|month|day')
--> may|tuesday|TUE|07|fm07|may      |tuesday  

SELECT to_char(date '2024-05-07', 'FMTMMonth|FMx|TMx|FM "at" DD|FMFMDD|FM')
--> T05onth|x|x| at 07|FM07|

SELECT to_char(date '2024-05-07', 'DD\MM\'), to_char(date '2024-05-07', 'FM\DD FM\"x')
--> 07\05\ | \07 "x
