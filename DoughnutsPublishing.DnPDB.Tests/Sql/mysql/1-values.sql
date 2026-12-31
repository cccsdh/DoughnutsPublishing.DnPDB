## Conditions are numbers
SELECT 1 = 1, 1 = 2, NULL = 1, TRUE, FALSE, true + 1, NOT 0, NOT 5, !1, NOT NULL
--> 1 | 0 | NULL | 1 | 0 | 2 | 1 | 0 | 0 | NULL

SELECT 1 AND 2, 0 OR 3, NULL AND 0, NULL OR 1, NULL AND 1, 1 XOR 1, 1 XOR 0, NULL XOR 1
--> 1 | 1 | 0 | 1 | NULL | 0 | 1 | NULL

SELECT 1 || 0, 0 || 0, 1 && 2, 'a' || 'b', '1a' || 0
--> 1 | 0 | 1 | 0 | 1

SELECT 5 IS TRUE, 0 IS FALSE, NULL IS UNKNOWN, 0 IS NOT TRUE, NULL IS NULL, 'a' IS TRUE
--> 1 | 1 | 1 | 1 | 1 | 0

SELECT 1 <=> 1, NULL <=> NULL, 1 <=> NULL, 'a' <=> 'A', (1, NULL) <=> (1, NULL)
--> 1 | 1 | 0 | 1 | 1

SELECT 'x' WHERE 5
--> x

SELECT 'x' WHERE '0abc'
--> none

SELECT 'x' WHERE 'abc'
--> none

SELECT 'x' WHERE 0.4
--> x

SELECT (1 = 1) + (2 = 2), (1 < 2) = TRUE, 3 > 2 > 1, 3 = 3 = 3
--> 2 | 1 | 0 | 0

SELECT 5 BETWEEN 1 AND 10, 5 NOT BETWEEN 1 AND 10, 2 IN (1, 2), 2 NOT IN (1, NULL), NULL IN (1), 3 IN (1, NULL)
--> 1 | 0 | 1 | NULL | NULL | NULL

SELECT IF(1 = 1, 'yes', 'no'), IF(NULL, 1, 2), CASE WHEN 1 THEN 'a' END, CASE 1 WHEN '1' THEN 'b' END
--> yes | 2 | a | b

SELECT EXISTS (SELECT 1), NOT EXISTS (SELECT 1)
--> 1 | 0

SELECT -(-3), - -3, +'5', -'5a', - TRUE
--> 3 | 3 | 5 | -5 | -1

## Strings and numbers
SELECT 'abc' = 0, '5' + 1, '5abc' + 1, 'abc' + 1, '1.5' * 2, '1e2' + 0, ' 7' + 0, '' + 0, '0x10' + 0
--> 1 | 6 | 6 | 1 | 3 | 100 | 7 | 0 | 0

SELECT '10' = 10, '10' = 10.0, '10a' = 10, 'a' < 1, '10' < '9', 10 < '9', '1' = '01', 1 = '01', '1.0' = 1
--> 1 | 1 | 1 | 1 | 1 | 0 | 0 | 1 | 1

SELECT '5' - '3', '6' / '4', '7' DIV '2', '7' % '4', -'3'
--> 2 | 1.5 | 3 | 3 | -3

SELECT 0.1 + 0.2, 0.1 + 0.2 = 0.3, 0.1e0 + 0.2e0, 1.10 + 2, 1.5 * 1.5, 1.50 * 2, 3 - 0.10
--> 0.3 | 1 | 0.30000000000000004 | 3.10 | 2.25 | 3.00 | 2.90

SELECT 1 + NULL, NULL * 0, 1 / NULL
--> NULL | NULL | NULL

SELECT 9007199254740993 = '9007199254740993', 9007199254740993 = 9007199254740992.0
--> 1 | 0

SELECT 1 IN ('1', 'a'), 'a' IN (0), '1' IN (1, 2), 'b' IN ('a', 'B')
--> 1 | 1 | 1 | 1

SELECT 5 BETWEEN '1' AND '10', '5' BETWEEN '1' AND '10', '5' BETWEEN 1 AND 10
--> 1 | 0 | 1

SELECT CONCAT(1, 2.50, 'a', TRUE), CONCAT('a', NULL), 'a' 'b' "c"
--> 12.50a1 | NULL | abc

