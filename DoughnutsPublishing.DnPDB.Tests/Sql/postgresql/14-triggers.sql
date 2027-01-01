## Triggers before a row is written
CREATE TABLE doc (id serial PRIMARY KEY, title text NOT NULL, body text, version int DEFAULT 1, changed text)

CREATE FUNCTION stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'UPDATE' THEN NEW.version := OLD.version + 1; END IF;
  NEW.changed := lower(TG_OP) || ' ' || TG_NAME || ' ' || TG_WHEN || ' ' || TG_LEVEL || ' ' || TG_TABLE_NAME || ' ' || TG_TABLE_SCHEMA || ' ' || TG_NARGS;
  RETURN NEW;
END $$

CREATE TRIGGER doc_stamp BEFORE INSERT OR UPDATE ON doc FOR EACH ROW EXECUTE FUNCTION stamp()

INSERT INTO doc (title) VALUES ('a'), ('b') RETURNING *
--> 1 | a | NULL | 1 | insert doc_stamp BEFORE ROW doc public 0
--> 2 | b | NULL | 1 | insert doc_stamp BEFORE ROW doc public 0

UPDATE doc SET body = 'text' WHERE title = 'a' RETURNING *
--> 1 | a | text | 2 | update doc_stamp BEFORE ROW doc public 0

SELECT * FROM doc ORDER BY id
--> 1 | a | text | 2 | update doc_stamp BEFORE ROW doc public 0
--> 2 | b | NULL | 1 | insert doc_stamp BEFORE ROW doc public 0

CREATE FUNCTION tidy() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.title = 'skip' THEN RETURN NULL; END IF;
  NEW.title := coalesce(NEW.title, TG_ARGV[0]) || TG_ARGV[1];
  RETURN NEW;
END $$

CREATE TRIGGER a_tidy BEFORE INSERT ON doc FOR EACH ROW EXECUTE PROCEDURE tidy('untitled', '.')

INSERT INTO doc (title) VALUES (NULL), ('skip'), ('c') RETURNING title
--> untitled.
--> c.

SELECT count(*) FROM doc
--> 4

INSERT INTO doc (title) VALUES ('d') ON CONFLICT (id) DO NOTHING RETURNING title
--> d.

DROP TRIGGER a_tidy ON doc

DROP TRIGGER a_tidy ON doc
--> error 42704

DROP TRIGGER IF EXISTS a_tidy ON doc

INSERT INTO doc (title) VALUES (NULL)
--> error 23502

CREATE FUNCTION keep() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF OLD.title = 'b' THEN RAISE EXCEPTION 'the document % stays', OLD.title; END IF; IF OLD.title = 'a' THEN RETURN NULL; END IF; RETURN OLD; END $$

CREATE TRIGGER doc_keep BEFORE DELETE ON doc FOR EACH ROW EXECUTE FUNCTION keep()

DELETE FROM doc WHERE title = 'b'
--> error P0001

DELETE FROM doc WHERE title <> 'b'
--> count 3

SELECT title FROM doc ORDER BY id
--> a
--> b

CREATE TRIGGER doc_stamp BEFORE INSERT ON doc FOR EACH ROW EXECUTE FUNCTION stamp()
--> error 42710

CREATE OR REPLACE TRIGGER doc_stamp BEFORE INSERT ON doc FOR EACH ROW EXECUTE FUNCTION stamp()

UPDATE doc SET title = 'bb' WHERE title = 'b' RETURNING title, version
--> bb | 1

ALTER TABLE doc DISABLE TRIGGER doc_stamp

INSERT INTO doc (title) VALUES ('quiet') RETURNING changed
--> NULL

ALTER TABLE doc ENABLE TRIGGER ALL

INSERT INTO doc (title) VALUES ('loud') RETURNING changed
--> insert doc_stamp BEFORE ROW doc public 0

DROP FUNCTION stamp()
--> error 2BP01

DROP FUNCTION stamp() CASCADE

INSERT INTO doc (title) VALUES ('none') RETURNING changed
--> NULL

## Triggers after the change
CREATE TABLE account (id int PRIMARY KEY, owner text, amount numeric DEFAULT 0)

CREATE TABLE audit (nr serial, op text, id int, old_amount numeric, new_amount numeric)

