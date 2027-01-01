## What the catalog shows
SET TimeZone = 'UTC'

CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR DEFAULT 'x' NOT NULL, c DECIMAL(5,2))

INSERT INTO t VALUES (1, 'q', 1.5), (2, 'r', NULL), (3, 'q', 2.5)
--> count 3

CREATE VIEW v AS SELECT a, b FROM t

DESCRIBE t
--> a | INTEGER | NO | PRI | NULL | NULL
--> b | VARCHAR | NO | NULL | 'x' | NULL
--> c | DECIMAL(5,2) | YES | NULL | NULL | NULL

DESC t
--> a | INTEGER | NO | PRI | NULL | NULL
--> b | VARCHAR | NO | NULL | 'x' | NULL
--> c | DECIMAL(5,2) | YES | NULL | NULL | NULL

DESCRIBE v
--> a | INTEGER | NO | PRI | NULL | NULL
--> b | VARCHAR | NO | NULL | 'x' | NULL

DESCRIBE SELECT a + 1 AS p, b FROM t
--> p | INTEGER | YES | NULL | NULL | NULL
--> b | VARCHAR | NO | NULL | 'x' | NULL

DESCRIBE
--> memory | main | t | {a,b,c} | {INTEGER,VARCHAR,DECIMAL(5,2)} | FALSE
--> memory | main | v | {a,b} | {INTEGER,VARCHAR} | FALSE

SHOW TABLES
--> t
--> v

SHOW t
--> a | INTEGER | NO | PRI | NULL | NULL
--> b | VARCHAR | NO | NULL | 'x' | NULL
--> c | DECIMAL(5,2) | YES | NULL | NULL | NULL

SHOW DATABASES
--> memory

SHOW SCHEMAS
--> memory | main | TRUE

SHOW search_path
--> 

SHOW timezone
--> UTC

SHOW ALL TABLES
--> memory | main | t | {a,b,c} | {INTEGER,VARCHAR,DECIMAL(5,2)} | FALSE
--> memory | main | v | {a,b} | {INTEGER,VARCHAR} | FALSE

SHOW TABLES FROM main
--> t
--> v

SELECT * FROM (DESCRIBE t)
--> a | INTEGER | NO | PRI | NULL | NULL
--> b | VARCHAR | NO | NULL | 'x' | NULL
--> c | DECIMAL(5,2) | YES | NULL | NULL | NULL

SELECT column_name FROM (SHOW t)
--> a
--> b
--> c

SELECT name FROM (SHOW TABLES)
--> t
--> v

SUMMARIZE t
--> a | INTEGER | 1 | 3 | 3 | 2.0 | 1.0 | 1 | 2 | 3 | 3 | 0.00
--> b | VARCHAR | q | r | 2 | NULL | NULL | NULL | NULL | NULL | 3 | 0.00
--> c | DECIMAL(5,2) | 1.50 | 2.50 | 2 | 2.0 | 0.7071067811865476 | 1.50 | 2.00 | 2.50 | 3 | 33.33

SELECT column_name, min FROM (SUMMARIZE t)
--> a | 1
--> b | q
--> c | 1.50

PRAGMA table_info('t')
--> 0 | a | INTEGER | TRUE | NULL | TRUE
--> 1 | b | VARCHAR | TRUE | 'x' | FALSE
--> 2 | c | DECIMAL(5,2) | FALSE | NULL | FALSE

PRAGMA table_info(v)
--> 0 | a | INTEGER | FALSE | NULL | FALSE
--> 1 | b | VARCHAR | FALSE | NULL | FALSE

PRAGMA show_tables
--> t
--> v

PRAGMA show('t')
--> error 42601 Parser Error: syntax error at or near "show"

PRAGMA database_list
--> 20746 | memory | NULL

PRAGMA show_databases
--> memory

CALL pragma_table_info('t')
--> 0 | a | INTEGER | TRUE | NULL | TRUE
--> 1 | b | VARCHAR | TRUE | 'x' | FALSE
--> 2 | c | DECIMAL(5,2) | FALSE | NULL | FALSE

SELECT * FROM pragma_table_info('t')
--> 0 | a | INTEGER | TRUE | NULL | TRUE
--> 1 | b | VARCHAR | TRUE | 'x' | FALSE
--> 2 | c | DECIMAL(5,2) | FALSE | NULL | FALSE

SELECT name, type FROM pragma_table_info('v')
--> a | INTEGER
--> b | VARCHAR

SELECT constraint_index, constraint_type, constraint_text, expression, constraint_column_indexes, constraint_column_names, constraint_name, referenced_table, referenced_column_names FROM duckdb_constraints()
--> 0 | PRIMARY KEY | PRIMARY KEY(a) | NULL | {0} | {a} | t_a_pkey | NULL | {}
--> 1 | NOT NULL | NOT NULL | NULL | {1} | {b} | t_b_not_null | NULL | {}
--> 2 | NOT NULL | NOT NULL | NULL | {0} | {a} | t_a_not_null | NULL | {}

SELECT count(*) > 100 FROM duckdb_functions()
--> TRUE

SELECT count(*) > 30 FROM duckdb_types()
--> TRUE

SELECT schema_name, schema_owner FROM information_schema.schemata ORDER BY 1, 2
--> information_schema | duckdb
--> main | duckdb
--> main | duckdb
--> main | duckdb
--> pg_catalog | duckdb

SELECT * FROM information_schema.table_constraints
--> memory | main | t_a_pkey | memory | main | t | PRIMARY KEY | NO | NO | YES | YES
--> memory | main | t_b_not_null | memory | main | t | CHECK | NO | NO | YES | YES
--> memory | main | t_a_not_null | memory | main | t | CHECK | NO | NO | YES | YES

SELECT * FROM information_schema.key_column_usage
--> memory | main | t_a_pkey | memory | main | t | a | 1 | NULL

SELECT * FROM information_schema.referential_constraints
--> none

SELECT table_name, column_name FROM information_schema.constraint_column_usage
--> t | a

SELECT * FROM information_schema.constraint_table_usage
--> memory | main | t | memory | main | t_a_pkey | PRIMARY KEY

SELECT * FROM information_schema.check_constraints
--> memory | main | t_b_not_null | b IS NOT NULL
--> memory | main | t_a_not_null | a IS NOT NULL

SELECT * FROM information_schema.sequences
--> error 42P01 Catalog Error: Table with name sequences does not exist!

SELECT name, type, tbl_name, sql FROM sqlite_master ORDER BY 1
--> t | table | t | CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR DEFAULT('x') NOT NULL, c DECIMAL(5,2));
--> v | view | v | CREATE VIEW v AS SELECT a, b FROM t;

SELECT tablename FROM pg_tables
--> t

SELECT viewname FROM pg_views WHERE schemaname = 'main'
--> v
--> duckdb_columns
--> duckdb_constraints
--> duckdb_databases
--> duckdb_indexes
--> duckdb_logs
--> duckdb_schemas
--> duckdb_tables
--> duckdb_types
--> duckdb_views
--> pragma_database_list
--> sqlite_master
--> sqlite_schema
--> sqlite_temp_master
--> sqlite_temp_schema

SELECT nspname FROM pg_namespace ORDER BY 1
--> main

SELECT typname FROM pg_type WHERE typname = 'integer'
--> none

## Triggers and changed tables in it
SET TimeZone = 'UTC'

CREATE TABLE a(x INT, y INT, PRIMARY KEY(x))

CREATE TABLE b(x INT CHECK (x > 1) UNIQUE, y INT NOT NULL CHECK (y > x), CONSTRAINT zz UNIQUE (y), CHECK (x < 100), CONSTRAINT nm CHECK (y < 7), UNIQUE (x, y))

CREATE TABLE c(x INT PRIMARY KEY UNIQUE, r INT REFERENCES a, s INT, q INT REFERENCES a(x), FOREIGN KEY (s) REFERENCES a)

CREATE TABLE d(x INT, x2 INT, PRIMARY KEY(x, x2))

CREATE TABLE e(p INT, q INT, FOREIGN KEY (p, q) REFERENCES d(x, x2))

CREATE TABLE "Wei rd"("a b" INT DEFAULT 1 + 2, "select" VARCHAR DEFAULT 'it''s', Upper INT DEFAULT NULL, ts TIMESTAMP DEFAULT current_timestamp, ts2 TIMESTAMP DEFAULT now(), nn INT DEFAULT -5, lst INT[] DEFAULT [1,2], bb BOOLEAN DEFAULT true, da DATE DEFAULT DATE '2020-01-01')

