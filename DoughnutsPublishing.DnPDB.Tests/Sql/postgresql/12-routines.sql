## Functions in SQL
CREATE TABLE item (id int PRIMARY KEY, name text NOT NULL, price numeric(10,2), kind text)

INSERT INTO item VALUES (1, 'pen', 1.50, 'office'), (2, 'cup', 4.00, 'home'), (3, 'ink', 9.90, 'office'), (4, 'mat', NULL, 'home')

CREATE FUNCTION add(a int, b int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT a + b $$

SELECT add(1, 2), add(b => 10, a => 5), add(1, NULL)
--> 3 | 15 | NULL

SELECT add('1', 2), add(1::smallint, 2::smallint)
--> 3 | 3

SELECT add(1.5, 2)
--> error 42883

SELECT add(1)
--> error 42883

SELECT add(1, 2, 3)
--> error 42883

SELECT public.add(1, 2), pg_typeof(add(1, 2))::text
--> 3 | integer

SELECT nope.add(1, 2)
--> error 3F000

SELECT id, add(id, 100) FROM item WHERE add(id, 0) > 2 ORDER BY id
--> 3 | 103
--> 4 | 104

CREATE FUNCTION add(a int, b int) RETURNS int LANGUAGE sql AS 'SELECT a - b'
--> error 42723

CREATE OR REPLACE FUNCTION add(a int, b int) RETURNS int LANGUAGE sql AS 'SELECT $1 + $2 + 1000'

SELECT add(1, 2)
--> 1003

CREATE OR REPLACE FUNCTION add(a int, b int) RETURNS bigint LANGUAGE sql AS 'SELECT 1::bigint'
--> error 42P13

CREATE FUNCTION add(a text, b text) RETURNS text LANGUAGE sql AS $$ SELECT a || '+' || b $$

SELECT add('x'::text, 'y'), add(1, 2), add('1', '2')
--> x+y | 1003 | 1+2

DROP FUNCTION add
--> error 42725

DROP FUNCTION add(text, text)

SELECT add('x'::text, 'y')
--> error 42883

DROP FUNCTION add(int, int), nothing(int)
--> error 42883

DROP FUNCTION IF EXISTS nothing(int)

SELECT add(1, 2)
--> 1003

DROP FUNCTION add

SELECT add(1, 2)
--> error 42883

CREATE FUNCTION greet(name text, greeting text DEFAULT 'Hello', mark text = '!') RETURNS text LANGUAGE sql AS $$ SELECT greeting || ' ' || name || mark $$

SELECT greet('Ann'), greet('Ann', 'Hi'), greet('Ann', mark => '?'), greet(mark := '.', name := 'Bob')
--> Hello Ann! | Hi Ann! | Hello Ann? | Hello Bob.

SELECT greet(greeting => 'x')
--> error 42883

CREATE FUNCTION bad(a int DEFAULT 1, b int) RETURNS int LANGUAGE sql AS 'SELECT 1'
--> error 42P13

CREATE FUNCTION twin(a int, OUT twice int, OUT half numeric) LANGUAGE sql AS $$ SELECT a * 2, a / 2.0 $$

SELECT * FROM twin(5)
--> 10 | 2.5000000000000000

SELECT twin(5)::text
--> (10,2.5000000000000000)

SELECT (twin(5)).half
--> 2.5000000000000000

SELECT twice, half FROM twin(7) AS b
--> 14 | 3.5000000000000000

CREATE FUNCTION one(INOUT a int) LANGUAGE sql AS $$ SELECT a + 1 $$

SELECT one(4), * FROM one(8)
--> 5 | 9

CREATE FUNCTION largest(VARIADIC n int[]) RETURNS int LANGUAGE sql AS $$ SELECT max(x) FROM unnest(n) x $$

SELECT largest(1, 5, 3), largest(VARIADIC ARRAY[2, 9])
--> 5 | 9

CREATE FUNCTION strict_add(a int, b int) RETURNS int LANGUAGE sql STRICT AS $$ SELECT coalesce(a, 0) + coalesce(b, 0) $$

SELECT strict_add(1, 2), strict_add(1, NULL)
--> 3 | NULL

CREATE FUNCTION first_of(anyarray) RETURNS anyelement LANGUAGE sql AS $$ SELECT $1[1] $$

SELECT first_of(ARRAY[3, 4]), first_of(ARRAY['a', 'b']), pg_typeof(first_of(ARRAY[1.5]))::text
--> 3 | a | numeric

CREATE FUNCTION bigger(a anyelement, b anyelement) RETURNS anyelement LANGUAGE sql AS $$ SELECT CASE WHEN a > b THEN a ELSE b END $$

SELECT bigger(1, 2), bigger('a'::text, 'b'), bigger(DATE '2024-01-01', '2023-01-01')
--> 2 | b | 2024-01-01

SELECT bigger(1, 'x'::text)
--> error 42883

CREATE FUNCTION of_kind(k text) RETURNS SETOF item LANGUAGE sql STABLE AS $$ SELECT * FROM item WHERE kind = k ORDER BY id $$

SELECT * FROM of_kind('office')
--> 1 | pen | 1.50 | office
--> 3 | ink | 9.90 | office

SELECT name FROM of_kind('home') WHERE price IS NOT NULL
--> cup

SELECT i.name, k.name FROM item i JOIN of_kind('office') k ON k.id > i.id ORDER BY 1, 2
--> cup | ink
--> pen | ink

CREATE FUNCTION prices(low numeric) RETURNS TABLE (label text, cost numeric) LANGUAGE sql AS $$ SELECT name, price FROM item WHERE price >= low ORDER BY price $$

SELECT * FROM prices(2)
--> cup | 4.00
--> ink | 9.90

SELECT label, cost * 2 AS double FROM prices(0) p WHERE p.cost < 5
--> pen | 3.00
--> cup | 8.00

SELECT kind, p.label FROM (VALUES ('a', 4), ('b', 9)) v(kind, m), LATERAL prices(m) p ORDER BY 1, 2
--> a | cup
--> a | ink
--> b | ink

CREATE FUNCTION names() RETURNS SETOF text LANGUAGE sql AS $$ SELECT name FROM item ORDER BY name $$

SELECT names()
--> cup
--> ink
--> mat
--> pen

SELECT * FROM names()
--> cup
--> ink
--> mat
--> pen

SELECT n FROM names() WITH ORDINALITY AS t(n, i) WHERE i > 2
--> mat
--> pen

SELECT id, names() FROM item WHERE id = 1
--> 1 | cup
--> 1 | ink
--> 1 | mat
--> 1 | pen

CREATE FUNCTION cheapest() RETURNS item LANGUAGE sql AS $$ SELECT * FROM item ORDER BY price LIMIT 1 $$

SELECT * FROM cheapest()
--> 1 | pen | 1.50 | office

SELECT cheapest()::text
--> (1,pen,1.50,office)

SELECT (cheapest()).name
--> pen

SELECT count(*) FROM of_kind('nothing')
--> 0

CREATE FUNCTION no_rows() RETURNS int LANGUAGE sql AS $$ SELECT id FROM item WHERE id = 99 $$

SELECT no_rows()
--> NULL

SELECT * FROM no_rows()
--> NULL

CREATE FUNCTION first_row() RETURNS int LANGUAGE sql AS $$ SELECT id FROM item ORDER BY id DESC $$

SELECT first_row()
--> 4

CREATE FUNCTION label(i item) RETURNS text LANGUAGE sql AS $$ SELECT i.name || ':' || i.kind $$

SELECT label(item) FROM item WHERE id = 1
--> pen:office

SELECT label(i) FROM item i WHERE id < 3 ORDER BY id
--> pen:office
--> cup:home

SELECT i.label FROM item i WHERE id = 2
--> cup:home

CREATE FUNCTION add_item(n text, p numeric) RETURNS int LANGUAGE sql AS $$ INSERT INTO item SELECT max(id) + 1, n, p, 'new' FROM item RETURNING id $$

SELECT add_item('box', 3)
--> 5

SELECT add_item('bag', 7), add_item('bat', 8)
--> 6 | 7

SELECT id, name FROM item WHERE kind = 'new' ORDER BY id
--> 5 | box
--> 6 | bag
--> 7 | bat

CREATE FUNCTION clean() RETURNS void LANGUAGE sql AS $$ DELETE FROM item WHERE kind = 'new'; $$

SELECT clean()
--> NULL

SELECT count(*) FROM item
--> 4

CREATE FUNCTION several() RETURNS int LANGUAGE sql AS $$ UPDATE item SET price = 1 WHERE id = 4; DELETE FROM item WHERE id = 1; SELECT count(*)::int FROM item; $$

SELECT several(), (SELECT count(*) FROM item)
--> 3 | 4

SELECT * FROM item ORDER BY id
--> 2 | cup | 4.00 | home
--> 3 | ink | 9.90 | office
--> 4 | mat | 1.00 | home

CREATE FUNCTION frozen() RETURNS void LANGUAGE sql STABLE AS $$ DELETE FROM item $$

SELECT frozen()
--> error 0A000

SELECT count(*) FROM item
--> 3

SELECT add_item(NULL, 1)
--> error 23502

SELECT count(*) FROM item
--> 3

CREATE FUNCTION f1() RETURNS int LANGUAGE sql AS $$ SELECT 'x'::text $$
--> error 42P13

CREATE FUNCTION f2() RETURNS int LANGUAGE sql AS $$ SELECT nothing FROM item $$
--> error 42703

CREATE FUNCTION f3() RETURNS int LANGUAGE sql AS $$ SELECT 1 FROM nowhere $$
--> error 42P01

CREATE FUNCTION f4() RETURNS int LANGUAGE sql AS $$ SELEC 1 $$
--> error 42601

CREATE FUNCTION f5() RETURNS int LANGUAGE sql AS $$ SELECT 1, 2 $$
--> error 42P13

CREATE FUNCTION f6() RETURNS int LANGUAGE sql AS $$ $$
--> error 42P13

CREATE FUNCTION f7() RETURNS nosuchtype LANGUAGE sql AS $$ SELECT 1 $$
--> error 42704

CREATE FUNCTION f8() RETURNS int LANGUAGE cobol AS $$ SELECT 1 $$
--> error 42704

CREATE FUNCTION f9() LANGUAGE sql AS $$ SELECT 1 $$
--> error 42P13

CREATE FUNCTION f10(a int, a int) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$
--> error 42P13

CREATE FUNCTION f11() RETURNS int LANGUAGE sql RETURN 42

SELECT f11()
--> 42

CREATE FUNCTION f13() RETURNS bigint LANGUAGE sql AS $$ SELECT 1 $$

SELECT f13(), pg_typeof(f13())::text
--> 1 | bigint

CREATE FUNCTION price_of(id int) RETURNS numeric LANGUAGE sql AS $$ SELECT price FROM item WHERE item.id = price_of.id $$

SELECT price_of(2), price_of(99)
--> 4.00 | NULL

CREATE FUNCTION all_of(id int) RETURNS bigint LANGUAGE sql AS $$ SELECT count(*) FROM item WHERE id = id $$

SELECT all_of(2)
--> 3

CREATE FUNCTION tax(p numeric) RETURNS numeric LANGUAGE sql IMMUTABLE AS $$ SELECT round(p * 0.2, 2) $$

CREATE TABLE sale (id serial PRIMARY KEY, net numeric CHECK (tax(net) < 100), gross numeric GENERATED ALWAYS AS (net + tax(net)) STORED, note text DEFAULT greet('you'))

INSERT INTO sale (net) VALUES (10) RETURNING *
--> 1 | 10 | 12.00 | Hello you!

INSERT INTO sale (net) VALUES (1000)
--> error 23514

CREATE INDEX sale_tax ON sale (tax(net))

SELECT id FROM sale WHERE tax(net) = 2
--> 1

CREATE VIEW taxed AS SELECT id, tax(net) AS tax FROM sale

SELECT * FROM taxed
--> 1 | 2.00

DROP FUNCTION tax(numeric)
--> error 2BP01

DROP FUNCTION greet(text, text, text)
--> error 2BP01

DROP FUNCTION tax(numeric) CASCADE

SELECT * FROM taxed
--> error 42P01

SELECT column_name FROM information_schema.columns WHERE table_name = 'sale' ORDER BY 1
--> id
--> net
--> note

ALTER FUNCTION names() RENAME TO item_names

SELECT count(*) FROM item_names()
--> 3

ALTER FUNCTION item_names() OWNER TO postgres

CREATE SCHEMA tools

ALTER FUNCTION item_names() SET SCHEMA tools

SELECT count(*) FROM tools.item_names()
--> 3

SELECT count(*) FROM item_names()
--> error 42883

SELECT proname, prokind, pronargs, provolatile, proisstrict, proretset, pg_get_function_arguments(oid), pg_get_function_result(oid), pg_get_function_identity_arguments(oid) FROM pg_proc WHERE proname IN ('of_kind', 'strict_add', 'twin', 'prices', 'largest', 'bigger', 'one') ORDER BY 1
--> bigger | f | 2 | v | FALSE | FALSE | a anyelement, b anyelement | anyelement | a anyelement, b anyelement
--> largest | f | 1 | v | FALSE | FALSE | VARIADIC n integer[] | integer | VARIADIC n integer[]
--> of_kind | f | 1 | s | FALSE | TRUE | k text | SETOF item | k text
--> one | f | 1 | v | FALSE | FALSE | INOUT a integer | integer | INOUT a integer
--> prices | f | 1 | v | FALSE | TRUE | low numeric | TABLE(label text, cost numeric) | low numeric
--> strict_add | f | 2 | v | TRUE | FALSE | a integer, b integer | integer | a integer, b integer
--> twin | f | 1 | v | FALSE | FALSE | a integer, OUT twice integer, OUT half numeric | record | a integer, OUT twice integer, OUT half numeric

SELECT routine_name, routine_type, data_type FROM information_schema.routines WHERE routine_schema = 'public' AND routine_name IN ('of_kind', 'strict_add', 'twin', 'clean') ORDER BY 1
--> clean | FUNCTION | void
--> of_kind | FUNCTION | USER-DEFINED
--> strict_add | FUNCTION | integer
--> twin | FUNCTION | record

SELECT 'strict_add'::regproc::text, 'strict_add(int,int)'::regprocedure::text
--> strict_add | strict_add(integer,integer)

SELECT to_regproc('nothing'), 'nothing'::regproc
--> error 42883

DROP SCHEMA tools
--> error 2BP01

DROP SCHEMA tools CASCADE

## Functions called with their schema
CREATE SCHEMA app

CREATE FUNCTION app.key(t text) RETURNS text LANGUAGE sql IMMUTABLE AS $$ SELECT lower(t) $$

CREATE TABLE app.t (a text)

CREATE INDEX ON app.t (app.key(a))

SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = 'app'
--> t_key_idx | CREATE INDEX t_key_idx ON app.t USING btree (app.key(a))

SELECT app.key('X'), app.key(1)
--> error 42883

SELECT app.missing(1)
--> error 42883

SELECT none.missing(1)
--> error 3F000

SELECT pg_catalog.lower('X'), pg_catalog.missing()
--> error 42883

SELECT * FROM app.key('Y')
--> y

SELECT * FROM app.missing()
--> error 42883

SET check_function_bodies = false

SHOW check_function_bodies
--> off

SET check_function_bodies = maybe
--> error 22023

CREATE FUNCTION app.later() RETURNS bigint LANGUAGE sql AS $$ SELECT count(*) FROM soon $$

CREATE FUNCTION app.later2() RETURNS int LANGUAGE plpgsql AS $$ DECLARE r soon%ROWTYPE; BEGIN SELECT * INTO r FROM soon; RETURN r.n; END $$

SELECT app.later()
--> error 42P01

SELECT app.later2()
--> error 42P01

CREATE TABLE app.soon (n int)

INSERT INTO app.soon VALUES (4)

SELECT app.later2()
--> error 42P01

SET search_path = app

SELECT later(), later2()
--> 1 | 4

SET search_path = public

ALTER FUNCTION app.later2() SET search_path = app

SELECT app.later2()
--> 4

ALTER FUNCTION app.later2 RESET ALL

SELECT app.later2()
--> error 42P01

ALTER FUNCTION app.key(text) STRICT STABLE SECURITY DEFINER

SELECT proisstrict, provolatile FROM pg_proc WHERE proname = 'key'
--> TRUE | s

ALTER FUNCTION app.key(text) CALLED ON NULL INPUT IMMUTABLE COST 10

SELECT proisstrict, provolatile FROM pg_proc WHERE proname = 'key'
--> FALSE | i

ALTER FUNCTION app.key(int) IMMUTABLE
--> error 42883

ALTER FUNCTION app.key(text) AS 'SELECT 1'
--> error 42601

CREATE FUNCTION app.typed(a app.soon.n%TYPE) RETURNS app.soon.n%TYPE LANGUAGE sql AS $$ SELECT a + 1 $$

SELECT app.typed(1), pg_get_function_arguments('app.typed'::regproc)
--> 2 | a integer

DROP TABLE app.soon

SELECT app.typed(1)
--> 2