CREATE FUNCTION log_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF (TG_OP = 'DELETE') THEN
    INSERT INTO audit (op, id, old_amount) VALUES (TG_OP, OLD.id, OLD.amount);
  ELSIF (TG_OP = 'UPDATE') THEN
    INSERT INTO audit (op, id, old_amount, new_amount) SELECT TG_OP, NEW.id, OLD.amount, NEW.amount;
  ELSE
    INSERT INTO audit (op, id, new_amount) VALUES (TG_OP, NEW.id, NEW.amount);
  END IF;
  RETURN NULL;
END $$

CREATE TRIGGER account_log AFTER INSERT OR UPDATE OR DELETE ON account FOR EACH ROW EXECUTE FUNCTION log_change()

INSERT INTO account VALUES (1, 'Ann', 10), (2, 'Bob', 20)

UPDATE account SET amount = amount + 1
--> count 2

DELETE FROM account WHERE id = 2
--> count 1

SELECT * FROM audit ORDER BY nr
--> 1 | INSERT | 1 | NULL | 10
--> 2 | INSERT | 2 | NULL | 20
--> 3 | UPDATE | 1 | 10 | 11
--> 4 | UPDATE | 2 | 20 | 21
--> 5 | DELETE | 2 | 21 | NULL

INSERT INTO account VALUES (1, 'x', 1)
--> error 23505

SELECT count(*) FROM audit
--> 5

INSERT INTO account VALUES (1, 'x', 5) ON CONFLICT (id) DO UPDATE SET amount = excluded.amount

INSERT INTO account VALUES (3, 'Cid', 7) ON CONFLICT (id) DO UPDATE SET amount = excluded.amount

SELECT op, id, old_amount, new_amount FROM audit WHERE nr > 5 ORDER BY nr
--> UPDATE | 1 | 11 | 5
--> INSERT | 3 | NULL | 7

MERGE INTO account a USING (VALUES (1, 100), (4, 400)) v(id, n) ON a.id = v.id WHEN MATCHED THEN UPDATE SET amount = v.n WHEN NOT MATCHED THEN INSERT (id, amount) VALUES (v.id, v.n)
--> count 2

SELECT op, id, old_amount, new_amount FROM audit ORDER BY nr DESC LIMIT 2
--> INSERT | 4 | NULL | 400
--> UPDATE | 1 | 5 | 100

WITH gone AS (DELETE FROM account WHERE id = 4 RETURNING id) SELECT count(*) FROM gone
--> 1

SELECT op, id FROM audit ORDER BY nr DESC LIMIT 1
--> DELETE | 4

## WHEN, UPDATE OF and statements
CREATE TABLE t (id int PRIMARY KEY, a int, b int)

CREATE TABLE seen (nr serial, what text)

CREATE FUNCTION see() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO seen (what) VALUES (TG_NAME || ' ' || TG_WHEN || ' ' || TG_LEVEL || ' ' || TG_OP); RETURN COALESCE(NEW, OLD); END $$

CREATE TRIGGER t1 AFTER UPDATE OF a ON t FOR EACH ROW EXECUTE FUNCTION see()

CREATE TRIGGER t2 AFTER UPDATE ON t FOR EACH ROW WHEN (OLD.b IS DISTINCT FROM NEW.b) EXECUTE FUNCTION see()

CREATE TRIGGER t3 BEFORE INSERT OR UPDATE OR DELETE ON t EXECUTE FUNCTION see()

CREATE TRIGGER t4 AFTER INSERT OR UPDATE OR DELETE ON t FOR EACH STATEMENT EXECUTE FUNCTION see()

CREATE TRIGGER t5 AFTER UPDATE ON t FOR EACH ROW WHEN (OLD.* IS DISTINCT FROM NEW.*) EXECUTE FUNCTION see()

CREATE TRIGGER t0 BEFORE UPDATE ON t FOR EACH ROW EXECUTE FUNCTION see()

INSERT INTO t VALUES (1, 1, 1), (2, 2, 2)

SELECT what FROM seen ORDER BY nr
--> t3 BEFORE STATEMENT INSERT
--> t4 AFTER STATEMENT INSERT

TRUNCATE seen

UPDATE t SET a = 5 WHERE id = 1
--> count 1

SELECT what FROM seen ORDER BY nr
--> t3 BEFORE STATEMENT UPDATE
--> t0 BEFORE ROW UPDATE
--> t1 AFTER ROW UPDATE
--> t5 AFTER ROW UPDATE
--> t4 AFTER STATEMENT UPDATE