SELECT 1 = 1.0, 1.0, 1.10, 100, 1e3, 1.5e0, .5, 5., 0x41, X'4142', b'101', 0b11, 0x41 + 0, 0xFF = 255
--> 1 | 1.0 | 1.10 | 100 | 1000 | 1.5 | 0.5 | 5 | X'41' | X'4142' | X'05' | X'03' | 65 | 1

SELECT CAST('12abc' AS SIGNED), CAST('abc' AS DECIMAL(5,2)), CAST(1.5 AS SIGNED), CAST(-1.5 AS SIGNED), CAST('1.9' AS SIGNED), CAST(2.5e0 AS SIGNED), CAST(-1 AS UNSIGNED), CAST('1.555' AS DECIMAL(5,2))
--> 12 | 0.00 | 2 | -2 | 1 | 2 | 18446744073709551615 | 1.56

## Division
SELECT 1/3, 2/3, 1.0/3, 1.00/3, 10/2, 1/0, 5 % 0, 5 DIV 0, 1.5 DIV 1, -7 DIV 2, -7 % 3, 7 % -3, 5.5 % 2, MOD(7, 2), 7 MOD 4
--> 0.3333 | 0.6667 | 0.33333 | 0.333333 | 5.0000 | NULL | NULL | NULL | 1 | -3 | -1 | 1 | 1.5 | 1 | 3

SELECT 1/3e0, 1e0/0, 5e0 % 3, 1/3*3, 2/4, 0.5/3, 1/7/7
--> 0.3333333333333333 | NULL | 2 | 0.9999 | 0.5000 | 0.16667 | 0.02041429

SELECT 10/3.00, 100000/3, 1000000000/7, 0.00001/3
--> 3.3333 | 33333.3333 | 142857142.8571 | 0.000003333

SELECT 5 & 3, 5 | 3, 5 ^ 3, ~0, 1 << 3, 16 >> 2, ~5 & 7, 1 << 63, -1 & 7, -1 | 0
--> 1 | 7 | 6 | 18446744073709551615 | 8 | 4 | 2 | 9223372036854775808 | 7 | 18446744073709551615

SELECT 2 + 3 * 4, (2 + 3) * 4, 10 - 2 - 3, 2 * 3 % 4, 1 + 1 << 2, 1 | 2 + 4, 5 & 4 = 4, NOT 1 + 1, NOT 1 = 2, ! 1 = 2, -2 ^ 2
--> 14 | 20 | 5 | 2 | 8 | 7 | 1 | 0 | 1 | 0 | 18446744073709551612

## Limits of numbers
SELECT 9223372036854775807, 9223372036854775808, 18446744073709551615, 18446744073709551616, -9223372036854775808
--> 9223372036854775807 | 9223372036854775808 | 18446744073709551615 | 18446744073709551616 | -9223372036854775808

SELECT 9223372036854775807 + 1
--> error 22003 1690

SELECT 9223372036854775807 * 2
--> error 22003 1690

SELECT 18446744073709551615 + 1
--> error 22003 1690

SELECT CAST(1 AS UNSIGNED) - 2
--> error 22003 1690

SELECT CAST(1 AS UNSIGNED) + 2, CAST(5 AS UNSIGNED) - 2, 9223372036854775808 - 1, CAST(1 AS UNSIGNED) * -1.0
--> 3 | 3 | 9223372036854775807 | -1.0

SELECT 1e308 * 10
--> error 22003 1690

SELECT 123456789012345678.123456789
--> 123456789012345678.123456789

SELECT ABS(-5), ABS(-9223372036854775808)
--> error 22003 1690

## How strings compare
SELECT 'a' = 'A', 'a' = 'Á', 'a' = 'a ', 'a' < 'B', 'B' < 'a', 'ß' = 'ss', 'æ' = 'ae', 'ø' = 'o', 'ł' = 'l', 'ñ' = 'n', 'ü' = 'u', 'ü' = 'ue'
--> 1 | 1 | 0 | 1 | 0 | 1 | 1 | 1 | 1 | 1 | 1 | 0

SELECT 'a' LIKE 'A', 'á' LIKE 'a', 'a ' LIKE 'a', 'abc' LIKE 'A%', 'ab' LIKE 'a_', 'a%' LIKE 'a\%', 'ab' LIKE 'a\%', 'a%' LIKE 'a|%' ESCAPE '|', NULL LIKE 'a', 12 LIKE '1%', 'a\\b' LIKE 'a\\\\b'
--> 1 | 1 | 0 | 1 | 1 | 1 | 0 | 1 | NULL | 1 | 1