SELECT sql FROM duckdb_tables() ORDER BY table_name
--> CREATE TABLE "Wei rd"("a b" INTEGER DEFAULT((1 + 2)), "select" VARCHAR DEFAULT('it''s'), Upper INTEGER DEFAULT(NULL), ts TIMESTAMP DEFAULT(current_timestamp), ts2 TIMESTAMP DEFAULT(now()), nn INTEGER DEFAULT(-5), lst INTEGER[] DEFAULT(list_value(1, 2)), bb BOOLEAN DEFAULT(true), da DATE DEFAULT(CAST('2020-01-01' AS DATE)));
--> CREATE TABLE a(x INTEGER, y INTEGER, PRIMARY KEY(x));
--> CREATE TABLE b(x INTEGER UNIQUE, y INTEGER NOT NULL, CHECK((x > 1)), CHECK((y > x)), UNIQUE(y), CHECK((x < 100)), CHECK((y < 7)), UNIQUE(x, y));
--> CREATE TABLE c(x INTEGER PRIMARY KEY UNIQUE, r INTEGER, s INTEGER, q INTEGER, FOREIGN KEY (r) REFERENCES a(x), FOREIGN KEY (q) REFERENCES a(x), FOREIGN KEY (s) REFERENCES a(x));
--> CREATE TABLE d(x INTEGER, x2 INTEGER, PRIMARY KEY(x, x2));
--> CREATE TABLE e(p INTEGER, q INTEGER, FOREIGN KEY (p, q) REFERENCES d(x, x2));

SELECT table_name, constraint_index, constraint_type, constraint_text, expression, constraint_column_indexes, constraint_column_names, constraint_name, referenced_table, referenced_column_names FROM duckdb_constraints() ORDER BY table_name, constraint_index
--> a | 0 | PRIMARY KEY | PRIMARY KEY(x) | NULL | {0} | {x} | a_x_pkey | NULL | {}
--> a | 1 | NOT NULL | NOT NULL | NULL | {0} | {x} | a_x_not_null | NULL | {}
--> b | 2 | CHECK | CHECK((x > 1)) | (x > 1) | {0} | {x} | b_x_check | NULL | {}
--> b | 3 | UNIQUE | UNIQUE(x) | NULL | {0} | {x} | b_x_key | NULL | {}
--> b | 4 | CHECK | CHECK((y > x)) | (y > x) | {1,0} | {y,x} | b_y_x_check | NULL | {}
--> b | 5 | NOT NULL | NOT NULL | NULL | {1} | {y} | b_y_not_null | NULL | {}
--> b | 6 | UNIQUE | UNIQUE(y) | NULL | {1} | {y} | b_y_key | NULL | {}
--> b | 7 | CHECK | CHECK((x < 100)) | (x < 100) | {0} | {x} | b_x_check | NULL | {}
--> b | 8 | CHECK | CHECK((y < 7)) | (y < 7) | {1} | {y} | b_y_check | NULL | {}
--> b | 9 | UNIQUE | UNIQUE(x, y) | NULL | {0,1} | {x,y} | b_x_y_key | NULL | {}
--> c | 10 | PRIMARY KEY | PRIMARY KEY(x) | NULL | {0} | {x} | c_x_pkey | NULL | {}
--> c | 11 | UNIQUE | UNIQUE(x) | NULL | {0} | {x} | c_x_key | NULL | {}
--> c | 12 | FOREIGN KEY | FOREIGN KEY (r) REFERENCES a(x) | NULL | {1} | {r} | c_r_x_fkey | a | {x}
--> c | 13 | FOREIGN KEY | FOREIGN KEY (q) REFERENCES a(x) | NULL | {3} | {q} | c_q_x_fkey | a | {x}
--> c | 14 | FOREIGN KEY | FOREIGN KEY (s) REFERENCES a(x) | NULL | {2} | {s} | c_s_x_fkey | a | {x}
--> c | 15 | NOT NULL | NOT NULL | NULL | {0} | {x} | c_x_not_null | NULL | {}
--> d | 16 | PRIMARY KEY | PRIMARY KEY(x, x2) | NULL | {0,1} | {x,x2} | d_x_x2_pkey | NULL | {}
--> d | 17 | NOT NULL | NOT NULL | NULL | {0} | {x} | d_x_not_null | NULL | {}
--> d | 18 | NOT NULL | NOT NULL | NULL | {1} | {x2} | d_x2_not_null | NULL | {}
--> e | 19 | FOREIGN KEY | FOREIGN KEY (p, q) REFERENCES d(x, x2) | NULL | {0,1} | {p,q} | e_p_q_x_x2_fkey | d | {x,x2}

SELECT column_name, column_default FROM duckdb_columns() WHERE table_name = 'Wei rd'
--> a b | (1 + 2)
--> select | 'it''s'
--> Upper | NULL
--> ts | current_timestamp
--> ts2 | now()
--> nn | -5
--> lst | list_value(1, 2)
--> bb | true
--> da | CAST('2020-01-01' AS DATE)

INSERT INTO "Wei rd"("a b") VALUES (1)
--> count 1

CREATE SCHEMA s1

CREATE TABLE s1.t(a INT)

CREATE VIEW s1.v AS SELECT * FROM s1.t

CREATE INDEX ii ON s1.t(a)

CREATE TYPE s1.ty AS ENUM('a')

CREATE SEQUENCE s1.sq

SELECT sql FROM duckdb_tables() WHERE schema_name = 's1'
--> CREATE TABLE s1.t(a INTEGER);

SELECT sql FROM duckdb_views() WHERE schema_name = 's1'
--> CREATE VIEW s1.v AS SELECT * FROM s1.t;

SELECT schema_name, sql FROM duckdb_indexes()
--> s1 | CREATE INDEX ii ON s1.t(a);

SELECT sql FROM duckdb_sequences()
--> CREATE SEQUENCE sq INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 1 NO CYCLE;

CREATE TABLE tgt(a INT, b INT)

CREATE TABLE logt(a INT)

CREATE TRIGGER tr AFTER INSERT ON tgt FOR EACH ROW INSERT INTO logt VALUES (NEW.a)

CREATE TRIGGER tr2 AFTER INSERT ON tgt INSERT INTO logt VALUES (1)
--> error 0A000 Not implemented Error: Mixing FOR EACH STATEMENT and FOR EACH ROW triggers on the same table is not yet supported

CREATE TRIGGER tr3 AFTER INSERT ON tgt REFERENCING NEW TABLE AS n FOR EACH STATEMENT INSERT INTO logt SELECT a FROM n
--> error 0A000 Not implemented Error: Mixing FOR EACH STATEMENT and FOR EACH ROW triggers on the same table is not yet supported

CREATE TRIGGER tr4 BEFORE INSERT ON tgt FOR EACH ROW INSERT INTO logt VALUES (NEW.a)
--> error 0A000 Not implemented Error: BEFORE FOR EACH ROW triggers are not yet supported

CREATE TRIGGER tr5 AFTER DELETE ON tgt REFERENCING OLD TABLE AS o FOR EACH STATEMENT INSERT INTO logt SELECT -a FROM o

CREATE TRIGGER tr6 AFTER UPDATE ON tgt REFERENCING OLD TABLE AS o NEW TABLE AS n FOR EACH STATEMENT INSERT INTO logt SELECT 100 + a FROM n

CREATE TRIGGER tr7 AFTER UPDATE OF b ON tgt FOR EACH ROW INSERT INTO logt VALUES (OLD.b)
--> error 0A000 Not implemented Error: UPDATE FOR EACH ROW triggers are not yet supported

INSERT INTO tgt VALUES (1, 2), (3, 4)
--> count 2

UPDATE tgt SET b = 9
--> count 2

DELETE FROM tgt WHERE a = 1
--> count 1

SELECT * FROM logt ORDER BY a
--> -1
--> 1
--> 3
--> 101
--> 103

DROP TRIGGER tr ON tgt

DROP TRIGGER tr2
--> error 42601 Parser Error: syntax error at or near "tr2"

DROP TRIGGER IF EXISTS nope ON tgt

DROP TABLE tgt

DROP TABLE a
--> error 2BP01 Catalog Error: Could not drop the table because this table is main key table of the table "c"

ALTER TABLE a DROP COLUMN x
--> error 2BP01 Catalog Error: Cannot drop column "x" because it is referenced in primary key constraint PRIMARY KEY(x)

ALTER TABLE a ALTER x TYPE BIGINT
--> error 2BP01 Binder Error: Cannot change the type of a column that has a UNIQUE or PRIMARY KEY constraint specified

ALTER TABLE c ALTER r TYPE BIGINT
--> error 2BP01 Binder Error: Cannot change the type of a column that has a FOREIGN KEY constraint specified