TRUNCATE seen

UPDATE t SET b = 9
--> count 2

SELECT what FROM seen ORDER BY nr
--> t3 BEFORE STATEMENT UPDATE
--> t0 BEFORE ROW UPDATE
--> t0 BEFORE ROW UPDATE
--> t2 AFTER ROW UPDATE
--> t5 AFTER ROW UPDATE
--> t2 AFTER ROW UPDATE
--> t5 AFTER ROW UPDATE
--> t4 AFTER STATEMENT UPDATE

TRUNCATE seen

UPDATE t SET b = 9
--> count 2

DELETE FROM t WHERE id = 77
--> count 0

SELECT what FROM seen ORDER BY nr
--> t3 BEFORE STATEMENT UPDATE
--> t0 BEFORE ROW UPDATE
--> t0 BEFORE ROW UPDATE
--> t4 AFTER STATEMENT UPDATE
--> t3 BEFORE STATEMENT DELETE
--> t4 AFTER STATEMENT DELETE

CREATE TRIGGER bad1 BEFORE INSERT ON t FOR EACH ROW WHEN (OLD.a = 1) EXECUTE FUNCTION see()
--> error 42P17

CREATE TRIGGER bad2 BEFORE INSERT ON t FOR EACH ROW EXECUTE FUNCTION nothing()
--> error 42883

CREATE TRIGGER bad3 BEFORE UPDATE OF nothing ON t FOR EACH ROW EXECUTE FUNCTION see()
--> error 42703

CREATE TRIGGER bad4 BEFORE INSERT ON nowhere FOR EACH ROW EXECUTE FUNCTION see()
--> error 42P01

CREATE TRIGGER bad5 INSTEAD OF INSERT ON t FOR EACH ROW EXECUTE FUNCTION see()
--> error 42809

CREATE FUNCTION no_trigger() RETURNS int LANGUAGE sql AS 'SELECT 1'

CREATE TRIGGER bad6 BEFORE INSERT ON t FOR EACH ROW EXECUTE FUNCTION no_trigger()
--> error 42P17

SELECT see()
--> error 0A000

## What triggers change elsewhere
CREATE TABLE parent (id int PRIMARY KEY, total int DEFAULT 0)

CREATE TABLE child (id int PRIMARY KEY, parent_id int REFERENCES parent ON DELETE CASCADE ON UPDATE CASCADE, n int)

CREATE TABLE history (nr serial, what text)

CREATE FUNCTION sum_up() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE p int := CASE TG_OP WHEN 'DELETE' THEN OLD.parent_id ELSE NEW.parent_id END;
BEGIN
  UPDATE parent SET total = (SELECT coalesce(sum(n), 0) FROM child WHERE parent_id = p) WHERE id = p;
  INSERT INTO history (what) VALUES (TG_OP || ' ' || p || ' ' || FOUND);
  RETURN NULL;
END $$

CREATE TRIGGER child_sum AFTER INSERT OR UPDATE OR DELETE ON child FOR EACH ROW EXECUTE FUNCTION sum_up()

INSERT INTO parent (id) VALUES (1), (2)

INSERT INTO child VALUES (1, 1, 5), (2, 1, 6), (3, 2, 7)

SELECT * FROM parent ORDER BY id
--> 1 | 11
--> 2 | 7

UPDATE child SET n = 10 WHERE id = 1
--> count 1

DELETE FROM child WHERE id = 2
--> count 1

SELECT * FROM parent ORDER BY id
--> 1 | 10
--> 2 | 7

INSERT INTO child VALUES (4, 99, 1)
--> error 23503

SELECT * FROM parent ORDER BY id
--> 1 | 10
--> 2 | 7

TRUNCATE history

DELETE FROM parent WHERE id = 1
--> count 1

SELECT what FROM history ORDER BY nr
--> DELETE 1 false

UPDATE parent SET id = 20 WHERE id = 2
--> count 1

SELECT * FROM child ORDER BY id
--> 3 | 20 | 7

SELECT what FROM history ORDER BY nr
--> DELETE 1 false
--> UPDATE 20 true

CREATE TABLE numbered (grp int, nr int, name text)

