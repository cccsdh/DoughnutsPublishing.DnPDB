## A schema with enums, domains and indexes on expressions
CREATE TYPE mood AS ENUM ('sad', 'ok', 'happy')

CREATE TABLE person (id serial PRIMARY KEY, name text NOT NULL, email varchar(100) UNIQUE, mood mood DEFAULT 'ok', born date CHECK (born > '1900-01-01'), tags text[] DEFAULT '{}')

INSERT INTO person (name, email, mood, born) VALUES ('Ann', 'Ann@x.org', 'happy', '1980-02-03'), ('Bob', 'bob@x.org', 'sad', NULL) RETURNING *
--> 1 | Ann | Ann@x.org | happy | 1980-02-03 | {}
--> 2 | Bob | bob@x.org | sad | NULL | {}

INSERT INTO person (name) VALUES ('Cid') RETURNING id, mood, tags
--> 3 | ok | {}

INSERT INTO person (name, mood) VALUES ('Dan', 'angry')
--> error 22P02

INSERT INTO person (name, mood) VALUES ('Dan', 'ok'::text)
--> error 42804

SELECT name, mood FROM person ORDER BY mood DESC, name
--> Ann | happy
--> Cid | ok
--> Bob | sad

SELECT name FROM person WHERE mood > 'sad' ORDER BY 1
--> Ann
--> Cid

SELECT min(mood), max(mood), count(DISTINCT mood) FROM person
--> sad | happy | 3

SELECT mood::text || '!' FROM person ORDER BY id
--> happy!
--> sad!
--> ok!

SELECT enum_range(NULL::mood), enum_first(NULL::mood), enum_last(NULL::mood), enum_range('ok'::mood, NULL)
--> {sad,ok,happy} | sad | happy | {ok,happy}

SELECT 'nope'::mood
--> error 22P02

SELECT 'sad'::mood < 'ok'::mood, 'sad'::mood = 'sad', pg_typeof('sad'::mood)::text, ARRAY['sad','ok']::mood[], 'ok' = ANY(ARRAY['sad','ok']::mood[])
--> TRUE | TRUE | mood | {sad,ok} | TRUE

SELECT 'sad'::mood = 'sad'::text
--> error 42883

ALTER TYPE mood ADD VALUE 'great'

ALTER TYPE mood ADD VALUE 'fine' BEFORE 'happy'

ALTER TYPE mood ADD VALUE IF NOT EXISTS 'fine'

ALTER TYPE mood ADD VALUE 'fine'
--> error 42710

ALTER TYPE mood ADD VALUE 'x' AFTER 'nothing'
--> error 22023

ALTER TYPE mood RENAME VALUE 'sad' TO 'unhappy'

SELECT enum_range(NULL::mood)
--> {unhappy,ok,fine,happy,great}

SELECT name, mood FROM person ORDER BY id
--> Ann | happy
--> Bob | unhappy
--> Cid | ok

ALTER TYPE mood RENAME TO feeling

SELECT pg_typeof(mood)::text FROM person LIMIT 1
--> feeling

DROP TYPE feeling
--> error 2BP01

CREATE TYPE feeling AS ENUM ('a')
--> error 42710

CREATE TYPE dup AS ENUM ('a', 'a')
--> error 23505

INSERT INTO person (name, email) VALUES ('Eve', 'bob@x.org')
--> error 23505

INSERT INTO person (name, born) VALUES ('Eve', '1800-01-01')
--> error 23514

INSERT INTO person (name) VALUES (NULL)
--> error 23502

SELECT conname, contype, CASE WHEN contype <> 'c' THEN pg_get_constraintdef(oid) END FROM pg_constraint WHERE conrelid = 'person'::regclass AND contype <> 'n' ORDER BY 1
--> person_born_check | c | NULL
--> person_email_key | u | UNIQUE (email)
--> person_pkey | p | PRIMARY KEY (id)

SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'person' ORDER BY 1
--> person_email_key | CREATE UNIQUE INDEX person_email_key ON public.person USING btree (email)
--> person_pkey | CREATE UNIQUE INDEX person_pkey ON public.person USING btree (id)

SELECT nextval('person_id_seq'), currval('person_id_seq'), lastval()
--> 7 | 7 | 7

SELECT setval('person_id_seq', 100), nextval('person_id_seq')
--> 100 | 101

SELECT setval('person_id_seq', 200, false), nextval('person_id_seq'::regclass), pg_get_serial_sequence('person', 'id')
--> 200 | 200 | public.person_id_seq

