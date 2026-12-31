## Strings
SELECT CONCAT('a', 1, 'b'), CONCAT('a', NULL), CONCAT_WS(', ', 'a', NULL, 'b'), CONCAT_WS(NULL, 'a')
--> a1b | NULL | a, b | NULL

SELECT LENGTH('é'), CHAR_LENGTH('é'), CHARACTER_LENGTH('ab'), OCTET_LENGTH('é'), BIT_LENGTH('a')
--> 2 | 1 | 2 | 2 | 8

SELECT UPPER('abc'), LOWER('ABC'), UCASE('x'), LCASE('X')
--> ABC | abc | X | x

SELECT LEFT('hello', 2), RIGHT('hello', 3), LEFT('a', 9), LEFT('abc', -1), RIGHT('abc', 0)
--> he | llo | a |  | 

SELECT SUBSTRING('hello', 2), SUBSTRING('hello', 2, 3), SUBSTR('hello', -3, 2), MID('hello', 2, 2), SUBSTRING('hello' FROM 2 FOR 2), SUBSTRING('hello', 0), SUBSTRING('hello', 9)
--> ello | ell | ll | el | el |  | 

SELECT SUBSTRING_INDEX('www.mysql.com', '.', 2), SUBSTRING_INDEX('www.mysql.com', '.', -2), SUBSTRING_INDEX('abc', 'x', 1), SUBSTRING_INDEX('a.b', '.', 0)
--> www.mysql | mysql.com | abc | 

SELECT TRIM('  a '), LTRIM('  a'), RTRIM('a  '), TRIM(BOTH 'x' FROM 'xxaxx'), TRIM(LEADING 'x' FROM 'xxa'), TRIM('ab' FROM 'abcab')
--> a | a | a | a | a | c

SELECT LPAD('5', 3, '0'), RPAD('ab', 5, 'xy'), LPAD('hello', 2, 'x'), LPAD('a', 3, ''), LPAD('a', -1, 'x')
--> 005 | abxyx | he | a | NULL

SELECT REPLACE('banana', 'a', 'o'), REPLACE('Banana', 'b', 'x'), REVERSE('abc'), REPEAT('ab', 3), REPEAT('a', -1), SPACE(3)
--> bonono | Banana | cba | ababab |  |    

SELECT INSTR('foobar', 'BAR'), LOCATE('bar', 'foobarbar'), LOCATE('bar', 'foobarbar', 5), POSITION('o' IN 'foo'), LOCATE('x', 'abc'), LOCATE('', 'abc')
--> 4 | 4 | 7 | 2 | 0 | 1

SELECT INSERT('Quadratic', 3, 4, 'What'), INSERT('Quadratic', -1, 4, 'What'), INSERT('Quadratic', 3, 100, 'What')
--> QuWhattic | Quadratic | QuWhat

SELECT ASCII('a'), ASCII(''), ORD('a'), ORD('é'), CHAR(77, 121 USING utf8mb4), HEX('abc'), HEX(255), UNHEX('4D79'), HEX(UNHEX('xx'))
--> 97 | 0 | 97 | 50089 | My | 616263 | FF | X'4D79' | NULL

SELECT FIELD('b', 'a', 'B', 'c'), FIELD('x', 'a'), ELT(2, 'a', 'b'), ELT(3, 'a', 'b'), FIND_IN_SET('b', 'a,b,c'), FIND_IN_SET('x', 'a,b'), FIND_IN_SET('b', NULL)
--> 2 | 0 | b | NULL | 2 | 0 | NULL

SELECT FORMAT(1234567.891, 2), FORMAT(1234.5, 0), FORMAT(-1234.567, 1), FORMAT(12, 3)
--> 1,234,567.89 | 1,235 | -1,234.6 | 12.000

SELECT STRCMP('a', 'b'), STRCMP('b', 'A'), STRCMP('a', 'A'), SOUNDEX('Robert'), SOUNDEX('Rupert'), 'Robert' SOUNDS LIKE 'Rupert'
--> -1 | 1 | 0 | R163 | R163 | 1

SELECT QUOTE('it''s'), QUOTE(NULL), TO_BASE64('abc'), CAST(FROM_BASE64('YWJj') AS CHAR)
--> 'it\'s' | NULL | YWJj | abc

SELECT MAKE_SET(5, 'a', 'b', 'c'), EXPORT_SET(5, 'Y', 'N', ',', 4), CONV('ff', 16, 10), CONV(10, 10, 2), BIN(5), OCT(8), CONV('zz', 36, 10)
--> a,c | Y,N,Y,N | 255 | 1010 | 101 | 10 | 1295

