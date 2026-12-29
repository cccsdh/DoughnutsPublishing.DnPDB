## Statements need no semicolons, and names can have brackets
CREATE TABLE [dbo].[Order Line]([Id] [int] NOT NULL PRIMARY KEY, [Text] [nvarchar](20) NULL, [select] INT)

INSERT [dbo].[Order Line]([Id], [Text], [select]) VALUES (1, N'a]b', 5) INSERT INTO [Order Line] VALUES (2, NULL, 6)

SELECT [Id], "Text", o.[select] FROM [Order Line] AS o ORDER BY Id
--> 1 | a]b | 5
--> 2 | NULL | 6

SELECT [Name] = Text, 'Two words' = 1, 3 [x]]y], 4 AS 'z' FROM dbo.[Order Line] WHERE Id != 2 AND Id !> 1
--> a]b | 1 | 3 | 4

SELECT 1 a SELECT 2 b
--> 1
--> 2

## Numbers and operators
SELECT 7 % 3, -7 % 3, 7.5 % 2, 5 & 3, 5 | 3, 5 ^ 3, ~5, 1 + 2 * 3 % 2, 0xFF & 15
--> 1 | -1 | 1.5 | 1 | 7 | 6 | -6 | 1 | 15

SELECT 0x0A1b, 0x, $12.5, -$1, 1e3, .5
--> X'0A1B' | X'' | 12.5000 | -1.0000 | 1000 | 0.5

SELECT 1 / 3.0, 2 / 3.0, 10.0 / 3, 1.0 * 3, 0.5 * 0.5, 7 / 2, -7 / 2, 5 / 2.0E0
--> 0.333333 | 0.666666 | 3.333333 | 3.0 | 0.25 | 3 | -3 | 2.5

SELECT CAST(1 AS DECIMAL(20,10)) / 3, CAST(1 AS DECIMAL(38,10)) / 3, CAST(1.123456789 AS DECIMAL(28,9)) * CAST(1.123456789 AS DECIMAL(28,9)), CAST(1.5 AS DECIMAL(5,1)) + CAST(2.25 AS DECIMAL(5,2)), CAST(100 AS DECIMAL(10,2)) / CAST(7 AS DECIMAL(10,2))
--> 0.333333333333 | 0.3333333333 | 1.262155 | 3.75 | 14.2857142857142

SELECT $2 / 3, $10 * 0.333, $1.5555 * $1.5555, $1 + 1, CAST(1.5 AS SMALLMONEY)
--> 0.6666 | 3.3300000 | 2.4196 | 2.0000 | 1.5000

SELECT 1 / 0
--> error 22012

SELECT 2147483647 + 1
--> error 22003

SELECT CAST(200 AS TINYINT) + CAST(100 AS TINYINT)
--> error 22003

SELECT CAST(255 AS TINYINT), CAST(1 AS BIT) + 1, CAST(5 AS BIT)
--> 255 | 2 | TRUE

SELECT CAST(256 AS TINYINT)
--> error 22003

SELECT AVG(x), SUM(x) FROM (VALUES (1), (2)) t(x)
--> 1 | 3

SELECT AVG(x), SUM(x), MIN(x) FROM (VALUES (CAST(1 AS DECIMAL(10,2))), (1), (0)) t(x)
--> 0.666666 | 2.00 | 0.00

SELECT AVG(x), SUM(x) FROM (VALUES ($2.00), ($0), ($0)) t(x)
--> 0.6666 | 2.0000

SELECT x, SUM(x) OVER (ORDER BY x), AVG(1.0 * x) OVER () FROM (VALUES (1), (2), (4)) t(x)
--> 1 | 1 | 2.333333
--> 2 | 3 | 2.333333
--> 4 | 7 | 2.333333

## Strings become numbers and dates
SELECT '5' + 1, 'a' + 'b', '1.5' * 2.0, N'x' + 'y', '10' - 3, 1 + '1'
--> 6 | ab | 3.00 | xy | 7 | 2

SELECT 'a' + 1
--> error 22018

SELECT '5' * '2'
--> error 42804

SELECT 'a' + NULL, NULL + 1, 'a' + ''
--> NULL | NULL | a

SELECT CASE WHEN 1 = 1 THEN 'a' ELSE 1 END
--> error 22018

SELECT CASE WHEN 1 = 0 THEN 'a' ELSE 1 END
--> 1

SELECT CASE WHEN 1 = 1 THEN 1 ELSE 2.50 END, COALESCE(NULL, 1, 2.5)
--> 1.00 | 1.0

SELECT 1 AS x UNION ALL SELECT 2.50
--> 1.00
--> 2.50

