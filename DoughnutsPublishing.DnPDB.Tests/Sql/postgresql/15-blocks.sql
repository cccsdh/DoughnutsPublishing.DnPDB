## DO
CREATE TABLE t (id int PRIMARY KEY, name text)

DO $$ BEGIN INSERT INTO t VALUES (1, 'a'); RAISE NOTICE 'done %', (SELECT count(*) FROM t); END $$
--> ! done 1

DO $$ DECLARE r record; BEGIN FOR r IN SELECT * FROM t LOOP RAISE NOTICE '%: %', r.id, r.name; END LOOP; END $$ LANGUAGE plpgsql
--> ! 1: a

DO LANGUAGE plpgsql 'BEGIN IF NOT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_name = ''u'') THEN CREATE TABLE u (a int); INSERT INTO u VALUES (5); END IF; END'

SELECT * FROM u
--> 5

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM t WHERE id = 7) THEN
    ALTER TABLE t ADD extra integer NOT NULL DEFAULT 0;
    END IF;
END $EF$;
DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM t WHERE id = 7) THEN
    INSERT INTO t (id, name, extra) VALUES (7, 'seven', 7);
    END IF;
END $EF$;

SELECT * FROM t ORDER BY id
--> 1 | a | 0
--> 7 | seven | 7

DO $$ BEGIN INSERT INTO t VALUES (8, 'x'); RAISE EXCEPTION 'stop'; END $$
--> error P0001

SELECT count(*) FROM t
--> 2

DO $$ BEGIN CREATE TYPE mood AS ENUM ('a'); EXCEPTION WHEN duplicate_object THEN NULL; END $$

DO $$ BEGIN CREATE TYPE mood AS ENUM ('a'); EXCEPTION WHEN duplicate_object THEN RAISE NOTICE 'there'; END $$
--> ! there

DO $$ BEGIN CREATE TABLE t (a int); EXCEPTION WHEN duplicate_table THEN RAISE NOTICE 'table there'; END $$
--> ! table there

DO $$ BEGIN DROP TABLE nowhere; EXCEPTION WHEN undefined_table THEN RAISE NOTICE 'no table'; END $$
--> ! no table

DO $$ BEGIN EXECUTE 'ALTER TABLE t ADD CONSTRAINT c CHECK (id < 100)'; EXCEPTION WHEN duplicate_object THEN NULL; END $$

INSERT INTO t VALUES (100, 'x', 0)
--> error 23514

## Procedures
CREATE TABLE t (id int PRIMARY KEY, name text)

CREATE PROCEDURE add_t(p_id int, p_name text DEFAULT 'none') LANGUAGE sql AS $$ INSERT INTO t VALUES (p_id, p_name) $$

CALL add_t(1, 'a')

CALL add_t(2)

CALL add_t(p_name => 'c', p_id => 3)

SELECT * FROM t ORDER BY id
--> 1 | a
--> 2 | none
--> 3 | c

CALL add_t(1)
--> error 23505

CALL nothing()
--> error 42883

SELECT add_t(9)
--> error 42809

CREATE PROCEDURE twice(INOUT n int, OUT note text) LANGUAGE plpgsql AS $$ BEGIN n := n * 2; note := 'was ' || n / 2; END $$

CALL twice(4, NULL)
--> 8 | was 4

DO $$ DECLARE a int := 5; b text; BEGIN CALL twice(a, b); RAISE NOTICE '% %', a, b; END $$
--> ! 10 was 5

CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT 1'

CALL f()
--> error 42809

CREATE PROCEDURE batches() LANGUAGE plpgsql AS $$
BEGIN
  FOR i IN 10..15 LOOP
    INSERT INTO t VALUES (i, 'b');
    IF i % 2 = 0 THEN COMMIT; ELSE ROLLBACK; END IF;
  END LOOP;
END $$

CALL batches()

SELECT id FROM t WHERE id >= 10 ORDER BY id
--> 10
--> 12
--> 14

