## UPDATE with FROM
CREATE TABLE T(Id INT PRIMARY KEY, V INT, S VARCHAR(10))

CREATE TABLE X(Id INT PRIMARY KEY, T INT, V INT)

INSERT INTO T VALUES (1, 1, 'a'), (2, 2, 'b'), (3, 3, 'c')

INSERT INTO X VALUES (1, 1, 10), (2, 2, 20)

UPDATE T SET V = X.V FROM X WHERE X.T = T.Id
--> count 2

UPDATE t SET t.V += x.V, S = UPPER(S) FROM T t INNER JOIN X x ON x.T = t.Id WHERE x.V = 20
--> count 1

UPDATE a SET V = ISNULL(x.V, -1) FROM T AS a LEFT JOIN X x ON x.T = a.Id WHERE a.Id = 3
--> count 1

SELECT * FROM T ORDER BY Id
--> 1 | 10 | a
--> 2 | 40 | B
--> 3 | -1 | c

UPDATE T SET V -= 1, S = S + 'x' WHERE Id = 1
--> count 1

UPDATE T SET V %= 5, S += 'y' WHERE Id = 1
--> count 1

SELECT * FROM T WHERE Id = 1
--> 1 | 4 | axy

DELETE t FROM T t JOIN X x ON x.T = t.Id WHERE x.V = 10
--> count 1

DELETE FROM T FROM X WHERE X.T = T.Id
--> count 1

SELECT * FROM T
--> 3 | -1 | c

DELETE T
--> count 1

SELECT COUNT(*) FROM T
--> 0

UPDATE nothing SET V = 1
--> error 42P01

## Changes through WITH and subqueries
CREATE TABLE T(Id INT PRIMARY KEY, K VARCHAR(5), V INT)

INSERT INTO T VALUES (1, 'a', 1), (2, 'a', 2), (3, 'b', 3), (4, 'a', 4)

WITH d AS (SELECT *, ROW_NUMBER() OVER (PARTITION BY K ORDER BY Id) AS n FROM T) DELETE FROM d WHERE n > 1
--> count 2

SELECT * FROM T ORDER BY Id
--> 1 | a | 1
--> 3 | b | 3

WITH d AS (SELECT Id AS i, V AS w FROM T WHERE K = 'b') UPDATE d SET w = w * 10
--> count 1

UPDATE x SET V = V + 1 FROM (SELECT TOP 1 * FROM T ORDER BY Id) x
--> count 1

SELECT * FROM T ORDER BY Id
--> 1 | a | 2
--> 3 | b | 30

WITH s AS (SELECT 9 AS i) INSERT INTO T SELECT i, 'z', i FROM s
--> count 1

WITH s AS (SELECT 9 AS i) UPDATE T SET V = 0 FROM s WHERE s.i = T.Id
--> count 1

SELECT V FROM T WHERE Id = 9
--> 0

CREATE VIEW B AS SELECT Id, V FROM T WHERE K = 'b'

UPDATE B SET V = 5
--> count 1

DELETE FROM B WHERE V = 5
--> count 1

SELECT Id FROM T ORDER BY Id
--> 1
--> 9

WITH g AS (SELECT K, SUM(V) AS v FROM T GROUP BY K) DELETE FROM g
--> error 42809

## OUTPUT
CREATE TABLE T(Id INT IDENTITY(1,1) PRIMARY KEY, S VARCHAR(10), N INT DEFAULT 7)

CREATE TABLE L(What VARCHAR(10), Id INT, Old VARCHAR(10))

INSERT INTO T(S) OUTPUT inserted.Id, INSERTED.N VALUES ('a'), ('b'), ('c')
--> 1 | 7
--> 2 | 7
--> 3 | 7

INSERT INTO T OUTPUT inserted.* VALUES ('d', 1)
--> 4 | d | 1

