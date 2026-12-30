## The search path, views and materialized views
CREATE SCHEMA app

CREATE TABLE app.t (id int PRIMARY KEY, name text)

INSERT INTO app.t VALUES (1, 'app')

SELECT * FROM t
--> error 42P01

SET search_path = app, public

SHOW search_path
--> app, public

SELECT current_schema(), current_schemas(false)
--> app | {app,public}

SELECT * FROM t
--> 1 | app

CREATE TABLE u (id int REFERENCES t)

SELECT 'u'::regclass::text, 'app.u'::regclass::text, 'pg_class'::regclass::text, to_regclass('public.u')::text
--> u | u | pg_class | NULL

SET search_path = public

SELECT 'app.u'::regclass::text
--> app.u

SELECT * FROM app.u
--> none

CREATE TABLE t (id int)

SELECT * FROM t
--> none

SET search_path = nothing

CREATE TABLE z (id int)
--> error 3F000

SELECT current_schema()
--> NULL

RESET search_path

SHOW search_path
--> "$user", public

CREATE VIEW v AS SELECT id, name FROM app.t

SELECT * FROM v
--> 1 | app

SELECT table_name, table_type FROM information_schema.tables WHERE table_schema IN ('app', 'public') ORDER BY table_schema, table_name
--> t | BASE TABLE
--> u | BASE TABLE
--> t | BASE TABLE
--> v | VIEW

CREATE OR REPLACE VIEW v AS SELECT id, name, id * 2 AS twice FROM app.t

SELECT * FROM v
--> 1 | app | 2

CREATE OR REPLACE VIEW v AS SELECT name FROM app.t
--> error 42P16

CREATE VIEW v AS SELECT 1
--> error 42P07

DROP TABLE app.t
--> error 2BP01

ALTER TABLE app.t RENAME COLUMN name TO title

SELECT * FROM v
--> 1 | app | 2

ALTER TABLE app.t DROP COLUMN title
--> error 2BP01

DROP TABLE v
--> error 42809

DROP VIEW t
--> error 42809

ALTER VIEW v RENAME TO w

SELECT * FROM w
--> 1 | app | 2

DROP VIEW v
--> error 42P01

DROP VIEW IF EXISTS v

CREATE MATERIALIZED VIEW mv AS SELECT id, title FROM app.t

SELECT * FROM mv
--> 1 | app

INSERT INTO app.t VALUES (2, 'two')

SELECT count(*) FROM mv
--> 1

REFRESH MATERIALIZED VIEW mv

SELECT count(*) FROM mv
--> 2

CREATE UNIQUE INDEX ON mv (id)

REFRESH MATERIALIZED VIEW CONCURRENTLY mv

INSERT INTO mv VALUES (3, 'x')
--> error 42809

DELETE FROM mv
--> error 42809

DROP TABLE mv
--> error 42809

DROP VIEW mv
--> error 42809

DROP MATERIALIZED VIEW mv

DROP SCHEMA app
--> error 2BP01

DROP SCHEMA app CASCADE

SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' ORDER BY 1
--> information_schema
--> public

SELECT * FROM w
--> error 42P01

CREATE SCHEMA public
--> error 42P06

CREATE SCHEMA IF NOT EXISTS public

DROP TABLE t

## Constraints that wait
CREATE TABLE p (id int PRIMARY KEY)

CREATE TABLE c (id int, pid int REFERENCES p DEFERRABLE INITIALLY DEFERRED, u int UNIQUE DEFERRABLE)

INSERT INTO c VALUES (1, 1, 1)
--> error 23503

BEGIN

INSERT INTO c VALUES (1, 1, 1)

INSERT INTO p VALUES (1)

COMMIT

SELECT * FROM c
--> 1 | 1 | 1

BEGIN

INSERT INTO c VALUES (2, 2, 2)

COMMIT
--> error 23503

SELECT * FROM c
--> 1 | 1 | 1

BEGIN

INSERT INTO c VALUES (2, 2, 2)

SET CONSTRAINTS ALL IMMEDIATE
--> error 23503

ROLLBACK

BEGIN

INSERT INTO c VALUES (2, 2, 2)

DELETE FROM c WHERE id = 2
--> count 1

COMMIT

BEGIN

DELETE FROM p WHERE id = 1
--> count 1

INSERT INTO p VALUES (1)

COMMIT

INSERT INTO c VALUES (2, 1, 2), (3, 1, 3)

UPDATE c SET u = u + 1
--> count 3