SELECT SHA2('a', 256), CRC32('MySQL')
--> ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb | 3259397556

SELECT 'abc' REGEXP '^a', 'abc' RLIKE 'B', 'abc' NOT REGEXP 'z', REGEXP_LIKE('Abc', 'a', 'c'), REGEXP_INSTR('dog cat dog', 'dog', 2), REGEXP_SUBSTR('abc def', '[a-z]+', 1, 2), REGEXP_REPLACE('a b c', 'b', 'X')
--> 1 | 1 | 1 | 0 | 9 | def | a X c

SELECT 'a_c' LIKE 'a\_c', 'abc' LIKE 'a\_c', 'abc' LIKE 'A%', 'a%' LIKE 'a|%' ESCAPE '|', 'abc' LIKE BINARY 'A%', NULL LIKE 'a'
--> 1 | 0 | 1 | 1 | 0 | NULL

SELECT INET_ATON('10.0.5.9'), INET_NTOA(167773449), IS_IPV4('10.0.5.9'), IS_IPV4('x'), IS_IPV6('::1'), IS_UUID('6ccd780c-baba-1026-9564-5b8c656024db')
--> 167773449 | 10.0.5.9 | 1 | 0 | 1 | 1

SELECT CHAR_LENGTH(UUID()), HEX(UUID_TO_BIN('6ccd780c-baba-1026-9564-5b8c656024db')), BIN_TO_UUID(UUID_TO_BIN('6ccd780c-baba-1026-9564-5b8c656024db'))
--> 36 | 6CCD780CBABA102695645B8C656024DB | 6ccd780c-baba-1026-9564-5b8c656024db

SELECT 'a' 'b', N'x', _utf8mb4'y', X'4142', 0x41, b'1000001', CONVERT('a' USING utf8mb4), CAST(X'41' AS CHAR)
--> ab | x | y | X'4142' | X'41' | X'41' | a | A

SELECT CAST('12abc' AS SIGNED), CAST(-1 AS UNSIGNED), CAST('1.256' AS DECIMAL(5, 2)), CAST(1.5 AS CHAR), CAST('2024-01-02' AS DATE), CAST('abc' AS CHAR(2)), CONVERT('5', SIGNED), CAST('10:11' AS TIME), CAST(1 AS DOUBLE)
--> 12 | 18446744073709551615 | 1.26 | 1.5 | 2024-01-02 | ab | 5 | 10:11:00 | 1

SELECT 'a' COLLATE utf8mb4_bin = 'A', BINARY 'a' = 'A', 'a' = 'A', 'a' < 'B'
--> 0 | 0 | 1 | 1

SELECT CHARSET('a'), COLLATION('a'), COLLATION(1)
--> utf8mb4 | utf8mb4_0900_ai_ci | binary

SELECT NOPE('a')
--> error 42000 1305

SELECT LPAD('a')
--> error 42000 1582

## Numbers
SELECT ABS(-5), ABS(-1.5), SIGN(-3), SIGN(0), CEIL(1.2), CEILING(-1.2), FLOOR(-1.2), FLOOR(5)
--> 5 | 1.5 | -1 | 0 | 2 | -1 | -2 | 5

SELECT ROUND(2.5), ROUND(-2.5), ROUND(1.255, 2), ROUND(1234, -2), ROUND(2.5e0), ROUND(1.5e0), TRUNCATE(1.999, 1), TRUNCATE(-1.999, 1), TRUNCATE(122, -2)
--> 3 | -3 | 1.26 | 1200 | 2 | 2 | 1.9 | -1.9 | 100

SELECT MOD(10, 3), 10 MOD 3, 10 % 3, MOD(-10, 3), MOD(5.5, 2), MOD(5, 0), 7 DIV 2, -7 DIV 2, 7 DIV 0
--> 1 | 1 | 1 | -1 | 1.5 | NULL | 3 | -3 | NULL

SELECT POW(2, 10), POWER(2, 0.5), SQRT(16), SQRT(-1), EXP(0), LN(1), LOG(2, 8), LOG10(100), LOG2(8), LOG(0)
--> 1024 | 1.4142135623730951 | 4 | NULL | 1 | 0 | 3 | 2 | 3 | NULL