SELECT BINARY 'a' = 'A', 'a' = BINARY 'a', 'a' COLLATE utf8mb4_bin = 'A', 'a' COLLATE utf8mb4_0900_as_cs = 'A', 'a' COLLATE utf8mb4_0900_as_ci = 'A', 'a' COLLATE utf8mb4_0900_as_ci = 'á', 'a' COLLATE utf8mb4_general_ci = 'a '
--> 0 | 1 | 0 | 0 | 1 | 0 | 1

SELECT 'a' COLLATE utf8mb4_0900_bin = 'a ', 'a' COLLATE utf8mb4_bin = 'a ', 'a' COLLATE utf8mb4_unicode_ci = 'á '
--> 0 | 1 | 1

SELECT x FROM (SELECT 'b' x UNION ALL SELECT 'A' UNION ALL SELECT 'a' UNION ALL SELECT 'C' UNION ALL SELECT '_' UNION ALL SELECT '1' UNION ALL SELECT 'á' UNION ALL SELECT '' UNION ALL SELECT NULL UNION ALL SELECT 'ab' UNION ALL SELECT ' a' UNION ALL SELECT '-') t ORDER BY x, BINARY x
--> NULL
-->
-->  a
--> _
--> -
--> 1
--> A
--> a
--> á
--> ab
--> b
--> C

SELECT x, COUNT(*) FROM (SELECT 'b' x UNION ALL SELECT 'A' UNION ALL SELECT 'a' UNION ALL SELECT 'B' UNION ALL SELECT 'á') t GROUP BY x ORDER BY x
--> A | 3
--> b | 2

SELECT DISTINCT x FROM (SELECT 'b' x UNION ALL SELECT 'A' UNION ALL SELECT 'a') t ORDER BY x
--> A
--> b

SELECT 'a' UNION SELECT 'A'
--> a

SELECT MIN(x), MAX(x), COUNT(DISTINCT x) FROM (SELECT 'b' x UNION ALL SELECT 'A' UNION ALL SELECT 'a' UNION ALL SELECT 'C') t
--> A | C | 3

SELECT 'a\nb', 'it''s', 'it\'s', "say ""x""", "it's", 'a\tb', 'a\%b', 'a\_b', 'a\xb', 'a\\b', '\Z' = CHAR(26), 'a\0b' = CONCAT('a', CHAR(0), 'b')
--> a
--> b | it's | it's | say "x" | it's | a	b | a\%b | a\_b | axb | a\b | 1 | 1

SELECT N'text', _utf8mb4'text', _binary'a' = 'A', LENGTH('é'), CHAR_LENGTH('é')
--> text | text | 0 | 2 | 1

## Dates in comparisons
SELECT DATE '2024-02-29' = '2024-02-29', DATE '2024-02-29' = '2024-2-29', DATE '2024-02-29' < '2024-03-01 10:00', DATE '2024-02-29' = 20240229, TIMESTAMP '2024-02-29 10:00:00' > DATE '2024-02-29'
--> 1 | 1 | 1 | 1 | 1

SELECT DATE '2024-02-29' + 1, TIMESTAMP '2024-02-29 10:11:12' + 0, TIME '10:11:12' + 0, TIME '10:11:12.5' + 0
--> 20240230 | 20240229101112 | 101112 | 101112.5

SELECT DATE '2024-02-29' = 'abc'
--> error HY000 1525

SELECT DATE '2024-02-30'
--> error HY000 1525

SELECT '2024-02-29' < DATE '2024-03-01', '2024-2-9' = DATE '2024-02-09', '20240229' = DATE '2024-02-29'
--> 1 | 1 | 1

SELECT DATE '2024-02-29', TIME '10:11:12', TIME '25:00:00', TIME '-10:00:00', TIMESTAMP '2024-02-29 10:11:12', TIMESTAMP '2024-02-29 10:11:12.123456', {d '2024-02-29'}, {ts '2024-02-29 10:11:12'}
--> 2024-02-29 | 10:11:12 | 1.01:00:00 | -10:00:00 | 2024-02-29 10:11:12 | 2024-02-29 10:11:12.123456 | 2024-02-29 | 2024-02-29 10:11:12
