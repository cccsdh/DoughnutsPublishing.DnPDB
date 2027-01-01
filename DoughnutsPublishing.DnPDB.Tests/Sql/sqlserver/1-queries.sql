## Names keep their case and ignore it
CREATE TABLE Person(Id INT PRIMARY KEY, Name VARCHAR(20) NOT NULL)

INSERT INTO PERSON(ID, NAME) VALUES (1, 'bob'), (2, 'Ann')

SELECT p.id, P.NAME FROM person AS p WHERE p.ID = 1
--> 1 | bob

SELECT COUNT(*) FROM dbo.Person
--> 2

SELECT TABLE_SCHEMA, TABLE_NAME FROM information_schema.tables
--> dbo | Person

CREATE TABLE PERSON(X INT)
--> error 42P07

## Strings ignore case and blanks at the end
CREATE TABLE T(Id INT PRIMARY KEY, S VARCHAR(20) UNIQUE)

INSERT INTO T VALUES (1, 'bob'), (2, 'Ann '), (3, NULL)

SELECT Id FROM T WHERE S = 'BOB  '
--> 1

SELECT Id FROM T WHERE S IN ('ANN', 'x')
--> 2

INSERT INTO T VALUES (4, 'BOB')
--> error 23505

INSERT INTO T VALUES (4, NULL)
--> error 23505

SELECT COUNT(DISTINCT x) FROM (VALUES ('a'), ('A '), ('b')) t(x)
--> 2

SELECT Id FROM T WHERE S = 'BOB' COLLATE Latin1_General_CS_AS

SELECT Id FROM T WHERE S = 'bob' COLLATE Latin1_General_BIN
--> 1

SELECT x FROM (VALUES ('b'), ('_'), ('1'), (' '), ('Z'), ('E'), ('f')) t(x) ORDER BY x
-->  
--> _
--> 1
--> b
--> E
--> f
--> Z

## LIKE
CREATE TABLE T(Id INT PRIMARY KEY, S VARCHAR(20))

INSERT INTO T VALUES (1, 'ABC'), (2, 'abc '), (3, 'x5'), (4, '50%'), (5, 'a[b'), (6, 'a-'), (7, 'ab]'), (8, NULL)

SELECT Id FROM T WHERE S LIKE 'a%' ORDER BY Id
--> 1
--> 2
--> 5
--> 6
--> 7

SELECT Id FROM T WHERE S LIKE 'abc' ORDER BY Id
--> 1
--> 2

SELECT Id FROM T WHERE S LIKE 'abc '
--> 2

SELECT Id FROM T WHERE S LIKE '[a-z][0-9]'
--> 3

SELECT Id FROM T WHERE S LIKE '[^a5]%'
--> 3

SELECT Id FROM T WHERE S LIKE '50[%]'
--> 4

SELECT Id FROM T WHERE S LIKE 'a[[]b' OR S LIKE 'a[-x]' ORDER BY Id
--> 5
--> 6

SELECT Id FROM T WHERE S LIKE 'a![b' ESCAPE '!'
--> 5

SELECT Id FROM T WHERE S LIKE 'a[b'

SELECT Id FROM T WHERE S LIKE '%B]'
--> 7

SELECT Id FROM T WHERE S LIKE '_b_' ORDER BY Id
--> 1
--> 2
--> 7

SELECT Id FROM T WHERE S LIKE 'a%' COLLATE Latin1_General_BIN ORDER BY Id
--> 2
--> 5
--> 6
--> 7
