## INSERT
CREATE TABLE k(id INTEGER PRIMARY KEY, v INTEGER DEFAULT 7, s VARCHAR)

INSERT INTO k BY NAME SELECT 'a' AS s, 1 AS id
--> count 1

INSERT INTO k BY POSITION SELECT 2, 3, 'b'
--> count 1

INSERT INTO k DEFAULT VALUES
--> error 23502 Constraint Error: NOT NULL constraint failed: k.id

INSERT INTO k AS z VALUES (3, 1, 'c') RETURNING k.id, v + 1 AS w
--> 3 | 2

SELECT * FROM k ORDER BY id
--> 1 | 7 | a
--> 2 | 3 | b
--> 3 | 1 | c

INSERT INTO k BY NAME VALUES (1)
--> error 42601 Binder Error: INSERT BY NAME can only be used when inserting from a SELECT statement

INSERT INTO k BY NAME SELECT 1 AS nope
--> error 42703 Binder Error: Table "k" does not have a column with name "nope"

INSERT INTO k(id) BY NAME SELECT 1
--> error 42601 Parser Error: syntax error at or near "BY"

INSERT INTO k(id, id) VALUES (1, 2)
--> error 42701 Binder Error: Duplicate column name "id" in INSERT

INSERT OR IGNORE INTO k VALUES (1, 100, 'zz'), (4, 4, 'd')
--> count 1

INSERT OR REPLACE INTO k(id, v) VALUES (1, 100), (5, 5)
--> count 2

SELECT * FROM k ORDER BY id
--> 1 | 100 | a
--> 2 | 3 | b
--> 3 | 1 | c
--> 4 | 4 | d
--> 5 | 5 | NULL

INSERT INTO k VALUES (1, 1, 'q'), (1, 2, 'r') ON CONFLICT DO UPDATE SET v = k.v + excluded.v, s = excluded.s RETURNING *
--> 1 | 101 | q

INSERT INTO k VALUES (2, 50, 'q') ON CONFLICT (id) DO UPDATE SET v = v + 1 WHERE k.v > 10

INSERT INTO k VALUES (2, 50, 'q') ON CONFLICT (id) DO NOTHING

INSERT INTO k VALUES (9, 1, 'q'), (9, 2, 'r') ON CONFLICT DO NOTHING
--> count 1

SELECT * FROM k ORDER BY id
--> 1 | 101 | q
--> 2 | 3 | b
--> 3 | 1 | c
--> 4 | 4 | d
--> 5 | 5 | NULL
--> 9 | 1 | q

INSERT INTO k VALUES (1, 1, 'q') ON CONFLICT (v) DO NOTHING
--> error 42P10 Binder Error: The specified columns as conflict target are not referenced by a UNIQUE/PRIMARY KEY CONSTRAINT or INDEX

INSERT INTO k VALUES (1, 1, 'q') ON CONFLICT (nope) DO NOTHING
--> error 42703 Binder Error: Table "k" does not have a column with name "nope"

INSERT INTO k VALUES (1, 1, 'q') ON CONFLICT (id) DO UPDATE SET v = nope
--> error 42703 Binder Error: Table "k" does not have a column named "nope"

INSERT INTO k VALUES (1, 1, 'q') ON CONFLICT (id) WHERE id > 1 DO NOTHING
--> error 0A000 Binder Error: ON CONFLICT WHERE clause is only supported in DO UPDATE SET ... WHERE ...

INSERT OR IGNORE INTO k VALUES (1, 1, 'q') ON CONFLICT DO NOTHING
--> error 42601 Parser Error: You can not provide both OR REPLACE|IGNORE and an ON CONFLICT clause, please remove the first if you want to have more granular control

CREATE TABLE u(a INTEGER UNIQUE, b INTEGER UNIQUE)

INSERT INTO u VALUES (1, 1) ON CONFLICT DO UPDATE SET a = 2
--> error 42P10 Binder Error: Conflict target has to be provided for a DO UPDATE operation when the table has multiple UNIQUE/PRIMARY KEY constraints

CREATE TABLE f(a INTEGER)

INSERT OR REPLACE INTO f VALUES (1)
--> error 42P10 Binder Error: There are no UNIQUE/PRIMARY KEY constraints that refer to this table, specify ON CONFLICT columns manually

INSERT INTO f VALUES (1) ON CONFLICT DO NOTHING
--> error 42P10 Binder Error: There are no UNIQUE/PRIMARY KEY constraints that refer to this table, specify ON CONFLICT columns manually

CREATE VIEW vw AS SELECT * FROM k

INSERT INTO vw VALUES (1)
--> error 42809 Catalog Error: vw is not an table

UPDATE vw SET v = 1
--> error 42809 Binder Error: Can only update base table

DELETE FROM vw
--> error 42809 Binder Error: Can only delete from base table

## UPDATE and DELETE
CREATE TABLE k(id INTEGER PRIMARY KEY, v INTEGER, s VARCHAR)

INSERT INTO k VALUES (1, 1, 'a'), (2, 2, 'b'), (3, 3, 'c'), (4, 4, 'd')
--> count 4

UPDATE k SET v = v * 10, s = 'z' WHERE id = 1 RETURNING *
--> 1 | 10 | z

UPDATE k SET (v, s) = (7, 'pp') WHERE id = 2
--> count 1

