## Tables and what describes them
SET TimeZone = 'UTC'

CREATE SEQUENCE s START 5 INCREMENT 2

SELECT nextval('s'), nextval('"s"'), currval('s')
--> 5 | 7 | 7

CREATE TYPE mood AS ENUM ('a', 'b')

CREATE TABLE t(id INTEGER PRIMARY KEY DEFAULT nextval('s'), n VARCHAR NOT NULL, d DECIMAL(9,2) DEFAULT 1.5, g INTEGER GENERATED ALWAYS AS (id * 2) VIRTUAL, m mood, l VARCHAR[], st STRUCT(a INTEGER, b VARCHAR), CHECK (d > 0), UNIQUE (n, d))

CREATE OR REPLACE VIEW v AS SELECT id, n || 'x' AS nx FROM t WHERE id > 1

CREATE INDEX ix ON t (n)

CREATE UNIQUE INDEX "I x" ON t (lower(n), d)

CREATE MACRO addm(a, b := 2) AS a + b

CREATE MACRO tm(x) AS TABLE SELECT * FROM t WHERE id = x

CREATE TABLE child(id INTEGER, t INTEGER REFERENCES t(id))

COMMENT ON TABLE t IS 'hello'

COMMENT ON COLUMN t.n IS 'col'

SELECT sql FROM duckdb_tables()
--> CREATE TABLE child(id INTEGER, t INTEGER, FOREIGN KEY (t) REFERENCES t(id));
--> CREATE TABLE t(id INTEGER DEFAULT(nextval('s')) PRIMARY KEY, n VARCHAR NOT NULL, d DECIMAL(9,2) DEFAULT(1.5), g INTEGER GENERATED ALWAYS AS((id * 2)), m ENUM('a', 'b'), l VARCHAR[], st STRUCT(a INTEGER, b VARCHAR), CHECK((d > 0)), UNIQUE(n, d));

SELECT sql FROM duckdb_views() WHERE NOT internal
--> CREATE VIEW v AS SELECT id, (n || 'x') AS nx FROM t WHERE (id > 1);

SELECT sql, is_unique, is_primary, expressions FROM duckdb_indexes()
--> CREATE UNIQUE INDEX "I x" ON t((lower(n)), d); | TRUE | FALSE | ['(lower(n))', d]
--> CREATE INDEX ix ON t(n); | FALSE | FALSE | [n]

SELECT sql, start_value, increment_by, last_value FROM duckdb_sequences()
--> CREATE SEQUENCE s INCREMENT BY 2 MINVALUE 1 MAXVALUE 9223372036854775807 START 9 NO CYCLE; | 5 | 2 | 7

SELECT function_name, function_type, parameters, macro_definition FROM duckdb_functions() WHERE NOT internal
--> addm | macro | {a,b} | (a + b)
--> tm | table_macro | {x} | SELECT * FROM t WHERE (id = x)

DESCRIBE t
--> id | INTEGER | NO | PRI | nextval('s') | NULL
--> n | VARCHAR | NO | UNI | NULL | NULL
--> d | DECIMAL(9,2) | YES | UNI | 1.5 | NULL
--> g | INTEGER | YES | NULL | NULL | NULL
--> m | ENUM('a', 'b') | YES | NULL | NULL | NULL
--> l | VARCHAR[] | YES | NULL | NULL | NULL
--> st | STRUCT(a INTEGER, b VARCHAR) | YES | NULL | NULL | NULL

SHOW TABLES
--> child
--> t
--> v

SUMMARIZE SELECT 1 AS a
--> a | INTEGER | 1 | 1 | 1 | 1.0 | NULL | 1 | 1 | 1 | 1 | 0.00

PRAGMA table_info('t')
--> 0 | id | INTEGER | TRUE | nextval('s') | TRUE
--> 1 | n | VARCHAR | TRUE | NULL | FALSE
--> 2 | d | DECIMAL(9,2) | FALSE | 1.5 | FALSE
--> 3 | g | INTEGER | FALSE | CAST((id * 2) AS INTEGER) | FALSE
--> 4 | m | ENUM('a', 'b') | FALSE | NULL | FALSE
--> 5 | l | VARCHAR[] | FALSE | NULL | FALSE
--> 6 | st | STRUCT(a INTEGER, b VARCHAR) | FALSE | NULL | FALSE

SHOW ALL TABLES
--> memory | main | child | {id,t} | {INTEGER,INTEGER} | FALSE
--> memory | main | t | {id,n,d,g,m,l,st} | {INTEGER,VARCHAR,DECIMAL(9,2),INTEGER,ENUM('a', 'b'),VARCHAR[],STRUCT(a INTEGER, b VARCHAR)} | FALSE
--> memory | main | v | {id,nx} | {INTEGER,VARCHAR} | FALSE

SELECT * FROM information_schema.tables
--> memory | main | child | BASE TABLE | NULL | NULL | NULL | NULL | NULL | YES | NO | NULL | NULL
--> memory | main | t | BASE TABLE | NULL | NULL | NULL | NULL | NULL | YES | NO | NULL | hello
--> memory | main | v | VIEW | NULL | NULL | NULL | NULL | NULL | NO | NO | NULL | NULL

SELECT * FROM information_schema.columns WHERE table_name = 't'
--> memory | main | t | id | 1 | nextval('s') | NO | INTEGER | NULL | NULL | 32 | 2 | 0 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | t | n | 2 | NULL | NO | VARCHAR | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | col
--> memory | main | t | d | 3 | 1.5 | YES | DECIMAL(9,2) | NULL | NULL | 9 | 10 | 2 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | t | g | 4 | CAST((id * 2) AS INTEGER) | YES | INTEGER | NULL | NULL | 32 | 2 | 0 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | ALWAYS | CAST((id * 2) AS INTEGER) | NULL | NULL
--> memory | main | t | m | 5 | NULL | YES | ENUM('a', 'b') | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | t | l | 6 | NULL | YES | VARCHAR[] | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | t | st | 7 | NULL | YES | STRUCT(a INTEGER, b VARCHAR) | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL

SELECT addm(1), addm(1, 5), addm(1, b := 7)
--> 3 | 6 | 8

## Keys, constraints and defaults
SET TimeZone = 'UTC'

CREATE TABLE t(a INTEGER, b INTEGER AS (a + 1), c INTEGER GENERATED ALWAYS AS (b * 2) VIRTUAL, d VARCHAR DEFAULT 'x' NOT NULL)

INSERT INTO t(a) VALUES (1), (2)
--> count 2

INSERT INTO t VALUES (3, 'y')
--> count 1

INSERT INTO t(a, b) VALUES (1, 2)
--> error 428C9 Binder Error: Cannot insert into a generated column

SELECT * FROM t
--> 1 | 2 | 4 | x
--> 2 | 3 | 6 | x
--> 3 | 4 | 8 | y

UPDATE t SET b = 3
--> error 428C9 Binder Error: Cant update column "b" because it is a generated column!

CREATE TABLE t(a INTEGER)
--> error 42P07 Catalog Error: Table with name "t" already exists!

CREATE TABLE IF NOT EXISTS t(a INTEGER)

CREATE TABLE s(a INTEGER GENERATED ALWAYS AS (1) STORED)
--> error 42601 Invalid Input Error: Can not create a STORED generated column!

CREATE TABLE only(a INTEGER AS (5))
--> error 42601 Parser Error: syntax error at or near "only"

CREATE OR REPLACE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR UNIQUE, c INTEGER CHECK (c > 0), d INTEGER NOT NULL DEFAULT 7)

INSERT INTO t VALUES (1, 'a', 1, 1)
--> count 1

INSERT INTO t VALUES (1, 'b', 1, 1)
--> error 23505 Constraint Error: Duplicate key "a: 1" violates primary key constraint.

INSERT INTO t VALUES (2, 'a', 1, 1)
--> error 23505 Constraint Error: Duplicate key "b: a" violates unique constraint.

INSERT INTO t VALUES (2, 'b', -1, 1)
--> error 23513 Constraint Error: CHECK constraint failed on table "t" with expression CHECK((c > 0))

INSERT INTO t VALUES (2, 'b', 1, NULL)
--> error 23502 Constraint Error: NOT NULL constraint failed: t.d

INSERT INTO t(b, c) VALUES ('q', 1)
--> error 23502 Constraint Error: NOT NULL constraint failed: t.a

SELECT sql FROM duckdb_tables()
--> CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR UNIQUE, c INTEGER, d INTEGER DEFAULT(7) NOT NULL, CHECK((c > 0)));

ALTER TABLE t ADD COLUMN e INTEGER DEFAULT 9

ALTER TABLE t ADD COLUMN e INTEGER
--> error 42701 Catalog Error: Column with name "e" already exists!

ALTER TABLE t ADD COLUMN IF NOT EXISTS e INTEGER

ALTER TABLE t ADD f VARCHAR

SELECT * FROM t
--> 1 | a | 1 | 1 | 9 | NULL

ALTER TABLE t ADD COLUMN g INTEGER NOT NULL
--> error 23502 Constraint Error: NOT NULL constraint failed: t.g

ALTER TABLE t DROP COLUMN e

ALTER TABLE t DROP e
--> error 42703 Binder Error: Table "t" does not have a column with name "e"

ALTER TABLE t DROP COLUMN IF EXISTS e

ALTER TABLE t DROP COLUMN b
--> error 2BP01 Catalog Error: Cannot drop column "b" because there is a UNIQUE constraint that depends on it

ALTER TABLE t DROP COLUMN a
--> error 2BP01 Catalog Error: Cannot drop column "a" because there is a PRIMARY KEY constraint that depends on it

ALTER TABLE t RENAME COLUMN f TO ff

ALTER TABLE t RENAME ff TO f

ALTER TABLE t ALTER f SET DEFAULT 'zz'

ALTER TABLE t ALTER COLUMN f DROP DEFAULT

ALTER TABLE t ALTER COLUMN d TYPE VARCHAR

ALTER TABLE t ALTER COLUMN d SET DATA TYPE INTEGER USING d::INTEGER + 1

ALTER TABLE t ALTER f SET NOT NULL
--> error 23502 Constraint Error: NOT NULL constraint failed: t.f

UPDATE t SET f = 'v'
--> count 1

ALTER TABLE t ALTER f SET NOT NULL

ALTER TABLE t ALTER f DROP NOT NULL

ALTER TABLE t ALTER nope DROP NOT NULL
--> error 42703 Binder Error: Table "t" does not have a column with name "nope"

SELECT sql FROM duckdb_tables()
--> CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR UNIQUE, c INTEGER, d INTEGER DEFAULT(7) NOT NULL, f VARCHAR, CHECK((c > 0)));

CREATE TABLE p(x INTEGER, y VARCHAR)

INSERT INTO p VALUES (1, 'a')
--> count 1

ALTER TABLE p ADD PRIMARY KEY (x)

ALTER TABLE p ADD PRIMARY KEY (x)
--> error 42P16 Catalog Error: table "p" can have only one primary key: PRIMARY KEY(x)

ALTER TABLE p ADD CONSTRAINT u UNIQUE (y)

ALTER TABLE p ADD CHECK (x > 0)
--> error 0A000 Not implemented Error: No support for adding CHECK constraints with ALTER TABLE

ALTER TABLE p DROP CONSTRAINT u
--> error 0A000 Not implemented Error: No support for that ALTER TABLE option yet!

ALTER TABLE p RENAME TO pp

ALTER TABLE nope RENAME TO pp
--> error 42P01 Catalog Error: Table with name nope does not exist!

ALTER TABLE IF EXISTS nope RENAME TO pp

ALTER TABLE pp RENAME TO t
--> error 42P07 Catalog Error: Could not rename "pp" to "t": another entry with this name already exists!

SELECT sql FROM duckdb_tables() ORDER BY table_name
--> CREATE TABLE pp(x INTEGER, y VARCHAR, PRIMARY KEY(x), UNIQUE(y));
--> CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR UNIQUE, c INTEGER, d INTEGER DEFAULT(7) NOT NULL, f VARCHAR, CHECK((c > 0)));