CREATE PROCEDURE half() LANGUAGE plpgsql AS $$ BEGIN INSERT INTO t VALUES (50, 'x'); COMMIT; INSERT INTO t VALUES (51, 'x'); RAISE EXCEPTION 'later'; END $$

CALL half()
--> error P0001

SELECT id FROM t WHERE id >= 50 ORDER BY id
--> 50

DROP FUNCTION add_t
--> error 42883

DROP PROCEDURE add_t

CALL add_t(5)
--> error 42883

DROP PROCEDURE twice(int)

DROP ROUTINE f

CREATE PROCEDURE p() LANGUAGE plpgsql AS $$ BEGIN RETURN 1; END $$
--> error 42601

BEGIN

CALL batches()
--> error 23505

ROLLBACK

## Temporary tables
CREATE TABLE t (id int PRIMARY KEY, name text)

INSERT INTO t VALUES (1, 'real')

CREATE TEMP TABLE t (id int, name text)

INSERT INTO t VALUES (2, 'temporary')

SELECT * FROM t
--> 2 | temporary

SELECT * FROM public.t
--> 1 | real

SELECT * FROM pg_temp.t
--> 2 | temporary

SELECT p.name, q.name FROM public.t p, t q
--> real | temporary

DROP TABLE t

SELECT * FROM t
--> 1 | real

CREATE TEMPORARY TABLE work ON COMMIT DROP AS SELECT 1 AS a

SELECT * FROM work
--> error 42P01

BEGIN

CREATE TEMP TABLE work (id serial PRIMARY KEY, a int UNIQUE, name text DEFAULT 'x') ON COMMIT DROP

INSERT INTO work (a) SELECT g FROM generate_series(1, 3) g

UPDATE work SET name = 'y' WHERE a = 2
--> count 1

DELETE FROM work WHERE a = 1
--> count 1

SELECT * FROM work ORDER BY id
--> 2 | 2 | y
--> 3 | 3 | x

INSERT INTO work (a) VALUES (2)
--> error 23505

ROLLBACK

BEGIN

CREATE TEMP TABLE work (a int) ON COMMIT DROP

INSERT INTO work VALUES (1)

COMMIT

SELECT * FROM work
--> error 42P01

CREATE TEMP TABLE kept (a int) ON COMMIT DELETE ROWS

INSERT INTO kept VALUES (1)

SELECT count(*) FROM kept
--> 0

BEGIN

INSERT INTO kept VALUES (1), (2)

SELECT count(*) FROM kept
--> 2

COMMIT

SELECT count(*) FROM kept
--> 0

CREATE TEMP TABLE stays (id int, name text)

INSERT INTO stays SELECT * FROM t

BEGIN

INSERT INTO stays VALUES (5, 'five')

ROLLBACK

SELECT * FROM stays
--> 1 | real

CREATE INDEX stays_i ON stays (name)

ALTER TABLE stays ADD COLUMN more int DEFAULT 3

SELECT * FROM stays
--> 1 | real | 3

TRUNCATE stays

SELECT count(*) FROM stays
--> 0

SELECT count(*) FROM information_schema.tables WHERE table_name IN ('stays', 'kept') AND table_type = 'LOCAL TEMPORARY'
--> 2

CREATE FUNCTION with_temp(n int) RETURNS bigint LANGUAGE plpgsql AS $$ DECLARE c bigint; BEGIN CREATE TEMP TABLE IF NOT EXISTS nums (n int); DELETE FROM nums; INSERT INTO nums SELECT generate_series(1, $1); SELECT sum(nums.n) INTO c FROM nums; DROP TABLE nums; RETURN c; END $$

SELECT with_temp(4)
--> 10

SELECT with_temp(5)
--> 15

SELECT * INTO TEMP copied FROM t

SELECT * FROM copied
--> 1 | real

CREATE TEMP TABLE like_t (LIKE t INCLUDING ALL)

INSERT INTO like_t VALUES (1, 'a')

INSERT INTO like_t VALUES (1, 'b')
--> error 23505

CREATE TEMP TABLE refers (id int REFERENCES t)
--> error 42P16

DISCARD TEMP

SELECT * FROM stays
--> error 42P01