CREATE FUNCTION number_it() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN SELECT coalesce(max(nr), 0) + 1 INTO NEW.nr FROM numbered WHERE grp = NEW.grp; RETURN NEW; END $$

CREATE TRIGGER numbered_nr BEFORE INSERT ON numbered FOR EACH ROW EXECUTE FUNCTION number_it()

INSERT INTO numbered (grp, name) VALUES (1, 'a'), (1, 'b'), (2, 'c'), (1, 'd') RETURNING *
--> 1 | 1 | a
--> 1 | 2 | b
--> 2 | 1 | c
--> 1 | 3 | d

CREATE TABLE deep (id int)

CREATE FUNCTION deeper() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.id < 5 THEN INSERT INTO deep VALUES (NEW.id + 1); END IF; RETURN NEW; END $$

CREATE TRIGGER deep_t AFTER INSERT ON deep FOR EACH ROW EXECUTE FUNCTION deeper()

INSERT INTO deep VALUES (1)

SELECT id FROM deep ORDER BY id
--> 1
--> 2
--> 3
--> 4
--> 5

CREATE FUNCTION no_new() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$

CREATE TABLE plain (id int, name text)

INSERT INTO plain VALUES (1, 'a')

CREATE TRIGGER plain_d BEFORE DELETE ON plain FOR EACH ROW EXECUTE FUNCTION no_new()

DELETE FROM plain
--> count 0

SELECT count(*) FROM plain
--> 1

CREATE FUNCTION same_row() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN UPDATE plain SET name = 'other' WHERE id = NEW.id AND name <> 'other'; RETURN NEW; END $$

CREATE TRIGGER plain_u BEFORE UPDATE ON plain FOR EACH ROW EXECUTE FUNCTION same_row()

UPDATE plain SET name = 'x'
--> error 54001

SELECT * FROM plain
--> 1 | a

## All changed rows as a table
CREATE TABLE stock (id int PRIMARY KEY, n int)

CREATE TABLE summary (nr serial, op text, rows bigint, before bigint, after bigint)

CREATE FUNCTION sum_new() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO summary (op, rows, after) SELECT TG_OP, count(*), sum(n) FROM fresh; RETURN NULL; END $$

CREATE FUNCTION sum_both() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO summary (op, rows, before, after) SELECT TG_OP, count(*), sum(o.n), sum(f.n) FROM fresh f JOIN stale o USING (id); RETURN NULL; END $$

CREATE TRIGGER stock_i AFTER INSERT ON stock REFERENCING NEW TABLE AS fresh FOR EACH STATEMENT EXECUTE FUNCTION sum_new()

CREATE TRIGGER stock_u AFTER UPDATE ON stock REFERENCING NEW TABLE AS fresh OLD TABLE AS stale FOR EACH STATEMENT EXECUTE FUNCTION sum_both()

INSERT INTO stock SELECT i, i * 10 FROM generate_series(1, 5) i

UPDATE stock SET n = n + 1 WHERE id > 3
--> count 2

UPDATE stock SET n = 0 WHERE id > 99
--> count 0

SELECT op, rows, before, after FROM summary ORDER BY nr
--> INSERT | 5 | NULL | 150
--> UPDATE | 2 | 90 | 92
--> UPDATE | 0 | NULL | NULL

CREATE TRIGGER stock_x AFTER INSERT OR UPDATE ON stock REFERENCING NEW TABLE AS fresh FOR EACH STATEMENT EXECUTE FUNCTION sum_new()
--> error 0A000

## Views that triggers make writable
CREATE TABLE person (id serial PRIMARY KEY, first text, last text)

INSERT INTO person (first, last) VALUES ('Ann', 'Ash'), ('Bob', 'Birch')

CREATE VIEW full_name AS SELECT id, first || ' ' || last AS name FROM person

INSERT INTO full_name (name) VALUES ('Cid Cedar')
--> error 0A000

CREATE FUNCTION write_name() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    INSERT INTO person (first, last) VALUES (split_part(NEW.name, ' ', 1), split_part(NEW.name, ' ', 2)) RETURNING id INTO NEW.id;
    RETURN NEW;
  ELSIF TG_OP = 'UPDATE' THEN
    IF NEW.name = 'nobody' THEN RETURN NULL; END IF;
    UPDATE person SET first = split_part(NEW.name, ' ', 1), last = split_part(NEW.name, ' ', 2) WHERE id = OLD.id;
    RETURN NEW;
  ELSE
    DELETE FROM person WHERE id = OLD.id;
    RETURN OLD;
  END IF;
