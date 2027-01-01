## Types
SET TimeZone = 'UTC'

CREATE SEQUENCE a

CREATE SEQUENCE a
--> error 42710 Catalog Error: Sequence with name "a" already exists!

CREATE SEQUENCE IF NOT EXISTS a

CREATE OR REPLACE SEQUENCE a START WITH 3

CREATE SEQUENCE b INCREMENT -1

CREATE SEQUENCE c MINVALUE 5 MAXVALUE 6 CYCLE

CREATE SEQUENCE c2 MAXVALUE 2

CREATE TEMP SEQUENCE tmps

CREATE SEQUENCE bad INCREMENT 0
--> error 22023 Parser Error: Increment must not be zero

CREATE SEQUENCE bad START 5 MAXVALUE 3
--> error 2200H Parser Error: START value (5) cannot be greater than MAXVALUE (3)

SELECT currval('a')
--> error 55000 Sequence Error: currval: sequence is not yet defined in this session

SELECT nextval('b'), nextval('b')
--> -1 | -2

SELECT nextval('c'), nextval('c'), nextval('c')
--> 5 | 6 | 5

SELECT nextval('c2')
--> 1

SELECT nextval('c2')
--> 2

SELECT nextval('c2')
--> error 2200H Sequence Error: nextval: reached maximum value of sequence "c2" (2)

SELECT nextval('nope')
--> error 42704 Catalog Error: Sequence with name nope does not exist!

SELECT nextval('main.a'), nextval('memory.main.a')
--> 3 | 4

SELECT setval('a', 10), nextval('a')
--> 10 | 11

SELECT setval('a', 20, false), nextval('a')
--> 20 | 20

SELECT lastval()
--> error 42883 Catalog Error: Scalar Function with name lastval does not exist!

SELECT sequence_name, temporary, start_value, min_value, max_value, increment_by, cycle, last_value, sql FROM duckdb_sequences() ORDER BY 1
--> a | FALSE | 3 | 1 | 9223372036854775807 | 1 | FALSE | 20 | CREATE SEQUENCE a INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 21 NO CYCLE;
--> b | FALSE | -1 | -9223372036854775808 | -1 | -1 | FALSE | -2 | CREATE SEQUENCE b INCREMENT BY -1 MINVALUE -9223372036854775808 MAXVALUE -1 START -3 NO CYCLE;
--> c | FALSE | 5 | 5 | 6 | 1 | TRUE | 5 | CREATE SEQUENCE c INCREMENT BY 1 MINVALUE 5 MAXVALUE 6 START 6 CYCLE;
--> c2 | FALSE | 1 | 1 | 2 | 1 | FALSE | 2 | CREATE SEQUENCE c2 INCREMENT BY 1 MINVALUE 1 MAXVALUE 2 START 3 NO CYCLE;
--> tmps | TRUE | 1 | 1 | 9223372036854775807 | 1 | FALSE | NULL | CREATE SEQUENCE tmps INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 1 NO CYCLE;

DROP SEQUENCE nope
--> error 42704 Catalog Error: Sequence with name nope does not exist!

DROP SEQUENCE IF EXISTS nope

DROP SEQUENCE c, c2
--> error 0A000 Not implemented Error: Can only drop one object at a time

ALTER SEQUENCE a RESTART
--> error 42601 Parser Error: syntax error at or near "RESTART"

ALTER SEQUENCE a RENAME TO z
--> error 0A000 Not implemented Error: Renaming sequences is not yet supported

ALTER SEQUENCE a OWNED BY t
--> error 42P01 Catalog Error: CatalogElement "main.t" does not exist!

CREATE TABLE q(i INTEGER DEFAULT nextval('a'), j INTEGER)

INSERT INTO q(j) VALUES (1), (2)
--> count 2

FROM q
--> 21 | 1
--> 22 | 2

DROP SEQUENCE a
--> error 2BP01 Dependency Error: Cannot drop entry "a" because there are entries that depend on it.

DROP SEQUENCE a CASCADE

SELECT count(*) FROM duckdb_tables()
--> 0

CREATE TYPE mood AS ENUM ('x', 'y')

CREATE TYPE mood AS ENUM ('x')
--> error 42710 Catalog Error: Type with name "mood" already exists!

