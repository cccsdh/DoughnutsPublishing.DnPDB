## Definitions of functions and triggers
CREATE TABLE item (id int PRIMARY KEY, name text, price numeric(10,2))

CREATE FUNCTION add(a int, b int DEFAULT 5) RETURNS int LANGUAGE sql IMMUTABLE STRICT AS $$ SELECT a + b $$

CREATE FUNCTION names(VARIADIC list text[]) RETURNS SETOF text LANGUAGE plpgsql STABLE SET search_path TO public AS $$ BEGIN RETURN QUERY SELECT unnest(list); END $$

CREATE PROCEDURE store(IN a int, OUT c numeric, INOUT b int DEFAULT 7) LANGUAGE plpgsql AS $$ BEGIN c := a; END $$

CREATE FUNCTION cheap(top numeric) RETURNS TABLE (id int, label varchar) LANGUAGE sql AS $$ SELECT id, name::varchar FROM item WHERE price < top $$

CREATE FUNCTION items() RETURNS SETOF item LANGUAGE sql AS $$ SELECT * FROM item $$

CREATE FUNCTION touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$

SELECT pg_get_functiondef('add'::regproc)
--> CREATE OR REPLACE FUNCTION public.add(a integer, b integer DEFAULT 5)
-->  RETURNS integer
-->  LANGUAGE sql
-->  IMMUTABLE STRICT
--> AS $function$ SELECT a + b $function$
-->

SELECT pg_get_functiondef('names'::regproc)
--> CREATE OR REPLACE FUNCTION public.names(VARIADIC list text[])
-->  RETURNS SETOF text
-->  LANGUAGE plpgsql
-->  STABLE
-->  SET search_path TO 'public'
--> AS $function$ BEGIN RETURN QUERY SELECT unnest(list); END $function$
-->

SELECT pg_get_functiondef('store'::regproc)
--> CREATE OR REPLACE PROCEDURE public.store(IN a integer, OUT c numeric, INOUT b integer DEFAULT 7)
-->  LANGUAGE plpgsql
--> AS $procedure$ BEGIN c := a; END $procedure$
-->

SELECT pg_get_functiondef('cheap(numeric)'::regprocedure)
--> CREATE OR REPLACE FUNCTION public.cheap(top numeric)
-->  RETURNS TABLE(id integer, label character varying)
-->  LANGUAGE sql
--> AS $function$ SELECT id, name::varchar FROM item WHERE price < top $function$
-->

SELECT pg_get_functiondef('items'::regproc), pg_get_functiondef('touch'::regproc)
--> CREATE OR REPLACE FUNCTION public.items()
-->  RETURNS SETOF item
-->  LANGUAGE sql
--> AS $function$ SELECT * FROM item $function$
-->  | CREATE OR REPLACE FUNCTION public.touch()
-->  RETURNS trigger
-->  LANGUAGE plpgsql
--> AS $function$ BEGIN RETURN NEW; END $function$
-->

SELECT oid::regprocedure::text FROM pg_proc WHERE pronamespace = 'public'::regnamespace ORDER BY 1
--> add(integer,integer)
--> cheap(numeric)
--> items()
--> names(text[])
--> store(integer,integer)
--> touch()

SELECT p.oid::regprocedure::text, prokind, pronargs, pronargdefaults, proargmodes, proargnames, prorettype::regtype::text, proretset, l.lanname FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace JOIN pg_language l ON l.oid = p.prolang WHERE n.nspname = 'public' ORDER BY 1
--> add(integer,integer) | f | 2 | 1 | NULL | {a,b} | integer | FALSE | sql
--> cheap(numeric) | f | 1 | 0 | {i,t,t} | {top,id,label} | record | TRUE | sql
--> items() | f | 0 | 0 | NULL | NULL | item | TRUE | sql
--> names(text[]) | f | 1 | 0 | {v} | {list} | text | TRUE | plpgsql
--> store(integer,integer) | p | 2 | 1 | {i,o,b} | {a,c,b} | record | FALSE | plpgsql
--> touch() | f | 0 | 0 | NULL | NULL | trigger | FALSE | plpgsql