ALTER TABLE c DROP COLUMN r
--> error 2BP01 Catalog Error: Cannot drop column "r" because there is a FOREIGN KEY constraint that depends on it

ALTER TABLE b DROP COLUMN x
--> error 2BP01 Catalog Error: Cannot drop column "x" because there is a UNIQUE constraint that depends on it

ALTER TABLE b RENAME COLUMN x TO xx

SELECT sql FROM duckdb_tables() WHERE table_name IN ('a', 'b', 'c') ORDER BY table_name
--> CREATE TABLE a(x INTEGER, y INTEGER, PRIMARY KEY(x));
--> CREATE TABLE b(xx INTEGER UNIQUE, y INTEGER NOT NULL, CHECK((xx > 1)), CHECK((y > xx)), UNIQUE(y), CHECK((xx < 100)), CHECK((y < 7)), UNIQUE(xx, y));
--> CREATE TABLE c(x INTEGER PRIMARY KEY UNIQUE, r INTEGER, s INTEGER, q INTEGER, FOREIGN KEY (r) REFERENCES a(x), FOREIGN KEY (q) REFERENCES a(x), FOREIGN KEY (s) REFERENCES a(x));

ALTER TABLE b ADD COLUMN z INT CHECK (z > 1)
--> error 0A000 Parser Error: Adding columns with CHECK constraints is not supported yet

ALTER TABLE b ADD COLUMN z INT UNIQUE

ALTER TABLE b ADD COLUMN z INT, ADD COLUMN z2 INT
--> error 42601 Parser Error: Only one ALTER command per statement is supported

ALTER TABLE b ADD COLUMN g INT GENERATED ALWAYS AS (y + 1)
--> error 0A000 Parser Error: Adding generated columns after table creation is not supported yet

ALTER TABLE b ALTER y TYPE VARCHAR USING 'x' || y
--> error 2BP01 Binder Error: Cannot change the type of a column that has a CHECK constraint specified

ALTER TABLE b ALTER y TYPE DATE
--> error 2BP01 Binder Error: Cannot change the type of a column that has a CHECK constraint specified

ALTER TABLE b SET SCHEMA s1
--> error 42601 Parser Error: syntax error at or near "SCHEMA"

ALTER TABLE b RENAME COLUMN nope TO n2
--> error 42703 Binder Error: Table "b" does not have a column with name "nope"

ALTER TABLE b RENAME COLUMN y TO x2

ALTER TABLE b ALTER nope SET DEFAULT 3
--> error 42703 Binder Error: Table "b" does not have a column with name "nope"

CREATE TABLE gg(a INT, b INT AS (a + 1), c INT AS (b + 1))

ALTER TABLE gg DROP COLUMN a
--> error 2BP01 Catalog Error: Cannot drop column: column is a dependency of 1 or more generated column(s)

ALTER TABLE gg DROP COLUMN b
--> error 2BP01 Catalog Error: Cannot drop column: column is a dependency of 1 or more generated column(s)

ALTER TABLE gg RENAME a TO a2

SELECT sql FROM duckdb_tables() WHERE table_name = 'gg'
--> CREATE TABLE gg(a2 INTEGER, b INTEGER GENERATED ALWAYS AS((a2 + 1)), c INTEGER GENERATED ALWAYS AS((b + 1)));

ALTER TABLE gg ALTER b TYPE BIGINT
--> error 0A000 Binder Error: Using generated columns in alter statement not supported

CREATE TABLE bad(a INT AS (b), b INT AS (a))
--> error 42P17 Invalid Input Error: Circular dependency encountered when resolving generated column expressions

CREATE TABLE bad(a INT AS (nope), b INT)
--> error 42703 Binder Error: Column "nope" referenced by generated column does not exist

CREATE TABLE bad(a INT DEFAULT b, b INT)
--> error 42703 Binder Error: DEFAULT value cannot contain column names

CREATE TABLE bad(a INT, CHECK (nope > 1))
--> error 42703 Binder Error: Table does not contain column "nope" referenced in check constraint!

CREATE TABLE bad(a INT, PRIMARY KEY (nope))
--> error 42703 Catalog Error: table "bad" does not have a column named "nope"

CREATE TABLE bad(a INT PRIMARY KEY, b INT PRIMARY KEY)
--> error 42P16 Parser Error: table "bad" has more than one primary key

CREATE TABLE bad()
--> error 42601 Parser Error: Table must have at least one column!

CREATE TABLE bad(a NOSUCH)
--> error 42704 Catalog Error: Type with name NOSUCH does not exist!

CREATE TABLE bad(a INT, b INT, PRIMARY KEY(a), FOREIGN KEY (b) REFERENCES bad(a))

SELECT sql FROM duckdb_tables() WHERE table_name = 'bad'
--> CREATE TABLE bad(a INTEGER, b INTEGER, PRIMARY KEY(a), FOREIGN KEY (b) REFERENCES bad(a));

CREATE TABLE nosch.t(a INT)
--> error 3F000 Catalog Error: Schema with name nosch does not exist!

CREATE TABLE lk(LIKE a)
--> error 42601 Parser Error: syntax error at or near "LIKE"

CREATE VIEW dup AS SELECT 1 AS a, 2 AS a

SELECT * FROM dup
--> 1 | 2

CREATE VIEW vp(a, b) AS SELECT 1
--> error 42601 Binder Error: More VIEW aliases than columns in query result

CREATE VIEW vp(a) AS SELECT 1, 2

SELECT * FROM vp
--> 1 | 2

SELECT sql FROM duckdb_views() WHERE view_name IN ('vp', 'dup')
--> CREATE VIEW dup AS SELECT 1 AS a, 2 AS a;
--> CREATE VIEW vp (a) AS SELECT 1, 2;

CREATE RECURSIVE VIEW rv(n) AS SELECT 1 UNION ALL SELECT n + 1 FROM rv WHERE n < 3

SELECT * FROM rv
--> 1
--> 2
--> 3

CREATE TABLE pl AS SELECT NULL AS n, 1 AS x

SELECT sql FROM duckdb_tables() WHERE table_name = 'pl'
--> CREATE TABLE pl(n "NULL", x INTEGER);

CREATE TABLE np AS SELECT 1, 2+3

SELECT sql FROM duckdb_tables() WHERE table_name = 'np'
--> CREATE TABLE np("1" INTEGER, "(2 + 3)" INTEGER);

## Functions and types in it
SET TimeZone = 'UTC'

CREATE TABLE t(a INTEGER PRIMARY KEY, b VARCHAR DEFAULT 'x' NOT NULL, c DECIMAL(5,2))

CREATE VIEW v AS SELECT a, b FROM t

CREATE SEQUENCE sq

CREATE TYPE ty AS ENUM ('a')

CREATE INDEX ix ON t(b)

CREATE MACRO mm(x) AS x