CREATE TYPE IF NOT EXISTS mood AS ENUM ('x')

CREATE OR REPLACE TYPE mood AS ENUM ('x', 'y', 'z')

CREATE TYPE num AS INTEGER

CREATE TYPE st AS STRUCT(a INTEGER, b VARCHAR)

CREATE TYPE un AS UNION(n INTEGER, s VARCHAR)

CREATE TYPE fromq AS ENUM (SELECT 'b' UNION ALL SELECT 'a')

CREATE TABLE ty(m mood, n num, s st, u un, f fromq)

INSERT INTO ty VALUES ('x', 5, {'a': 1, 'b': 'q'}, 3, 'a')
--> count 1

INSERT INTO ty(m) VALUES ('nope')
--> error 22018 Conversion Error: Could not convert string 'nope' to ENUM('x', 'y', 'z')

SELECT 'x'::mood, enum_range(NULL::mood), 5::num, {'a': 1, 'b': 'c'}::st
--> x | {x,y,z} | 5 | {a=1,b=c}

SELECT type_name, logical_type, type_category, internal, labels FROM duckdb_types() WHERE NOT internal ORDER BY 1
--> fromq | ENUM | NULL | FALSE | {b,a}
--> mood | ENUM | NULL | FALSE | {x,y,z}
--> num | INTEGER | NUMERIC | FALSE | NULL
--> st | STRUCT | COMPOSITE | FALSE | NULL
--> un | UNION | COMPOSITE | FALSE | NULL

SELECT sql FROM duckdb_types() WHERE NOT internal
--> error 42703 Binder Error: Referenced column "sql" not found in FROM clause!

DROP TYPE mood
--> error 2BP01 Dependency Error: Cannot drop entry "mood" because there are entries that depend on it.

DROP TYPE num
--> error 2BP01 Dependency Error: Cannot drop entry "num" because there are entries that depend on it.

DROP TYPE nope
--> error 42704 Catalog Error: Type with name nope does not exist!

SELECT sql FROM duckdb_tables() WHERE table_name = 'ty'
--> CREATE TABLE ty(m ENUM('x', 'y', 'z'), n INTEGER, s STRUCT(a INTEGER, b VARCHAR), u UNION(n INTEGER, s VARCHAR), f ENUM('b', 'a'));

## Macros
SET TimeZone = 'UTC'

CREATE TABLE t(a INTEGER, b VARCHAR, c INTEGER)

INSERT INTO t VALUES (1, 'x', 5), (2, 'y', 6), (3, NULL, 7)
--> count 3

CREATE INDEX i1 ON t (a)

CREATE INDEX i1 ON t (b)
--> error 42710 Catalog Error: Index with name "i1" already exists!

CREATE INDEX IF NOT EXISTS i1 ON t (b)

CREATE UNIQUE INDEX i2 ON t (upper(b), (a + c))

CREATE INDEX i3 ON t USING ART (a, c)

CREATE INDEX i4 ON t (a) WHERE a > 1
--> error 0A000 Not implemented Error: Creating partial indexes is not supported currently

CREATE INDEX ON t (c)
--> error 0A000 Not implemented Error: Please provide an index name, e.g., CREATE INDEX my_name ...

CREATE INDEX i5 ON t (a DESC)

CREATE INDEX i5 ON nope (a)
--> error 42P01 Catalog Error: Table with name nope does not exist!

CREATE INDEX i5 ON t (nope)
--> error 42703 Binder Error: Table "t" does not have a column named "nope"

INSERT INTO t VALUES (1, 'X', 5)
--> error 23505 Constraint Error: Duplicate key "upper(b): X, (a + c): 6" violates unique constraint.

INSERT INTO t VALUES (1, 'X', 6)
--> count 1

SELECT index_name, is_unique, is_primary, expressions, sql, index_count FROM duckdb_indexes() ORDER BY 1
--> error 42703 Binder Error: Referenced column "index_count" not found in FROM clause!

SELECT index_name, is_unique, is_primary, expressions, sql FROM duckdb_indexes() ORDER BY 1
--> i1 | FALSE | FALSE | [a] | CREATE INDEX i1 ON t(a);
--> i2 | TRUE | FALSE | ['(upper(b))', '((a + c))'] | CREATE UNIQUE INDEX i2 ON t((upper(b)), ((a + c)));
--> i3 | FALSE | FALSE | [a, c] | CREATE INDEX i3 ON t(a, c);
--> i5 | FALSE | FALSE | [a] | CREATE INDEX i5 ON t(a);

