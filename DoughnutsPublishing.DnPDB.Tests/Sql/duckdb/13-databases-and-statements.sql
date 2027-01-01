## Prepared statements and variables
SET TimeZone = 'UTC'

SET VARIABLE x = 5

SELECT getvariable('x'), getvariable('nope'), typeof(getvariable('x'))
--> 5 | NULL | INTEGER

SET VARIABLE l = [1, 2]

SELECT getvariable('l')[1], getvariable('X')
--> 1 | 5

SELECT * FROM duckdb_variables() ORDER BY ALL
--> l | [1, 2] | INTEGER[]
--> x | 5 | INTEGER

RESET VARIABLE x

SELECT getvariable('x')
--> NULL

RESET VARIABLE nope

SET VARIABLE y TO (SELECT max(i) FROM range(5) t(i))

SELECT getvariable('y') + 1, getvariable('y')
--> 5 | 4

SET VARIABLE files = ['a', 'b']

SELECT unnest(getvariable('files'))
--> a
--> b

SELECT * FROM range(getvariable('y'))
--> 0
--> 1
--> 2
--> 3

PREPARE p AS SELECT $1 + 1, $2

EXECUTE p(1, 'x')
--> 2 | x

EXECUTE p(1)
--> error 07001 Invalid Input Error: Values were not provided for the following parameters: 2

EXECUTE p(1, 2, 3)
--> error 07001 Invalid Input Error: Parameter argument/count mismatch, identifiers of the excess parameters: 3

PREPARE n AS SELECT $a AS a, $b::INTEGER AS b

EXECUTE n(a := 1, b := '2')
--> 1 | 2

EXECUTE n(b := 2, a := 'z')
--> z | 2

EXECUTE n(1, 2)
--> error 07001 Invalid Input Error: Parameter argument/count mismatch, identifiers of the excess parameters: 1, 2

EXECUTE n(a := 1)
--> error 07001 Invalid Input Error: Values were not provided for the following parameters: b

EXECUTE n(a := 1, b := 2, c := 3)
--> error 07001 Invalid Input Error: Parameter argument/count mismatch, identifiers of the excess parameters: c

PREPARE q AS SELECT ? * ?

EXECUTE q(3, 4)
--> 12

EXECUTE q(3 + 1, 4)
--> 16

EXECUTE nope
--> error 26000 Binder Error: Prepared statement "nope" does not exist

CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR)

PREPARE i AS INSERT INTO t VALUES ($1, $2)

EXECUTE i(1, 'a')

EXECUTE i(1, 'a')
--> error 23505 Constraint Error: Duplicate key "a: 1" violates primary key constraint.

EXECUTE i(2, 'b')

SELECT * FROM t
--> 1 | a
--> 2 | b

PREPARE p AS SELECT 1

EXECUTE p
--> 1

DEALLOCATE p

EXECUTE p
--> error 26000 Binder Error: Prepared statement "p" does not exist

DEALLOCATE nope

DEALLOCATE PREPARE q

EXECUTE q(1, 2)
--> error 26000 Binder Error: Prepared statement "q" does not exist

PREPARE bad AS SELECT * FROM nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

PREPARE two AS SELECT $1, ?

PREPARE w AS SELECT * FROM t WHERE a = $1 AND b LIKE $2

EXECUTE w(1, 'a%')
--> 1 | a

DROP TABLE t

EXECUTE w(1, 'a%')
--> error 42P01 Catalog Error: Table with name t does not exist!

PREPARE c AS CREATE TABLE made(a INTEGER)
--> error 42601 Parser Error: CREATE_STATEMENT is not a preparable statement

EXECUTE c
--> error 26000 Binder Error: Prepared statement "c" does not exist

SELECT * FROM made
--> error 42P01 Catalog Error: Table with name made does not exist!

DEALLOCATE ALL
--> error 42601 Parser Error: syntax error at or near "ALL"

EXECUTE w(1, '')
--> error 42P01 Catalog Error: Table with name t does not exist!

