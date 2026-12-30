## An audit trail
CREATE TABLE account (id int GENERATED ALWAYS AS IDENTITY PRIMARY KEY, owner text NOT NULL, balance numeric(12,2) NOT NULL DEFAULT 0, tags text[] DEFAULT '{}', updated_at timestamptz)

CREATE TABLE audit (id bigserial PRIMARY KEY, table_name text, operation char(1), row_id int, old_data jsonb, new_data jsonb, changed jsonb, by_user text DEFAULT current_user)

CREATE OR REPLACE FUNCTION audit_row() RETURNS trigger AS $body$
DECLARE
  v_old jsonb;
  v_new jsonb;
  v_diff jsonb := '{}';
  k text;
BEGIN
  IF TG_OP = 'UPDATE' THEN
    v_old := to_jsonb(OLD) - 'updated_at'; v_new := to_jsonb(NEW) - 'updated_at';
    IF v_old = v_new THEN RETURN NULL; END IF;
    FOR k IN SELECT jsonb_object_keys(v_new) LOOP
      IF v_old -> k IS DISTINCT FROM v_new -> k THEN v_diff := v_diff || jsonb_build_object(k, v_new -> k); END IF;
    END LOOP;
    INSERT INTO audit (table_name, operation, row_id, old_data, new_data, changed) VALUES (TG_TABLE_NAME, 'U', NEW.id, v_old, v_new, v_diff);
  ELSIF TG_OP = 'DELETE' THEN
    INSERT INTO audit (table_name, operation, row_id, old_data) VALUES (TG_TABLE_SCHEMA || '.' || TG_RELNAME, 'D', OLD.id, row_to_json(OLD)::jsonb);
  ELSE
    INSERT INTO audit (table_name, operation, row_id, new_data) SELECT TG_RELNAME, left(TG_OP, 1), NEW.id, to_jsonb(NEW.*);
  END IF;
  RETURN NULL;
END;
$body$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE FUNCTION touch() RETURNS trigger LANGUAGE plpgsql AS $$ begin new.updated_at = now(); return new; end; $$

CREATE TRIGGER account_audit AFTER INSERT OR UPDATE OR DELETE ON account FOR EACH ROW EXECUTE PROCEDURE audit_row()

CREATE TRIGGER account_touch BEFORE UPDATE ON account FOR EACH ROW EXECUTE PROCEDURE touch()

INSERT INTO account (owner, balance, tags) VALUES ('Ann', 10, '{a,b}'), ('Bob', 20.5, NULL)

UPDATE account SET balance = balance * 2, owner = upper(owner) WHERE id = 1
--> count 1

UPDATE account SET balance = balance
--> count 2

DELETE FROM account WHERE id = 2
--> count 1

SELECT id, table_name, operation, row_id, old_data - 'updated_at' AS old_data, new_data, changed, by_user FROM audit ORDER BY id
--> 1 | account | I | 1 | NULL | {"id": 1, "tags": ["a", "b"], "owner": "Ann", "balance": 10.00, "updated_at": null} | NULL | postgres
--> 2 | account | I | 2 | NULL | {"id": 2, "tags": null, "owner": "Bob", "balance": 20.50, "updated_at": null} | NULL | postgres
--> 3 | account | U | 1 | {"id": 1, "tags": ["a", "b"], "owner": "Ann", "balance": 10.00} | {"id": 1, "tags": ["a", "b"], "owner": "ANN", "balance": 20.00} | {"owner": "ANN", "balance": 20.00} | postgres
--> 4 | public.account | D | 2 | {"id": 2, "tags": null, "owner": "Bob", "balance": 20.50} | NULL | NULL | postgres

SELECT updated_at = now() OR updated_at < now() AS touched FROM account
--> TRUE

## Transfers and errors
CREATE TABLE account (id int PRIMARY KEY, balance numeric NOT NULL CHECK (balance >= 0))

INSERT INTO account VALUES (1, 100), (2, 50)

CREATE FUNCTION transfer(p_from int, p_to int, p_amount numeric) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
  v_state text; v_message text; v_constraint text; v_table text; v_detail text;