DESCRIBE SELECT * FROM duckdb_tables()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> table_oid | BIGINT | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> temporary | BOOLEAN | YES | NULL | NULL | NULL
--> has_primary_key | BOOLEAN | YES | NULL | NULL | NULL
--> estimated_size | BIGINT | YES | NULL | NULL | NULL
--> column_count | BIGINT | YES | NULL | NULL | NULL
--> index_count | BIGINT | YES | NULL | NULL | NULL
--> check_constraint_count | BIGINT | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_views()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> view_name | VARCHAR | YES | NULL | NULL | NULL
--> view_oid | BIGINT | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> temporary | BOOLEAN | YES | NULL | NULL | NULL
--> column_count | BIGINT | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL
--> is_bound | BOOLEAN | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_columns()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> table_oid | BIGINT | YES | NULL | NULL | NULL
--> column_name | VARCHAR | YES | NULL | NULL | NULL
--> column_index | INTEGER | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> column_default | VARCHAR | YES | NULL | NULL | NULL
--> is_nullable | BOOLEAN | YES | NULL | NULL | NULL
--> data_type | VARCHAR | YES | NULL | NULL | NULL
--> data_type_id | BIGINT | YES | NULL | NULL | NULL
--> character_maximum_length | INTEGER | YES | NULL | NULL | NULL
--> numeric_precision | INTEGER | YES | NULL | NULL | NULL
--> numeric_precision_radix | INTEGER | YES | NULL | NULL | NULL
--> numeric_scale | INTEGER | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> is_generated | BOOLEAN | YES | NULL | NULL | NULL
--> generation_expression | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_indexes()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> index_name | VARCHAR | YES | NULL | NULL | NULL
--> index_oid | BIGINT | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> table_oid | BIGINT | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> is_unique | BOOLEAN | YES | NULL | NULL | NULL
--> is_primary | BOOLEAN | YES | NULL | NULL | NULL
--> expressions | VARCHAR | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_constraints()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> table_oid | BIGINT | YES | NULL | NULL | NULL
--> constraint_index | BIGINT | YES | NULL | NULL | NULL
--> constraint_type | VARCHAR | YES | NULL | NULL | NULL
--> constraint_text | VARCHAR | YES | NULL | NULL | NULL
--> expression | VARCHAR | YES | NULL | NULL | NULL
--> constraint_column_indexes | BIGINT[] | YES | NULL | NULL | NULL
--> constraint_column_names | VARCHAR[] | YES | NULL | NULL | NULL
--> constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> referenced_table | VARCHAR | YES | NULL | NULL | NULL
--> referenced_column_names | VARCHAR[] | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_schemas()
--> oid | BIGINT | YES | NULL | NULL | NULL
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL
--> parent_schema | VARCHAR | YES | NULL | NULL | NULL
--> parent_schema_oid | BIGINT | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_databases()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> path | VARCHAR | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> type | VARCHAR | YES | NULL | NULL | NULL
--> readonly | BOOLEAN | YES | NULL | NULL | NULL
--> encrypted | BOOLEAN | YES | NULL | NULL | NULL
--> cipher | VARCHAR | YES | NULL | NULL | NULL
--> options | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_sequences()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> sequence_name | VARCHAR | YES | NULL | NULL | NULL
--> sequence_oid | BIGINT | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> temporary | BOOLEAN | YES | NULL | NULL | NULL
--> start_value | BIGINT | YES | NULL | NULL | NULL
--> min_value | BIGINT | YES | NULL | NULL | NULL
--> max_value | BIGINT | YES | NULL | NULL | NULL
--> increment_by | BIGINT | YES | NULL | NULL | NULL
--> cycle | BOOLEAN | YES | NULL | NULL | NULL
--> last_value | BIGINT | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_types()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> type_oid | BIGINT | YES | NULL | NULL | NULL
--> type_name | VARCHAR | YES | NULL | NULL | NULL
--> type_size | BIGINT | YES | NULL | NULL | NULL
--> logical_type | VARCHAR | YES | NULL | NULL | NULL
--> type_category | VARCHAR | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> extension_name | VARCHAR | YES | NULL | NULL | NULL
--> labels | VARCHAR[] | YES | NULL | NULL | NULL
--> parameters | VARCHAR[] | YES | NULL | NULL | NULL
--> parameter_types | VARCHAR[] | YES | NULL | NULL | NULL
--> varargs | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_functions()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | VARCHAR | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> function_name | VARCHAR | YES | NULL | NULL | NULL
--> alias_of | VARCHAR | YES | NULL | NULL | NULL
--> function_type | VARCHAR | YES | NULL | NULL | NULL
--> description | VARCHAR | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> return_type | VARCHAR | YES | NULL | NULL | NULL
--> parameters | VARCHAR[] | YES | NULL | NULL | NULL
--> parameter_types | VARCHAR[] | YES | NULL | NULL | NULL
--> varargs | VARCHAR | YES | NULL | NULL | NULL
--> macro_definition | VARCHAR | YES | NULL | NULL | NULL
--> has_side_effects | BOOLEAN | YES | NULL | NULL | NULL
--> internal | BOOLEAN | YES | NULL | NULL | NULL
--> extension_name | VARCHAR | YES | NULL | NULL | NULL
--> function_oid | BIGINT | YES | NULL | NULL | NULL
--> examples | VARCHAR[] | YES | NULL | NULL | NULL
--> stability | VARCHAR | YES | NULL | NULL | NULL
--> categories | VARCHAR[] | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_extensions()
--> extension_name | VARCHAR | YES | NULL | NULL | NULL
--> loaded | BOOLEAN | YES | NULL | NULL | NULL
--> installed | BOOLEAN | YES | NULL | NULL | NULL
--> install_path | VARCHAR | YES | NULL | NULL | NULL
--> description | VARCHAR | YES | NULL | NULL | NULL
--> aliases | VARCHAR[] | YES | NULL | NULL | NULL
--> extension_version | VARCHAR | YES | NULL | NULL | NULL
--> install_mode | VARCHAR | YES | NULL | NULL | NULL
--> installed_from | VARCHAR | YES | NULL | NULL | NULL
--> signature_key_fingerprint | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_keywords()
--> keyword_name | VARCHAR | YES | NULL | NULL | NULL
--> keyword_category | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_dependencies()
--> classid | BIGINT | YES | NULL | NULL | NULL
--> objid | BIGINT | YES | NULL | NULL | NULL
--> objsubid | INTEGER | YES | NULL | NULL | NULL
--> refclassid | BIGINT | YES | NULL | NULL | NULL
--> refobjid | BIGINT | YES | NULL | NULL | NULL
--> refobjsubid | INTEGER | YES | NULL | NULL | NULL
--> deptype | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_variables()
--> name | VARCHAR | YES | NULL | NULL | NULL
--> value | VARCHAR | YES | NULL | NULL | NULL
--> type | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM duckdb_triggers()
--> database_name | VARCHAR | YES | NULL | NULL | NULL
--> database_oid | BIGINT | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_oid | BIGINT | YES | NULL | NULL | NULL
--> trigger_name | VARCHAR | YES | NULL | NULL | NULL
--> trigger_oid | BIGINT | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> action_timing | VARCHAR | YES | NULL | NULL | NULL
--> event_manipulation | VARCHAR | YES | NULL | NULL | NULL
--> columns | VARCHAR[] | YES | NULL | NULL | NULL
--> for_each | VARCHAR | YES | NULL | NULL | NULL
--> comment | VARCHAR | YES | NULL | NULL | NULL
--> tags | MAP(VARCHAR, VARCHAR) | YES | NULL | NULL | NULL
--> temporary | BOOLEAN | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.tables
--> table_catalog | VARCHAR | YES | NULL | NULL | NULL
--> table_schema | VARCHAR | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> table_type | VARCHAR | YES | NULL | NULL | NULL
--> self_referencing_column_name | VARCHAR | YES | NULL | NULL | NULL
--> reference_generation | VARCHAR | YES | NULL | NULL | NULL
--> user_defined_type_catalog | VARCHAR | YES | NULL | NULL | NULL
--> user_defined_type_schema | VARCHAR | YES | NULL | NULL | NULL
--> user_defined_type_name | VARCHAR | YES | NULL | NULL | NULL
--> is_insertable_into | VARCHAR | YES | NULL | NULL | NULL
--> is_typed | VARCHAR | YES | NULL | NULL | NULL
--> commit_action | VARCHAR | YES | NULL | NULL | NULL
--> TABLE_COMMENT | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.columns
--> table_catalog | VARCHAR | YES | NULL | NULL | NULL
--> table_schema | VARCHAR | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> column_name | VARCHAR | YES | NULL | NULL | NULL
--> ordinal_position | INTEGER | YES | NULL | NULL | NULL
--> column_default | VARCHAR | YES | NULL | NULL | NULL
--> is_nullable | VARCHAR | YES | NULL | NULL | NULL
--> data_type | VARCHAR | YES | NULL | NULL | NULL
--> character_maximum_length | INTEGER | YES | NULL | NULL | NULL
--> character_octet_length | INTEGER | YES | NULL | NULL | NULL
--> numeric_precision | INTEGER | YES | NULL | NULL | NULL
--> numeric_precision_radix | INTEGER | YES | NULL | NULL | NULL
--> numeric_scale | INTEGER | YES | NULL | NULL | NULL
--> datetime_precision | INTEGER | YES | NULL | NULL | NULL
--> interval_type | VARCHAR | YES | NULL | NULL | NULL
--> interval_precision | INTEGER | YES | NULL | NULL | NULL
--> character_set_catalog | VARCHAR | YES | NULL | NULL | NULL
--> character_set_schema | VARCHAR | YES | NULL | NULL | NULL
--> character_set_name | VARCHAR | YES | NULL | NULL | NULL
--> collation_catalog | VARCHAR | YES | NULL | NULL | NULL
--> collation_schema | VARCHAR | YES | NULL | NULL | NULL
--> collation_name | VARCHAR | YES | NULL | NULL | NULL
--> domain_catalog | VARCHAR | YES | NULL | NULL | NULL
--> domain_schema | VARCHAR | YES | NULL | NULL | NULL
--> domain_name | VARCHAR | YES | NULL | NULL | NULL
--> udt_catalog | VARCHAR | YES | NULL | NULL | NULL
--> udt_schema | VARCHAR | YES | NULL | NULL | NULL
--> udt_name | VARCHAR | YES | NULL | NULL | NULL
--> scope_catalog | VARCHAR | YES | NULL | NULL | NULL
--> scope_schema | VARCHAR | YES | NULL | NULL | NULL
--> scope_name | VARCHAR | YES | NULL | NULL | NULL
--> maximum_cardinality | BIGINT | YES | NULL | NULL | NULL
--> dtd_identifier | VARCHAR | YES | NULL | NULL | NULL
--> is_self_referencing | BOOLEAN | YES | NULL | NULL | NULL
--> is_identity | BOOLEAN | YES | NULL | NULL | NULL
--> identity_generation | VARCHAR | YES | NULL | NULL | NULL
--> identity_start | VARCHAR | YES | NULL | NULL | NULL
--> identity_increment | VARCHAR | YES | NULL | NULL | NULL
--> identity_maximum | VARCHAR | YES | NULL | NULL | NULL
--> identity_minimum | VARCHAR | YES | NULL | NULL | NULL
--> identity_cycle | BOOLEAN | YES | NULL | NULL | NULL
--> is_generated | VARCHAR | YES | NULL | NULL | NULL
--> generation_expression | VARCHAR | YES | NULL | NULL | NULL
--> is_updatable | BOOLEAN | YES | NULL | NULL | NULL
--> COLUMN_COMMENT | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.schemata
--> catalog_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_name | VARCHAR | YES | NULL | NULL | NULL
--> schema_owner | VARCHAR | YES | NULL | NULL | NULL
--> default_character_set_catalog | VARCHAR | YES | NULL | NULL | NULL
--> default_character_set_schema | VARCHAR | YES | NULL | NULL | NULL
--> default_character_set_name | VARCHAR | YES | NULL | NULL | NULL
--> sql_path | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.views
--> table_catalog | VARCHAR | YES | NULL | NULL | NULL
--> table_schema | VARCHAR | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> view_definition | VARCHAR | YES | NULL | NULL | NULL
--> check_option | VARCHAR | YES | NULL | NULL | NULL
--> is_updatable | VARCHAR | YES | NULL | NULL | NULL
--> is_insertable_into | VARCHAR | YES | NULL | NULL | NULL
--> is_trigger_updatable | VARCHAR | YES | NULL | NULL | NULL
--> is_trigger_deletable | VARCHAR | YES | NULL | NULL | NULL
--> is_trigger_insertable_into | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.table_constraints
--> constraint_catalog | VARCHAR | YES | NULL | NULL | NULL
--> constraint_schema | VARCHAR | YES | NULL | NULL | NULL
--> constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> table_catalog | VARCHAR | YES | NULL | NULL | NULL
--> table_schema | VARCHAR | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> constraint_type | VARCHAR | YES | NULL | NULL | NULL
--> is_deferrable | VARCHAR | YES | NULL | NULL | NULL
--> initially_deferred | VARCHAR | YES | NULL | NULL | NULL
--> enforced | VARCHAR | YES | NULL | NULL | NULL
--> nulls_distinct | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.key_column_usage
--> constraint_catalog | VARCHAR | YES | NULL | NULL | NULL
--> constraint_schema | VARCHAR | YES | NULL | NULL | NULL
--> constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> table_catalog | VARCHAR | YES | NULL | NULL | NULL
--> table_schema | VARCHAR | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> column_name | VARCHAR | YES | NULL | NULL | NULL
--> ordinal_position | BIGINT | YES | NULL | NULL | NULL
--> position_in_unique_constraint | BIGINT | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.referential_constraints
--> constraint_catalog | VARCHAR | YES | NULL | NULL | NULL
--> constraint_schema | VARCHAR | YES | NULL | NULL | NULL
--> constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> unique_constraint_catalog | VARCHAR | YES | NULL | NULL | NULL
--> unique_constraint_schema | VARCHAR | YES | NULL | NULL | NULL
--> unique_constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> match_option | VARCHAR | YES | NULL | NULL | NULL
--> update_rule | VARCHAR | YES | NULL | NULL | NULL
--> delete_rule | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.constraint_column_usage
--> table_catalog | VARCHAR | YES | NULL | NULL | NULL
--> table_schema | VARCHAR | YES | NULL | NULL | NULL
--> table_name | VARCHAR | YES | NULL | NULL | NULL
--> column_name | VARCHAR | YES | NULL | NULL | NULL
--> constraint_catalog | VARCHAR | YES | NULL | NULL | NULL
--> constraint_schema | VARCHAR | YES | NULL | NULL | NULL
--> constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> constraint_type | VARCHAR | YES | NULL | NULL | NULL
--> constraint_text | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.check_constraints
--> constraint_catalog | VARCHAR | YES | NULL | NULL | NULL
--> constraint_schema | VARCHAR | YES | NULL | NULL | NULL
--> constraint_name | VARCHAR | YES | NULL | NULL | NULL
--> check_clause | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM information_schema.character_sets
--> character_set_catalog | VARCHAR | YES | NULL | NULL | NULL
--> character_set_schema | VARCHAR | YES | NULL | NULL | NULL
--> character_set_name | VARCHAR | YES | NULL | NULL | NULL
--> character_repertoire | VARCHAR | YES | NULL | NULL | NULL
--> form_of_use | VARCHAR | YES | NULL | NULL | NULL
--> default_collate_catalog | VARCHAR | YES | NULL | NULL | NULL
--> default_collate_schema | VARCHAR | YES | NULL | NULL | NULL
--> default_collate_name | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_class
--> oid | BIGINT | YES | NULL | NULL | NULL
--> relname | VARCHAR | YES | NULL | NULL | NULL
--> relnamespace | BIGINT | YES | NULL | NULL | NULL
--> reltype | INTEGER | YES | NULL | NULL | NULL
--> reloftype | INTEGER | YES | NULL | NULL | NULL
--> relowner | INTEGER | YES | NULL | NULL | NULL
--> relam | INTEGER | YES | NULL | NULL | NULL
--> relfilenode | INTEGER | YES | NULL | NULL | NULL
--> reltablespace | INTEGER | YES | NULL | NULL | NULL
--> relpages | INTEGER | YES | NULL | NULL | NULL
--> reltuples | FLOAT | YES | NULL | NULL | NULL
--> relallvisible | INTEGER | YES | NULL | NULL | NULL
--> reltoastrelid | INTEGER | YES | NULL | NULL | NULL
--> reltoastidxid | INTEGER | YES | NULL | NULL | NULL
--> relhasindex | BOOLEAN | YES | NULL | NULL | NULL
--> relisshared | BOOLEAN | YES | NULL | NULL | NULL
--> relpersistence | VARCHAR | YES | NULL | NULL | NULL
--> relkind | VARCHAR | YES | NULL | NULL | NULL
--> relnatts | BIGINT | YES | NULL | NULL | NULL
--> relchecks | BIGINT | YES | NULL | NULL | NULL
--> relhasoids | BOOLEAN | YES | NULL | NULL | NULL
--> relhaspkey | BOOLEAN | YES | NULL | NULL | NULL
--> relhasrules | BOOLEAN | YES | NULL | NULL | NULL
--> relhastriggers | BOOLEAN | YES | NULL | NULL | NULL
--> relhassubclass | BOOLEAN | YES | NULL | NULL | NULL
--> relrowsecurity | BOOLEAN | YES | NULL | NULL | NULL
--> relispopulated | BOOLEAN | YES | NULL | NULL | NULL
--> relreplident | "NULL" | YES | NULL | NULL | NULL
--> relispartition | BOOLEAN | YES | NULL | NULL | NULL
--> relrewrite | INTEGER | YES | NULL | NULL | NULL
--> relfrozenxid | INTEGER | YES | NULL | NULL | NULL
--> relminmxid | "NULL" | YES | NULL | NULL | NULL
--> relacl | "NULL" | YES | NULL | NULL | NULL
--> reloptions | "NULL" | YES | NULL | NULL | NULL
--> relpartbound | "NULL" | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_attribute
--> attrelid | BIGINT | YES | NULL | NULL | NULL
--> attname | VARCHAR | YES | NULL | NULL | NULL
--> atttypid | BIGINT | YES | NULL | NULL | NULL
--> attstattarget | INTEGER | YES | NULL | NULL | NULL
--> attlen | "NULL" | YES | NULL | NULL | NULL
--> attnum | INTEGER | YES | NULL | NULL | NULL
--> attndims | INTEGER | YES | NULL | NULL | NULL
--> attcacheoff | INTEGER | YES | NULL | NULL | NULL
--> atttypmod | INTEGER | YES | NULL | NULL | NULL
--> attbyval | BOOLEAN | YES | NULL | NULL | NULL
--> attstorage | "NULL" | YES | NULL | NULL | NULL
--> attalign | "NULL" | YES | NULL | NULL | NULL
--> attnotnull | BOOLEAN | YES | NULL | NULL | NULL
--> atthasdef | BOOLEAN | YES | NULL | NULL | NULL
--> atthasmissing | BOOLEAN | YES | NULL | NULL | NULL
--> attidentity | VARCHAR | YES | NULL | NULL | NULL
--> attgenerated | VARCHAR | YES | NULL | NULL | NULL
--> attisdropped | BOOLEAN | YES | NULL | NULL | NULL
--> attislocal | BOOLEAN | YES | NULL | NULL | NULL
--> attinhcount | INTEGER | YES | NULL | NULL | NULL
--> attcollation | INTEGER | YES | NULL | NULL | NULL
--> attcompression | "NULL" | YES | NULL | NULL | NULL
--> attacl | "NULL" | YES | NULL | NULL | NULL
--> attoptions | "NULL" | YES | NULL | NULL | NULL
--> attfdwoptions | "NULL" | YES | NULL | NULL | NULL
--> attmissingval | "NULL" | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_namespace
--> oid | BIGINT | YES | NULL | NULL | NULL
--> nspname | VARCHAR | YES | NULL | NULL | NULL
--> nspowner | INTEGER | YES | NULL | NULL | NULL
--> nspacl | "NULL" | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_tables
--> schemaname | VARCHAR | YES | NULL | NULL | NULL
--> tablename | VARCHAR | YES | NULL | NULL | NULL
--> tableowner | VARCHAR | YES | NULL | NULL | NULL
--> tablespace | "NULL" | YES | NULL | NULL | NULL
--> hasindexes | BOOLEAN | YES | NULL | NULL | NULL
--> hasrules | BOOLEAN | YES | NULL | NULL | NULL
--> hastriggers | BOOLEAN | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_views
--> schemaname | VARCHAR | YES | NULL | NULL | NULL
--> viewname | VARCHAR | YES | NULL | NULL | NULL
--> viewowner | VARCHAR | YES | NULL | NULL | NULL
--> definition | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_type
--> oid | BIGINT | YES | NULL | NULL | NULL
--> typname | VARCHAR | YES | NULL | NULL | NULL
--> typnamespace | BIGINT | YES | NULL | NULL | NULL
--> typowner | INTEGER | YES | NULL | NULL | NULL
--> typlen | BIGINT | YES | NULL | NULL | NULL
--> typbyval | BOOLEAN | YES | NULL | NULL | NULL
--> typtype | VARCHAR | YES | NULL | NULL | NULL
--> typcategory | VARCHAR | YES | NULL | NULL | NULL
--> typispreferred | BOOLEAN | YES | NULL | NULL | NULL
--> typisdefined | BOOLEAN | YES | NULL | NULL | NULL
--> typdelim | "NULL" | YES | NULL | NULL | NULL
--> typrelid | "NULL" | YES | NULL | NULL | NULL
--> typsubscript | "NULL" | YES | NULL | NULL | NULL
--> typelem | "NULL" | YES | NULL | NULL | NULL
--> typarray | "NULL" | YES | NULL | NULL | NULL
--> typinput | "NULL" | YES | NULL | NULL | NULL
--> typoutput | "NULL" | YES | NULL | NULL | NULL
--> typreceive | "NULL" | YES | NULL | NULL | NULL
--> typsend | "NULL" | YES | NULL | NULL | NULL
--> typmodin | "NULL" | YES | NULL | NULL | NULL
--> typmodout | "NULL" | YES | NULL | NULL | NULL
--> typanalyze | "NULL" | YES | NULL | NULL | NULL
--> typalign | VARCHAR | YES | NULL | NULL | NULL
--> typstorage | VARCHAR | YES | NULL | NULL | NULL
--> typnotnull | "NULL" | YES | NULL | NULL | NULL
--> typbasetype | "NULL" | YES | NULL | NULL | NULL
--> typtypmod | "NULL" | YES | NULL | NULL | NULL
--> typndims | "NULL" | YES | NULL | NULL | NULL
--> typcollation | "NULL" | YES | NULL | NULL | NULL
--> typdefaultbin | "NULL" | YES | NULL | NULL | NULL
--> typdefault | "NULL" | YES | NULL | NULL | NULL
--> typacl | "NULL" | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_constraint
--> oid | BIGINT | YES | NULL | NULL | NULL
--> conname | VARCHAR | YES | NULL | NULL | NULL
--> connamespace | BIGINT | YES | NULL | NULL | NULL
--> contype | VARCHAR | YES | NULL | NULL | NULL
--> condeferrable | BOOLEAN | YES | NULL | NULL | NULL
--> condeferred | BOOLEAN | YES | NULL | NULL | NULL
--> convalidated | BOOLEAN | YES | NULL | NULL | NULL
--> conrelid | BIGINT | YES | NULL | NULL | NULL
--> contypid | INTEGER | YES | NULL | NULL | NULL
--> conindid | INTEGER | YES | NULL | NULL | NULL
--> conparentid | INTEGER | YES | NULL | NULL | NULL
--> confrelid | INTEGER | YES | NULL | NULL | NULL
--> confupdtype | "NULL" | YES | NULL | NULL | NULL
--> confdeltype | "NULL" | YES | NULL | NULL | NULL
--> confmatchtype | "NULL" | YES | NULL | NULL | NULL
--> conislocal | BOOLEAN | YES | NULL | NULL | NULL
--> coninhcount | INTEGER | YES | NULL | NULL | NULL
--> connoinherit | BOOLEAN | YES | NULL | NULL | NULL
--> conkey | BIGINT[] | YES | NULL | NULL | NULL
--> confkey | "NULL" | YES | NULL | NULL | NULL
--> conpfeqop | "NULL" | YES | NULL | NULL | NULL
--> conppeqop | "NULL" | YES | NULL | NULL | NULL
--> conffeqop | "NULL" | YES | NULL | NULL | NULL
--> conexclop | "NULL" | YES | NULL | NULL | NULL
--> conbin | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_index
--> indexrelid | BIGINT | YES | NULL | NULL | NULL
--> indrelid | BIGINT | YES | NULL | NULL | NULL
--> indnatts | INTEGER | YES | NULL | NULL | NULL
--> indnkeyatts | INTEGER | YES | NULL | NULL | NULL
--> indisunique | BOOLEAN | YES | NULL | NULL | NULL
--> indisprimary | BOOLEAN | YES | NULL | NULL | NULL
--> indisexclusion | BOOLEAN | YES | NULL | NULL | NULL
--> indimmediate | BOOLEAN | YES | NULL | NULL | NULL
--> indisclustered | BOOLEAN | YES | NULL | NULL | NULL
--> indisvalid | BOOLEAN | YES | NULL | NULL | NULL
--> indcheckxmin | BOOLEAN | YES | NULL | NULL | NULL
--> indisready | BOOLEAN | YES | NULL | NULL | NULL
--> indislive | BOOLEAN | YES | NULL | NULL | NULL
--> indisreplident | BOOLEAN | YES | NULL | NULL | NULL
--> indkey | INTEGER[] | YES | NULL | NULL | NULL
--> indcollation | BIGINT[] | YES | NULL | NULL | NULL
--> indclass | BIGINT[] | YES | NULL | NULL | NULL
--> indoption | INTEGER[] | YES | NULL | NULL | NULL
--> indexprs | VARCHAR | YES | NULL | NULL | NULL
--> indpred | "NULL" | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_indexes
--> schemaname | VARCHAR | YES | NULL | NULL | NULL
--> tablename | VARCHAR | YES | NULL | NULL | NULL
--> indexname | VARCHAR | YES | NULL | NULL | NULL
--> tablespace | "NULL" | YES | NULL | NULL | NULL
--> indexdef | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_database
--> oid | BIGINT | YES | NULL | NULL | NULL
--> datname | VARCHAR | YES | NULL | NULL | NULL
--> datallowconn | BOOLEAN | YES | NULL | NULL | NULL
--> datistemplate | BOOLEAN | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM pg_catalog.pg_sequences
--> schemaname | VARCHAR | YES | NULL | NULL | NULL
--> sequencename | VARCHAR | YES | NULL | NULL | NULL
--> sequenceowner | VARCHAR | YES | NULL | NULL | NULL
--> data_type | INTEGER | YES | NULL | NULL | NULL
--> start_value | BIGINT | YES | NULL | NULL | NULL
--> min_value | BIGINT | YES | NULL | NULL | NULL
--> max_value | BIGINT | YES | NULL | NULL | NULL
--> increment_by | BIGINT | YES | NULL | NULL | NULL
--> cycle | BOOLEAN | YES | NULL | NULL | NULL
--> cache_size | INTEGER | YES | NULL | NULL | NULL
--> last_value | BIGINT | YES | NULL | NULL | NULL