CREATE TABLE ch(id INTEGER PRIMARY KEY, x INTEGER REFERENCES pp(x))

INSERT INTO ch VALUES (1, 1)
--> count 1

INSERT INTO ch VALUES (2, 9)
--> error 23503 Constraint Error: Violates foreign key constraint because key "x: 9" does not exist in the referenced table

DELETE FROM pp
--> error 23503 Constraint Error: Violates foreign key constraint because key "x: 1" is still referenced by a foreign key in a different table. If this is an unexpected constraint violation, please refer to our foreign key limitations in the documentation

DROP TABLE pp
--> error 2BP01 Catalog Error: Could not drop the table because this table is main key table of the table "ch"

ALTER TABLE ch ADD COLUMN z INTEGER

ALTER TABLE pp ADD COLUMN z INTEGER

ALTER TABLE pp RENAME TO ppp
--> error 2BP01 Dependency Error: Cannot alter entry "pp" because there are entries that depend on it.

CREATE TABLE cx(x INTEGER REFERENCES pp(x) ON DELETE CASCADE)
--> error 0A000 Parser Error: FOREIGN KEY constraints cannot use CASCADE, SET NULL or SET DEFAULT

CREATE TABLE cx(x INTEGER REFERENCES pp(y))
--> error 42804 Binder Error: Failed to create foreign key: incompatible types between column "y" ("VARCHAR") and column "x" ("INTEGER")

CREATE TABLE cx(x INTEGER REFERENCES nope(y))
--> error 42P01 Catalog Error: Table with name nope does not exist!

TRUNCATE ch
--> count 1

DROP TABLE ch

DROP TABLE ch
--> error 42P01 Catalog Error: Table with name ch does not exist!

DROP TABLE IF EXISTS ch

DROP TABLE pp, t
--> error 0A000 Not implemented Error: Can only drop one object at a time

CREATE TABLE stt(s STRUCT(a INTEGER, b INTEGER))

INSERT INTO stt VALUES ({'a': 1, 'b': 2})
--> count 1

ALTER TABLE stt ADD COLUMN s.c INTEGER

ALTER TABLE stt DROP COLUMN s.a

ALTER TABLE stt RENAME COLUMN s.b TO bb

FROM stt
--> {bb=2,c=NULL}

CREATE TABLE asq AS SELECT 1 AS a, 'x' AS b

CREATE TABLE asq2(p, q) AS SELECT 1 AS a, 'x' AS b WITH NO DATA

CREATE OR REPLACE TABLE asq AS FROM range(3) r(i)

SELECT sql FROM duckdb_tables() ORDER BY table_name
--> CREATE TABLE asq(i BIGINT);
--> CREATE TABLE asq2(p INTEGER, q VARCHAR);
--> CREATE TABLE pp(x INTEGER, y VARCHAR, z INTEGER, PRIMARY KEY(x), UNIQUE(y));
--> CREATE TABLE stt(s STRUCT(bb INTEGER, c INTEGER));
--> CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR UNIQUE, c INTEGER, d INTEGER DEFAULT(7) NOT NULL, f VARCHAR, CHECK((c > 0)));

CREATE TABLE x1 AS FROM asq WITH NO DATA

CREATE TABLE w(a INT) WITH (x = 1)
--> error 42601 Catalog Error: WITH clause is not supported for tables in a duckdb catalog

CREATE TABLE same(a INT, A INT)
--> error 42701 Catalog Error: Column with name "A" already exists!

CREATE TABLE nul(a INTEGER NULL, b INTEGER NOT NULL NULL)

CREATE TABLE coll(a VARCHAR COLLATE NOCASE)

CREATE TABLE pk2(a INTEGER, b INTEGER, PRIMARY KEY (b, a))

SELECT sql FROM duckdb_tables() ORDER BY table_name
--> CREATE TABLE asq(i BIGINT);
--> CREATE TABLE asq2(p INTEGER, q VARCHAR);
--> CREATE TABLE coll(a VARCHAR COLLATE NOCASE);
--> CREATE TABLE nul(a INTEGER, b INTEGER NOT NULL);
--> CREATE TABLE pk2(a INTEGER, b INTEGER, PRIMARY KEY(b, a));
--> CREATE TABLE pp(x INTEGER, y VARCHAR, z INTEGER, PRIMARY KEY(x), UNIQUE(y));
--> CREATE TABLE stt(s STRUCT(bb INTEGER, c INTEGER));
--> CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR UNIQUE, c INTEGER, d INTEGER DEFAULT(7) NOT NULL, f VARCHAR, CHECK((c > 0)));
--> CREATE TABLE x1(i BIGINT);

## Generated columns and replacing
SET TimeZone = 'UTC'

CREATE TABLE p(x INT PRIMARY KEY, y INT)

CREATE TABLE f1(a INT REFERENCES p(y))
--> error 42830 Binder Error: Failed to create foreign key: referenced table "p" does not have a primary key or unique constraint on the columns y

CREATE TABLE np(z INT)

CREATE TABLE f1(a INT REFERENCES np)
--> error 42830 Binder Error: Failed to create foreign key: there is no primary key for referenced table "np"

CREATE TABLE f1(a INT, b INT, FOREIGN KEY (a, b) REFERENCES p(x))
--> error 42830 Parser Error: The number of referencing and referenced columns for foreign keys must be the same

CREATE TABLE f1(a INT REFERENCES p(nope))
--> error 42703 Binder Error: Failed to create foreign key: referenced table "p" does not have a column named "nope"

CREATE TABLE f1(a INT, FOREIGN KEY (nope) REFERENCES p(x))
--> error 42703 Binder Error: column "nope" named in key does not exist

CREATE TABLE f1(a INT REFERENCES p ON DELETE RESTRICT ON UPDATE NO ACTION)

CREATE INDEX ix ON np(z)

ALTER TABLE np ADD COLUMN w INT

