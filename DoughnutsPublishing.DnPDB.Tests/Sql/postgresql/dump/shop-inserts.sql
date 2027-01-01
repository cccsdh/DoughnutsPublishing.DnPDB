--
-- PostgreSQL database dump
--

\restrict KZsPrxPFGDId0QzgEoMC4vhTCuPPnZlUa2AwTcd25VvtJjDOCZ20qj1mv1ZK5me

-- Dumped from database version 18.7 (Debian 18.7-1.pgdg13+5)
-- Dumped by pg_dump version 18.7 (Debian 18.7-1.pgdg13+5)

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

ALTER TABLE IF EXISTS ONLY sales.orders DROP CONSTRAINT IF EXISTS orders_customer_id_fkey;
ALTER TABLE IF EXISTS ONLY sales.line DROP CONSTRAINT IF EXISTS line_order_id_fkey;
DROP INDEX IF EXISTS sales.orders_open;
DROP INDEX IF EXISTS sales.customer_tags;
DROP INDEX IF EXISTS sales.customer_email;
ALTER TABLE IF EXISTS ONLY sales.orders DROP CONSTRAINT IF EXISTS orders_pkey;
ALTER TABLE IF EXISTS ONLY sales.customer DROP CONSTRAINT IF EXISTS one_name;
ALTER TABLE IF EXISTS ONLY sales.line DROP CONSTRAINT IF EXISTS line_pkey;
ALTER TABLE IF EXISTS ONLY sales.customer DROP CONSTRAINT IF EXISTS customer_pkey;
ALTER TABLE IF EXISTS sales.customer ALTER COLUMN id DROP DEFAULT;
DROP MATERIALIZED VIEW IF EXISTS sales.spent;
DROP VIEW IF EXISTS sales.totals;
DROP TABLE IF EXISTS sales.orders;
DROP TABLE IF EXISTS sales.line;
DROP SEQUENCE IF EXISTS sales.customer_id_seq;
DROP TABLE IF EXISTS sales.customer;
DROP TABLE IF EXISTS public.note;
DROP SEQUENCE IF EXISTS public.ticket;
DROP TYPE IF EXISTS sales.status;
DROP DOMAIN IF EXISTS sales.email;
DROP EXTENSION IF EXISTS pgcrypto;
DROP SCHEMA IF EXISTS sales;
--
-- Name: sales; Type: SCHEMA; Schema: -; Owner: postgres
--

CREATE SCHEMA sales;


ALTER SCHEMA sales OWNER TO postgres;

--
-- Name: pgcrypto; Type: EXTENSION; Schema: -; Owner: -
--

CREATE EXTENSION IF NOT EXISTS pgcrypto WITH SCHEMA public;


--
-- Name: EXTENSION pgcrypto; Type: COMMENT; Schema: -; Owner: 
--

COMMENT ON EXTENSION pgcrypto IS 'cryptographic functions';


--
-- Name: email; Type: DOMAIN; Schema: sales; Owner: postgres
--

CREATE DOMAIN sales.email AS text
	CONSTRAINT email_check CHECK ((VALUE ~ '^[^@]+@[^@]+$'::text));


ALTER DOMAIN sales.email OWNER TO postgres;

--
-- Name: status; Type: TYPE; Schema: sales; Owner: postgres
--

CREATE TYPE sales.status AS ENUM (
    'new',
    'paid',
    'in transit'
);


ALTER TYPE sales.status OWNER TO postgres;

--
-- Name: ticket; Type: SEQUENCE; Schema: public; Owner: postgres
--

CREATE SEQUENCE public.ticket
    START WITH 1000
    INCREMENT BY 10
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


ALTER SEQUENCE public.ticket OWNER TO postgres;

SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: note; Type: TABLE; Schema: public; Owner: postgres
--

CREATE TABLE public.note (
    n integer DEFAULT nextval('public.ticket'::regclass),
    body text
);


ALTER TABLE public.note OWNER TO postgres;

--
-- Name: customer; Type: TABLE; Schema: sales; Owner: postgres
--

CREATE TABLE sales.customer (
    id integer NOT NULL,
    name character varying(80) NOT NULL,
    email sales.email,
    "Nick Name" text,
    tags text[] DEFAULT '{}'::text[] NOT NULL,
    info jsonb,
    created timestamp with time zone DEFAULT now() NOT NULL,
    balance numeric(12,2) DEFAULT 0,
    CONSTRAINT customer_balance_check CHECK ((balance >= (0)::numeric))
);