DESCRIBE SELECT * FROM sqlite_master
--> type | VARCHAR | YES | NULL | NULL | NULL
--> name | VARCHAR | YES | NULL | NULL | NULL
--> tbl_name | VARCHAR | YES | NULL | NULL | NULL
--> rootpage | INTEGER | YES | NULL | NULL | NULL
--> sql | VARCHAR | YES | NULL | NULL | NULL

SELECT * FROM information_schema.tables
--> memory | main | t | BASE TABLE | NULL | NULL | NULL | NULL | NULL | YES | NO | NULL | NULL
--> memory | main | v | VIEW | NULL | NULL | NULL | NULL | NULL | NO | NO | NULL | NULL

SELECT * FROM information_schema.columns WHERE table_name IN ('t', 'v')
--> memory | main | t | a | 1 | NULL | NO | INTEGER | NULL | NULL | 32 | 2 | 0 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | t | b | 2 | 'x' | NO | VARCHAR | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | t | c | 3 | NULL | YES | DECIMAL(5,2) | NULL | NULL | 5 | 10 | 2 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | v | a | 1 | NULL | YES | INTEGER | NULL | NULL | 32 | 2 | 0 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL
--> memory | main | v | b | 2 | NULL | YES | VARCHAR | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL

SELECT * FROM information_schema.schemata
--> memory | main | duckdb | NULL | NULL | NULL | NULL
--> system | information_schema | duckdb | NULL | NULL | NULL | NULL
--> system | main | duckdb | NULL | NULL | NULL | NULL
--> system | pg_catalog | duckdb | NULL | NULL | NULL | NULL
--> temp | main | duckdb | NULL | NULL | NULL | NULL