SELECT SIN(0), COS(0), TAN(0), COT(1), ATAN(1), ATAN2(1, 1), DEGREES(PI()), RADIANS(180), ACOS(2)
--> 0 | 1 | 0 | 0.6420926159343306 | 0.7853981633974483 | 0.7853981633974483 | 180 | 3.141592653589793 | NULL

SELECT GREATEST(1, 5, 3), LEAST(1, 5, 3), GREATEST('a', 'B', 'c'), GREATEST(1, NULL), LEAST(1.5, 2), GREATEST('10', 9)
--> 5 | 1 | c | NULL | 1.5 | 9

SELECT 5 & 3, 5 | 3, 5 ^ 3, ~0, 1 << 4, 256 >> 4, BIT_COUNT(7)
--> 1 | 7 | 6 | 18446744073709551615 | 16 | 16 | 3

SELECT 1 + 1.5, 2 * 1.50, 10 / 4, 10 / 3.00, 0.1 + 0.2, 1e0 / 3, 5 - 7, -(-3), 1 / 0
--> 2.5 | 3.00 | 2.5000 | 3.3333 | 0.3 | 0.3333333333333333 | -2 | 3 | NULL

SELECT 9223372036854775807 + 1
--> error 22003 1690

SELECT CAST(5 AS UNSIGNED) - 7
--> error 22003 1690

SELECT 18446744073709551615, 9223372036854775808 - 1, 1.0 * 3
--> 18446744073709551615 | 9223372036854775807 | 3.0

SELECT IF(1 > 0, 'y', 'n'), IF(NULL, 1, 2), IFNULL(NULL, 'x'), IFNULL(1, 2), NULLIF(1, 1), NULLIF(1, 2), ISNULL(NULL), ISNULL(1), COALESCE(NULL, NULL, 3)
--> y | 2 | x | 1 | NULL | 1 | 1 | 0 | 3

SELECT CASE 2 WHEN 1 THEN 'a' WHEN 2 THEN 'b' END, CASE WHEN 0 THEN 'a' END, INTERVAL(23, 1, 15, 17, 30, 44, 200)
--> b | NULL | 3

SELECT RAND(3) = RAND(3), RAND() BETWEEN 0 AND 1
--> 1 | 1

SELECT EXP(800)
--> error 22003 1690

## Aggregates
CREATE TABLE t (id INT, g VARCHAR(5), n INT, d DECIMAL(5, 2), f DOUBLE)

INSERT INTO t VALUES (1, 'a', 10, 1.50, 1.5), (2, 'a', 20, 2.25, 2.5), (3, 'b', NULL, NULL, NULL), (4, 'b', 5, 3.00, 0.5), (5, NULL, 5, 1.00, 4)

SELECT COUNT(*), COUNT(n), COUNT(DISTINCT n), SUM(n), AVG(n), MIN(n), MAX(n) FROM t
--> 5 | 4 | 3 | 40 | 10.0000 | 5 | 20

SELECT SUM(d), AVG(d), MIN(d), MAX(d), SUM(f), AVG(f) FROM t
--> 7.75 | 1.937500 | 1.00 | 3.00 | 8.5 | 2.125

SELECT STD(n), STDDEV(n), STDDEV_POP(n), STDDEV_SAMP(n), VARIANCE(n), VAR_POP(n), VAR_SAMP(n) FROM t
--> 6.123724356957945 | 6.123724356957945 | 6.123724356957945 | 7.0710678118654755 | 37.5 | 37.5 | 50

SELECT GROUP_CONCAT(id), GROUP_CONCAT(id ORDER BY id DESC), GROUP_CONCAT(DISTINCT n ORDER BY n SEPARATOR '; '), GROUP_CONCAT(g, '-', id ORDER BY id) FROM t
--> 1,2,3,4,5 | 5,4,3,2,1 | 5; 10; 20 | a-1,a-2,b-3,b-4

SELECT g, GROUP_CONCAT(n ORDER BY id SEPARATOR '') FROM t GROUP BY g ORDER BY g
--> NULL | 5
--> a | 1020
--> b | 5

SELECT BIT_AND(n), BIT_OR(n), BIT_XOR(n) FROM t
--> 0 | 31 | 30

SELECT COUNT(DISTINCT g, n), SUM(DISTINCT n), AVG(DISTINCT n) FROM t
--> 3 | 35 | 11.6667

SELECT SUM(n), AVG(n), COUNT(*), GROUP_CONCAT(n), BIT_AND(n), MAX(n) FROM t WHERE id > 100
--> NULL | NULL | 0 | NULL | 18446744073709551615 | NULL