DROP INDEX i1

DROP INDEX i1
--> error 42704 Catalog Error: Index with name i1 does not exist!

DROP INDEX IF EXISTS i1

ALTER TABLE t DROP COLUMN c
--> error 2BP01 Catalog Error: Cannot drop this column: an index depends on it!

ALTER TABLE t ALTER a TYPE BIGINT
--> error 2BP01 Catalog Error: Cannot change the type of this column: an index depends on it!

CREATE VIEW v AS SELECT a, b FROM t

CREATE VIEW v AS SELECT 1
--> error 42P07 Catalog Error: View with name "v" already exists!

CREATE VIEW IF NOT EXISTS v AS SELECT 1

CREATE OR REPLACE VIEW v(p, q) AS SELECT a, b FROM t WHERE a > 1 ORDER BY a LIMIT 5

SELECT * FROM v
--> 2 | y
--> 3 | NULL

CREATE VIEW w AS SELECT * FROM nope
--> error 42P01 Catalog Error: Table with name nope does not exist!

CREATE VIEW vv AS FROM v

CREATE TEMP VIEW tv AS SELECT 1 AS one

CREATE OR REPLACE TEMPORARY VIEW tv AS SELECT 2 AS one

SELECT * FROM tv
--> 2

CREATE TEMP TABLE tt(a INTEGER PRIMARY KEY)

INSERT INTO tt VALUES (1)
--> count 1

SELECT * FROM tt, temp.tt AS o
--> 1 | 1

SELECT table_name, temporary, schema_name, database_name FROM duckdb_tables()
--> t | FALSE | main | memory
--> tt | TRUE | main | temp

SELECT view_name, temporary, sql, column_count FROM duckdb_views() WHERE NOT internal ORDER BY 1
--> tv | TRUE | CREATE TEMP VIEW tv AS SELECT 2 AS one; | 1
--> v | FALSE | CREATE VIEW v (p, q) AS SELECT a, b FROM t WHERE (a > 1) ORDER BY a LIMIT 5; | 2
--> vv | FALSE | CREATE VIEW vv AS SELECT * FROM v; | 2

CREATE OR REPLACE TABLE v(a INTEGER)
--> error 42809 Catalog Error: Existing object "v" is of type View, trying to replace with type Table

DROP VIEW t
--> error 42809 Catalog Error: Existing object "t" is of type Table, trying to drop type View

DROP TABLE v
--> error 42809 Catalog Error: Existing object "v" is of type View, trying to drop type Table

DROP VIEW v

DROP VIEW v
--> error 42P01 Catalog Error: View with name v does not exist!

SELECT * FROM vv
--> error 42P01 Catalog Error: Table with name v does not exist!

ALTER VIEW tv RENAME TO tv2

SELECT * FROM tv2
--> 2

DROP VIEW IF EXISTS zz

ALTER TABLE t DROP COLUMN b
--> error 2BP01 Catalog Error: Cannot drop this column: an index depends on it!

CREATE SCHEMA s

CREATE SCHEMA s
--> error 42710 Catalog Error: Schema with name "s" already exists!

CREATE SCHEMA IF NOT EXISTS s

CREATE TABLE s.x(a INTEGER)

INSERT INTO s.x VALUES (1)
--> count 1

SELECT x.a, s.x.a, memory.s.x.a FROM s.x
--> 1 | 1 | 1

SELECT * FROM memory.s.x
--> 1

USE s

SELECT current_schema(), current_database(), current_catalog()
--> s | memory | memory

SELECT * FROM x
--> 1

SELECT * FROM t
--> 1 | x | 5
--> 2 | y | 6
--> 3 | NULL | 7
--> 1 | X | 6

CREATE TABLE y(b INTEGER)

USE memory

USE memory.main

USE nope
--> error 3F000 Catalog Error: SET schema: No catalog + schema named "nope" found.