CREATE TABLE T(Id INT PRIMARY KEY, N DECIMAL(9,2), D DATETIME, S VARCHAR(5), B BIT)

INSERT INTO T VALUES ('1', '1.005', '2024-01-05', 12, 'true')

INSERT INTO T VALUES (2, 1.005, '20240106 10:11:12.345', '7', 0)

INSERT INTO T VALUES (3, 2, 1.5, NULL, 5)

SELECT Id, N, D, S, B FROM T WHERE Id < '3' ORDER BY Id
--> 1 | 1.01 | 2024-01-05 00:00:00 | 12 | TRUE
--> 2 | 1.01 | 2024-01-06 10:11:12.347 | 7 | FALSE

SELECT Id FROM T WHERE D = '2024-01-05'
--> 1

SELECT Id FROM T WHERE D > '2024-01-05' AND S = 7
--> 2

SELECT Id FROM T WHERE B = 1 AND N = '2'
--> 3

SELECT Id FROM T WHERE B <> 'false' ORDER BY Id
--> 1
--> 3

SELECT D + 1, D - 1.5, D - CAST('2024-01-01' AS DATETIME) FROM T WHERE Id = 1
--> 2024-01-06 00:00:00 | 2024-01-03 12:00:00 | 1900-01-05 00:00:00

SELECT Id FROM T WHERE Id = 'x'
--> error 22018

INSERT INTO T(Id, S) VALUES (4, 'too long')
--> error 22001

INSERT INTO T(Id, S) VALUES (4, 'fits     ')

SELECT CAST('2024-01-05' AS DATE) + 1
--> error 42804

## TOP
CREATE TABLE T(Id INT PRIMARY KEY, V INT)

INSERT INTO T VALUES (1, 10), (2, 20), (3, 20), (4, 30), (5, 40)

SELECT TOP 2 Id FROM T ORDER BY Id DESC
--> 5
--> 4

SELECT TOP (1 + 1) Id FROM T ORDER BY Id
--> 1
--> 2

SELECT TOP 2 WITH TIES Id, V FROM T ORDER BY V
--> 1 | 10
--> 2 | 20
--> 3 | 20

SELECT TOP 30 PERCENT Id FROM T ORDER BY Id
--> 1
--> 2

SELECT DISTINCT TOP 2 V FROM T ORDER BY V DESC
--> 40
--> 30

SELECT TOP 1 Id FROM T WHERE Id > 3 UNION ALL SELECT TOP 1 Id FROM T WHERE Id < 2
--> 4
--> 1

SELECT Id FROM T ORDER BY Id OFFSET 1 ROWS FETCH NEXT 2 ROWS ONLY
--> 2
--> 3

SELECT * FROM (SELECT TOP 1 * FROM T ORDER BY V DESC) x
--> 5 | 40

UPDATE TOP (2) T SET V = V + 1 WHERE Id > 3
--> count 2

DELETE TOP (1) FROM T WHERE Id = 5
--> count 1

SELECT * FROM T ORDER BY Id
--> 1 | 10
--> 2 | 20
--> 3 | 20
--> 4 | 31

## Hints say nothing about results
CREATE TABLE T(Id INT PRIMARY KEY, V INT)

INSERT INTO T WITH (TABLOCK) VALUES (1, 10), (2, 20)

SELECT a.Id FROM T a WITH (NOLOCK, INDEX(1)) INNER HASH JOIN T AS b WITH (NOLOCK) ON a.Id = b.Id ORDER BY a.Id OPTION (RECOMPILE, MAXDOP 1)
--> 1
--> 2

SELECT Id FROM T (NOLOCK) WHERE Id = 1
--> 1

UPDATE T WITH (ROWLOCK) SET V = 1 WHERE Id = 1 OPTION (MAXDOP 1)
--> count 1

## APPLY
CREATE TABLE P(Id INT PRIMARY KEY, Name VARCHAR(10))

CREATE TABLE C(Id INT PRIMARY KEY, P INT, V INT)

INSERT INTO P VALUES (1, 'a'), (2, 'b')

INSERT INTO C VALUES (1, 1, 5), (2, 1, 7), (3, 1, 6)

SELECT p.Name, x.V FROM P p CROSS APPLY (SELECT TOP 2 V FROM C WHERE C.P = p.Id ORDER BY V DESC) x ORDER BY x.V
--> a | 6
--> a | 7

SELECT p.Name, x.V FROM P p OUTER APPLY (SELECT TOP 1 V FROM C WHERE C.P = p.Id ORDER BY V DESC) x ORDER BY p.Id
--> a | 7
--> b | NULL