SELECT routine_name, routine_type, data_type, type_udt_name, external_language, is_deterministic FROM information_schema.routines WHERE specific_schema = 'public' ORDER BY 1
--> add | FUNCTION | integer | int4 | SQL | YES
--> cheap | FUNCTION | record | record | SQL | NO
--> items | FUNCTION | USER-DEFINED | item | SQL | NO
--> names | FUNCTION | text | text | PLPGSQL | NO
--> store | PROCEDURE | NULL | NULL | PLPGSQL | NO
--> touch | FUNCTION | trigger | trigger | PLPGSQL | NO

SELECT p.ordinal_position, p.parameter_mode, p.parameter_name, p.data_type, p.udt_name, r.routine_name FROM information_schema.parameters p JOIN information_schema.routines r ON r.specific_name = p.specific_name WHERE p.specific_schema = 'public' ORDER BY 6, 1
--> 1 | IN | a | integer | int4 | add
--> 2 | IN | b | integer | int4 | add
--> 1 | IN | top | numeric | numeric | cheap
--> 2 | OUT | id | integer | int4 | cheap
--> 3 | OUT | label | character varying | varchar | cheap
--> 1 | IN | list | ARRAY | _text | names
--> 1 | IN | a | integer | int4 | store
--> 2 | OUT | c | numeric | numeric | store
--> 3 | INOUT | b | integer | int4 | store

SELECT to_regproc('add') IS NOT NULL, to_regproc('none'), to_regprocedure('add(int, int)')::text, to_regprocedure('add(text)')
--> TRUE | NULL | add(integer,integer) | NULL

CREATE TRIGGER t1 BEFORE INSERT OR UPDATE OF name, price ON item FOR EACH ROW WHEN (NEW.price > 1) EXECUTE FUNCTION touch('a', 'it''s')

CREATE TRIGGER t2 AFTER INSERT ON item REFERENCING NEW TABLE AS made FOR EACH STATEMENT EXECUTE FUNCTION touch()

CREATE CONSTRAINT TRIGGER t3 AFTER DELETE ON item DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION touch()

SELECT replace(pg_get_triggerdef(oid), '(((new.price > (1)::numeric)))', '((NEW.price > 1))') FROM pg_trigger WHERE NOT tgisinternal AND tgname <> 't1' ORDER BY tgname
--> CREATE TRIGGER t2 AFTER INSERT ON public.item REFERENCING NEW TABLE AS made FOR EACH STATEMENT EXECUTE FUNCTION touch()
--> CREATE CONSTRAINT TRIGGER t3 AFTER DELETE ON public.item DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION touch()

SELECT tgname, tgtype, tgdeferrable, tginitdeferred, tgnargs, tgattr, tgoldtable, tgnewtable FROM pg_trigger WHERE NOT tgisinternal AND tgname <> 't3' ORDER BY 1
--> t1 | 23 | FALSE | FALSE | 2 | {2,3} | NULL | NULL
--> t2 | 4 | FALSE | FALSE | 0 | {} | NULL | made

SELECT relname, relhastriggers FROM pg_class WHERE relname = 'item'
--> item | TRUE

SELECT to_regproc('now') IS NOT NULL, 'add'::regproc = 'add(int,int)'::regprocedure
--> TRUE | TRUE

## Views, more
CREATE TABLE person (id serial PRIMARY KEY, name text NOT NULL, age int DEFAULT 1, city text)

CREATE VIEW adult AS SELECT id AS nr, name, age, upper(name) AS loud FROM person WHERE age >= 18

INSERT INTO adult AS a (name, age) VALUES ('Ann', 20) RETURNING a.nr, a.loud, a.*
--> 1 | ANN | 1 | Ann | 20 | ANN

INSERT INTO adult (name, loud) VALUES ('x', 'X')
--> error 0A000

INSERT INTO adult VALUES (7, 'Bo', 33)

INSERT INTO adult VALUES (8, 'Bo', 33, 'BO')
--> error 0A000

INSERT INTO adult (nr, name, age) VALUES (7, 'Cy', 44) ON CONFLICT (nr) DO UPDATE SET name = excluded.name, age = adult.age + excluded.age RETURNING *
--> 7 | Cy | 77 | CY

INSERT INTO adult (nr, name) VALUES (7, 'Cy') ON CONFLICT DO NOTHING RETURNING *
--> none

INSERT INTO adult DEFAULT VALUES
--> error 23502

UPDATE adult SET age = age + 1 WHERE loud = 'ANN' RETURNING nr, loud, age
--> 1 | ANN | 21

UPDATE adult SET age = 3 WHERE nr = 7 RETURNING *
--> 7 | Cy | 3 | CY

