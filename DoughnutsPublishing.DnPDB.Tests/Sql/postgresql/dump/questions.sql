## Questions
SELECT id, name, email, "Nick Name", tags, info, created, balance FROM sales.customer ORDER BY id
--> 1 | Ann | ann@x.org | tab	here | {vip,a b,NULL} | {"a": 1, "b": [1, 2]} | 2024-01-02 03:04:05.678+00:00 | 10.50
--> 2 | Bob; the "builder" | NULL | line
--> break \ slash | {} | NULL | 2024-05-31 22:00:00+00:00 | 0.00
--> 3 | Çağrı | c@x.org |  | {x} | {} | 2024-01-01 00:00:00+00:00 | 99999.99

SELECT * FROM sales.orders ORDER BY id
--> 1 | 1 | paid | 2024-02-29 | 1.5 | X'DEADBEEF' | 1m 2d 03:04:05 | 6ecd8c99-4036-403d-bf84-cf8400f67836 | TRUE
--> 2 | 1 | in transit | NULL | 1E-10 | NULL | NULL | NULL | FALSE
--> 3 | 3 | NULL | 2024-12-31 | NaN | X'' | 0m -1d 00:00:00 | NULL | NULL

SELECT * FROM sales.line ORDER BY 1, 2
--> 1 | 1 | pen | 1.25 | 4 | 5.00
--> 1 | 2 | ink | 10.00 | 1 | 10.00
--> 3 | 1 | NULL | 0.01 | 1000 | 10.00

SELECT * FROM public.note ORDER BY 1
--> 1000 | first
--> 1010 | \N is not null
--> 1020 | \.

SELECT * FROM sales.totals ORDER BY 1
--> Ann | 3 | 15.00
--> Bob; the "builder" | 0 | 0
--> Çağrı | 1 | 10.00

SELECT * FROM sales.spent ORDER BY 1
--> Ann | 15.00
--> Çağrı | 10.00

SELECT conname, contype, condeferrable FROM pg_constraint c JOIN pg_class r ON r.oid = c.conrelid JOIN pg_namespace n ON n.oid = r.relnamespace WHERE nspname IN ('sales', 'public') ORDER BY 1
--> customer_balance_check | c | FALSE
--> customer_created_not_null | n | FALSE
--> customer_id_not_null | n | FALSE
--> customer_name_not_null | n | FALSE
--> customer_pkey | p | FALSE
--> customer_tags_not_null | n | FALSE
--> line_no_not_null | n | FALSE
--> line_order_id_fkey | f | TRUE
--> line_order_id_not_null | n | FALSE
--> line_pkey | p | FALSE
--> one_name | u | FALSE
--> orders_customer_id_fkey | f | FALSE
--> orders_customer_id_not_null | n | FALSE
--> orders_id_not_null | n | FALSE
--> orders_pkey | p | FALSE
--> orders_placed_check | c | FALSE

SELECT indexname FROM pg_indexes WHERE schemaname IN ('sales', 'public') ORDER BY 1
--> customer_email
--> customer_pkey
--> customer_tags
--> line_pkey
--> one_name
--> orders_open
--> orders_pkey

SELECT schemaname, sequencename, last_value, increment_by FROM pg_sequences ORDER BY 1, 2
--> public | ticket | 1020 | 10
--> sales | customer_id_seq | 3 | 1
--> sales | orders_id_seq | 3 | 1

INSERT INTO sales.customer (name, email) VALUES ('Dan', 'dan@x.org') RETURNING id, tags, balance
--> 4 | {} | 0.00

INSERT INTO sales.customer (name, email) VALUES ('Eve', 'eve')
--> error 23514

INSERT INTO sales.customer (name, email) VALUES ('Eve', 'ANN@x.org')
--> error 23505

INSERT INTO sales.orders (customer_id) VALUES (3) RETURNING id, status, active
--> 4 | new | TRUE

INSERT INTO public.note (body) VALUES ('next') RETURNING *
--> 1030 | next

DELETE FROM sales.customer WHERE id = 1
--> error 23503