SELECT nextval('nothing_seq')
--> error 42P01

SELECT column_name, data_type, udt_name, is_nullable, column_default IS NOT NULL, character_maximum_length FROM information_schema.columns WHERE table_name = 'person' ORDER BY ordinal_position
--> id | integer | int4 | NO | TRUE | NULL
--> name | text | text | NO | FALSE | NULL
--> email | character varying | varchar | YES | FALSE | 100
--> mood | USER-DEFINED | feeling | YES | TRUE | NULL
--> born | date | date | YES | FALSE | NULL
--> tags | ARRAY | _text | YES | TRUE | NULL

CREATE DOMAIN positive AS integer DEFAULT 1 CHECK (VALUE > 0)

CREATE DOMAIN code AS varchar(5) NOT NULL CONSTRAINT code_upper CHECK (VALUE = upper(VALUE))

CREATE TABLE item (n positive, c code, big bigint GENERATED ALWAYS AS (n * 10) STORED)

INSERT INTO item (c) VALUES ('AB') RETURNING *
--> 1 | AB | 10

INSERT INTO item (n, c) VALUES (0, 'AB')
--> error 23514

INSERT INTO item (n, c) VALUES (2, 'ab')
--> error 23514

INSERT INTO item (n) VALUES (2)
--> error 23502

INSERT INTO item (n, c) VALUES (2, 'ABCDEF')
--> error 22001

SELECT 5::positive, '7'::positive
--> 5 | 7

SELECT 0::positive
--> error 23514

SELECT NULL::code
--> error 23502

UPDATE item SET n = -1
--> error 23514

ALTER DOMAIN positive ADD CONSTRAINT small CHECK (VALUE < 100)

INSERT INTO item (n, c) VALUES (100, 'X')
--> error 23514

ALTER DOMAIN positive ADD CHECK (VALUE > 5)
--> error 23514

ALTER DOMAIN positive DROP CONSTRAINT small

INSERT INTO item (n, c) VALUES (100, 'X') RETURNING n
--> 100

ALTER DOMAIN positive DROP CONSTRAINT nothing
--> error 42704

DROP DOMAIN positive
--> error 2BP01

DROP DOMAIN positive CASCADE

SELECT * FROM item ORDER BY 1
--> AB
--> X

CREATE UNIQUE INDEX person_lower ON person (lower(email::text))

SELECT * FROM person ORDER BY id
--> 1 | Ann | Ann@x.org | happy | 1980-02-03 | {}
--> 2 | Bob | bob@x.org | unhappy | NULL | {}
--> 3 | Cid | NULL | ok | NULL | {}

INSERT INTO person (name, email) VALUES ('Fay', 'ANN@X.ORG')
--> error 23505

INSERT INTO person (name, email) VALUES ('Fay', 'ANN@X.ORG') ON CONFLICT (lower(email::text)) DO UPDATE SET name = excluded.name RETURNING name, email
--> Fay | Ann@x.org

INSERT INTO person VALUES (50, 'Gus', 'gus@x.org')

CREATE INDEX ON person (lower(name), born DESC NULLS LAST)

CREATE INDEX ON person ((id + 1))

CREATE INDEX ON person (name) WHERE born IS NOT NULL

CREATE INDEX person_lower ON person (name)
--> error 42P07

CREATE INDEX IF NOT EXISTS person_lower ON person (name)

CREATE INDEX ON person USING gin (tags)

SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'person' AND indexname <> 'person_lower' ORDER BY 1
--> person_email_key | CREATE UNIQUE INDEX person_email_key ON public.person USING btree (email)
--> person_expr_idx | CREATE INDEX person_expr_idx ON public.person USING btree (((id + 1)))
--> person_lower_born_idx | CREATE INDEX person_lower_born_idx ON public.person USING btree (lower(name), born DESC NULLS LAST)
--> person_name_idx | CREATE INDEX person_name_idx ON public.person USING btree (name) WHERE (born IS NOT NULL)
--> person_pkey | CREATE UNIQUE INDEX person_pkey ON public.person USING btree (id)
--> person_tags_idx | CREATE INDEX person_tags_idx ON public.person USING gin (tags)

ALTER TABLE person DROP COLUMN email

SELECT indexname FROM pg_indexes WHERE tablename = 'person' ORDER BY 1
--> person_expr_idx
--> person_lower_born_idx
--> person_name_idx
--> person_pkey
--> person_tags_idx