UPDATE T SET S = S + '!' OUTPUT deleted.S, inserted.S, inserted.Id * 2 AS twice WHERE Id < 3
--> a | a! | 2
--> b | b! | 4

DELETE FROM T OUTPUT 'gone', deleted.Id, deleted.S INTO L WHERE Id = 1
--> count 1

DELETE FROM T OUTPUT deleted.S INTO L(Old) OUTPUT deleted.Id WHERE Id = 2
--> 2

SELECT * FROM L ORDER BY Id
--> NULL | NULL | b!
--> gone | 1 | a!

UPDATE t SET N = x.v OUTPUT inserted.N, x.v FROM T t JOIN (VALUES (3, 33)) x(i, v) ON x.i = t.Id
--> 33 | 33

SELECT * FROM T ORDER BY Id
--> 3 | c | 33
--> 4 | d | 1

## MERGE
CREATE TABLE T(Id INT PRIMARY KEY, V INT)

CREATE TABLE S(Id INT PRIMARY KEY, V INT)

INSERT INTO T VALUES (1, 1), (2, 2), (3, 3)

INSERT INTO S VALUES (2, 20), (4, 40)

MERGE INTO T AS t USING S AS s ON t.Id = s.Id WHEN MATCHED THEN UPDATE SET V = s.V WHEN NOT MATCHED BY TARGET THEN INSERT (Id, V) VALUES (s.Id, s.V) WHEN NOT MATCHED BY SOURCE AND t.Id > 2 THEN DELETE;
--> count 3

SELECT * FROM T ORDER BY Id
--> 1 | 1
--> 2 | 20
--> 4 | 40

MERGE T USING (VALUES (1, 5), (9, 9)) s(i, v) ON T.Id = s.i WHEN MATCHED AND s.v > 100 THEN DELETE WHEN MATCHED THEN UPDATE SET V += s.v WHEN NOT MATCHED THEN INSERT VALUES (s.i, s.v) OUTPUT $action, inserted.Id, deleted.V, s.v;
--> UPDATE | 1 | 1 | 5
--> INSERT | 9 | NULL | 9

MERGE T USING S ON 1 = 0 WHEN NOT MATCHED BY SOURCE THEN UPDATE SET V = 0;
--> count 4

SELECT * FROM T ORDER BY Id
--> 1 | 0
--> 2 | 0
--> 4 | 0
--> 9 | 0

MERGE T USING (VALUES (1), (1)) s(i) ON T.Id = s.i WHEN MATCHED THEN UPDATE SET V = 3;
--> error 21000

## INSERT without column names leaves out what fills itself
CREATE TABLE T(A INT, Id INT IDENTITY(10,5), B AS A * 2, V ROWVERSION, C VARCHAR(5) DEFAULT 'c')

INSERT INTO T VALUES (1, 'x')
--> error 42601

INSERT INTO T VALUES (1, DEFAULT, 'x')

INSERT INTO T VALUES (1, NULL, 'x')

INSERT INTO T VALUES (1, 0x01, 'x')
--> error 428C9

INSERT INTO T(A) VALUES (2)

INSERT INTO T DEFAULT VALUES

INSERT INTO T SELECT A + 10, NULL, C FROM T WHERE A = 1

SELECT A, Id, B, C FROM T ORDER BY Id
--> 1 | 10 | 2 | x
--> 1 | 15 | 2 | x
--> 2 | 20 | 4 | c
--> NULL | 25 | NULL | c
--> 11 | 30 | 22 | x
--> 11 | 35 | 22 | x

INSERT INTO T(Id) VALUES (3)
--> error 428C9

INSERT INTO T(B) VALUES (3)
--> error 428C9

SELECT COUNT(DISTINCT V) FROM T
--> 6

SELECT a.Id FROM T a JOIN T b ON a.V > b.V AND b.Id = 20 WHERE a.Id > 20
--> 25
--> 30
--> 35

UPDATE T SET Id = 5
--> error 428C9