END $$

CREATE TRIGGER write_name INSTEAD OF INSERT OR UPDATE OR DELETE ON full_name FOR EACH ROW EXECUTE FUNCTION write_name()

INSERT INTO full_name (name) VALUES ('Cid Cedar') RETURNING *
--> 3 | Cid Cedar

UPDATE full_name SET name = 'Bea Birch' WHERE id = 2
--> count 1

UPDATE full_name SET name = 'nobody'
--> count 0

DELETE FROM full_name WHERE name LIKE 'Ann%' RETURNING name
--> Ann Ash

SELECT * FROM person ORDER BY id
--> 2 | Bea | Birch
--> 3 | Cid | Cedar

## Views that are written through
CREATE TABLE person (id serial PRIMARY KEY, name text NOT NULL, age int DEFAULT 18, city text)

CREATE VIEW adult AS SELECT id AS nr, name, age FROM person WHERE age >= 18

INSERT INTO adult (name, age) VALUES ('Ann', 30), ('Kid', 5) RETURNING nr, name
--> 1 | Ann
--> 2 | Kid

INSERT INTO adult (name) SELECT 'Bob'

SELECT * FROM adult ORDER BY nr
--> 1 | Ann | 30
--> 3 | Bob | 18

UPDATE adult SET age = age + 1 WHERE name = 'Ann'
--> count 1

UPDATE adult SET age = 1 WHERE name = 'Kid'
--> count 0

DELETE FROM adult WHERE name = 'Bob'
--> count 1

SELECT * FROM person ORDER BY id
--> 1 | Ann | 31 | NULL
--> 2 | Kid | 5 | NULL

INSERT INTO adult (name, city) VALUES ('x', 'y')
--> error 42703

CREATE VIEW counted AS SELECT city, count(*) AS n FROM person GROUP BY city

INSERT INTO counted VALUES ('x', 1)
--> error 55000

DELETE FROM counted
--> error 55000

CREATE VIEW computed AS SELECT id, name, age * 2 AS twice FROM person

INSERT INTO computed (id, name) VALUES (50, 'fifty')

INSERT INTO computed (id, name, twice) VALUES (51, 'x', 1)
--> error 0A000

## Triggers in the catalog
CREATE TABLE t (id int PRIMARY KEY, a int, b text)

CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END'

CREATE TRIGGER one BEFORE INSERT OR UPDATE OF a, b ON t FOR EACH ROW WHEN (NEW.a > 1) EXECUTE FUNCTION f('x', 1)

CREATE TRIGGER two AFTER DELETE ON t EXECUTE FUNCTION f()

SELECT tgname, tgenabled, tgtype, tgnargs, tgrelid::regclass::text, tgfoid::regproc::text FROM pg_trigger WHERE NOT tgisinternal ORDER BY 1
--> one | O | 23 | 2 | t | f
--> two | O | 8 | 0 | t | f

SELECT pg_get_triggerdef(oid) FROM pg_trigger WHERE tgname = 'two'
--> CREATE TRIGGER two AFTER DELETE ON public.t FOR EACH STATEMENT EXECUTE FUNCTION f()

SELECT trigger_name, event_manipulation, event_object_table, action_order, action_orientation, action_timing FROM information_schema.triggers ORDER BY 1, 2
--> one | INSERT | t | 1 | ROW | BEFORE
--> one | UPDATE | t | 1 | ROW | BEFORE
--> two | DELETE | t | 1 | STATEMENT | AFTER

ALTER TRIGGER one ON t RENAME TO uno

SELECT tgname FROM pg_trigger ORDER BY 1
--> two
--> uno

ALTER TABLE t RENAME COLUMN a TO aa

INSERT INTO t VALUES (1, 2, 'x'), (2, 0, 'y')

UPDATE t SET aa = 3
--> count 2

ALTER TABLE t DROP COLUMN aa
--> error 2BP01

ALTER TABLE t DROP COLUMN aa CASCADE

SELECT tgname FROM pg_trigger ORDER BY 1
--> two

ALTER TABLE t RENAME TO tt

DELETE FROM tt
--> count 2

DROP TABLE tt

SELECT count(*) FROM pg_trigger
--> 0