DROP INDEX person_expr_idx

DROP INDEX person_expr_idx
--> error 42704

DROP INDEX IF EXISTS person_expr_idx

DROP INDEX person_pkey
--> error 2BP01

ALTER INDEX person_name_idx RENAME TO by_name

SELECT to_regclass('by_name')::text, to_regclass('person_name_idx')::text, to_regclass('person')::text
--> by_name | NULL | person

CREATE TABLE ord (id int GENERATED BY DEFAULT AS IDENTITY, person_id int REFERENCES person ON DELETE CASCADE, a int, b int, UNIQUE (a, b), CHECK (a < b), CHECK (a > 0), PRIMARY KEY (id))

SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'ord'::regclass AND contype <> 'n' ORDER BY 1
--> ord_a_b_key | UNIQUE (a, b)
--> ord_a_check | CHECK ((a > 0))
--> ord_check | CHECK ((a < b))
--> ord_person_id_fkey | FOREIGN KEY (person_id) REFERENCES person(id) ON DELETE CASCADE
--> ord_pkey | PRIMARY KEY (id)

INSERT INTO ord (id, person_id, a, b) VALUES (1, 1, 1, 2)

INSERT INTO ord (person_id, a, b) VALUES (1, 2, 3)
--> error 23505

INSERT INTO ord (person_id, a, b) VALUES (1, 2, 4) RETURNING id
--> 2

INSERT INTO ord (person_id, a, b) VALUES (999, 5, 6)
--> error 23503

SELECT setval(pg_get_serial_sequence('ord', 'id'), (SELECT max(id) FROM ord)), nextval('ord_id_seq')
--> 2 | 3

DROP TABLE person
--> error 2BP01

DROP SEQUENCE person_id_seq
--> error 2BP01

DROP SEQUENCE ord_id_seq
--> error 2BP01

TRUNCATE person
--> error 0A000

TRUNCATE person, ord RESTART IDENTITY

INSERT INTO person (name) VALUES ('New') RETURNING id
--> 1

INSERT INTO ord (person_id, a, b) VALUES (1, 2, 4) RETURNING id
--> 1

DROP TABLE person CASCADE

SELECT conname FROM pg_constraint WHERE conrelid = 'ord'::regclass AND contype = 'f'
--> none

ALTER TABLE ord RENAME COLUMN a TO aa

ALTER TABLE ord RENAME CONSTRAINT ord_a_b_key TO ab_unique

ALTER TABLE ord RENAME TO orders

SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'orders'::regclass AND contype IN ('u', 'p') ORDER BY 1
--> ab_unique | UNIQUE (aa, b)
--> ord_pkey | PRIMARY KEY (id)

ALTER TABLE orders ALTER COLUMN b TYPE text USING 'b' || b, DROP CONSTRAINT ab_unique
--> error 42883

ALTER TABLE orders ALTER COLUMN b TYPE int

SELECT * FROM orders
--> 1 | 1 | 2 | 4

ALTER TABLE orders ADD COLUMN IF NOT EXISTS aa int

ALTER TABLE orders ADD COLUMN extra numeric(10,2) NOT NULL DEFAULT 1.5, ADD COLUMN ts timestamptz

SELECT extra, ts FROM orders
--> 1.50 | NULL

ALTER TABLE orders ADD COLUMN bad int NOT NULL
--> error 23502

ALTER TABLE orders DROP COLUMN nothing
--> error 42703

ALTER TABLE orders DROP COLUMN IF EXISTS nothing

ALTER TABLE nothing ADD COLUMN x int
--> error 42P01

ALTER TABLE IF EXISTS nothing ADD COLUMN x int

ALTER TABLE orders ALTER COLUMN extra DROP NOT NULL, ALTER COLUMN extra DROP DEFAULT, ALTER COLUMN extra SET DEFAULT 9

ALTER TABLE orders ADD CONSTRAINT extra_ok CHECK (extra > 5)
--> error 23514

ALTER TABLE orders ADD CONSTRAINT extra_ok CHECK (extra > 5) NOT VALID

INSERT INTO orders (extra) VALUES (1)
--> error 23514

DROP TABLE orders

DROP TABLE orders
--> error 42P01

DROP TABLE IF EXISTS orders, item

SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public'
--> 0

DROP TYPE feeling

SELECT count(*) FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace WHERE n.nspname = 'public'
--> 2