BEGIN
  IF p_amount <= 0 THEN RAISE EXCEPTION USING ERRCODE = 'invalid_parameter_value', MESSAGE = format('%s is no amount', p_amount); END IF;
  UPDATE account SET balance = balance + p_amount WHERE id = p_to;
  IF NOT FOUND THEN RAISE EXCEPTION 'Account % is unknown', p_to USING ERRCODE = 'P0002'; END IF;
  UPDATE account SET balance = balance - p_amount WHERE id = p_from;
  RETURN 'done';
EXCEPTION
  WHEN check_violation THEN
    GET STACKED DIAGNOSTICS v_state = RETURNED_SQLSTATE, v_constraint = CONSTRAINT_NAME, v_table = TABLE_NAME;
    RETURN concat_ws(' ', 'too little:', v_state, v_table, v_constraint);
  WHEN no_data_found OR SQLSTATE '22023' THEN
    RETURN SQLSTATE || ': ' || SQLERRM;
END $$

SELECT transfer(1, 2, 30), transfer(1, 2, 500), transfer(1, 9, 1), transfer(1, 2, -5)
--> done | too little: 23514 account account_balance_check | P0002: Account 9 is unknown | 22023: -5 is no amount

SELECT * FROM account ORDER BY id
--> 1 | 70
--> 2 | 80

SELECT transfer(NULL, 2, 5)
--> done

SELECT * FROM account ORDER BY id
--> 1 | 70
--> 2 | 85

CREATE FUNCTION rethrow() RETURNS void LANGUAGE plpgsql AS $$ BEGIN PERFORM 1/0; EXCEPTION WHEN division_by_zero THEN RAISE NOTICE 'seen %', SQLSTATE; RAISE; END $$

SELECT rethrow()
--> error 22012

CREATE FUNCTION wrapped() RETURNS int LANGUAGE plpgsql AS $$ BEGIN BEGIN INSERT INTO account VALUES (1, 1); EXCEPTION WHEN OTHERS THEN RAISE unique_violation USING MESSAGE = 'again: ' || SQLSTATE; END; RETURN 1; END $$

SELECT wrapped()
--> error 23505

## Dynamic SQL and searching
CREATE TABLE "Order Items" ("Id" int, "Name" text, qty int)

INSERT INTO "Order Items" SELECT i, 'item ' || i, i % 3 FROM generate_series(1, 10) i

CREATE FUNCTION count_of(t regclass, col text, val anyelement) RETURNS bigint LANGUAGE plpgsql AS $$ DECLARE n bigint; BEGIN EXECUTE format('SELECT count(*) FROM %s WHERE %I = $1', t, col) INTO n USING val; RETURN n; END $$

SELECT count_of('"Order Items"', 'qty', 1), count_of('"Order Items"', 'Name', 'item 3'::text)
--> 4 | 1

CREATE FUNCTION search(p_name text DEFAULT NULL, p_qty int DEFAULT NULL, p_sort text DEFAULT 'Id', p_page int DEFAULT 1, p_size int DEFAULT 3) RETURNS TABLE (id int, name text, total bigint) LANGUAGE plpgsql STABLE AS $$
DECLARE q text := 'SELECT "Id", "Name", count(*) OVER () FROM "Order Items" WHERE true';
BEGIN
  IF p_name IS NOT NULL THEN q := q || ' AND "Name" ILIKE ''%'' || $1 || ''%'''; END IF;
  IF p_qty IS NOT NULL THEN q := q || ' AND qty = $2'; END IF;
  q := q || format(' ORDER BY %I LIMIT %s OFFSET %s', p_sort, p_size, (p_page - 1) * p_size);
  RETURN QUERY EXECUTE q USING p_name, p_qty;
END $$

SELECT * FROM search()
--> 1 | item 1 | 10
--> 2 | item 2 | 10
--> 3 | item 3 | 10

SELECT * FROM search(p_qty => 1, p_page => 2)
--> 10 | item 10 | 4