ALTER TABLE np RENAME COLUMN z TO zz
--> error 2BP01 Dependency Error: Cannot alter entry "np" because there are entries that depend on it.

ALTER TABLE np RENAME TO np2
--> error 2BP01 Dependency Error: Cannot alter entry "np" because there are entries that depend on it.

ALTER TABLE np ALTER z SET DEFAULT 3

ALTER TABLE np ALTER z SET NOT NULL
--> error 2BP01 Dependency Error: Cannot alter entry "np" because there are entries that depend on it.

ALTER TABLE np DROP COLUMN w
--> error 2BP01 Dependency Error: Cannot alter entry "np" because there are entries that depend on it.

SELECT table_name, sql FROM duckdb_tables()
--> f1 | CREATE TABLE f1(a INTEGER, FOREIGN KEY (a) REFERENCES p(x));
--> np | CREATE TABLE np(z INTEGER DEFAULT(3), w INTEGER);
--> p | CREATE TABLE p(x INTEGER PRIMARY KEY, y INTEGER);

SELECT index_name, table_name, sql FROM duckdb_indexes()
--> ix | np | CREATE INDEX ix ON np(z);

CREATE SEQUENCE np

CREATE INDEX np ON p(y)

CREATE TYPE np AS INT

CREATE MACRO np(a) AS a

CREATE VIEW np AS SELECT 1
--> error 42P07 Catalog Error: Table with name "np" already exists!

CREATE TABLE only1(a INT)

ALTER TABLE only1 DROP COLUMN a
--> error 42P16 Catalog Error: Cannot drop column: table only has one column remaining!

CREATE VIEW v1 AS SELECT * FROM only1

ALTER TABLE only1 ADD COLUMN b INT

SELECT * FROM v1
--> none

ALTER TABLE only1 RENAME a TO q

SELECT * FROM v1
--> none

ALTER TABLE v1 RENAME TO v2

ALTER VIEW v1 RENAME TO v2
--> error 42P01 Catalog Error: View with name v1 does not exist!

ALTER VIEW nope RENAME TO v2
--> error 42P01 Catalog Error: View with name nope does not exist!

CREATE MACRO tm(n) AS TABLE SELECT * FROM nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

CREATE MACRO tm(n) AS TABLE SELECT nope FROM only1
--> error 42703 Binder Error: Referenced column "nope" not found in FROM clause!

CREATE MACRO s2(x) AS (SELECT max(q) FROM only1 WHERE q < x)

SELECT s2(3)
--> NULL

CREATE MACRO lam(l, k) AS list_transform(l, lambda e: e + k)

SELECT lam([1, 2], 10)
--> {11,12}

CREATE MACRO st(s) AS s.a + 1

SELECT st({'a': 4})
--> 5

CREATE MACRO up(s) AS s.upper()

SELECT up('q')
--> Q

CREATE MACRO deft(a := 1, b := 2) AS a * 10 + b

SELECT deft(), deft(3), deft(b := 5), deft(b := 5, a := 1)
--> 12 | 32 | 15 | 15

CREATE MACRO dupp(a, a) AS a
--> error 42601 Parser Error: Duplicate parameter "a" in macro definition

CREATE MACRO ord(a := 1, b) AS a
--> error 42601 Parser Error: Parameter without a default follows parameter with a default

CREATE MACRO mixt(a) AS a, (a, b) AS TABLE SELECT 1
--> error 42601 Parser Error: Cannot mix table and scalar macro function definitions

CREATE MACRO tover(a) AS TABLE SELECT a AS r, (a, b) AS TABLE SELECT a + b AS r
--> error 42601 Parser Error: syntax error at or near "SELECT"

FROM tover(1)
--> error 42883 Catalog Error: Table Function with name tover does not exist!

FROM tover(1, 2)
--> error 42883 Catalog Error: Table Function with name tover does not exist!

CREATE MACRO lower(x) AS 'mine'

SELECT lower('ABC')
--> mine

SELECT function_name, parameters, macro_definition FROM duckdb_functions() WHERE NOT internal ORDER BY function_oid
--> np | {a} | a
--> s2 | {x} | (SELECT max(q) FROM only1 WHERE (q < x))
--> lam | {l,k} | list_transform(l, (lambda e: (e + k)))
--> st | {s} | (s.a + 1)
--> up | {s} | s.upper()
--> deft | {a,b} | ((a * 10) + b)
--> lower | {x} | 'mine'

CREATE TYPE dl AS ENUM ('a', 'a')
--> error 23505 Invalid Input Error: Attempted to create ENUM type with duplicate value a

CREATE TYPE bad AS nosuch
--> error 42704 Catalog Error: Type with name nosuch does not exist!

CREATE TYPE al AS mood2[]
--> error 42704 Catalog Error: Type with name mood2 does not exist!

CREATE TYPE lis AS INTEGER[]

SELECT [1]::lis, NULL::main.lis, NULL::"memory"."main"."lis"
--> {1} | NULL | NULL

SELECT typeof(CAST(NULL AS "memory"."main"."lis"))
--> INTEGER[]

CREATE TEMP TYPE tty AS ENUM ('q')

SELECT 'q'::tty
--> q

CREATE TABLE usetype(a lis)

DROP TYPE lis
--> error 2BP01 Dependency Error: Cannot drop entry "lis" because there are entries that depend on it.

DROP TYPE lis CASCADE

SELECT table_name FROM duckdb_tables()
--> f1
--> np
--> only1
--> p

CREATE TABLE temp.zt(a INT)
--> error 42601 Parser Error: Only TEMPORARY table names can use the "temp" catalog

SELECT * FROM temp.main.zt
--> error 42P01 Catalog Error: Table with name zt does not exist!

SELECT * FROM main.zt
--> error 42P01 Catalog Error: Table with name zt does not exist!

CREATE TABLE zt(b INT)

SELECT * FROM zt
--> none

SELECT * FROM memory.zt
--> none

INSERT INTO zt VALUES (1)
--> count 1

DROP TABLE zt