SELECT schema_name, database_name, internal, sql FROM duckdb_schemas() ORDER BY 1, 2
--> information_schema | system | TRUE | NULL
--> main | memory | TRUE | NULL
--> main | system | TRUE | NULL
--> main | temp | TRUE | NULL
--> pg_catalog | system | TRUE | NULL
--> s | memory | FALSE | NULL

DROP SCHEMA s
--> error 2BP01 Dependency Error: Cannot drop entry "s" because there are entries that depend on it.

DROP SCHEMA s CASCADE

DROP SCHEMA main
--> error 42501 Catalog Error: Cannot drop entry "main" because it is an internal system entry

SELECT table_name FROM duckdb_tables() ORDER BY 1
--> t
--> tt

COMMENT ON TABLE t IS 'it''s'

COMMENT ON COLUMN t.a IS 'num'

COMMENT ON VIEW tv2 IS 'v'

COMMENT ON INDEX i3 IS 'i'

COMMENT ON TABLE t IS NULL

COMMENT ON TABLE nope IS 'x'
--> error 42P01 Catalog Error: Table with name nope does not exist!

COMMENT ON COLUMN t.nope IS 'x'
--> error 42703 Binder Error: Table "t" does not have a column with name "nope"

SELECT comment FROM duckdb_tables()
--> NULL
--> NULL

SELECT column_name, comment FROM duckdb_columns() WHERE table_name = 't'
--> a | num
--> b | NULL
--> c | NULL

SELECT database_name, internal, type, readonly, path, comment FROM duckdb_databases() ORDER BY 1
--> memory | FALSE | duckdb | FALSE | NULL | NULL
--> system | TRUE | duckdb | FALSE | NULL | NULL
--> temp | TRUE | duckdb | FALSE | NULL | NULL

## Triggers
SET TimeZone = 'UTC'

CREATE TABLE t(a INTEGER, b VARCHAR)

INSERT INTO t VALUES (1, 'x'), (2, 'y')
--> count 2

CREATE MACRO f(x) AS x * 2

CREATE MACRO f(x) AS x * 2
--> error 42710 Catalog Error: Macro Function with name "f" already exists!

CREATE OR REPLACE MACRO f(x, y := 10) AS x * y

CREATE FUNCTION g(a) AS (SELECT max(a) FROM t)
--> error 42702 Binder Error: Conflicting column names for column a!

SELECT f(3), f(3, 4), f(3, y := 5), f(a), g(5) FROM t ORDER BY a
--> error 42883 Catalog Error: Scalar Function with name g does not exist!

SELECT f()
--> error 42883 Binder Error: Macro f() does not support the supplied arguments. You might need to add explicit type casts.

SELECT f(1, 2, 3)
--> error 42883 Binder Error: Macro f() does not support the supplied arguments. You might need to add explicit type casts.

SELECT f(1, z := 3)
--> error 42883 Binder Error: Macro f() does not support the supplied arguments. You might need to add explicit type casts.

CREATE MACRO o(x) AS x, (x, y) AS x + y, (x, y, z) AS x * y * z

SELECT o(1), o(1, 2), o(2, 3, 4)
--> 1 | 3 | 24

SELECT o()
--> error 42883 Binder Error: Macro o() does not support the supplied arguments. You might need to add explicit type casts.

CREATE MACRO tb(n) AS TABLE SELECT * FROM t WHERE a = n

SELECT * FROM tb(1)
--> 1 | x

FROM tb(2) AS q(z)
--> 2 | y

SELECT tb(1)
--> error 42809 Binder Error: Function "tb" is a table function but it was used as a scalar function. This function has to be called in a FROM clause (similar to a table).

SELECT * FROM f(1)
--> error 42883 Catalog Error: Table Function with name f does not exist!

CREATE MACRO tb2(n := 1) AS TABLE (SELECT a FROM t WHERE a >= n)

FROM tb2()
--> 1
--> 2

FROM tb2(n := 2)
--> 2

CREATE TEMP MACRO tm(x) AS x || 'z'

SELECT tm('a')
--> az

CREATE MACRO s(x) AS sum(x) + 1

SELECT s(a) FROM t
--> 4

CREATE MACRO typed(x INTEGER, y VARCHAR) AS x::VARCHAR || y

SELECT typed(1, 'a')
--> 1a

SELECT typed('a', 'a')
--> error 42883 Binder Error: Macro typed() does not support the supplied arguments. You might need to add explicit type casts.