ALTER TABLE sales.customer OWNER TO postgres;

--
-- Name: TABLE customer; Type: COMMENT; Schema: sales; Owner: postgres
--

COMMENT ON TABLE sales.customer IS 'Who buys; and "more"';


--
-- Name: COLUMN customer.email; Type: COMMENT; Schema: sales; Owner: postgres
--

COMMENT ON COLUMN sales.customer.email IS 'It''s checked';


--
-- Name: customer_id_seq; Type: SEQUENCE; Schema: sales; Owner: postgres
--

CREATE SEQUENCE sales.customer_id_seq
    AS integer
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


ALTER SEQUENCE sales.customer_id_seq OWNER TO postgres;

--
-- Name: customer_id_seq; Type: SEQUENCE OWNED BY; Schema: sales; Owner: postgres
--

ALTER SEQUENCE sales.customer_id_seq OWNED BY sales.customer.id;


--
-- Name: line; Type: TABLE; Schema: sales; Owner: postgres
--

CREATE TABLE sales.line (
    order_id bigint NOT NULL,
    no smallint NOT NULL,
    item text,
    price numeric(10,2),
    qty integer,
    total numeric GENERATED ALWAYS AS ((price * (qty)::numeric)) STORED
);


ALTER TABLE sales.line OWNER TO postgres;

--
-- Name: orders; Type: TABLE; Schema: sales; Owner: postgres
--

CREATE TABLE sales.orders (
    id bigint NOT NULL,
    customer_id integer NOT NULL,
    status sales.status DEFAULT 'new'::sales.status,
    placed date,
    weight double precision,
    photo bytea,
    took interval,
    code uuid,
    active boolean DEFAULT true,
    CONSTRAINT orders_placed_check CHECK (((placed > '2000-01-01'::date) OR (placed IS NULL)))
);


ALTER TABLE sales.orders OWNER TO postgres;

--
-- Name: orders_id_seq; Type: SEQUENCE; Schema: sales; Owner: postgres
--

ALTER TABLE sales.orders ALTER COLUMN id ADD GENERATED ALWAYS AS IDENTITY (
    SEQUENCE NAME sales.orders_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1
);


--
-- Name: totals; Type: VIEW; Schema: sales; Owner: postgres
--

CREATE VIEW sales.totals AS
 SELECT c.name,
    count(o.id) AS orders,
    COALESCE(sum(l.total), (0)::numeric) AS total
   FROM ((sales.customer c
     LEFT JOIN sales.orders o ON ((o.customer_id = c.id)))
     LEFT JOIN sales.line l ON ((l.order_id = o.id)))
  GROUP BY c.name;


ALTER VIEW sales.totals OWNER TO postgres;

--
-- Name: spent; Type: MATERIALIZED VIEW; Schema: sales; Owner: postgres
--

CREATE MATERIALIZED VIEW sales.spent AS
 SELECT name,
    total
   FROM sales.totals
  WHERE (total > (0)::numeric)
  WITH NO DATA;


ALTER MATERIALIZED VIEW sales.spent OWNER TO postgres;

--
-- Name: customer id; Type: DEFAULT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.customer ALTER COLUMN id SET DEFAULT nextval('sales.customer_id_seq'::regclass);


--
-- Data for Name: note; Type: TABLE DATA; Schema: public; Owner: postgres
--

INSERT INTO public.note VALUES (1000, 'first');
INSERT INTO public.note VALUES (1010, '\N is not null');
INSERT INTO public.note VALUES (1020, '\.');


--
-- Data for Name: customer; Type: TABLE DATA; Schema: sales; Owner: postgres
--