SELECT * FROM zt
--> error 42P01 Catalog Error: Table with name zt does not exist!

CREATE TABLE memory.main.mmm(a INT)

CREATE TABLE nodb.main.mmm(a INT)
--> error 3F000 Catalog Error: Schema with name nodb does not exist!

CREATE TABLE memory.nos.mmm(a INT)
--> error 3F000 Catalog Error: Schema with name nos does not exist!

DROP TABLE nos.x
--> error 42P01 Catalog Error: Table with name "nos.x" does not exist because schema "nos" does not exist.

DROP TABLE IF EXISTS nos.x

DROP SCHEMA nos
--> error 3F000 Catalog Error: Schema with name nos does not exist!

DROP SCHEMA IF EXISTS nos

DROP SCHEMA pg_catalog
--> error 3F000 Catalog Error: Schema with name pg_catalog does not exist!

CREATE SCHEMA memory.s9

CREATE TABLE s9.a(i INT)

CREATE TABLE s9.b(i INT)

ALTER TABLE s9.a ADD COLUMN j INT

SELECT sql FROM duckdb_schemas() WHERE schema_name = 's9'
--> NULL

SELECT currval('np')
--> error 55000 Sequence Error: currval: sequence is not yet defined in this session

SELECT nextval('np')
--> 1

SELECT currval('np')
--> 1

SELECT nextval(NULL)
--> NULL

SELECT nextval('np') FROM range(3)
--> 2
--> 3
--> 4

CREATE TRIGGER tg AFTER INSERT ON nope FOR EACH ROW INSERT INTO only1 VALUES (1)
--> error 42P01 Catalog Error: Table with name nope does not exist!

CREATE TRIGGER tg AFTER INSERT ON p FOR EACH ROW INSERT INTO only1(q) VALUES (NEW.x)

CREATE TRIGGER tg AFTER INSERT ON p FOR EACH ROW INSERT INTO only1(q) VALUES (NEW.x)
--> error 42710 Catalog Error: Trigger with name "tg" already exists!

CREATE TRIGGER IF NOT EXISTS tg AFTER INSERT ON p FOR EACH ROW INSERT INTO only1(q) VALUES (NEW.x)

CREATE OR REPLACE TRIGGER tg AFTER INSERT ON p FOR EACH ROW INSERT INTO only1(q) VALUES (NEW.x + 1)

CREATE TRIGGER tw AFTER INSERT ON p FOR EACH ROW WHEN (NEW.x > 5) INSERT INTO only1(q) VALUES (-NEW.x)
--> error 42601 Parser Error: syntax error at or near "WHEN"

CREATE TRIGGER td AFTER DELETE ON p FOR EACH ROW INSERT INTO only1(q) VALUES (OLD.x)

CREATE TRIGGER tu AFTER DELETE ON p FOR EACH ROW UPDATE only1 SET b = OLD.x
--> error 0A000 Not implemented Error: UPDATE trigger bodies in FOR EACH ROW triggers are not yet supported

INSERT INTO p VALUES (1, 1), (9, 9)
--> count 2

DELETE FROM p
--> count 2

SELECT * FROM only1 ORDER BY 1, 2
--> 1 | NULL
--> 2 | NULL
--> 9 | NULL
--> 10 | NULL

SELECT trigger_name, event_manipulation, for_each, sql FROM duckdb_triggers()
--> td | DELETE | ROW | CREATE TRIGGER td AFTER DELETE ON p FOR EACH ROW INSERT INTO only1 (q) (VALUES ("OLD".x));
--> tg | INSERT | ROW | CREATE TRIGGER tg AFTER INSERT ON p FOR EACH ROW INSERT INTO only1 (q) (VALUES (("NEW".x + 1)));

DROP TRIGGER nope ON p
--> error 42704 Catalog Error: Trigger with name "nope" does not exist on table "p"

DROP TRIGGER tg ON nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

SELECT dependency_type FROM duckdb_dependencies()
--> error 42703 Binder Error: Referenced column "dependency_type" not found in FROM clause!

CREATE TABLE gen(a INT, b AS (a * 2), c AS (b || 'x'), d INT AS (e + 1), e INT)

INSERT INTO gen VALUES (1, 5)
--> count 1

SELECT * FROM gen
--> 1 | 2 | 2x | 6 | 5

SELECT sql FROM duckdb_tables() WHERE table_name = 'gen'
--> CREATE TABLE gen(a INTEGER, b INTEGER GENERATED ALWAYS AS((a * 2)), c VARCHAR GENERATED ALWAYS AS((b || 'x')), d INTEGER GENERATED ALWAYS AS((e + 1)), e INTEGER);

INSERT INTO gen(b) VALUES (1)
--> error 428C9 Binder Error: Cannot insert into a generated column

INSERT INTO gen DEFAULT VALUES
--> count 1

UPDATE gen SET a = 7
--> count 2

SELECT * FROM gen
--> 7 | 14 | 14x | 6 | 5
--> 7 | 14 | 14x | NULL | NULL

CREATE INDEX gx ON gen(b)

## ALTER TABLE
SET TimeZone = 'UTC'

CREATE TABLE a(x INT UNIQUE, y INT, z INT CHECK (z > 0), w INT, UNIQUE (y), CHECK (w > z))

ALTER TABLE a DROP COLUMN y
--> error 2BP01 Catalog Error: Cannot drop column "y" because it is referenced in unique constraint UNIQUE(y)

ALTER TABLE a DROP COLUMN x
--> error 2BP01 Catalog Error: Cannot drop column "x" because there is a UNIQUE constraint that depends on it

ALTER TABLE a DROP COLUMN z
--> error 2BP01 Catalog Error: Cannot drop column "z" because there is a CHECK constraint that depends on it

ALTER TABLE a DROP COLUMN w
--> error 2BP01 Catalog Error: Cannot drop column "w" because there is a CHECK constraint that depends on it

SELECT sql FROM duckdb_tables()
--> CREATE TABLE a(x INTEGER UNIQUE, y INTEGER, z INTEGER, w INTEGER, CHECK((z > 0)), UNIQUE(y), CHECK((w > z)));