UPDATE k SET (v, s) = (SELECT 5, 'pq') WHERE id = 3
--> error 42826 Binder Error: Subquery returns 2 columns - expected 1

UPDATE k SET v = q.n FROM (VALUES (3, 1), (3, 5)) q(id, n) WHERE k.id = q.id
--> count 2

UPDATE k AS t SET v = t.v + 1 WHERE t.id = 3
--> count 1

SELECT * FROM k ORDER BY id
--> 1 | 10 | z
--> 2 | 7 | pp
--> 3 | 6 | c
--> 4 | 4 | d

UPDATE k SET v = 1, v = 2
--> error 42701 Binder Error: Multiple assignments to same column "v"

UPDATE k SET nope = 1
--> error 42703 Binder Error: Referenced update column nope not found in table!

UPDATE k SET k.v = 1
--> error 42601 Parser Error: Qualified column names in UPDATE .. SET not supported

UPDATE k SET v = q.n FROM (VALUES (3, 1)) q(id, n) WHERE k.id = q.id RETURNING q.n
--> error 42P01 Binder Error: Referenced table "q" not found!

DELETE FROM k USING (VALUES (1), (1), (2)) q(id) WHERE k.id = q.id
--> count 2

DELETE FROM k WHERE id = 3 RETURNING id, s
--> 3 | c

TRUNCATE k
--> count 1

SELECT count(*) FROM k
--> 0

## MERGE
CREATE TABLE u(id INTEGER PRIMARY KEY, v INTEGER)

INSERT INTO u VALUES (1, 1), (2, 2), (5, 5)
--> count 3

CREATE TABLE src(id INTEGER, v INTEGER)

INSERT INTO src VALUES (1, 10), (3, 30)
--> count 2

MERGE INTO u USING src USING (id) WHEN MATCHED THEN UPDATE WHEN NOT MATCHED THEN INSERT
--> count 2

SELECT * FROM u ORDER BY id
--> 1 | 10
--> 2 | 2
--> 3 | 30
--> 5 | 5

MERGE INTO u USING (SELECT 7 AS v, 2 AS id) q ON u.id = q.id WHEN MATCHED THEN UPDATE SET * WHEN NOT MATCHED THEN INSERT *
--> count 1

MERGE INTO u USING (SELECT 70 AS v, 5 AS id) q ON u.id = q.id WHEN MATCHED THEN UPDATE BY NAME RETURNING merge_action, *
--> UPDATE | 5 | 70

MERGE INTO u USING (VALUES (1, 1), (1, 2)) q(id, v) ON u.id = q.id WHEN MATCHED THEN UPDATE SET v = q.v
--> count 2

SELECT * FROM u ORDER BY id
--> 1 | 2
--> 3 | 30
--> 5 | 70
--> 7 | 2

MERGE INTO u USING src ON u.id = src.id WHEN MATCHED AND src.v > 20 THEN DELETE WHEN MATCHED THEN DO NOTHING WHEN NOT MATCHED BY SOURCE THEN UPDATE SET v = -1
--> count 3

SELECT * FROM u ORDER BY id
--> 1 | 2
--> 5 | -1
--> 7 | -1

MERGE INTO u USING src ON u.id = src.id WHEN MATCHED THEN ERROR
--> error P0001 Constraint Error: Merge error condition WHEN MATCHED

MERGE INTO u USING src ON u.id = src.id WHEN MATCHED THEN ERROR 'bad'
--> error P0001 Constraint Error: Merge error condition WHEN MATCHED: bad

MERGE INTO u USING src ON u.id = src.id WHEN NOT MATCHED THEN INSERT (id) VALUES (src.id, 1)
--> error 42601 Binder Error: Column name/value mismatch for insert on "u": expected 1 columns but 2 values were supplied

MERGE INTO u USING src ON u.id = src.id WHEN NOT MATCHED THEN INSERT VALUES (src.id)
--> error 42601 Binder Error: table "u" has 2 columns but 1 values were supplied

MERGE INTO u USING (SELECT 1 AS id) q ON u.id = q.id WHEN MATCHED THEN UPDATE SET *
--> error 42601 Binder Error: Data provided for UPDATE did not match column count in table - expected 2 columns but got 1

MERGE INTO u USING src ON u.id = src.id WHEN NOT MATCHED BY SOURCE THEN UPDATE SET v = src.v
--> error 42P01 Binder Error: Referenced table "src" not found!

## Changes in WITH
CREATE TABLE k(id INTEGER PRIMARY KEY, v INTEGER)

INSERT INTO k VALUES (1, 1), (2, 2)
--> count 2

WITH d AS (UPDATE k SET v = v + 1 RETURNING *), e AS (SELECT sum(v) AS t FROM k) SELECT * FROM e
--> 5

WITH d AS (INSERT INTO k VALUES (20, 1) RETURNING id) INSERT INTO k SELECT id + 1, 2 FROM d RETURNING *
--> 21 | 2

WITH d AS (DELETE FROM k RETURNING id) SELECT (SELECT count(*) FROM k) AS n, count(*) FROM d
--> 0 | 4

SELECT * FROM (WITH d AS (DELETE FROM k RETURNING id) SELECT * FROM d) x
--> error 0A000 Binder Error: WITH clause containing a data-modifying statement must be at the top level