SELECT p.Id, s.value FROM P p CROSS APPLY STRING_SPLIT('x,y', ',') s ORDER BY p.Id, s.value
--> 1 | x
--> 1 | y
--> 2 | x
--> 2 | y

SELECT p.Id, v.n FROM P p CROSS APPLY (VALUES (p.Id * 10), (p.Id * 100)) v(n) ORDER BY v.n
--> 1 | 10
--> 2 | 20
--> 1 | 100
--> 2 | 200

## PIVOT and UNPIVOT
CREATE TABLE S(Y INT, Q VARCHAR(2), A INT)

INSERT INTO S VALUES (2023, 'Q1', 1), (2023, 'Q1', 2), (2023, 'Q2', 5), (2024, 'Q2', 7)

SELECT * FROM S PIVOT (SUM(A) FOR Q IN ([Q1], [Q2])) AS p ORDER BY Y
--> 2023 | 3 | 5
--> 2024 | NULL | 7

SELECT Y, [Q1], q2 AS Two FROM (SELECT Y, Q, A FROM S) s PIVOT (COUNT(A) FOR Q IN (Q1, Q2)) p ORDER BY Y
--> 2023 | 2 | 1
--> 2024 | 0 | 1

SELECT * FROM S PIVOT (AVG(A) FOR Q IN (Q1, Y)) AS p
--> error 42701

CREATE TABLE W(Id INT, A INT, B INT, C INT)

INSERT INTO W VALUES (1, 10, NULL, 30), (2, 5, 6, 7)

SELECT * FROM W UNPIVOT (V FOR N IN (A, B)) u ORDER BY Id, N
--> 1 | 30 | 10 | A
--> 2 | 7 | 5 | A
--> 2 | 7 | 6 | B

## Grouping
CREATE TABLE G(A VARCHAR(5), B INT, V INT)

INSERT INTO G VALUES ('x', 1, 1), ('X', 2, 2), ('y', 1, 4)

SELECT A, SUM(V) FROM G GROUP BY A WITH ROLLUP ORDER BY A
--> NULL | 7
--> x | 3
--> y | 4

SELECT B, COUNT(*), COUNT_BIG(*), GROUPING(B) FROM G GROUP BY B WITH CUBE ORDER BY B
--> NULL | 3 | 3 | 1
--> 1 | 2 | 2 | 0
--> 2 | 1 | 1 | 0

SELECT STRING_AGG(A, ',') WITHIN GROUP (ORDER BY V DESC) FROM G
--> y,X,x

SELECT STRING_AGG(V, '-') WITHIN GROUP (ORDER BY V) FROM G WHERE V < 9
--> 1-2-4

SELECT CAST(STDEV(V) AS DECIMAL(9,4)), CAST(VARP(V) AS DECIMAL(9,4)) FROM G
--> 1.5275 | 1.5556

SELECT A FROM G GROUP BY A HAVING SUM(V) > 3
--> y

## WITH does not say RECURSIVE
WITH n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 4) SELECT SUM(i) FROM n
--> 10

WITH a AS (SELECT 1 AS x), b AS (SELECT x + 1 AS y FROM a) SELECT x, y FROM a, b
--> 1 | 2

CREATE TABLE E(Id INT PRIMARY KEY, Boss INT, Name VARCHAR(10))

INSERT INTO E VALUES (1, NULL, 'top'), (2, 1, 'mid'), (3, 2, 'low')

;WITH t AS (SELECT Id, CAST(Name AS VARCHAR(100)) AS P, 0 AS L FROM E WHERE Boss IS NULL UNION ALL SELECT e.Id, CAST(t.P + '/' + e.Name AS VARCHAR(100)), L + 1 FROM E e JOIN t ON t.Id = e.Boss) SELECT * FROM t ORDER BY Id
--> 1 | top | 0
--> 2 | top/mid | 1
--> 3 | top/mid/low | 2

## SELECT INTO
CREATE TABLE T(Id INT PRIMARY KEY, S VARCHAR(5))

INSERT INTO T VALUES (1, 'a'), (2, 'b')

SELECT Id, S + '!' AS S2, 1.5 AS N INTO U FROM T WHERE Id < 3

SELECT * FROM U ORDER BY Id
--> 1 | a! | 1.5
--> 2 | b! | 1.5

SELECT Id + 1 INTO V FROM T
--> error 42601

## Rows as JSON
CREATE TABLE J(Id INT PRIMARY KEY, S NVARCHAR(20), B BIT, D DATETIME2(3), N DECIMAL(9,2), F FLOAT)

