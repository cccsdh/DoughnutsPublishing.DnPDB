## Definitions commit

create table t (a int)

create table keep (a int)

insert into t values (1)
--> count 1

create index t_a on t (a)

drop index t_a

## Session formats

alter session set nls_date_format = 'YYYY-MM-DD'

create table d (d date default '2024-01-01', t timestamp)

insert into d (t) values (timestamp '2024-05-06 07:08:09')
--> count 1

insert into d values ('2024-02-03', null)
--> count 1

insert into d values ('03-FEB-24', null)
--> count 1

select to_char(d), d || '', cast(d as varchar2(20)), cast('2024-01-05' as date) from d order by d
--> 0003-02-24 | 0003-02-24 | 0003-02-24 | 2024-01-05 00:00:00
--> 2024-01-01 | 2024-01-01 | 2024-01-01 | 2024-01-05 00:00:00
--> 2024-02-03 | 2024-02-03 | 2024-02-03 | 2024-01-05 00:00:00

select count(*) from d where d = '2024-02-03'
--> 1

select count(*) from d where d > '2024-01-01'
--> 1

alter session set nls_date_format = 'DD.MM.YYYY HH24:MI' nls_language = 'AMERICAN'

select to_char(d) from d order by d
--> 24.02.0003 00:00
--> 01.01.2024 00:00
--> 03.02.2024 00:00

select count(*) from d where d = '03.02.2024 00:00'
--> 1

alter session set nls_date_format = 'XYZ'
--> error 22007 1821

select extract(day from d), extract(hour from t) from d order by d
--> 24 | NULL
--> 1 | 7
--> 3 | NULL

## Conditions

create table b (id int, f boolean)

insert into b values (1, true)
--> count 1

insert into b values (2, 'no')
--> count 1

insert into b values (3, 1)
--> count 1

insert into b values (4, null)
--> count 1

select * from b order by id
--> 1 | TRUE
--> 2 | FALSE
--> 3 | TRUE
--> 4 | NULL

select id from b where f order by id
--> 1
--> 3

select id from b where not f
--> 2

select id from b where f is null
--> 4

select id from b where f = true order by id
--> 1
--> 3

## Names

create table "Mixed" ("a B" int, plain int)

insert into "Mixed" ("a B", PLAIN) values (1, 2)
--> count 1

select "a B", Plain from "Mixed"
--> 1 | 2

select * from mixed
--> error 42P01 942

select m."a B" from "Mixed" m where m.plain = 2
--> 1

select "Mixed".plain from "Mixed"
--> 2

create table level_ (left int, right int, full int)

select l.left, l.right from level_ l left join level_ r on l.left = r.right
--> none

create table order (a int)
--> error 42601 903