SELECT SUM(g = 'a'), SUM(n > 5), AVG(n > 5) FROM t
--> 2 | 2 | 0.5000

SELECT SUM(g) FROM t
--> 0

SELECT id, SUM(n) OVER (PARTITION BY g ORDER BY id) FROM t ORDER BY id
--> 1 | 10
--> 2 | 30
--> 3 | NULL
--> 4 | 5
--> 5 | 5

SELECT id, ROW_NUMBER() OVER w, DENSE_RANK() OVER (ORDER BY n), PERCENT_RANK() OVER (ORDER BY n), LEAD(id) OVER w, NTH_VALUE(id, 2) OVER w FROM t WINDOW w AS (ORDER BY id) ORDER BY id
--> 1 | 1 | 3 | 0.75 | 2 | NULL
--> 2 | 2 | 4 | 1 | 3 | 2
--> 3 | 3 | 1 | 0 | 4 | 2
--> 4 | 4 | 2 | 0.25 | 5 | 2
--> 5 | 5 | 2 | 0.25 | NULL | 2

SELECT id, SUM(n) OVER (ORDER BY id ROWS BETWEEN 1 PRECEDING AND CURRENT ROW), COUNT(*) OVER () FROM t ORDER BY id
--> 1 | 10 | 5
--> 2 | 30 | 5
--> 3 | 20 | 5
--> 4 | 5 | 5
--> 5 | 10 | 5

SELECT DATABASE() IS NOT NULL, VERSION() LIKE '9.%', CONNECTION_ID() > 0, USER() IS NOT NULL, CURRENT_USER() IS NOT NULL, SCHEMA() = DATABASE()
--> 1 | 1 | 1 | 1 | 1 | 1

SELECT BENCHMARK(1, 1), SLEEP(0), GET_LOCK('a', 1), IS_FREE_LOCK('b'), RELEASE_LOCK('a'), RELEASE_LOCK('b')
--> 0 | 0 | 1 | 1 | 1 | NULL

## Bytes
CREATE TABLE b (id INT PRIMARY KEY, b BLOB, v VARBINARY(20), f BINARY(4), s VARCHAR(20))

INSERT INTO b VALUES (1, X'020304', X'0102', X'01', 'aé'), (2, X'0102ff', X'', X'41', 'A')

SELECT POSITION(X'01' IN b), LOCATE(X'03', b, 2), INSTR(b, X'04'), LOCATE(X'02', v), LOCATE('A', f) FROM b ORDER BY id
--> 0 | 2 | 3 | 2 | 0
--> 1 | 0 | 0 | 0 | 1

SELECT LENGTH(b), CHAR_LENGTH(b), CHAR_LENGTH(f), HEX(f), HEX(SUBSTRING(b, 2)), HEX(LEFT(b, 1)), HEX(RIGHT(b, 2)), HEX(REVERSE(b)) FROM b ORDER BY id
--> 3 | 3 | 4 | 01000000 | 0304 | 02 | 0304 | 040302
--> 3 | 3 | 4 | 41000000 | 02FF | 01 | 02FF | FF0201

SELECT HEX(REPLACE(b, X'02', X'0A0B')), HEX(LPAD(v, 4, X'00')), HEX(RPAD(v, 1, X'00')), HEX(CONCAT(b, 'x')), HEX(REPEAT(v, 2)), HEX(TRIM(X'20FF20')), HEX(INSERT(b, 2, 1, X'FE')), HEX(SUBSTRING_INDEX(b, X'02', 1)), HEX(TRIM(LEADING X'01' FROM b)) FROM b ORDER BY id
--> 0A0B0304 | 00000102 | 01 | 02030478 | 01020102 | FF | 02FE04 |  | 020304
--> 010A0BFF | 00000000 | 00 | 0102FF78 |  | FF | 01FEFF | 01 | 02FF

SELECT id FROM b WHERE b = X'020304' OR f = X'41000000' ORDER BY id
--> 1
--> 2

SELECT STRCMP(b, X'0203'), b < X'0200', v = '', HEX(COALESCE(v, 'x')), HEX(LOWER(X'41')) FROM b ORDER BY id
--> 1 | 0 | 0 | 0102 | 41
--> -1 | 1 | 1 |  | 41

SELECT HEX(MIN(b)), HEX(MAX(f)), GROUP_CONCAT(HEX(v) ORDER BY id) FROM b
--> 0102FF | 41000000 | 0102,