## EXPORT, IMPORT and ATTACH
SET TimeZone = 'UTC'

CREATE TYPE mood AS ENUM ('a', 'b')

CREATE SCHEMA app

CREATE SEQUENCE ids START 5

CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR DEFAULT 'x', m mood, l INTEGER[], g AS (a + 1))

CREATE TABLE ch(a INTEGER REFERENCES t(a), "odd name" VARCHAR)

INSERT INTO t VALUES (1, 'q', 'a', [1, 2]), (2, NULL, NULL, NULL)
--> count 2

INSERT INTO ch VALUES (1, 'z')
--> count 1

CREATE INDEX ix ON t(b)

CREATE VIEW v AS SELECT a FROM t

CREATE MACRO f(x) AS x + 1

SELECT nextval('ids')
--> 5

EXPORT DATABASE '{dir}/ex'

EXPORT DATABASE '{dir}/ej' (FORMAT json)

EXPORT DATABASE '{dir}/ec' (FORMAT csv, DELIMITER '|')

IMPORT DATABASE '{dir}/ex'
--> error 42710 Catalog Error: Schema with name "app" already exists!

DROP VIEW v

DROP TABLE ch

DROP SCHEMA app CASCADE

DROP TABLE t

DROP TYPE mood

DROP SEQUENCE ids

DROP MACRO f

IMPORT DATABASE '{dir}/ex'

SELECT * FROM t
--> 1 | q | a | {1,2} | 2
--> 2 | NULL | NULL | NULL | 3

SELECT * FROM ch
--> 1 | z

SELECT f(1), nextval('ids')
--> 2 | 6

ATTACH ':memory:' AS two

ATTACH ':memory:' AS two
--> error 42P04 Binder Error: Failed to attach database: database with name "two" already exists

ATTACH IF NOT EXISTS ':memory:' AS two

CREATE TABLE two.x(a INTEGER)

CREATE SCHEMA two.s

CREATE TABLE two.s.y(a INTEGER PRIMARY KEY)

INSERT INTO two.x VALUES (1), (2)
--> count 2

INSERT INTO two.s.y SELECT a * 2 FROM two.x
--> count 2

SELECT * FROM two.x JOIN two.s.y ON x.a * 2 = y.a
--> 1 | 2
--> 2 | 4

SELECT * FROM two.main.x, t
--> 1 | 1 | q | a | {1,2} | 2
--> 1 | 2 | NULL | NULL | NULL | 3
--> 2 | 1 | q | a | {1,2} | 2
--> 2 | 2 | NULL | NULL | NULL | 3

UPDATE two.x SET a = a + 1
--> count 2

DELETE FROM two.x WHERE a = 2
--> count 1

SELECT * FROM two.x
--> 3

CREATE TABLE copied AS FROM two.x

SELECT database_name, schema_name, table_name FROM duckdb_tables() ORDER BY ALL
--> memory | main | ch
--> memory | main | copied
--> memory | main | t
--> two | main | x
--> two | s | y

SELECT database_name, type, internal FROM duckdb_databases() ORDER BY ALL
--> memory | duckdb | FALSE
--> system | duckdb | TRUE
--> temp | duckdb | TRUE
--> two | duckdb | FALSE

SHOW DATABASES
--> memory
--> two

SHOW ALL TABLES
--> memory | main | ch | {a,odd name} | {INTEGER,VARCHAR} | FALSE
--> memory | main | copied | {a} | {INTEGER} | FALSE
--> memory | main | t | {a,b,m,l,g} | {INTEGER,VARCHAR,ENUM('a', 'b'),INTEGER[],INTEGER} | FALSE
--> memory | main | v | {a} | {INTEGER} | FALSE
--> two | main | x | {a} | {INTEGER} | FALSE
--> two | s | y | {a} | {INTEGER} | FALSE

USE two

SELECT * FROM x
--> 3

CREATE TABLE inner_(a INTEGER)

SELECT * FROM memory.copied
--> 3

USE two.s

SELECT * FROM y
--> 2
--> 4

USE memory

