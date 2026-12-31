## Queries

create table e (id int, dept varchar2(5), sal number(8,2), hired date)

insert into e values (1, 'a', 100, date '2020-01-31')
--> count 1

insert into e values (2, 'a', 200.5, date '2021-02-28')
--> count 1

insert into e values (3, 'b', 300, null)
--> count 1

insert into e values (4, null, null, date '2022-12-31')
--> count 1

select dept, count(*), sum(sal), avg(sal), min(sal), max(hired) from e group by dept order by dept
--> a | 2 | 300.5 | 150.25 | 100 | 2021-02-28 00:00:00
--> b | 1 | 300 | 300 | 300 | NULL
--> NULL | 1 | NULL | NULL | NULL | 2022-12-31 00:00:00

select dept, count(*), sum(sal) from e group by dept order by dept desc
--> NULL | 1 | NULL
--> b | 1 | 300
--> a | 2 | 300.5

select sal from e order by sal nulls first
--> NULL
--> 100
--> 200.5
--> 300

select dept, sal, row_number() over (partition by dept order by sal) rn, sum(sal) over (order by id) s from e order by id
--> a | 100 | 1 | 100
--> a | 200.5 | 2 | 300.5
--> b | 300 | 1 | 600.5
--> NULL | NULL | 1 | 600.5

select upper(dept) || 'x', sum(sal) + 1 from e group by upper(dept) || 'x' order by 1
--> Ax | 301.5
--> Bx | 301
--> x | NULL

select dept, id from e group by dept
--> error 42803 979

select * from e where hired = '31-JAN-20'
--> 1 | a | 100 | 2020-01-31 00:00:00

select id from e where hired between '01-JAN-20' and '31-DEC-21' order by id
--> 1
--> 2

select id from e where sal in ('100', 300) order by id
--> 1
--> 3

select id from e where dept in ('a  ', 'b') order by id
--> 3

select id from e where dept like 'a%' order by id
--> 1
--> 2

select id from e where sal like '2%'
--> 2

select id from e where dept not in ('a', null)
--> none

select a.id, b.id from e a, e b where a.id = b.id and a.dept = b.dept order by 1
--> 1 | 1
--> 2 | 2
--> 3 | 3

select a.id, b.id from e a left join e b on a.id = b.id + 1 order by a.id
--> 1 | NULL
--> 2 | 1
--> 3 | 2
--> 4 | 3

select id from e minus select 1 from dual order by 1
--> 2
--> 3
--> 4

select id from e intersect select 1 from dual
--> 1

select distinct dept from e order by dept
--> a
--> b
--> NULL

select id from e order by id offset 1 rows fetch next 2 rows only
--> 2
--> 3

select x.* from (select id, sal from e where id < 3) x order by id
--> 1 | 100
--> 2 | 200.5

with q as (select id from e where id > 2) select count(*) from q
--> 2

select (select max(id) from e) + 1 from dual
--> 5

select case when sal > 150 then 'high' when sal is null then '' else 'low' end from e order by id
--> low
--> high
--> high
--> NULL

select nullif(1, 1), nullif('a', 'b') from dual
--> NULL | a

select extract(year from hired), extract(month from hired) from e where id = 2
--> 2021 | 2

select id from e where nothere = 1
--> error 42703 904

select e.nothere from e
--> error 42703 904

select id from e as x
--> error 42601 3048

select count(*) from e where id = 1 or 1 = 1
--> 4

delete e where id = 4
--> count 1

delete from e x where x.id = 3
--> count 1

update e x set x.sal = 1, dept = null where x.id = 1
--> count 1

select * from e order by id
--> 1 | NULL | 1 | 2020-01-31 00:00:00
--> 2 | a | 200.5 | 2021-02-28 00:00:00