SELECT * FROM search('ITEM 1', p_sort => 'Name')
--> 1 | item 1 | 2
--> 10 | item 10 | 2

SELECT s.name, x FROM search(p_size => 2) s, LATERAL (SELECT s.id * 10 AS x) l
--> item 1 | 10
--> item 2 | 20

CREATE FUNCTION make(t text) RETURNS void LANGUAGE plpgsql AS $$ BEGIN EXECUTE 'CREATE TABLE ' || quote_ident(t) || ' (id serial PRIMARY KEY, v text)'; EXECUTE format('INSERT INTO %I (v) VALUES (%L), (%L)', t, 'it''s', NULL); END $$

SELECT make('New One')
--> NULL

SELECT * FROM "New One"
--> 1 | it's
--> 2 | NULL

SELECT make('New One')
--> error 42P07

## Recursion, trees and arrays
CREATE FUNCTION fib(n int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN IF n < 2 THEN RETURN n; END IF; RETURN fib(n - 1) + fib(n - 2); END $$

SELECT fib(12)
--> 144

CREATE FUNCTION fact(n numeric) RETURNS numeric LANGUAGE sql AS $$ SELECT CASE WHEN n <= 1 THEN 1 ELSE n * fact(n - 1) END $$

SELECT fact(15)
--> 1307674368000

CREATE TABLE node (id int PRIMARY KEY, parent_id int REFERENCES node, name text)

INSERT INTO node VALUES (1, NULL, 'root'), (2, 1, 'a'), (3, 1, 'b'), (4, 2, 'c'), (5, 4, 'd')

CREATE FUNCTION path_of(p int) RETURNS text LANGUAGE sql STABLE AS $$ WITH RECURSIVE up AS (SELECT id, parent_id, name, 1 AS level FROM node WHERE id = p UNION ALL SELECT n.id, n.parent_id, n.name, level + 1 FROM node n JOIN up ON n.id = up.parent_id) SELECT string_agg(name, '/' ORDER BY level DESC) FROM up $$

SELECT id, path_of(id) FROM node ORDER BY id
--> 1 | root
--> 2 | root/a
--> 3 | root/b
--> 4 | root/a/c
--> 5 | root/a/c/d

CREATE FUNCTION bubble(a int[]) RETURNS int[] LANGUAGE plpgsql AS $$
DECLARE t int; swapped boolean;
BEGIN
  LOOP
    swapped := false;
    FOR i IN array_lower(a, 1) .. array_upper(a, 1) - 1 LOOP
      IF a[i] > a[i + 1] THEN t := a[i]; a[i] := a[i + 1]; a[i + 1] := t; swapped := true; END IF;
    END LOOP;
    EXIT WHEN NOT swapped;
  END LOOP;
  RETURN a;
END $$

SELECT bubble(ARRAY[5, 3, 9, 1])
--> {1,3,5,9}

CREATE FUNCTION words(s text) RETURNS TABLE (word text, n bigint) LANGUAGE sql AS $$ SELECT lower(w), count(*) FROM regexp_split_to_table(s, '\s+') w GROUP BY 1 ORDER BY 2 DESC, 1 $$

SELECT * FROM words('the cat and THE dog and the bird') LIMIT 3
--> the | 3
--> and | 2
--> bird | 1

SELECT (words('a b a')).*
--> a | 2
--> b | 1

CREATE FUNCTION is_even(n int) RETURNS boolean LANGUAGE plpgsql AS $$ BEGIN RETURN CASE WHEN n = 0 THEN true ELSE NOT is_even(n - 1) END; END $$

SELECT is_even(301)
--> FALSE

## A queue and counters
CREATE TABLE job (id serial PRIMARY KEY, state text DEFAULT 'new', tries int DEFAULT 0)

CREATE TABLE stats (state text PRIMARY KEY, n int NOT NULL)

CREATE FUNCTION count_jobs() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP IN ('INSERT', 'UPDATE') THEN INSERT INTO stats VALUES (NEW.state, 1) ON CONFLICT (state) DO UPDATE SET n = stats.n + 1; END IF;
  IF TG_OP IN ('DELETE', 'UPDATE') THEN UPDATE stats SET n = n - 1 WHERE state = OLD.state; END IF;
  RETURN NULL;
END $$

CREATE TRIGGER count_jobs AFTER INSERT OR DELETE OR UPDATE OF state ON job FOR EACH ROW EXECUTE FUNCTION count_jobs()

INSERT INTO job (state) SELECT 'new' FROM generate_series(1, 4)

CREATE FUNCTION take_job() RETURNS SETOF job LANGUAGE sql AS $$ UPDATE job SET state = 'busy', tries = tries + 1 WHERE id = (SELECT id FROM job WHERE state = 'new' ORDER BY id FOR UPDATE SKIP LOCKED LIMIT 1) RETURNING * $$

SELECT * FROM take_job()
--> 1 | busy | 1

SELECT id FROM take_job()
--> 2

DELETE FROM job WHERE id = 1
--> count 1

SELECT * FROM stats ORDER BY state
--> busy | 1
--> new | 2

CREATE PROCEDURE finish_all(INOUT done int) LANGUAGE plpgsql AS $$ DECLARE r job%ROWTYPE; BEGIN done := 0; FOR r IN SELECT * FROM job WHERE state <> 'done' ORDER BY id LOOP UPDATE job SET state = 'done' WHERE id = r.id; done := done + 1; IF done % 2 = 0 THEN COMMIT; END IF; END LOOP; END $$

CALL finish_all(NULL)
--> 3

SELECT * FROM stats ORDER BY state
--> busy | 0
--> done | 3
--> new | 0

DO $$ DECLARE c CURSOR (s text) FOR SELECT id FROM job WHERE state = s ORDER BY id; v int; n int := 0; BEGIN OPEN c('done'); LOOP FETCH c INTO v; EXIT WHEN NOT FOUND; n := n + v; END LOOP; CLOSE c; RAISE NOTICE 'sum %', n; END $$
--> ! sum 9

## Rules between tables
CREATE TABLE room (id int PRIMARY KEY, seats int)

CREATE TABLE booking (room_id int REFERENCES room, day date, people int, PRIMARY KEY (room_id, day))

CREATE FUNCTION check_booking() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE s room.seats%TYPE;
BEGIN
  SELECT seats INTO STRICT s FROM room WHERE id = NEW.room_id;
  IF NEW.people > s THEN RAISE EXCEPTION 'Room % has only % seats', NEW.room_id, s USING ERRCODE = 'check_violation', HINT = 'Take another room'; END IF;
  RETURN NEW;
EXCEPTION WHEN no_data_found THEN RAISE EXCEPTION 'no room %', NEW.room_id;
END $$

CREATE CONSTRAINT TRIGGER check_booking AFTER INSERT OR UPDATE ON booking DEFERRABLE INITIALLY IMMEDIATE FOR EACH ROW EXECUTE FUNCTION check_booking()

INSERT INTO room VALUES (1, 4), (2, 10)

INSERT INTO booking VALUES (1, '2024-05-01', 3)

INSERT INTO booking VALUES (1, '2024-05-02', 5)
--> error 23514

BEGIN

SET CONSTRAINTS ALL DEFERRED

INSERT INTO booking VALUES (1, '2024-05-02', 5)

UPDATE room SET seats = 5 WHERE id = 1
--> count 1

COMMIT

SELECT * FROM booking ORDER BY day
--> 1 | 2024-05-01 | 3
--> 1 | 2024-05-02 | 5

CREATE FUNCTION no_change() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION '% on % is not allowed', TG_OP, TG_TABLE_NAME; END $$

CREATE TRIGGER room_fixed BEFORE DELETE OR TRUNCATE ON room FOR EACH STATEMENT EXECUTE FUNCTION no_change()

DELETE FROM room WHERE id = 99
--> error P0001

TRUNCATE booking, room
--> error P0001

ALTER TABLE room DISABLE TRIGGER USER

DELETE FROM room WHERE id = 2
--> count 1

SELECT count(*) FROM room
--> 1