SELECT * FROM information_schema.views WHERE table_name = 'v'
--> memory | main | v | CREATE VIEW v AS SELECT a, b FROM t; | NONE | NO | NO | NO | NO | NO

SELECT * FROM pg_catalog.pg_indexes
--> main | t | ix | NULL | CREATE INDEX ix ON t(b);

SHOW ALL TABLES
--> memory | main | t | {a,b,c} | {INTEGER,VARCHAR,DECIMAL(5,2)} | FALSE
--> memory | main | v | {a,b} | {INTEGER,VARCHAR} | FALSE

## Names of constraints, SUMMARIZE and SHOW
SET TimeZone = 'UTC'

CREATE TABLE p(id INT, k2 INT, PRIMARY KEY(id, k2), UNIQUE (id))

CREATE TABLE ch(q INT, r INT REFERENCES p(id), s INT, FOREIGN KEY (q, s) REFERENCES p(id, k2), FOREIGN KEY (s, q) REFERENCES p)

SELECT constraint_index, constraint_type, constraint_text, expression, constraint_column_indexes, constraint_column_names, constraint_name, referenced_table, referenced_column_names FROM duckdb_constraints()
--> 0 | FOREIGN KEY | FOREIGN KEY (r) REFERENCES p(id) | NULL | {1} | {r} | ch_r_id_fkey | p | {id}
--> 1 | FOREIGN KEY | FOREIGN KEY (q, s) REFERENCES p(id, k2) | NULL | {0,2} | {q,s} | ch_q_s_id_k2_fkey | p | {id,k2}
--> 2 | FOREIGN KEY | FOREIGN KEY (s, q) REFERENCES p(id, k2) | NULL | {2,0} | {s,q} | ch_s_q_id_k2_fkey | p | {id,k2}
--> 3 | PRIMARY KEY | PRIMARY KEY(id, k2) | NULL | {0,1} | {id,k2} | p_id_k2_pkey | NULL | {}
--> 4 | UNIQUE | UNIQUE(id) | NULL | {0} | {id} | p_id_key | NULL | {}
--> 5 | NOT NULL | NOT NULL | NULL | {0} | {id} | p_id_not_null | NULL | {}
--> 6 | NOT NULL | NOT NULL | NULL | {1} | {k2} | p_k2_not_null | NULL | {}