SELECT * FROM x
--> error 42P01 Catalog Error: Table with name x does not exist!

DETACH two

SELECT * FROM two.x
--> error 42P01 Catalog Error: Table with name "two.x" does not exist because schema "two" does not exist.

DETACH two
--> error 3D000 Binder Error: Failed to detach database with name "two": database not found

DETACH DATABASE IF EXISTS two

DETACH memory
--> error 55006 Binder Error: Cannot detach database "memory" because it is the default database. Select a different database using `USE` to allow detaching this database

ATTACH '{dir}/none.db' AS n (READ_ONLY)
--> error 58P01 IO Error: Cannot open database "{dir}\none.db" in read-only mode: database does not exist

ATTACH '{dir}/file.db' AS bad (NOPE 1)
--> error 42704 Binder Error: Unrecognized option for attach "nope"

ATTACH '{dir}/x' AS memory
--> error 42P04 Binder Error: Failed to attach database: database with name "memory" already exists

BEGIN

ATTACH ':memory:' AS tx

CREATE TABLE tx.a(i INTEGER)

ROLLBACK

SELECT * FROM tx.a
--> error 42P01 Catalog Error: Table with name "tx.a" does not exist because schema "tx" does not exist.

FROM tx.t
--> error 42P01 Catalog Error: Table with name "tx.t" does not exist because schema "tx" does not exist.

CREATE TABLE src(a INT)

VACUUM

ANALYZE

VACUUM ANALYZE src

INSTALL json

LOAD json

SELECT 1; SELECT 2
--> 1
--> 2

## A database and back
SET TimeZone = 'UTC'

CREATE TABLE p(id INTEGER PRIMARY KEY, name VARCHAR NOT NULL, d DATE, amt DECIMAL(10,2), tags VARCHAR[], st STRUCT(a INTEGER, b VARCHAR), m MAP(VARCHAR, INTEGER), ts TIMESTAMPTZ, bl BLOB)

INSERT INTO p VALUES (1, 'x', DATE '2024-01-02', 1.50, ['a','b c'], {'a': 1, 'b': 'q'}, MAP {'k': 1}, TIMESTAMPTZ '2024-01-02 10:00:00+00', 'ab'::BLOB), (2, '', NULL, NULL, NULL, NULL, NULL, NULL, NULL), (3, 'NULL', NULL, NULL, [], NULL, NULL, NULL, NULL)
--> count 3

CREATE SEQUENCE s START 5

SELECT nextval('s')
--> 5

CREATE TYPE mood AS ENUM ('a', 'b')

CREATE TABLE c(id INTEGER DEFAULT nextval('s'), pid INTEGER REFERENCES p(id), m mood)

INSERT INTO c(pid, m) VALUES (1, 'a'), (2, 'b')
--> count 2

CREATE VIEW v AS SELECT c.id, p.name FROM c JOIN p ON p.id = c.pid

CREATE INDEX ix ON c(pid)

CREATE MACRO f(x) AS x + 1

EXPORT DATABASE '{dir}/all'

SELECT content FROM read_text('{dir}/all/p.csv')
--> id,name,d,amt,tags,st,m,ts,bl
--> 1,x,2024-01-02,1.50,"[a, b c]","{'a': 1, 'b': q}",{k=1},2024-01-02 10:00:00+00,ab
--> 2,"",,,,,,,
--> 3,NULL,,,[],,,,
--> 

SELECT content FROM read_text('{dir}/all/c.csv')
--> id,pid,m
--> 6,1,a
--> 7,2,b
--> 