ALTER TABLE a RENAME y TO x
--> error 42701 Catalog Error: Column with name "x" already exists!

ALTER TABLE a ALTER z TYPE BIGINT
--> error 2BP01 Binder Error: Cannot change the type of a column that has a CHECK constraint specified

ALTER TABLE a ALTER y TYPE BIGINT
--> error 2BP01 Binder Error: Cannot change the type of a column that has a UNIQUE or PRIMARY KEY constraint specified

CREATE TABLE b(x INT, y INT, z INT, CHECK (x > 0))

ALTER TABLE b DROP COLUMN x

ALTER TABLE b DROP COLUMN y

SELECT sql FROM duckdb_tables() WHERE table_name = 'b'
--> CREATE TABLE b(z INTEGER);

CREATE INDEX bi ON b(x)
--> error 42703 Binder Error: Table "b" does not have a column named "x"

ALTER TABLE b ALTER z TYPE BIGINT

ALTER TABLE b DROP COLUMN z
--> error 42P16 Catalog Error: Cannot drop column: table only has one column remaining!

DROP INDEX bi
--> error 42704 Catalog Error: Index with name bi does not exist!

CREATE INDEX bi ON b(z)

ALTER TABLE b DROP COLUMN x
--> error 42703 Binder Error: Table "b" does not have a column with name "x"

ALTER TABLE b ALTER x TYPE BIGINT
--> error 42703 Binder Error: Table "b" does not have a column with name "x"

CREATE TABLE pk(a INT NOT NULL PRIMARY KEY, b INT UNIQUE NOT NULL DEFAULT 3, c INT UNIQUE PRIMARY KEY)
--> error 42P16 Parser Error: table "pk" has more than one primary key

CREATE TABLE pk(a INT NOT NULL PRIMARY KEY, b INT UNIQUE NOT NULL DEFAULT 3, c INT UNIQUE)

SELECT sql FROM duckdb_tables() WHERE table_name = 'pk'
--> CREATE TABLE pk(a INTEGER PRIMARY KEY, b INTEGER DEFAULT(3) NOT NULL UNIQUE, c INTEGER UNIQUE);

SELECT constraint_name, constraint_text FROM duckdb_constraints() WHERE table_name = 'pk'
--> pk_a_not_null | NOT NULL
--> pk_a_pkey | PRIMARY KEY(a)
--> pk_b_key | UNIQUE(b)
--> pk_b_not_null | NOT NULL
--> pk_c_key | UNIQUE(c)

ALTER TABLE pk ALTER a DROP NOT NULL
--> error 42P16 Catalog Error: column "a" is in a primary key

ALTER TABLE pk ALTER b DROP NOT NULL

ALTER TABLE pk ALTER b SET NOT NULL

ALTER TABLE pk ADD COLUMN n INT DEFAULT 4 NOT NULL

ALTER TABLE pk ADD UNIQUE (n, b)

SELECT constraint_name, constraint_text FROM duckdb_constraints() WHERE table_name = 'pk'
--> pk_a_not_null | NOT NULL
--> pk_a_pkey | PRIMARY KEY(a)
--> pk_b_key | UNIQUE(b)
--> pk_c_key | UNIQUE(c)
--> pk_b_not_null | NOT NULL
--> pk_n_not_null | NOT NULL
--> pk_n_b_key | UNIQUE(n, b)

SELECT sql FROM duckdb_tables() WHERE table_name = 'pk'
--> CREATE TABLE pk(a INTEGER PRIMARY KEY, b INTEGER DEFAULT(3) NOT NULL UNIQUE, c INTEGER UNIQUE, n INTEGER DEFAULT(4) NOT NULL, UNIQUE(n, b));

CREATE TABLE child(i INT REFERENCES pk(a))

ALTER TABLE pk DROP COLUMN n
--> error 2BP01 Catalog Error: Cannot drop column "n" because it is referenced in unique constraint UNIQUE(n, b)

ALTER TABLE pk RENAME n TO nn
--> error 2BP01 Dependency Error: Cannot alter entry "pk" because there are entries that depend on it.

ALTER TABLE pk ALTER n SET DEFAULT 9

ALTER TABLE pk ADD UNIQUE (c)
--> error 42710 Catalog Error: table "pk" already has the constraint UNIQUE(c)

ALTER TABLE child RENAME i TO ii
--> error 2BP01 Catalog Error: Cannot rename column "i" because this is involved in the foreign key constraint

ALTER TABLE child RENAME TO child2

ALTER TABLE child ADD COLUMN q INT
--> error 42P01 Catalog Error: Table with name child does not exist!

ALTER TABLE child DROP COLUMN q
--> error 42P01 Catalog Error: Table with name child does not exist!

DROP SCHEMA main CASCADE
--> error 42501 Catalog Error: Cannot drop entry "main" because it is an internal system entry

CREATE TABLE ctas AS SELECT 1 AS a, 2 AS a, 3 AS A

SELECT sql FROM duckdb_tables() WHERE table_name = 'ctas'
--> CREATE TABLE ctas(a INTEGER, a_1 INTEGER, A_2 INTEGER);

CREATE TABLE ctas2(x) AS SELECT 1 AS a, 2 AS b

SELECT sql FROM duckdb_tables() WHERE table_name = 'ctas2'
--> CREATE TABLE ctas2(x INTEGER, b INTEGER);

CREATE TABLE ctas3(x, y, z) AS SELECT 1 AS a, 2 AS b
--> error 42601 Binder Error: Target table has more column names than query result.

CREATE TABLE ctas4(a) AS SELECT 1 AS b, 2 AS a
--> error 42701 Catalog Error: Column with name "a" already exists!

SELECT sql FROM duckdb_tables() WHERE table_name = 'ctas4'
--> none

CREATE TABLE cn AS SELECT 'a' AS s, 1.5 AS d, [1] AS l, NULL AS n

SELECT sql FROM duckdb_tables() WHERE table_name = 'cn'
--> CREATE TABLE cn(s VARCHAR, d DECIMAL(2,1), l INTEGER[], n "NULL");