SELECT table_name, index_count, check_constraint_count, estimated_size FROM duckdb_tables()
--> ch | 3 | 0 | 0
--> p | 2 | 0 | 0

SELECT * FROM information_schema.key_column_usage WHERE table_name = 'ch'
--> memory | main | ch_r_id_fkey | memory | main | ch | r | 1 | 1
--> memory | main | ch_q_s_id_k2_fkey | memory | main | ch | q | 1 | 1
--> memory | main | ch_q_s_id_k2_fkey | memory | main | ch | s | 2 | 2
--> memory | main | ch_s_q_id_k2_fkey | memory | main | ch | s | 1 | 1
--> memory | main | ch_s_q_id_k2_fkey | memory | main | ch | q | 2 | 2

DESCRIBE ch
--> q | INTEGER | YES | NULL | NULL | NULL
--> r | INTEGER | YES | NULL | NULL | NULL
--> s | INTEGER | YES | NULL | NULL | NULL

DESCRIBE p
--> id | INTEGER | NO | PRI | NULL | NULL
--> k2 | INTEGER | NO | PRI | NULL | NULL

CREATE INDEX e1 ON p(k2, (id + 1))

CREATE UNIQUE INDEX e2 ON p((k2 * 2), lower(k2::VARCHAR))

SELECT index_name, is_unique, expressions, sql FROM duckdb_indexes()
--> e1 | FALSE | [k2, '((id + 1))'] | CREATE INDEX e1 ON p(k2, ((id + 1)));
--> e2 | TRUE | ['((k2 * 2))', '(lower(CAST(k2 AS VARCHAR)))'] | CREATE UNIQUE INDEX e2 ON p(((k2 * 2)), (lower(CAST(k2 AS VARCHAR))));

CREATE SEQUENCE c2 MAXVALUE 2

SELECT nextval('c2'), nextval('c2')
--> 1 | 2

SELECT last_value, sql FROM duckdb_sequences()
--> 2 | CREATE SEQUENCE c2 INCREMENT BY 1 MINVALUE 1 MAXVALUE 2 START 3 NO CYCLE;

SELECT currval('c2')
--> 2

SELECT lastval()
--> error 42883 Catalog Error: Scalar Function with name lastval does not exist!

SELECT setval('c2', 1)
--> 1

SELECT nextval(x) FROM (VALUES ('c2'), (NULL)) v(x)
--> error 42601 Binder Error: The "sequence_name" argument in function "nextval" must be a constant expression

CREATE TYPE lst AS INTEGER[]

CREATE TYPE mp AS MAP(VARCHAR, INTEGER)

CREATE TYPE dc AS DECIMAL(5, 1)

CREATE TYPE en AS ENUM ('a', 'b')

CREATE TYPE ts AS TIMESTAMP

CREATE TYPE als AS en

CREATE TYPE ste AS STRUCT(a en, b INTEGER)

SELECT type_name, type_size, logical_type, type_category, labels FROM duckdb_types() WHERE NOT internal ORDER BY 1
--> als | 1 | ENUM | NULL | {a,b}
--> dc | 4 | DECIMAL | NUMERIC | NULL
--> en | 1 | ENUM | NULL | {a,b}
--> lst | 16 | LIST | COMPOSITE | NULL
--> mp | 16 | MAP | COMPOSITE | NULL
--> ste | 0 | STRUCT | COMPOSITE | NULL
--> ts | 8 | TIMESTAMP | DATETIME | NULL

SELECT typeof(NULL::en), typeof(NULL::ste), typeof(NULL::memory.main.dc), typeof(NULL::lst), typeof(NULL::main.mp)
--> ENUM('a', 'b') | STRUCT(a ENUM('a', 'b'), b INTEGER) | DECIMAL(5,1) | INTEGER[] | MAP(VARCHAR, INTEGER)

CREATE TABLE ty(a en, b ste, c lst, d en[])

SELECT sql FROM duckdb_tables() WHERE table_name = 'ty'
--> CREATE TABLE ty(a ENUM('a', 'b'), b STRUCT(a ENUM('a', 'b'), b INTEGER), c INTEGER[], d ENUM('a', 'b')[]);

SELECT column_name, data_type, data_type_id, numeric_precision, numeric_scale, numeric_precision_radix FROM duckdb_columns() WHERE table_name = 'ty'
--> a | ENUM('a', 'b') | 104 | NULL | NULL | NULL
--> b | STRUCT(a ENUM('a', 'b'), b INTEGER) | 100 | NULL | NULL | NULL
--> c | INTEGER[] | 101 | NULL | NULL | NULL
--> d | ENUM('a', 'b')[] | 101 | NULL | NULL | NULL