INSERT INTO J VALUES (1, 'a/"b"', 1, '2024-01-05T10:11:12.5', 1.5, 1.5), (2, NULL, 0, NULL, NULL, NULL)

SELECT * FROM J ORDER BY Id FOR JSON PATH
--> [{"Id":1,"S":"a\/\"b\"","B":true,"D":"2024-01-05T10:11:12.500","N":1.50,"F":1.500000000000000e+000},{"Id":2,"B":false}]

SELECT Id, S FROM J ORDER BY Id FOR JSON PATH, INCLUDE_NULL_VALUES, ROOT('rows')
--> {"rows":[{"Id":1,"S":"a\/\"b\""},{"Id":2,"S":null}]}

SELECT Id AS [a.id], B AS [a.b.c], N AS [z] FROM J ORDER BY Id FOR JSON PATH
--> [{"a":{"id":1,"b":{"c":true}},"z":1.50},{"a":{"id":2,"b":{"c":false}}}]

SELECT Id, S FROM J WHERE Id = 1 FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER
--> {"Id":1,"S":"a\/\"b\""}

SELECT Id, (SELECT B AS x FROM J i WHERE i.Id = o.Id FOR JSON PATH) AS k, JSON_QUERY('[1,2]') AS q FROM J o ORDER BY Id FOR JSON PATH
--> [{"Id":1,"k":[{"x":true}],"q":[1,2]},{"Id":2,"k":[{"x":false}],"q":[1,2]}]

SELECT Id FROM J WHERE Id = 9 FOR JSON PATH
--> none

SELECT (SELECT Id FROM J WHERE Id = 9 FOR JSON PATH)
--> NULL

SELECT Id + 1 FROM J FOR JSON PATH
--> error 42601

## Rows as XML, as for lists
CREATE TABLE J(Id INT PRIMARY KEY, S NVARCHAR(20))

INSERT INTO J VALUES (1, 'a&b'), (2, 'c')

SELECT STUFF((SELECT ', ' + S FROM J ORDER BY Id FOR XML PATH('')), 1, 2, '')
--> a&amp;b, c

SELECT STUFF((SELECT ', ' + S FROM J ORDER BY Id FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)'), 1, 2, '')
--> a&b, c

SELECT Id AS [@id], S AS s FROM J ORDER BY Id FOR XML PATH('j'), ROOT('all')
--> <all><j id="1"><s>a&amp;b</s></j><j id="2"><s>c</s></j></all>

## JSON as rows
SELECT * FROM OPENJSON('{"a":1,"b":"x","c":null,"d":true,"e":[1,2],"f":{"g":1.50}}')
--> a | 1 | 2
--> b | x | 1
--> c | NULL | 0
--> d | true | 3
--> e | [1,2] | 4
--> f | {"g":1.50} | 5

SELECT * FROM OPENJSON('[{"id":1,"n":{"x":"q"}},{"id":2}]') WITH (id INT, x VARCHAR(5) '$.n.x', n NVARCHAR(MAX) AS JSON)
--> 1 | q | {"x":"q"}
--> 2 | NULL | NULL

SELECT * FROM OPENJSON('{"a":{"b":[5,6]}}', '$.a.b')
--> 0 | 5 | 2
--> 1 | 6 | 2

SELECT * FROM OPENJSON('{"a":1}', '$.z')
--> none

SELECT * FROM OPENJSON('{"a":1}', 'strict $.z')
--> error 22035

SELECT * FROM STRING_SPLIT('a,,b', ',')
--> a
-->
--> b

SELECT value, ordinal FROM STRING_SPLIT('a b', ' ', 1)
--> a | 1
--> b | 2

SELECT value FROM GENERATE_SERIES(1, 5, 2)
--> 1
--> 3
--> 5

## Comparing with a pattern
SELECT x FROM (VALUES ('abc'), ('ABD'), ('a%c'), ('xyz')) t(x) WHERE x LIKE 'a[b-c]%'
--> abc
--> ABD

SELECT x FROM (VALUES ('abc'), ('a%c'), ('a_c')) t(x) WHERE x LIKE 'a[%_]c'
--> a%c
--> a_c

SELECT x FROM (VALUES ('abc'), ('a%c')) t(x) WHERE x LIKE 'a!%c' ESCAPE '!'
--> a%c

SELECT x FROM (VALUES ('abc'), ('bcd')) t(x) WHERE x NOT LIKE '[^a]%'
--> abc

SELECT 1 WHERE 'ab ' LIKE 'ab'
--> 1

SELECT 1 WHERE N'ab ' LIKE N'ab'
--> none