INSERT INTO cn VALUES ('x', 2, [3], NULL)
--> count 1

CREATE TABLE lower1(a INT, CONSTRAINT x CHECK (a IN (1, 2) AND a BETWEEN 1 AND 3 OR a IS NULL))

SELECT sql FROM duckdb_tables() WHERE table_name = 'lower1'
--> CREATE TABLE lower1(a INTEGER, CHECK((((a IN (1, 2)) AND (a BETWEEN 1 AND 3)) OR (a IS NULL))));

CREATE SCHEMA q1

CREATE TABLE q1.t(a INT)

CREATE TABLE fk2(a INT REFERENCES q1.t)
--> error 0A000 Binder Error: Creating foreign keys across different schemas or catalogs is not supported

CREATE TABLE q1.p(a INT PRIMARY KEY)

CREATE TABLE fk2(a INT REFERENCES q1.p)
--> error 0A000 Binder Error: Creating foreign keys across different schemas or catalogs is not supported

CREATE TABLE q1.c(a INT REFERENCES q1.p)

SELECT sql FROM duckdb_tables() WHERE schema_name = 'q1'
--> CREATE TABLE q1.c(a INTEGER, FOREIGN KEY (a) REFERENCES q1.p(a));
--> CREATE TABLE q1.p(a INTEGER PRIMARY KEY);
--> CREATE TABLE q1.t(a INTEGER);

DROP TABLE q1.p
--> error 2BP01 Catalog Error: Could not drop the table because this table is main key table of the table "c"

CREATE MACRO cm(x) AS x + (SELECT 1)

CREATE OR REPLACE MACRO cm(x) AS cm(x)

SELECT cm(1)
--> error 54001 Binder Error: Max expression depth limit of 1000 exceeded. Use "SET max_expression_depth TO x" to increase the maximum expression depth.

CREATE TABLE "My Tab"(a INT)

CREATE INDEX "My Ix" ON "My Tab"("a")

SELECT sql FROM duckdb_indexes()
--> CREATE INDEX bi ON b(z);
--> CREATE INDEX "My Ix" ON "My Tab"(a);

DROP TABLE "My Tab"

SELECT count(*) FROM duckdb_indexes()
--> 1

COMMENT ON COLUMN a.y IS 'cc'

ALTER TABLE a RENAME y TO yy

SELECT column_name, comment FROM duckdb_columns() WHERE table_name = 'a'
--> x | NULL
--> yy | cc
--> z | NULL
--> w | NULL

COMMENT ON TABLE a IS 'tt'

ALTER TABLE a ADD COLUMN zz INT

ALTER TABLE a RENAME TO a9

SELECT comment FROM duckdb_tables() WHERE table_name = 'a9'
--> tt

SELECT * FROM information_schema.nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

SELECT * FROM pg_catalog.nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

## Triggers, macros, schemas and temporary tables
SET TimeZone = 'UTC'

CREATE TABLE x(a INT NOT NULL, b INT, PRIMARY KEY(a))

SELECT sql FROM duckdb_tables()
--> CREATE TABLE x(a INTEGER, b INTEGER, PRIMARY KEY(a));

CREATE TABLE x2(a INT PRIMARY KEY NOT NULL, b INT UNIQUE NOT NULL)

SELECT sql FROM duckdb_tables() WHERE table_name = 'x2'
--> CREATE TABLE x2(a INTEGER PRIMARY KEY, b INTEGER NOT NULL UNIQUE);

CREATE TABLE "t 2"(a INT, "B c" VARCHAR DEFAULT 'q')

INSERT INTO "t 2"(a) VALUES (1)
--> count 1

SELECT * FROM "T 2"
--> 1 | q

CREATE TABLE g(a INT, b AS (a + 1), c INT GENERATED ALWAYS AS (b * 2) VIRTUAL)

INSERT INTO g VALUES (1), (5)
--> count 2

SELECT * FROM g
--> 1 | 2 | 4
--> 5 | 6 | 12

UPDATE g SET a = 7 WHERE b = 2
--> count 1

SELECT c FROM g ORDER BY a
--> 12
--> 16

INSERT INTO g(a, b) VALUES (1, 2)
--> error 428C9 Binder Error: Cannot insert into a generated column

UPDATE g SET b = 1
--> error 428C9 Binder Error: Cant update column "b" because it is a generated column!

CREATE SEQUENCE ids START 10

CREATE TABLE s(id INT DEFAULT nextval('ids') PRIMARY KEY, v VARCHAR)

INSERT INTO s(v) VALUES ('a'), ('b') RETURNING id
--> 10
--> 11

INSERT INTO s(v) SELECT 'c' RETURNING *
--> 12 | c

SELECT currval('ids')
--> 12

CREATE TEMP TABLE s(z INT)

SELECT * FROM s
--> none

SELECT * FROM main.s
--> none

SELECT * FROM memory.s
--> 10 | a
--> 11 | b
--> 12 | c

SELECT * FROM temp.s
--> none

INSERT INTO s VALUES (3)
--> count 1

SELECT count(*) FROM s
--> 1

DROP TABLE s

SELECT count(*) FROM s
--> 3

CREATE TABLE lg(a INT, op VARCHAR)

CREATE TABLE ev(a INT)

CREATE TRIGGER t1 AFTER INSERT ON ev REFERENCING NEW TABLE AS n FOR EACH STATEMENT INSERT INTO lg SELECT a, 'i' FROM n

CREATE TRIGGER t2 AFTER UPDATE ON ev REFERENCING OLD TABLE AS o NEW TABLE AS n FOR EACH STATEMENT INSERT INTO lg SELECT o.a, 'old' FROM o

CREATE TRIGGER t3 AFTER DELETE ON ev FOR EACH ROW INSERT INTO lg VALUES (OLD.a, 'd')

INSERT INTO ev VALUES (1), (2)
--> count 2

UPDATE ev SET a = a + 10 WHERE a = 1
--> count 1

DELETE FROM ev WHERE a = 2
--> count 1