INSERT INTO sales.customer VALUES (1, 'Ann', 'ann@x.org', 'tab	here', '{vip,"a b",NULL}', '{"a": 1, "b": [1, 2]}', '2024-01-02 03:04:05.678+00', 10.50);
INSERT INTO sales.customer VALUES (2, 'Bob; the "builder"', NULL, 'line
break \ slash', '{}', NULL, '2024-05-31 22:00:00+00', 0.00);
INSERT INTO sales.customer VALUES (3, 'Çağrı', 'c@x.org', '', '{x}', '{}', '2024-01-01 00:00:00+00', 99999.99);


--
-- Data for Name: line; Type: TABLE DATA; Schema: sales; Owner: postgres
--

INSERT INTO sales.line VALUES (1, 1, 'pen', 1.25, 4, DEFAULT);
INSERT INTO sales.line VALUES (1, 2, 'ink', 10.00, 1, DEFAULT);
INSERT INTO sales.line VALUES (3, 1, NULL, 0.01, 1000, DEFAULT);


--
-- Data for Name: orders; Type: TABLE DATA; Schema: sales; Owner: postgres
--

INSERT INTO sales.orders OVERRIDING SYSTEM VALUE VALUES (1, 1, 'paid', '2024-02-29', 1.5, '\xdeadbeef', '1 mon 2 days 03:04:05', '6ecd8c99-4036-403d-bf84-cf8400f67836', true);
INSERT INTO sales.orders OVERRIDING SYSTEM VALUE VALUES (2, 1, 'in transit', NULL, 1e-10, NULL, NULL, NULL, false);
INSERT INTO sales.orders OVERRIDING SYSTEM VALUE VALUES (3, 3, NULL, '2024-12-31', 'NaN', '\x', '-1 days', NULL, NULL);


--
-- Name: ticket; Type: SEQUENCE SET; Schema: public; Owner: postgres
--

SELECT pg_catalog.setval('public.ticket', 1020, true);


--
-- Name: customer_id_seq; Type: SEQUENCE SET; Schema: sales; Owner: postgres
--

SELECT pg_catalog.setval('sales.customer_id_seq', 3, true);


--
-- Name: orders_id_seq; Type: SEQUENCE SET; Schema: sales; Owner: postgres
--

SELECT pg_catalog.setval('sales.orders_id_seq', 3, true);


--
-- Name: customer customer_pkey; Type: CONSTRAINT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.customer
    ADD CONSTRAINT customer_pkey PRIMARY KEY (id);


--
-- Name: line line_pkey; Type: CONSTRAINT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.line
    ADD CONSTRAINT line_pkey PRIMARY KEY (order_id, no);


--
-- Name: customer one_name; Type: CONSTRAINT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.customer
    ADD CONSTRAINT one_name UNIQUE (name);


--
-- Name: orders orders_pkey; Type: CONSTRAINT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.orders
    ADD CONSTRAINT orders_pkey PRIMARY KEY (id);


--
-- Name: customer_email; Type: INDEX; Schema: sales; Owner: postgres
--

CREATE UNIQUE INDEX customer_email ON sales.customer USING btree (lower((email)::text));


--
-- Name: customer_tags; Type: INDEX; Schema: sales; Owner: postgres
--

CREATE INDEX customer_tags ON sales.customer USING gin (tags);


--
-- Name: orders_open; Type: INDEX; Schema: sales; Owner: postgres
--

CREATE INDEX orders_open ON sales.orders USING btree (placed DESC) WHERE (status <> 'paid'::sales.status);


--
-- Name: line line_order_id_fkey; Type: FK CONSTRAINT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.line
    ADD CONSTRAINT line_order_id_fkey FOREIGN KEY (order_id) REFERENCES sales.orders(id) DEFERRABLE INITIALLY DEFERRED;


--
-- Name: orders orders_customer_id_fkey; Type: FK CONSTRAINT; Schema: sales; Owner: postgres
--

ALTER TABLE ONLY sales.orders
    ADD CONSTRAINT orders_customer_id_fkey FOREIGN KEY (customer_id) REFERENCES sales.customer(id) ON DELETE CASCADE;


--
-- Name: TABLE customer; Type: ACL; Schema: sales; Owner: postgres
--

GRANT SELECT ON TABLE sales.customer TO PUBLIC;


--
-- Name: spent; Type: MATERIALIZED VIEW DATA; Schema: sales; Owner: postgres
--

REFRESH MATERIALIZED VIEW sales.spent;


--
-- PostgreSQL database dump complete
--

\unrestrict KZsPrxPFGDId0QzgEoMC4vhTCuPPnZlUa2AwTcd25VvtJjDOCZ20qj1mv1ZK5me