CREATE TABLE al(a BOOLEAN, b TINYINT, c SMALLINT, d INTEGER, e BIGINT, f HUGEINT, g UTINYINT, h USMALLINT, i UINTEGER, j UBIGINT, k UHUGEINT, l FLOAT, m DOUBLE, n DECIMAL(9,3), o VARCHAR, p BLOB, q DATE, r TIME, s TIMESTAMP, t TIMESTAMPTZ, u INTERVAL, v UUID, w BIT, x JSON, y TIMESTAMP_S, z TIMESTAMP_MS, aa TIMESTAMP_NS)

SELECT string_agg(data_type || ' ' || data_type_id || ' ' || coalesce(numeric_precision::VARCHAR, '-') || ' ' || coalesce(numeric_precision_radix::VARCHAR, '-') || ' ' || coalesce(numeric_scale::VARCHAR, '-'), '; ' ORDER BY column_index) FROM duckdb_columns() WHERE table_name = 'al'
--> BOOLEAN 10 - - -; TINYINT 11 8 2 0; SMALLINT 12 16 2 0; INTEGER 13 32 2 0; BIGINT 14 64 2 0; HUGEINT 50 128 2 0; UTINYINT 28 - - -; USMALLINT 29 - - -; UINTEGER 30 - - -; UBIGINT 31 - - -; UHUGEINT 49 - - -; FLOAT 22 24 2 0; DOUBLE 23 53 2 0; DECIMAL(9,3) 21 9 10 3; VARCHAR 25 - - -; BLOB 26 - - -; DATE 15 - - -; TIME 16 - - -; TIMESTAMP 19 - - -; TIMESTAMP WITH TIME ZONE 32 - - -; INTERVAL 27 - - -; UUID 54 - - -; BIT 36 - - -; JSON 25 - - -; TIMESTAMP_S 17 - - -; TIMESTAMP_MS 18 - - -; TIMESTAMP_NS 20 - - -

SELECT string_agg(atttypid::VARCHAR, ' ' ORDER BY attnum) FROM pg_attribute JOIN pg_class c ON c.oid = attrelid WHERE relname = 'al'
--> 16 16395 21 23 20 16434 16412 16413 16414 16415 16433 700 701 1700 1043 17 1082 1083 1114 1184 1186 2950 1560 1043 16401 16402 16404

SUMMARIZE al
--> a | BOOLEAN | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> b | TINYINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> c | SMALLINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> d | INTEGER | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> e | BIGINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> f | HUGEINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> g | UTINYINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> h | USMALLINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> i | UINTEGER | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> j | UBIGINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> k | UHUGEINT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> l | FLOAT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> m | DOUBLE | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> n | DECIMAL(9,3) | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> o | VARCHAR | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> p | BLOB | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> q | DATE | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> r | TIME | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> s | TIMESTAMP | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> t | TIMESTAMP WITH TIME ZONE | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> u | INTERVAL | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> v | UUID | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> w | BIT | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> x | JSON | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> y | TIMESTAMP_S | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> z | TIMESTAMP_MS | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL
--> aa | TIMESTAMP_NS | NULL | NULL | 0 | NULL | NULL | NULL | NULL | NULL | 0 | NULL

CREATE TABLE sm(a INT, b DATE, c BOOLEAN, d VARCHAR, e DOUBLE, f TIMESTAMP, g INT[])

INSERT INTO sm VALUES (1, '2020-01-01', true, 'x', 1.5, '2020-01-01 10:00', [1]), (2, '2020-01-03', false, 'y', 2.5, '2020-01-02 10:00', [2]), (3, NULL, NULL, NULL, NULL, NULL, NULL), (10, '2020-02-01', true, 'x', 9, '2021-01-02 10:00', [1])
--> count 4

PRAGMA table_info('nope')
--> error 42P01 Catalog Error: Table with name nope does not exist!

PRAGMA nope
--> error 42704 Catalog Error: Pragma Function with name nope does not exist!

DESCRIBE nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

SHOW nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

DESCRIBE INSERT INTO sm(a) VALUES (1)
--> error 42601 Parser Error: syntax error at or near "INTO"

SUMMARIZE nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

SELECT * FROM duckdb_nope()
--> error 42883 Catalog Error: Table Function with name duckdb_nope does not exist!

SELECT * FROM duckdb_databases()
--> memory | 20746 | NULL | NULL | {} | FALSE | duckdb | FALSE | FALSE | NULL | {}
--> system | 0 | NULL | NULL | {} | TRUE | duckdb | FALSE | FALSE | NULL | {}
--> temp | 22530 | NULL | NULL | {} | TRUE | duckdb | FALSE | FALSE | NULL | {}

SELECT * FROM duckdb_triggers()
--> none

SELECT table_schema, table_name FROM information_schema.tables WHERE table_name LIKE 'p%'
--> main | p

CREATE TEMP TABLE tt(a INT PRIMARY KEY)

CREATE TEMP SEQUENCE tts

CREATE TEMP VIEW ttv AS SELECT * FROM tt

SELECT database_name, schema_name, table_name, temporary, sql FROM duckdb_tables() WHERE temporary
--> temp | main | tt | TRUE | CREATE TEMP TABLE tt(a INTEGER PRIMARY KEY);

SELECT database_name, schema_name, sequence_name, temporary, sql FROM duckdb_sequences() WHERE temporary
--> temp | main | tts | TRUE | CREATE SEQUENCE tts INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 1 NO CYCLE;

SELECT database_name, schema_name, view_name, temporary, sql FROM duckdb_views() WHERE temporary AND NOT internal
--> temp | main | ttv | TRUE | CREATE TEMP VIEW ttv AS SELECT * FROM tt;

SHOW TABLES
--> al
--> ch
--> p
--> sm
--> tt
--> ttv
--> ty

CREATE SCHEMA other

CREATE TABLE other.zz(a INT)

SHOW TABLES
--> al
--> ch
--> p
--> sm
--> tt
--> ttv
--> ty

SHOW TABLES FROM other
--> zz

SHOW TABLES FROM nope
--> error 3F000 Catalog Error: SHOW TABLES FROM: No catalog + schema named "memory.nope" found.

SHOW SCHEMAS
--> memory | main | TRUE
--> memory | other | FALSE

SHOW ALL TABLES
--> memory | main | al | {a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q,r,s,t,u,v,w,x,y,z,aa} | {BOOLEAN,TINYINT,SMALLINT,INTEGER,BIGINT,HUGEINT,UTINYINT,USMALLINT,UINTEGER,UBIGINT,UHUGEINT,FLOAT,DOUBLE,DECIMAL(9,3),VARCHAR,BLOB,DATE,TIME,TIMESTAMP,TIMESTAMP WITH TIME ZONE,INTERVAL,UUID,BIT,JSON,TIMESTAMP_S,TIMESTAMP_MS,TIMESTAMP_NS} | FALSE
--> memory | main | ch | {q,r,s} | {INTEGER,INTEGER,INTEGER} | FALSE
--> memory | main | p | {id,k2} | {INTEGER,INTEGER} | FALSE
--> memory | main | sm | {a,b,c,d,e,f,g} | {INTEGER,DATE,BOOLEAN,VARCHAR,DOUBLE,TIMESTAMP,INTEGER[]} | FALSE
--> memory | main | ty | {a,b,c,d} | {ENUM('a', 'b'),STRUCT(a ENUM('a', 'b'), b INTEGER),INTEGER[],ENUM('a', 'b')[]} | FALSE
--> memory | other | zz | {a} | {INTEGER} | FALSE
--> temp | main | tt | {a} | {INTEGER} | TRUE
--> temp | main | ttv | {a} | {INTEGER} | TRUE

SELECT count(*) FROM information_schema.tables
--> 8

SELECT oid IS NOT NULL, relname FROM pg_class WHERE relname = 'zz'
--> TRUE | zz

SELECT 'zz'::regclass
--> error 42704 Catalog Error: Type with name regclass does not exist!

CREATE VIEW broken AS SELECT * FROM other.zz

DROP TABLE other.zz

SELECT view_name, column_count, is_bound FROM duckdb_views() WHERE NOT internal ORDER BY 1
--> broken | 1 | TRUE
--> ttv | 1 | TRUE

SELECT count(*) FROM duckdb_columns() WHERE table_name = 'broken'
--> 1

DESCRIBE broken
--> error 42P01 Catalog Error: Table with name zz does not exist!

SELECT * FROM information_schema.columns WHERE table_name = 'broken'
--> memory | main | broken | a | 1 | NULL | YES | INTEGER | NULL | NULL | 32 | 2 | 0 | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NULL | NEVER | NULL | NULL | NULL