UPDATE c SET u = 2
--> error 23505

INSERT INTO c VALUES (4, 1, 2)
--> error 23505

BEGIN

SET CONSTRAINTS c_u_key DEFERRED

INSERT INTO c VALUES (4, 1, 2)

UPDATE c SET u = 50 WHERE id = 4
--> count 1

COMMIT

SET CONSTRAINTS nothing DEFERRED
--> error 42704

SELECT * FROM c ORDER BY id
--> 1 | 1 | 2
--> 2 | 1 | 3
--> 3 | 1 | 4
--> 4 | 1 | 50

SELECT conname, condeferrable, condeferred, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'c'::regclass ORDER BY 1
--> c_pid_fkey | TRUE | TRUE | FOREIGN KEY (pid) REFERENCES p(id) DEFERRABLE INITIALLY DEFERRED
--> c_u_key | TRUE | FALSE | UNIQUE (u) DEFERRABLE

## Sequences, copies of tables and names
CREATE SEQUENCE s START 5 INCREMENT BY 5 MAXVALUE 15

SELECT nextval('s'), nextval('s'), nextval('s')
--> 5 | 10 | 15

SELECT nextval('s')
--> error 2200H

ALTER SEQUENCE s RESTART

SELECT nextval('s')
--> 5

ALTER SEQUENCE s RESTART WITH 7 MAXVALUE 100 CYCLE

SELECT nextval('s'), nextval('s')
--> 7 | 12

ALTER SEQUENCE s RENAME TO s2

SELECT nextval('s')
--> error 42P01

SELECT nextval('s2')
--> 17

SELECT schemaname, sequencename, data_type::text, start_value, min_value, max_value, increment_by, cycle, last_value FROM pg_sequences WHERE sequencename = 's2'
--> public | s2 | bigint | 5 | 1 | 100 | 5 | TRUE | 17

CREATE TABLE q (id int DEFAULT nextval('s2'), t text)

DROP SEQUENCE s2
--> error 2BP01

INSERT INTO q (t) VALUES ('a') RETURNING *
--> 22 | a

DROP SEQUENCE s2 CASCADE

INSERT INTO q (t) VALUES ('b') RETURNING *
--> NULL | b

CREATE TABLE like1 (LIKE q INCLUDING ALL, more int)

INSERT INTO like1 VALUES (1, 'x', 2) RETURNING *
--> 1 | x | 2

CREATE TABLE as1 AS SELECT id, t || '!' AS tt FROM q

SELECT * FROM as1
--> 22 | a!
--> NULL | b!

SELECT column_name, data_type FROM information_schema.columns WHERE table_name = 'as1' ORDER BY ordinal_position
--> id | integer
--> tt | text

SELECT * INTO as2 FROM q WHERE id IS NULL

SELECT * FROM as2
--> NULL | b

CREATE TABLE IF NOT EXISTS as2 (x int)

CREATE TABLE as2 (x int)
--> error 42P07

CREATE TABLE bad (x int, x int)
--> error 42701

CREATE TABLE bad (x int PRIMARY KEY, y int PRIMARY KEY)
--> error 42P16

CREATE TABLE bad (x nothing)
--> error 42704

CREATE TABLE bad (x int REFERENCES nothing)
--> error 42P01

CREATE TABLE bad (x int REFERENCES as2)
--> error 42704

CREATE TABLE bad (x int DEFAULT 'a')
--> error 22P02

CREATE TABLE bad (x int CHECK (y > 1))
--> error 42703

CREATE TABLE bad (j json UNIQUE)
--> error 42704

COMMENT ON TABLE q IS 'about q'

GRANT SELECT ON q TO PUBLIC

ALTER TABLE q OWNER TO postgres

CREATE EXTENSION IF NOT EXISTS pgcrypto

CREATE TABLE "Order Items" ("Id" int PRIMARY KEY, "Unit Price" numeric(8,2))

INSERT INTO "Order Items" VALUES (1, 2.5)

SELECT "Id", "Unit Price" FROM "Order Items"
--> 1 | 2.50

SELECT Id FROM "Order Items"
--> error 42703

SELECT '"Order Items"'::regclass::text, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = '"Order Items"'::regclass AND contype = 'p'
--> "Order Items" | PRIMARY KEY ("Id")

SELECT a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull FROM pg_attribute a WHERE a.attrelid = '"Order Items"'::regclass AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attnum
--> Id | integer | TRUE
--> Unit Price | numeric(8,2) | FALSE