SELECT * FROM adult ORDER BY nr
--> 1 | Ann | 21 | ANN

DELETE FROM adult WHERE nr = 7
--> count 0

DELETE FROM adult a USING person p WHERE p.id = a.nr RETURNING a.loud, p.name
--> ANN | Ann

SELECT id, name, age FROM person ORDER BY id
--> 7 | Cy | 3

CREATE VIEW over_view AS SELECT nr, name AS n FROM adult WHERE nr > 1

INSERT INTO over_view (nr, n) VALUES (20, 'Di') RETURNING *
--> 20 | Di

UPDATE over_view SET n = 'Do' WHERE nr = 20
--> count 0

CREATE VIEW checked AS SELECT id, name, age FROM person WHERE age > 10

INSERT INTO checked (name, age) VALUES ('high', 50) RETURNING id > 0, name
--> TRUE | high

UPDATE checked SET age = 1 WHERE name = 'high'
--> count 1

SELECT table_name, is_insertable_into FROM information_schema.tables WHERE table_schema = 'public' ORDER BY 1
--> adult | YES
--> checked | YES
--> over_view | YES
--> person | YES

## Triggers that call each other
CREATE TABLE a (id int PRIMARY KEY, n int)

CREATE TABLE b (id int PRIMARY KEY, a_id int REFERENCES a ON DELETE CASCADE ON UPDATE CASCADE)

CREATE TABLE log (nr serial, what text)

CREATE FUNCTION note() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO log (what) VALUES (concat_ws(' ', TG_NAME, TG_TABLE_NAME, TG_OP, TG_LEVEL, TG_WHEN, pg_trigger_depth())); RETURN coalesce(NEW, OLD); END $$

CREATE TRIGGER a1 BEFORE INSERT OR UPDATE OR DELETE ON a FOR EACH ROW EXECUTE FUNCTION note()

CREATE TRIGGER a2 AFTER INSERT OR UPDATE OR DELETE ON a FOR EACH STATEMENT EXECUTE FUNCTION note()

CREATE TRIGGER b1 AFTER UPDATE OR DELETE ON b FOR EACH ROW EXECUTE FUNCTION note()

INSERT INTO a VALUES (1, 1), (2, 2)

INSERT INTO b VALUES (10, 1), (11, 1), (12, 2)

UPDATE a SET id = 5 WHERE id = 1
--> count 1

DELETE FROM a
--> count 2

SELECT what FROM log ORDER BY nr
--> a1 a INSERT ROW BEFORE 1
--> a1 a INSERT ROW BEFORE 1
--> a2 a INSERT STATEMENT AFTER 1
--> a1 a UPDATE ROW BEFORE 1
--> a2 a UPDATE STATEMENT AFTER 1
--> b1 b UPDATE ROW AFTER 1
--> b1 b UPDATE ROW AFTER 1
--> a1 a DELETE ROW BEFORE 1
--> a1 a DELETE ROW BEFORE 1
--> a2 a DELETE STATEMENT AFTER 1
--> b1 b DELETE ROW AFTER 1
--> b1 b DELETE ROW AFTER 1
--> b1 b DELETE ROW AFTER 1

CREATE FUNCTION chain() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.n < 4 THEN INSERT INTO a VALUES (NEW.id + 1, NEW.n + 1); END IF; RETURN NULL; END $$

CREATE TRIGGER a3 AFTER INSERT ON a FOR EACH ROW EXECUTE FUNCTION chain()

INSERT INTO a VALUES (100, 1)

SELECT * FROM a ORDER BY id
--> 100 | 1
--> 101 | 2
--> 102 | 3
--> 103 | 4

INSERT INTO a VALUES (103, 9), (100, 9) ON CONFLICT (id) DO UPDATE SET n = excluded.n RETURNING *
--> 103 | 9
--> 100 | 9

MERGE INTO a USING (VALUES (100, 0), (200, 9)) v(i, m) ON a.id = v.i WHEN MATCHED THEN DELETE WHEN NOT MATCHED THEN INSERT VALUES (i, m)
--> count 2

SELECT id, n FROM a ORDER BY id
--> 101 | 2
--> 102 | 3
--> 103 | 9
--> 200 | 9

TRUNCATE a
--> error 0A000

TRUNCATE a CASCADE

SELECT count(*) FROM a
--> 0