CREATE MACRO lim(x) AS TABLE SELECT * FROM t ORDER BY a LIMIT x

FROM lim(1)
--> 1 | x

CREATE MACRO nested(x) AS f(f(x))

SELECT nested(2)
--> 200

CREATE MACRO rec(x) AS rec(x)
--> error 42883 Catalog Error: Scalar Function with name rec does not exist!

SELECT rec(1)
--> error 42883 Catalog Error: Scalar Function with name rec does not exist!

CREATE MACRO arr(x) AS [x, x + 1]

SELECT arr(1), arr(x := 4)
--> {1,2} | {4,5}

CREATE SCHEMA sc

CREATE MACRO sc.m(x) AS x + 100

SELECT sc.m(1)
--> 101

CREATE MACRO bad(x) AS nope + x
--> error 42703 Binder Error: Referenced column "nope" was not found because the FROM clause is missing

SELECT bad(1)
--> error 42883 Catalog Error: Scalar Function with name bad does not exist!

CREATE MACRO noargs() AS 42

SELECT noargs()
--> 42

SELECT (1).f()
--> 10

SELECT function_name, schema_name, function_type, description, comment, return_type, parameters, parameter_types, varargs, macro_definition, has_side_effects, internal FROM duckdb_functions() WHERE NOT internal ORDER BY 1, 9
--> arr | main | macro | NULL | NULL | NULL | {x} | {NULL} | NULL | list_value(x, (x + 1)) | NULL | FALSE
--> f | main | macro | NULL | NULL | NULL | {x,y} | {NULL,NULL} | NULL | (x * y) | NULL | FALSE
--> lim | main | table_macro | NULL | NULL | NULL | {x} | {NULL} | NULL | SELECT * FROM t ORDER BY a LIMIT x | NULL | FALSE
--> m | sc | macro | NULL | NULL | NULL | {x} | {NULL} | NULL | (x + 100) | NULL | FALSE
--> nested | main | macro | NULL | NULL | NULL | {x} | {NULL} | NULL | f(f(x)) | NULL | FALSE
--> noargs | main | macro | NULL | NULL | NULL | {} | {} | NULL | 42 | NULL | FALSE
--> o | main | macro | NULL | NULL | NULL | {x} | {NULL} | NULL | x | NULL | FALSE
--> o | main | macro | NULL | NULL | NULL | {x,y} | {NULL,NULL} | NULL | (x + y) | NULL | FALSE
--> o | main | macro | NULL | NULL | NULL | {x,y,z} | {NULL,NULL,NULL} | NULL | ((x * y) * z) | NULL | FALSE
--> s | main | macro | NULL | NULL | NULL | {x} | {NULL} | NULL | (sum(x) + 1) | NULL | FALSE
--> tb | main | table_macro | NULL | NULL | NULL | {n} | {NULL} | NULL | SELECT * FROM t WHERE (a = n) | NULL | FALSE
--> tb2 | main | table_macro | NULL | NULL | NULL | {n} | {NULL} | NULL | SELECT a FROM t WHERE (a >= n) | NULL | FALSE
--> tm | main | macro | NULL | NULL | NULL | {x} | {NULL} | NULL | (x || 'z') | NULL | FALSE
--> typed | main | macro | NULL | NULL | NULL | {x,y} | {INTEGER,VARCHAR} | NULL | (CAST(x AS VARCHAR) || y) | NULL | FALSE

DROP MACRO f

DROP FUNCTION g
--> error 42883 Catalog Error: Macro Function with name g does not exist!

DROP MACRO tb

DROP MACRO TABLE tb
--> error 42883 Catalog Error: Table Macro Function with name tb does not exist!

DROP MACRO IF EXISTS nope

DROP MACRO nope
--> error 42883 Catalog Error: Macro Function with name nope does not exist!

SELECT f(1)
--> error 42883 Catalog Error: Scalar Function with name f does not exist!

CREATE VIEW vm AS SELECT noargs() AS n

SELECT * FROM vm
--> 42

DROP MACRO noargs

SELECT * FROM vm
--> error 42883 Catalog Error: Scalar Function with name noargs does not exist!

COMMENT ON MACRO o IS 'over'

COMMENT ON MACRO TABLE tb2 IS 'tab'