## Constraint triggers and settings
CREATE TABLE t (id int PRIMARY KEY, n int)

CREATE FUNCTION look() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF (SELECT sum(n) FROM t) > 10 THEN RAISE EXCEPTION 'too much' USING ERRCODE = 'check_violation'; END IF; RETURN NULL; END $$

CREATE CONSTRAINT TRIGGER t_look AFTER INSERT OR UPDATE ON t DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION look()

INSERT INTO t VALUES (1, 11)
--> error 23514

BEGIN

INSERT INTO t VALUES (1, 11)

UPDATE t SET n = 5
--> count 1

COMMIT

SELECT * FROM t
--> 1 | 5

BEGIN

INSERT INTO t VALUES (2, 6)

COMMIT
--> error 23514

SELECT * FROM t
--> 1 | 5

CREATE FUNCTION who() RETURNS text LANGUAGE plpgsql AS $$ BEGIN RETURN current_setting('app.user', true); END $$

SELECT set_config('app.user', 'ann', false), who()
--> ann | ann

CREATE SCHEMA other

CREATE TABLE other.x (a int)

INSERT INTO other.x VALUES (42)

CREATE FUNCTION from_other() RETURNS int LANGUAGE plpgsql SET search_path = other AS $$ BEGIN RETURN (SELECT a FROM x); END $$

SELECT from_other()
--> 42

SHOW search_path
--> "$user", public

CREATE FUNCTION guarded() RETURNS text LANGUAGE plpgsql SECURITY DEFINER SET search_path TO other, pg_temp SET work_mem = '1MB' AS $$ BEGIN RETURN current_setting('search_path') || ' ' || current_setting('work_mem'); END $$

SELECT guarded()
--> other, pg_temp 1MB

SELECT current_setting('work_mem')
--> 4MB

COMMENT ON FUNCTION guarded() IS 'x'

GRANT EXECUTE ON FUNCTION guarded() TO postgres

## Temporary tables that use the types and functions of the database
CREATE DOMAIN small AS int CHECK (VALUE < 10)

CREATE TYPE mood AS ENUM ('sad', 'happy')

CREATE FUNCTION twice(n int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT n * 2 $$

CREATE TEMP TABLE t (id serial, a small, m mood DEFAULT 'happy', d int DEFAULT twice(4), g int GENERATED ALWAYS AS (twice(id)) STORED, CHECK (twice(d) < 100))

INSERT INTO t (a) VALUES (3) RETURNING *
--> 1 | 3 | happy | 8 | 2

INSERT INTO t (a) VALUES (30)
--> error 23514

INSERT INTO t (d) VALUES (300)
--> error 23514

CREATE INDEX ON t (twice(d))

SELECT id FROM t WHERE twice(d) = 16 AND m > 'sad'
--> 1

CREATE FUNCTION on_t() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN NEW.d := twice(NEW.a); RETURN NEW; END $$

CREATE TRIGGER on_t BEFORE UPDATE ON t FOR EACH ROW EXECUTE FUNCTION on_t()

UPDATE t SET a = 5 RETURNING a, d
--> 5 | 10

CREATE TEMP TABLE copy AS SELECT * FROM t

SELECT * FROM copy
--> 1 | 5 | happy | 10 | 2

CREATE TEMP TABLE (LIKE t)
--> error 42601

CREATE TEMP TABLE same (LIKE t INCLUDING ALL)

INSERT INTO same (a) VALUES (4) RETURNING a, d, g
--> 4 | 8 | 8

DROP FUNCTION twice(int)
--> error 2BP01

DROP DOMAIN small
--> error 2BP01


## Foreign keys of temporary tables
CREATE TEMP TABLE tp (id int PRIMARY KEY)

CREATE TEMP TABLE tc (id int REFERENCES tp ON DELETE CASCADE)

INSERT INTO tp VALUES (1), (2)

INSERT INTO tc VALUES (1), (2)

INSERT INTO tc VALUES (3)
--> error 23503

DELETE FROM tp WHERE id = 1

SELECT * FROM tc
--> 2
