## Variables, conditions and loops
CREATE TABLE item (id int PRIMARY KEY, name text NOT NULL, price numeric(10,2), kind text)

INSERT INTO item VALUES (1, 'pen', 1.50, 'office'), (2, 'cup', 4.00, 'home'), (3, 'ink', 9.90, 'office'), (4, 'mat', NULL, 'home')

CREATE FUNCTION fact(n int) RETURNS bigint LANGUAGE plpgsql AS $$
BEGIN
  IF n <= 1 THEN RETURN 1; END IF;
  RETURN n * fact(n - 1);
END $$

SELECT fact(5), fact(20), fact(0)
--> 120 | 2432902008176640000 | 1

SELECT fact(25)
--> error 22003

CREATE FUNCTION size_of(n numeric) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
  answer text := 'unknown';
BEGIN
  IF n < 2 THEN answer := 'small';
  ELSIF n < 5 THEN answer = 'medium';
  ELSEIF n >= 5 THEN
    answer := 'large';
  END IF;
  RETURN answer;
END;
$$

SELECT name, size_of(price) FROM item ORDER BY id
--> pen | small
--> cup | medium
--> ink | large
--> mat | unknown

CREATE FUNCTION loops(top int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
  s text := '';
  n int := 0;
  c CONSTANT int := 2;
BEGIN
  FOR i IN 1..top LOOP s := s || i || ','; END LOOP;
  s := s || '|';
  FOR i IN REVERSE top..1 BY 2 LOOP s := s || i || ','; END LOOP;
  s := s || '|';
  WHILE n < top LOOP
    n := n + 1;
    CONTINUE WHEN n = c;
    s := s || n || ',';
  END LOOP;
  s := s || '|';
  LOOP
    n := n - 1;
    EXIT WHEN n < 1;
    s := s || n;
  END LOOP;
  <<outer>>
  FOR i IN 1..3 LOOP
    FOR j IN 1..3 LOOP
      CONTINUE outer WHEN j = 2;
      EXIT outer WHEN i = 3;
      s := s || '(' || i || j || ')';
    END LOOP;
  END LOOP;
  RETURN s;
END $$

SELECT loops(4)
--> 1,2,3,4,|4,2,|1,3,4,|321(11)(21)

CREATE FUNCTION in_case(n int) RETURNS text LANGUAGE plpgsql AS $$
BEGIN
  CASE n
    WHEN 1 THEN RETURN 'one';
    WHEN 2, 3 THEN RETURN 'few';
    ELSE NULL;
  END CASE;
  CASE WHEN n > 100 THEN RETURN 'many'; WHEN n > 10 THEN RETURN 'some'; END CASE;
  RETURN 'never';
END $$

SELECT in_case(1), in_case(3), in_case(50), in_case(500)
--> one | few | some | many

SELECT in_case(5)
--> error 20000

CREATE FUNCTION total(items int[]) RETURNS int LANGUAGE plpgsql AS $$
DECLARE x int; sum int := 0;
BEGIN
  FOREACH x IN ARRAY items LOOP
    IF x IS NULL THEN CONTINUE; END IF;
    sum := sum + x;
  END LOOP;
  items[1] := 100;
  RETURN sum + items[1] + coalesce(array_length(items, 1), 0);
END $$

SELECT total(ARRAY[1, 2, NULL, 4]), total('{}')
--> 111 | 101

SELECT total(NULL)
--> error 22004

CREATE FUNCTION no_return(n int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN n := n + 1; END $$

SELECT no_return(1)
--> error 2F005

CREATE FUNCTION constant() RETURNS int LANGUAGE plpgsql AS $$ DECLARE c CONSTANT int := 1; BEGIN c := 2; RETURN c; END $$
--> error 22005

CREATE FUNCTION not_null(n int) RETURNS int LANGUAGE plpgsql AS $$ DECLARE c int NOT NULL := 1; BEGIN c := n; RETURN c; END $$

SELECT not_null(5)
--> 5

SELECT not_null(NULL)
--> error 22004

CREATE FUNCTION types() RETURNS text LANGUAGE plpgsql AS $$
DECLARE a int := '5'; b text := 7; c int := 2.5; d varchar(3); e numeric(5,1) := 1.26; f date := '2024-02-01'; g boolean := 'yes';
BEGIN
  d := 'abc';
  RETURN a || b || c || d || e || f || g;
END $$

SELECT types()
--> 573abc1.32024-02-01true

CREATE FUNCTION too_long() RETURNS text LANGUAGE plpgsql AS $$ DECLARE d varchar(3); BEGIN d := 'abcd'; RETURN d; END $$

SELECT too_long()
--> error 22001

CREATE FUNCTION not_a_number(t text) RETURNS int LANGUAGE plpgsql AS $$ DECLARE d int; BEGIN d := t; RETURN d; END $$

SELECT not_a_number('12')
--> 12

SELECT not_a_number('x')
--> error 22P02

CREATE FUNCTION blocks() RETURNS text LANGUAGE plpgsql AS $$
<<top>>
DECLARE x int := 1; y text;
BEGIN
  DECLARE x int := 2;
  BEGIN
    y := x || '-' || top.x;
    top.x := 5;
  END;
  RETURN y || '-' || x;
END $$

SELECT blocks()
--> 2-1-5

CREATE FUNCTION endless(n int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN endless(n + 1); END $$

SELECT endless(1)
--> error 54001

## Rows in variables
CREATE TABLE item (id int PRIMARY KEY, name text NOT NULL, price numeric(10,2), kind text)

INSERT INTO item VALUES (1, 'pen', 1.50, 'office'), (2, 'cup', 4.00, 'home'), (3, 'ink', 9.90, 'office'), (4, 'mat', NULL, 'home')

CREATE FUNCTION describe(p_id int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE r item%ROWTYPE; n item.name%TYPE; q record; cnt int;
BEGIN
  SELECT * INTO r FROM item WHERE id = p_id;
  IF NOT FOUND THEN RETURN 'nothing: ' || coalesce(r.name, '-'); END IF;
  SELECT name INTO n FROM item WHERE id = p_id;
  SELECT i.id AS nr, upper(i.name) AS big INTO q FROM item i WHERE i.id = p_id;
  SELECT count(*) INTO cnt FROM item;
  RETURN r.name || n || q.nr || q.big || cnt;
END $$

SELECT describe(2), describe(99)
--> cupcup2CUP4 | nothing: -

CREATE FUNCTION two_values(OUT a int, OUT b text) LANGUAGE plpgsql AS $$
BEGIN
  SELECT id, name INTO a, b FROM item ORDER BY id DESC LIMIT 1;
  a := a * 10;
END $$

SELECT * FROM two_values()
--> 40 | mat

CREATE FUNCTION strict_name(k text) RETURNS text LANGUAGE plpgsql AS $$
DECLARE n text;
BEGIN
  SELECT name INTO STRICT n FROM item WHERE kind = k;
  RETURN n;
END $$

SELECT strict_name('home')
--> error P0003

SELECT strict_name('nothing')
--> error P0002

CREATE FUNCTION unset() RETURNS text LANGUAGE plpgsql AS $$ DECLARE r record; BEGIN RETURN r.name; END $$

SELECT unset()
--> error 55000

CREATE FUNCTION wrong_field() RETURNS text LANGUAGE plpgsql AS $$ DECLARE r record; BEGIN SELECT 1 AS a INTO r; RETURN r.b; END $$

SELECT wrong_field()
--> error 42703

CREATE FUNCTION ambiguous(id int) RETURNS text LANGUAGE plpgsql AS $$ DECLARE n text; BEGIN SELECT name INTO n FROM item WHERE id = id; RETURN n; END $$

SELECT ambiguous(1)
--> error 42702

CREATE FUNCTION unambiguous(id int) RETURNS text LANGUAGE plpgsql AS $$ DECLARE n text; BEGIN SELECT name INTO n FROM item i WHERE i.id = unambiguous.id; RETURN n; END $$

SELECT unambiguous(1)
--> pen

CREATE FUNCTION column_wins(id int) RETURNS bigint LANGUAGE plpgsql AS $$
#variable_conflict use_column
DECLARE n bigint; BEGIN SELECT count(*) INTO n FROM item WHERE id = id; RETURN n; END $$

SELECT column_wins(1)
--> 4

CREATE FUNCTION all_names() RETURNS text LANGUAGE plpgsql AS $$
DECLARE r record; s text := ''; n text; p numeric;
BEGIN
  FOR r IN SELECT * FROM item ORDER BY id LOOP
    s := s || r.name || coalesce(r.price::text, '?') || ';';
    IF r.id = 3 THEN EXIT; END IF;
  END LOOP;
  FOR n, p IN SELECT name, price FROM item WHERE price > 2 ORDER BY 1 LOOP
    s := s || n || p;
  END LOOP;
  FOR r IN SELECT * FROM item WHERE false LOOP s := 'never'; END LOOP;
  IF NOT FOUND THEN s := s || '.'; END IF;
  RETURN s;
END $$

SELECT all_names()
--> pen1.50;cup4.00;ink9.90;cup4.00ink9.90.

CREATE FUNCTION change_row() RETURNS item LANGUAGE plpgsql AS $$
DECLARE r item;
BEGIN
  SELECT * INTO r FROM item WHERE id = 1;
  r.name := 'new ' || r.name;
  r.price := '3';
  RETURN r;
END $$

SELECT * FROM change_row()
--> 1 | new pen | 3.00 | office

SELECT (change_row()).name
--> new pen

CREATE FUNCTION row_as_text() RETURNS text LANGUAGE plpgsql AS $$ DECLARE r record; BEGIN SELECT id, name, price INTO r FROM item WHERE id = 4; RETURN r::text || row_to_json(r)::text; END $$

SELECT row_as_text()
--> (4,mat,){"id":4,"name":"mat","price":null}

CREATE FUNCTION make_row(n text) RETURNS item LANGUAGE plpgsql AS $$ DECLARE r item; BEGIN r := ROW(9, n, 1, 'made'); INSERT INTO item SELECT r.*; INSERT INTO item VALUES (r.id + 1, r.name, r.price, r.kind); RETURN r; END $$

SELECT * FROM make_row('box')
--> 9 | box | 1.00 | made

SELECT * FROM item WHERE id > 8 ORDER BY id
--> 9 | box | 1.00 | made
--> 10 | box | 1.00 | made

## Rows as a result
CREATE TABLE item (id int PRIMARY KEY, name text NOT NULL, price numeric(10,2), kind text)

INSERT INTO item VALUES (1, 'pen', 1.50, 'office'), (2, 'cup', 4.00, 'home'), (3, 'ink', 9.90, 'office'), (4, 'mat', NULL, 'home')

CREATE FUNCTION squares(n int) RETURNS SETOF int LANGUAGE plpgsql AS $$ BEGIN FOR i IN 1..n LOOP RETURN NEXT i * i; END LOOP; RETURN; END $$

SELECT * FROM squares(3)
--> 1
--> 4
--> 9

SELECT squares(2)
--> 1
--> 4

SELECT sum(s) FROM squares(4) s
--> 30

CREATE FUNCTION find_items(k text, OUT nr int, OUT label text) RETURNS SETOF record LANGUAGE plpgsql AS $$
BEGIN
  FOR nr, label IN SELECT id, name FROM item WHERE kind = k ORDER BY id LOOP
    label := upper(label);
    RETURN NEXT;
  END LOOP;
END $$

SELECT * FROM find_items('home')
--> 2 | CUP
--> 4 | MAT

CREATE FUNCTION listed(k text) RETURNS TABLE (nr int, label text) LANGUAGE plpgsql AS $$
BEGIN
  RETURN QUERY SELECT id, name FROM item WHERE kind = k ORDER BY id;
  IF FOUND THEN RETURN QUERY SELECT 0, 'found'; END IF;
  nr := 99; label := 'end';
  RETURN NEXT;
END $$

SELECT * FROM listed('office')
--> 1 | pen
--> 3 | ink
--> 0 | found
--> 99 | end

SELECT * FROM listed('nothing')
--> 99 | end

CREATE FUNCTION whole(k text) RETURNS SETOF item LANGUAGE plpgsql AS $$
DECLARE r item;
BEGIN
  FOR r IN SELECT * FROM item WHERE kind = k ORDER BY id LOOP r.name := r.name || '!'; RETURN NEXT r; END LOOP;
  RETURN QUERY EXECUTE 'SELECT * FROM item WHERE id = $1' USING 1;
END $$

SELECT * FROM whole('home')
--> 2 | cup! | 4.00 | home
--> 4 | mat! | NULL | home
--> 1 | pen | 1.50 | office

CREATE FUNCTION wrong_types() RETURNS TABLE (a int) LANGUAGE plpgsql AS $$ BEGIN RETURN QUERY SELECT name FROM item; END $$

SELECT * FROM wrong_types()
--> error 42804

CREATE FUNCTION wrong_count() RETURNS TABLE (a int) LANGUAGE plpgsql AS $$ BEGIN RETURN QUERY SELECT id, id FROM item; END $$

SELECT * FROM wrong_count()
--> error 42804

CREATE FUNCTION same_name() RETURNS TABLE (id int, name text) LANGUAGE plpgsql AS $$ BEGIN RETURN QUERY SELECT id, name FROM item; END $$

SELECT * FROM same_name()
--> error 42702

CREATE FUNCTION any_record(n int) RETURNS SETOF record LANGUAGE plpgsql AS $$ BEGIN RETURN QUERY SELECT id, name FROM item WHERE id <= n ORDER BY id; END $$

SELECT * FROM any_record(2) AS t(a int, b text)
--> 1 | pen
--> 2 | cup

SELECT * FROM any_record(2)
--> error 42601

## Dynamic statements
CREATE TABLE item (id int PRIMARY KEY, name text NOT NULL, price numeric(10,2), kind text)

INSERT INTO item VALUES (1, 'pen', 1.50, 'office'), (2, 'cup', 4.00, 'home'), (3, 'ink', 9.90, 'office'), (4, 'mat', NULL, 'home')

CREATE FUNCTION count_of(t text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint;
BEGIN
  EXECUTE format('SELECT count(*) FROM %I', t) INTO n;
  RETURN n;
END $$

SELECT count_of('item')
--> 4

SELECT count_of('no such')
--> error 42P01

CREATE FUNCTION dynamic(k text, low int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE r record; s text := ''; n int;
BEGIN
  FOR r IN EXECUTE 'SELECT * FROM item WHERE kind = $1 AND id > $2 ORDER BY id' USING k, low LOOP s := s || r.name; END LOOP;
  EXECUTE 'UPDATE item SET price = 0 WHERE kind = $1' USING k;
  GET DIAGNOSTICS n = ROW_COUNT;
  RETURN s || n;
END $$

SELECT dynamic('office', 1)
--> ink2

SELECT id, price FROM item ORDER BY id
--> 1 | 0.00
--> 2 | 4.00
--> 3 | 0.00
--> 4 | NULL

CREATE FUNCTION make_table(t text) RETURNS void LANGUAGE plpgsql AS $$ BEGIN EXECUTE 'CREATE TABLE ' || quote_ident(t) || ' (a int)'; EXECUTE 'INSERT INTO ' || t || ' VALUES (1), (2)'; END $$

SELECT make_table('made')
--> NULL

SELECT * FROM made
--> 1
--> 2

CREATE FUNCTION null_command() RETURNS void LANGUAGE plpgsql AS $$ BEGIN EXECUTE NULL; END $$

SELECT null_command()
--> error 22004

CREATE FUNCTION fetch_all() RETURNS text LANGUAGE plpgsql AS $$
DECLARE c CURSOR FOR SELECT name FROM item ORDER BY id; d CURSOR (k text) FOR SELECT id FROM item WHERE kind = k ORDER BY id; r refcursor; n text; s text := ''; i int;
BEGIN
  OPEN c;
  LOOP
    FETCH c INTO n;
    EXIT WHEN NOT FOUND;
    s := s || n;
  END LOOP;
  CLOSE c;
  FOR x IN d('home') LOOP s := s || x.id; END LOOP;
  OPEN d(k := 'office');
  FETCH d INTO i;
  CLOSE d;
  OPEN r FOR SELECT name FROM item ORDER BY name;
  FETCH NEXT FROM r INTO n;
  s := s || i || n;
  MOVE r;
  FETCH r INTO n;
  RETURN s || n;
END $$

SELECT fetch_all()
--> pencupinkmat241cupmat

CREATE FUNCTION performs() RETURNS text LANGUAGE plpgsql AS $$
DECLARE a boolean; b boolean; n int;
BEGIN
  PERFORM 1 FROM item WHERE id = 1; a := FOUND;
  PERFORM id FROM item WHERE id = 99; b := FOUND;
  UPDATE item SET kind = 'x' WHERE id < 3;
  GET DIAGNOSTICS n := ROW_COUNT;
  RETURN a || '/' || b || '/' || n || '/' || FOUND;
END $$

SELECT performs()
--> true/false/2/true

CREATE FUNCTION inserts(p_name text) RETURNS int LANGUAGE plpgsql AS $$
DECLARE new_id int; old_name text;
BEGIN
  INSERT INTO item (id, name) VALUES ((SELECT max(id) + 1 FROM item), p_name) RETURNING id INTO new_id;
  UPDATE item SET name = name || new_id WHERE id = 1 RETURNING name INTO old_name;
  DELETE FROM item WHERE id = 2;
  RETURN new_id;
END $$

SELECT inserts('new')
--> 5

SELECT id, name FROM item ORDER BY id
--> 1 | pen5
--> 3 | ink
--> 4 | mat
--> 5 | new

CREATE FUNCTION no_target() RETURNS int LANGUAGE plpgsql AS $$ BEGIN SELECT 1; RETURN 1; END $$

SELECT no_target()
--> error 42601

## Errors and how to handle them
CREATE TABLE item (id int PRIMARY KEY, name text NOT NULL, price numeric(10,2) CHECK (price > 0))

INSERT INTO item VALUES (1, 'pen', 1.50)

CREATE FUNCTION try_insert(p_id int, p_name text, p numeric) RETURNS text LANGUAGE plpgsql AS $$
BEGIN
  INSERT INTO item VALUES (100 + p_id, 'before', 1);
  INSERT INTO item VALUES (p_id, p_name, p);
  RETURN 'ok';
EXCEPTION
  WHEN unique_violation THEN RETURN 'unique ' || SQLSTATE;
  WHEN not_null_violation OR check_violation THEN RETURN 'invalid ' || SQLSTATE;
  WHEN SQLSTATE '22003' THEN RETURN 'range';
END $$

SELECT try_insert(1, 'x', 1)
--> unique 23505

SELECT try_insert(2, NULL, 1), try_insert(3, 'x', -1), try_insert(4, 'x', 1e12)
--> invalid 23502 | invalid 23514 | range

SELECT try_insert(5, 'cup', 2)

SELECT * FROM item ORDER BY id
--> 1 | pen | 1.50
--> 5 | cup | 2.00
--> 105 | before | 1.00

CREATE FUNCTION divide(a int, b int) RETURNS int LANGUAGE plpgsql AS $$
BEGIN
  RETURN a / b;
EXCEPTION WHEN division_by_zero THEN
  RAISE NOTICE 'no division of % by zero', a;
  RETURN NULL;
END $$

SELECT divide(6, 3)
--> 2

SELECT divide(6, 0)
--> NULL
--> ! no division of 6 by zero

CREATE FUNCTION fail(kind int) RETURNS int LANGUAGE plpgsql AS $$
BEGIN
  IF kind = 1 THEN RAISE EXCEPTION 'number % and %%', kind;
  ELSIF kind = 2 THEN RAISE EXCEPTION 'own state' USING ERRCODE = 'AB123', HINT = 'a hint', DETAIL = 'a detail';
  ELSIF kind = 3 THEN RAISE EXCEPTION USING ERRCODE = 'unique_violation', MESSAGE = 'twice';
  ELSIF kind = 4 THEN RAISE unique_violation;
  ELSIF kind = 5 THEN RAISE SQLSTATE '22012';
  ELSIF kind = 6 THEN RAISE 'plain';
  ELSIF kind = 7 THEN ASSERT 1 = 2, 'must be';
  END IF;
  RETURN 0;
END $$

SELECT fail(1)
--> error P0001

SELECT fail(2)
--> error AB123

SELECT fail(3)
--> error 23505

SELECT fail(4)
--> error 23505

SELECT fail(5)
--> error 22012

SELECT fail(6)
--> error P0001

SELECT fail(7)
--> error P0004

CREATE FUNCTION caught(kind int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE a text; b text; c text; d text;
BEGIN
  PERFORM fail(kind);
  RETURN 'fine';
EXCEPTION WHEN OTHERS THEN
  GET STACKED DIAGNOSTICS a = RETURNED_SQLSTATE, b = MESSAGE_TEXT, c = PG_EXCEPTION_HINT, d = PG_EXCEPTION_DETAIL;
  RETURN a || '|' || b || '|' || c || '|' || d || '|' || (SQLERRM = b);
END $$

SELECT caught(0), caught(1), caught(2), caught(3), caught(4), caught(5), caught(6)
--> fine | P0001|number 1 and %|||true | AB123|own state|a hint|a detail|true | 23505|twice|||true | 23505|unique_violation|||true | 22012|22012|||true | P0001|plain|||true

CREATE FUNCTION again() RETURNS text LANGUAGE plpgsql AS $$
BEGIN
  BEGIN
    PERFORM fail(2);
  EXCEPTION WHEN SQLSTATE 'AB123' THEN
    RAISE NOTICE 'seen %', SQLERRM;
    RAISE;
  END;
  RETURN 'never';
END $$

SELECT again()
--> error AB123

CREATE FUNCTION not_caught() RETURNS text LANGUAGE plpgsql AS $$ BEGIN PERFORM 1 / 0; RETURN 'x'; EXCEPTION WHEN unique_violation THEN RETURN 'y'; END $$

SELECT not_caught()
--> error 22012

CREATE FUNCTION too_few() RETURNS void LANGUAGE plpgsql AS $$ BEGIN RAISE NOTICE 'a % b %', 1; END $$
--> error 42601

CREATE FUNCTION messages() RETURNS void LANGUAGE plpgsql AS $$ DECLARE r record; BEGIN RAISE NOTICE 'one'; RAISE INFO 'two %, % and %', 2, 'x'::text, NULL::int; RAISE WARNING 'three'; RAISE DEBUG 'four'; SELECT 1 AS a, 'b' AS b INTO r; RAISE NOTICE '% %', r, ARRAY[1,2]; END $$

SELECT messages()
--> NULL
--> ! one
--> ! two 2, x and <NULL>
--> ! three
--> ! (1,b) {1,2}

## What cannot be created
CREATE FUNCTION g1() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN 1 $$
--> error 42601

CREATE FUNCTION g2() RETURNS int LANGUAGE plpgsql AS $$ BEGIN x := 1; END $$
--> error 42601

CREATE FUNCTION g3() RETURNS int LANGUAGE plpgsql AS $$ BEGIN IF true THEN RETURN 1; END $$
--> error 42601

CREATE FUNCTION g4() RETURNS int LANGUAGE plpgsql AS $$ DECLARE a int; a int; BEGIN RETURN 1; END $$
--> error 42601

CREATE FUNCTION g5() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN; END $$
--> error 42601

CREATE FUNCTION g6() RETURNS void LANGUAGE plpgsql AS $$ BEGIN RETURN 1; END $$
--> error 42804

CREATE FUNCTION g7() RETURNS int LANGUAGE plpgsql AS $$ BEGIN EXIT; RETURN 1; END $$
--> error 42601

CREATE FUNCTION g8() RETURNS int LANGUAGE plpgsql AS $$ DECLARE a nosuch; BEGIN RETURN 1; END $$
--> error 42704

CREATE FUNCTION g9() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN nothing; END $$

SELECT g9()
--> error 42703

CREATE FUNCTION g10() RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN (SELECT max(x) FROM nowhere); END $$

SELECT g10()
--> error 42P01

CREATE FUNCTION g11() RETURNS int LANGUAGE plpgsql AS $$ BEGIN BEGIN RETURN 1; EXCEPTION WHEN no_such_condition THEN RETURN 2; END; END $$
--> error 42704