SELECT replace(replace(content, '\', '/'), '/', '') LIKE '%COPY p FROM%' FROM read_text('{dir}/all/load.sql')
--> TRUE

DROP VIEW v

DROP TABLE c

DROP TABLE p

DROP SEQUENCE s

DROP TYPE mood

DROP MACRO f

IMPORT DATABASE '{dir}/all'

SELECT * FROM p ORDER BY id
--> 1 | x | 2024-01-02 | 1.50 | {a,b c} | {a=1,b=q} | {k=1} | 2024-01-02 10:00:00+00:00 | X'6162'
--> 2 |  | NULL | NULL | NULL | NULL | NULL | NULL | NULL
--> 3 | NULL | NULL | NULL | {} | NULL | NULL | NULL | NULL

SELECT * FROM c ORDER BY id
--> 6 | 1 | a
--> 7 | 2 | b

SELECT * FROM v ORDER BY id
--> 6 | x
--> 7 | 

SELECT nextval('s'), f(1)
--> 8 | 2

SELECT index_name FROM duckdb_indexes()
--> ix

IMPORT DATABASE '{dir}/all'
--> error 42710 Catalog Error: Sequence with name "s" already exists!

COPY p(id, name) TO '{dir}/two.csv'
--> count 3

SELECT * FROM '{dir}/two.csv'
--> 1 | x
--> 2 | NULL
--> 3 | NULL

CREATE TABLE q(id INTEGER, name VARCHAR, extra VARCHAR DEFAULT 'dflt')

COPY q(id, name) FROM '{dir}/two.csv'
--> count 3

SELECT * FROM q ORDER BY id
--> 1 | x | dflt
--> 2 | NULL | dflt
--> 3 | NULL | dflt

COPY q FROM '{dir}/two.csv'
--> error 22P04 Invalid Input Error: Error when sniffing file "{dir}/two.csv".

COPY q(nope) FROM '{dir}/two.csv'
--> error 42703 Binder Error: Table "q" does not have a column with name "nope"

COPY nope FROM '{dir}/two.csv'
--> error 42P01 Catalog Error: Table with name nope does not exist!

COPY nope TO '{dir}/z.csv'
--> error 42P01 Catalog Error: Table with name nope does not exist!

COPY q FROM '{dir}/missing.csv'
--> error 58P01 IO Error: No files found that match the pattern "{dir}/missing.csv"

COPY q TO '{dir}/q.json'
--> count 3

SELECT content FROM read_text('{dir}/q.json')
--> {"id":1,"name":"x","extra":"dflt"}
--> {"id":2,"name":null,"extra":"dflt"}
--> {"id":3,"name":"NULL","extra":"dflt"}
--> 

TRUNCATE q
--> count 3

COPY q FROM '{dir}/q.json'
--> count 3

SELECT * FROM q ORDER BY id
--> 1 | x | dflt
--> 2 | NULL | dflt
--> 3 | NULL | dflt

COPY (SELECT 1 AS a, 'x|y' AS b) TO '{dir}/bar.csv' WITH (DELIMITER '|', HEADER false)
--> count 1

SELECT content FROM read_text('{dir}/bar.csv')
--> 1|"x|y"
--> 

COPY (SELECT 1 AS a, 'x|y' AS b) TO '{dir}/bar2.csv' CSV HEADER DELIMITER '|'
--> count 1

SELECT content FROM read_text('{dir}/bar2.csv')
--> a|b
--> 1|"x|y"
--> 

COPY (SELECT range AS i, range % 2 AS g FROM range(4)) TO '{dir}/parts' (FORMAT csv, PARTITION_BY (g))
--> count 4

SELECT * FROM read_csv('{dir}/parts/**/*.csv') ORDER BY i
--> 0 | 0
--> 1 | 1
--> 2 | 0
--> 3 | 1

SELECT g, sum(i) FROM read_csv('{dir}/parts/*/*.csv', hive_partitioning = true) GROUP BY g ORDER BY g
--> 0 | 2
--> 1 | 4

SELECT * FROM read_csv('{dir}/parts/*/*.csv', hive_partitioning = false) ORDER BY i
--> 0
--> 1
--> 2
--> 3

CREATE TABLE made AS SELECT * FROM '{dir}/two.csv'

SELECT column_name, data_type FROM duckdb_columns() WHERE table_name = 'made' ORDER BY column_index
--> id | BIGINT
--> name | VARCHAR

CREATE VIEW fv AS SELECT * FROM '{dir}/two.csv'

SELECT count(*) FROM fv
--> 3

INSERT INTO q SELECT id, name, 'n' FROM '{dir}/two.csv' WHERE id > 1
--> count 2

SELECT count(*) FROM q
--> 5

SELECT t.name, two.id FROM q t JOIN '{dir}/two.csv' two ON two.id = t.id ORDER BY ALL
--> NULL | 3
--> NULL | 3
--> x | 1
--> NULL | 2
--> NULL | 2

COPY (SELECT 1 AS a) TO '{dir}/x.csv.gz'
--> count 1

SELECT * FROM '{dir}/x.csv.gz'
--> 1

COPY (SELECT DATE '2024-02-01' AS d, TIMESTAMP '2024-02-01 03:04:05' AS t) TO '{dir}/fmt.csv' (DATEFORMAT '%d/%m/%Y', TIMESTAMPFORMAT '%Y%m%d %H:%M')
--> count 1

SELECT content FROM read_text('{dir}/fmt.csv')
--> d,t
--> 01/02/2024,20240201 03:04
--> 

SELECT * FROM read_csv('{dir}/fmt.csv', dateformat = '%d/%m/%Y', timestampformat = '%Y%m%d %H:%M')
--> 2024-02-01 | 2024-02-01 03:04:00

SELECT delimiter, hasheader, columns FROM sniff_csv('{dir}/two.csv')
--> , | TRUE | {{name=id,type=BIGINT},{name=name,type=VARCHAR}}

SELECT * FROM read_csv('{dir}/two.csv', columns = {'id': 'BIGINT', 'n': 'VARCHAR'})
--> 1 | x
--> 2 | NULL
--> 3 | NULL

SELECT * FROM read_csv('{dir}/two.csv', types = {'id': 'VARCHAR'})
--> 1 | x
--> 2 | NULL
--> 3 | NULL

SELECT * FROM read_csv(['{dir}/two.csv', '{dir}/x.csv.gz'], union_by_name = true) ORDER BY ALL
--> 1 | x | NULL
--> 2 | NULL | NULL
--> 3 | NULL | NULL
--> NULL | NULL | 1

ATTACH ':memory:' AS m

CREATE SCHEMA m.app

CREATE TABLE m.app.parent(id INTEGER PRIMARY KEY)

USE m.app

CREATE TABLE child(id INTEGER REFERENCES parent(id))

INSERT INTO parent VALUES (1)
--> count 1

INSERT INTO child VALUES (1), (2)
--> error 23503 Constraint Error: Violates foreign key constraint because key "id: 2" does not exist in the referenced table

INSERT INTO child VALUES (1)
--> count 1

SELECT m.app.child.id, app.child.id, child.id FROM m.app.child
--> 1 | 1 | 1

CREATE VIEW w AS SELECT * FROM child

SELECT * FROM w
--> 1

CREATE SEQUENCE sq

SELECT nextval('sq'), nextval('m.app.sq')
--> 1 | 2

CREATE MACRO g(x) AS x * 2

SELECT g(4)
--> 8

CREATE TEMP TABLE tt(a INTEGER)

SELECT database_name, schema_name, table_name, sql FROM duckdb_tables() ORDER BY ALL
--> m | app | child | CREATE TABLE app.child(id INTEGER, FOREIGN KEY (id) REFERENCES app.parent(id));
--> m | app | parent | CREATE TABLE app.parent(id INTEGER PRIMARY KEY);
--> memory | main | c | CREATE TABLE c(id INTEGER DEFAULT(nextval('s')), pid INTEGER, m ENUM('a', 'b'), FOREIGN KEY (pid) REFERENCES p(id));
--> memory | main | made | CREATE TABLE made(id BIGINT, "name" VARCHAR);
--> memory | main | p | CREATE TABLE p(id INTEGER PRIMARY KEY, "name" VARCHAR NOT NULL, d DATE, amt DECIMAL(10,2), tags VARCHAR[], st STRUCT(a INTEGER, b VARCHAR), m MAP(VARCHAR, INTEGER), ts TIMESTAMP WITH TIME ZONE, bl BLOB);
--> memory | main | q | CREATE TABLE q(id INTEGER, "name" VARCHAR, extra VARCHAR DEFAULT('dflt'));
--> temp | main | tt | CREATE TEMP TABLE tt(a INTEGER);

SELECT database_name, schema_name FROM duckdb_schemas() WHERE NOT internal ORDER BY ALL
--> m | app

SELECT database_name, schema_name, view_name, sql FROM duckdb_views() WHERE NOT internal ORDER BY ALL
--> m | app | w | CREATE VIEW app.w AS SELECT * FROM child;
--> memory | main | fv | CREATE VIEW fv AS SELECT * FROM "{dir}/two.csv";
--> memory | main | v | CREATE VIEW v AS SELECT c.id, p."name" FROM (c INNER JOIN p ON ((p.id = c.pid)));

USE memory

SELECT * FROM m.app.w
--> 1

DROP SCHEMA m.app
--> error 2BP01 Dependency Error: Cannot drop entry "app" because there are entries that depend on it.

DROP SCHEMA m.app CASCADE

CREATE TABLE m.nope.x(a INTEGER)
--> error 3F000 Catalog Error: Schema with name nope does not exist!

SELECT * FROM m.zzz
--> error 42P01 Catalog Error: Table with name zzz does not exist!

BEGIN

CREATE TABLE m.r(a INTEGER)

ROLLBACK

SELECT * FROM m.r
--> error 42P01 Catalog Error: Table with name r does not exist!

DETACH m

SHOW DATABASES
--> memory

## Joins in views
SET TimeZone = 'UTC'

CREATE TABLE a(i INTEGER)

CREATE TABLE b(i INTEGER)

CREATE VIEW v AS SELECT a.i FROM a JOIN b ON a.i = b.i

SELECT sql FROM duckdb_views() WHERE NOT internal
--> CREATE VIEW v AS SELECT a.i FROM (a INNER JOIN b ON ((a.i = b.i)));

CREATE VIEW v2 AS SELECT a.i FROM (a INNER JOIN b ON (a.i = b.i))

SELECT sql FROM duckdb_views() WHERE NOT internal
--> CREATE VIEW v AS SELECT a.i FROM (a INNER JOIN b ON ((a.i = b.i)));
--> CREATE VIEW v2 AS SELECT a.i FROM (a INNER JOIN b ON ((a.i = b.i)));

CREATE TEMP TABLE tp(id INTEGER PRIMARY KEY)

CREATE TEMP TABLE tc(id INTEGER REFERENCES tp(id))

INSERT INTO tp VALUES (1)
--> count 1

INSERT INTO tc VALUES (1)
--> count 1

DELETE FROM tp
--> error 23503 Constraint Error: Violates foreign key constraint because key "id: 1" is still referenced by a foreign key in a different table. If this is an unexpected constraint violation, please refer to our foreign key limitations in the documentation

INSERT INTO tc VALUES (3)
--> error 23503 Constraint Error: Violates foreign key constraint because key "id: 3" does not exist in the referenced table

CREATE TABLE d(i INTEGER, j INTEGER)

CREATE VIEW w1 AS SELECT a.i FROM a, b

CREATE VIEW w2 AS SELECT a.i FROM a CROSS JOIN b

CREATE VIEW w3 AS SELECT a.i FROM a LEFT JOIN b USING (i) JOIN d ON d.i = a.i

CREATE VIEW w4 AS SELECT a.i FROM a NATURAL JOIN b

CREATE VIEW w5 AS SELECT a.i FROM a POSITIONAL JOIN b

CREATE VIEW w6 AS SELECT a.i FROM a ASOF JOIN b ON a.i >= b.i

CREATE VIEW w7 AS SELECT i FROM a SEMI JOIN b USING (i)

CREATE VIEW w8 AS SELECT a.i FROM a, b JOIN d ON b.i = d.i

## What EXPORT writes
SET TimeZone = 'UTC'

CREATE SCHEMA app

CREATE SEQUENCE app.s START 7

CREATE TYPE app.mood AS ENUM ('ok', 'bad')

CREATE MACRO app.inc(x) AS x + 1

CREATE TABLE app.t (id INTEGER DEFAULT nextval('app.s'), m app.mood)

CREATE INDEX ix ON app.t(id)

SELECT sql FROM duckdb_sequences()
--> CREATE SEQUENCE s INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 7 NO CYCLE;

SELECT sql FROM duckdb_tables()
--> CREATE TABLE app.t(id INTEGER DEFAULT(nextval('app.s')), m ENUM('ok', 'bad'));

EXPORT DATABASE '{dir}/a'

SELECT content FROM read_text('{dir}/a/schema.sql')
--> CREATE SCHEMA app;
--> CREATE SEQUENCE app.s INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 7 NO CYCLE;
--> CREATE TYPE app.mood AS ENUM ( 'ok', 'bad' );
--> CREATE TABLE app.t(id INTEGER DEFAULT(nextval('app.s')), m ENUM('ok', 'bad'));
--> CREATE MACRO app.inc (x) AS ((x + 1));
--> CREATE INDEX ix ON app.t(id);
--> 
--> 

SELECT replace(content, '\', '/') FROM read_text('{dir}/a/load.sql')
--> COPY app.t FROM '{dir}/a/app_t.csv' (FORMAT 'csv', allow_quoted_nulls false, header 1, delimiter ',', quote '"');
--> 

SELECT CASE WHEN range > 1 THEN error('no')::INTEGER ELSE 1 END AS a FROM range(5)
--> error 22023 Invalid Input Error: no

COPY (SELECT CASE WHEN range > 1 THEN error('no')::INTEGER ELSE 1 END AS a FROM range(5)) TO '{dir}/x.csv'
--> error 22023 Invalid Input Error: no

SELECT CASE WHEN range > 1 THEN error('no') ELSE 1 END AS a FROM range(5)
--> error 22023 Invalid Input Error: no

SELECT error('no')::INTEGER
--> error 22023 Invalid Input Error: no

SELECT error('no')::INTEGER FROM range(2)
--> error 22023 Invalid Input Error: no

SELECT CAST('x' || range AS INTEGER) FROM range(2)
--> error 22018 Conversion Error: Could not convert string 'x0' to INT32

COPY (SELECT CAST('x' || range AS INTEGER) FROM range(2)) TO '{dir}/x.csv'
--> error 22018 Conversion Error: Could not convert string 'x0' to INT32

CREATE MACRO two(x, y := 2) AS x + y

CREATE MACRO many(a) AS a, (a, b) AS a * b

CREATE MACRO tab(n) AS TABLE SELECT range AS r FROM range(n) WHERE range > 1

CREATE MACRO typed(a INTEGER, b VARCHAR := 'q') AS b || a

CREATE TRIGGER g AFTER INSERT ON app.t FOR EACH STATEMENT SELECT 1
--> error 42601 Parser Error: syntax error at or near "SELECT"

EXPORT DATABASE '{dir}/b'

SELECT content FROM read_text('{dir}/b/schema.sql')
--> CREATE SCHEMA app;
--> CREATE SEQUENCE app.s INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 7 NO CYCLE;
--> CREATE TYPE app.mood AS ENUM ( 'ok', 'bad' );
--> CREATE TABLE app.t(id INTEGER DEFAULT(nextval('app.s')), m ENUM('ok', 'bad'));
--> CREATE MACRO app.inc (x) AS ((x + 1));
--> CREATE MACRO two (x, y := 2) AS ((x + y));
--> CREATE MACRO many (a) AS (a), (a, b) AS ((a * b));
--> CREATE MACRO tab (n) AS TABLE (SELECT "range" AS r FROM "range"(n) WHERE ("range" > 1));
--> CREATE MACRO typed (a INTEGER, b VARCHAR := 'q') AS ((b || a));
--> CREATE INDEX ix ON app.t(id);
--> 
--> 