SELECT * FROM lg
--> 1 | i
--> 2 | i
--> 1 | old
--> 2 | d

DROP TRIGGER t1 ON ev

INSERT INTO ev VALUES (9)
--> count 1

SELECT count(*) FROM lg
--> 4

CREATE SCHEMA w

USE w

CREATE TABLE inw(a INT)

SELECT current_schema(), current_database()
--> w | memory

SHOW TABLES
--> ev
--> g
--> inw
--> lg
--> s
--> t 2
--> x
--> x2

SELECT count(*) FROM ev
--> 2

USE main

SELECT * FROM inw
--> error 42P01 Catalog Error: Table with name inw does not exist!

SELECT * FROM w.inw
--> none

DROP SCHEMA w
--> error 2BP01 Dependency Error: Cannot drop entry "w" because there are entries that depend on it.

DROP SCHEMA w CASCADE

SELECT * FROM w.inw
--> error 42P01 Catalog Error: Table with name "w.inw" does not exist because schema "w" does not exist.

CREATE MACRO addm(a, b := 5) AS a + b

SELECT addm(1), addm(1, 2), addm(a := 3, b := 4), sum(addm(a)) FROM ev
--> 6 | 3 | 7 | 30

SELECT addm(a) AS k, count(*) FROM ev GROUP BY k ORDER BY k
--> 14 | 1
--> 16 | 1

SELECT addm(a), count(*) FROM ev GROUP BY addm(a) ORDER BY ALL
--> 14 | 1
--> 16 | 1

CREATE MACRO topn(n) AS TABLE SELECT a FROM ev ORDER BY a DESC LIMIT n

SELECT * FROM topn(1) t JOIN ev USING (a)
--> 11

SELECT (SELECT max(a) FROM topn(5))
--> 11

CREATE MACRO inl(t) AS (SELECT count(*) FROM ev WHERE ev.a < t)

SELECT inl(10), inl(100)
--> 1 | 2

CREATE MACRO st(s) AS s.x + 1

SELECT st({'x': 4})
--> 5

CREATE TYPE mood AS ENUM ('sad', 'ok')

CREATE TABLE pe(n VARCHAR, m mood DEFAULT 'ok', ms mood[])

INSERT INTO pe VALUES ('a', 'sad', ['ok']), ('b', DEFAULT, NULL)
--> count 2

SELECT * FROM pe WHERE m > 'sad'
--> none

INSERT INTO pe VALUES ('c', 'nope', NULL)
--> error 22018 Conversion Error: Could not convert string 'nope' to ENUM('sad', 'ok')

SELECT enum_range(NULL::mood)
--> {sad,ok}

DROP TYPE mood
--> error 2BP01 Dependency Error: Cannot drop entry "mood" because there are entries that depend on it.

## Collations and comments
SET TimeZone = 'UTC'

CREATE TABLE a(a INT, b AS (a + 1), c INT AS (a + 1), d BIGINT GENERATED ALWAYS AS (a * 2), e VARCHAR AS (a))

SELECT sql FROM duckdb_tables()
--> CREATE TABLE a(a INTEGER, b INTEGER GENERATED ALWAYS AS((a + 1)), c INTEGER GENERATED ALWAYS AS((a + 1)), d BIGINT GENERATED ALWAYS AS((a * 2)), e VARCHAR GENERATED ALWAYS AS(a));

SELECT column_name, column_default, generation_expression, data_type FROM duckdb_columns() WHERE table_name = 'a'
--> a | NULL | NULL | INTEGER
--> b | CAST((a + 1) AS INTEGER) | CAST((a + 1) AS INTEGER) | INTEGER
--> c | CAST((a + 1) AS INTEGER) | CAST((a + 1) AS INTEGER) | INTEGER
--> d | CAST((a * 2) AS BIGINT) | CAST((a * 2) AS BIGINT) | BIGINT
--> e | CAST(a AS VARCHAR) | CAST(a AS VARCHAR) | VARCHAR

DESCRIBE a
--> a | INTEGER | YES | NULL | NULL | NULL
--> b | INTEGER | YES | NULL | NULL | NULL
--> c | INTEGER | YES | NULL | NULL | NULL
--> d | BIGINT | YES | NULL | NULL | NULL
--> e | VARCHAR | YES | NULL | NULL | NULL

INSERT INTO a VALUES (1), (2), (3), (4), (5), (6), (7), (8), (9), (100)
--> count 10

SELECT approx_quantile(range, 0.3), approx_quantile(range, 0.5), approx_quantile(range, 0.99) FROM range(1000)
--> 300 | 500 | 990

COMMENT ON VIEW nov IS 'x'
--> error 42P01 Catalog Error: View with name nov does not exist!

CREATE VIEW cv AS SELECT 1 AS q

COMMENT ON COLUMN cv.q IS 'vc'

SELECT comment FROM duckdb_columns() WHERE table_name = 'cv'
--> vc

CREATE TABLE cc(a VARCHAR COLLATE NOCASE, b VARCHAR COLLATE NOCASE.NOACCENT UNIQUE)

INSERT INTO cc VALUES ('Abc', 'X')
--> count 1

SELECT * FROM cc WHERE a IN ('ABC')
--> Abc | X

SELECT a FROM (SELECT 'b' AS a UNION ALL SELECT 'A' UNION ALL SELECT 'C') ORDER BY a COLLATE NOCASE
--> A
--> b
--> C

SELECT 'a' COLLATE NOCASE = 'A', lower('A') COLLATE NOCASE
--> TRUE | a

SELECT a, count(*) FROM (VALUES ('x'), ('X')) v(a) GROUP BY a COLLATE NOCASE
--> error 42803 Binder Error: column "a" must appear in the GROUP BY clause or must be part of an aggregate function.

SELECT DISTINCT a COLLATE NOCASE FROM (VALUES ('x'), ('X')) v(a)
--> x

SELECT column_name, data_type FROM duckdb_columns() WHERE table_name = 'cc'
--> a | VARCHAR
--> b | VARCHAR

