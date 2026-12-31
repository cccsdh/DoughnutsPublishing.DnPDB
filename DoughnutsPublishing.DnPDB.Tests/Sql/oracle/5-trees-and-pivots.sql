## ROWNUM

create table t (id int, g varchar2(2), n number)

insert into t values (3, 'a', 10)
--> count 1

insert into t values (1, 'b', 20)
--> count 1

insert into t values (2, 'a', 30)
--> count 1

insert into t values (4, null, 40)
--> count 1

select rownum, id from t
--> 1 | 3
--> 2 | 1
--> 3 | 2
--> 4 | 4

select rownum, id from t order by id
--> 2 | 1
--> 3 | 2
--> 1 | 3
--> 4 | 4

select id from t where rownum <= 2
--> 3
--> 1

select id from t where rownum = 2
--> none

select id from t where rownum = 1
--> 3

select id from t where rownum > 1
--> none

select id from t where rownum < 3 and id < 3
--> 1
--> 2

select * from (select id from t order by id) where rownum <= 2
--> 1
--> 2

select id from (select id, rownum r from (select id from t order by id)) where r between 2 and 3
--> 2
--> 3

select max(rownum), count(rownum) from t
--> 4 | 4

select rownum, count(*) from t group by rownum order by 1
--> 1 | 1
--> 2 | 1
--> 3 | 1
--> 4 | 1

select a.id, rownum from t a, t b where a.id = b.id and rownum < 4 order by a.id
--> 1 | 2
--> 2 | 3
--> 3 | 1

update t set n = rownum where rownum <= 3
--> count 3

select id, n from t order by id
--> 1 | 2
--> 2 | 3
--> 3 | 1
--> 4 | 40

delete from t where rownum = 1
--> count 1

select count(*) from t
--> 3

select rownum r, t.* from t where g is null
--> 1 | 4 | NULL | 40

select id from t where rownum <= 1 union all select id from t where rownum <= 1
--> 1
--> 1

select (select count(*) from t x where rownum <= 2) from dual
--> 2

## ROWID

create table r (id int primary key, v varchar2(3))

insert into r values (1, 'a')
--> count 1

insert into r values (2, 'a')
--> count 1

insert into r values (3, 'b')
--> count 1

select length(rowid) from r where id = 1
--> 18

select id from r where rowid = (select max(rowid) from r where v = 'b')
--> 3

delete from r where rowid not in (select min(rowid) from r group by v)
--> count 1

select id from r order by rowid
--> 1
--> 3

select r.id from r where r.rowid is not null order by 1
--> 1
--> 3

## CONNECT BY

create table e (id int, name varchar2(10), boss int)

insert into e values (1, 'king', null)
--> count 1

insert into e values (2, 'blake', 1)
--> count 1

insert into e values (3, 'clark', 1)
--> count 1

insert into e values (4, 'allen', 2)
--> count 1

insert into e values (5, 'ward', 2)
--> count 1

insert into e values (6, 'miller', 3)
--> count 1

select level, name from e start with boss is null connect by prior id = boss order siblings by name
--> 1 | king
--> 2 | blake
--> 3 | allen
--> 3 | ward
--> 2 | clark
--> 3 | miller

select lpad(' ', 2 * level) || name from e connect by boss = prior id start with boss is null order siblings by name desc
-->   king
-->     clark
-->       miller
-->     blake
-->       ward
-->       allen

select name, sys_connect_by_path(name, '/'), connect_by_root name, connect_by_isleaf from e start with id = 1 connect by prior id = boss order by id
--> king | /king | king | 0
--> blake | /king/blake | king | 0
--> clark | /king/clark | king | 0
--> allen | /king/blake/allen | king | 1
--> ward | /king/blake/ward | king | 1
--> miller | /king/clark/miller | king | 1

select name, prior name from e start with id = 1 connect by prior id = boss order by id
--> king | NULL
--> blake | king
--> clark | king
--> allen | blake
--> ward | blake
--> miller | clark

select name from e where level = 2 start with id = 1 connect by prior id = boss order by name
--> blake
--> clark

select name from e where name <> 'blake' start with id = 1 connect by prior id = boss order by name
--> allen
--> clark
--> king
--> miller
--> ward

select level, count(*) from e start with id = 1 connect by prior id = boss group by level order by level
--> 1 | 1
--> 2 | 2
--> 3 | 3

select level from dual connect by level <= 5
--> 1
--> 2
--> 3
--> 4
--> 5

select rownum from dual connect by rownum <= 3
--> 1
--> 2
--> 3

select date '2024-01-01' + level - 1 from dual connect by level <= 3
--> 2024-01-01 00:00:00
--> 2024-01-02 00:00:00
--> 2024-01-03 00:00:00

select count(*) from e connect by prior id = boss
--> 14

select name, level from e start with id = 4 connect by id = prior boss order by level
--> allen | 1
--> blake | 2
--> king | 3

update e set boss = 6 where id = 1
--> count 1

select name from e start with id = 1 connect by prior id = boss
--> error 54000 1436

select name, connect_by_iscycle from e start with id = 1 connect by nocycle prior id = boss order by id
--> king | 0
--> blake | 0
--> clark | 0
--> allen | 0
--> ward | 0
--> miller | 1

select e.name, d.dummy, level from e, dual d where e.id < 10 start with e.id = 2 connect by nocycle prior e.id = e.boss and level < 3 order by e.id
--> blake | X | 1
--> allen | X | 2
--> ward | X | 2

select id, level from (select 1 id, 3 n from dual union all select 2, 2 from dual) connect by level <= n and prior id = id and prior sys_guid() is not null order by id, level
--> 1 | 1
--> 1 | 2
--> 1 | 3
--> 2 | 1
--> 2 | 2

select max(level) from e start with id = 2 connect by nocycle prior id = boss
--> 2

select (select max(level) from dual connect by level <= e.id) from e where id < 4 order by id
--> 1
--> 2
--> 3

## Outer joins with a plus

create table a (id int, x int)

create table b (id int, a_id int, y int)

create table c (id int, b_id int)

insert into a values (1, 1)
--> count 1

insert into a values (2, 2)
--> count 1

insert into a values (3, 3)
--> count 1

insert into b values (10, 1, 5)
--> count 1

insert into b values (11, 1, 6)
--> count 1

insert into b values (12, 2, 5)
--> count 1

insert into c values (100, 10)
--> count 1

select a.id, b.id from a, b where a.id = b.a_id(+) order by 1, 2
--> 1 | 10
--> 1 | 11
--> 2 | 12
--> 3 | NULL

select a.id, b.id from a, b where a.id = b.a_id(+) and b.y(+) = 6 order by 1, 2
--> 1 | 11
--> 2 | NULL
--> 3 | NULL

select a.id, b.id from a, b where a.id = b.a_id(+) and b.y = 6 order by 1, 2
--> 1 | 11

select a.id, b.id, c.id from a, b, c where a.id = b.a_id(+) and b.id = c.b_id(+) order by 1, 2
--> 1 | 10 | 100
--> 1 | 11 | NULL
--> 2 | 12 | NULL
--> 3 | NULL | NULL

select * from b, a where a.id = b.a_id(+) order by 4, 1
--> 10 | 1 | 5 | 1 | 1
--> 11 | 1 | 6 | 1 | 1
--> 12 | 2 | 5 | 2 | 2
--> NULL | NULL | NULL | 3 | 3

select a.id from a, b where a.id = b.a_id(+) and b.id is null
--> 3

select a.id, y from a, b where a.id = a_id(+) and x > 1 order by 1
--> 2 | 5
--> 3 | NULL

select a.id from a, b where a.id(+) = b.a_id(+)
--> error 42601 1468

select a.id from a, b where a.id = b.a_id(+) or a.id = 1
--> error 42601 25556

select a.id, b.id from a, b where b.a_id(+) = a.id and b.y(+) between 5 and 5 order by 1, 2
--> 1 | 10
--> 2 | 12
--> 3 | NULL

select a.id, b.id from a, b where a.id = b.a_id(+) and b.y(+) in (6, 7) order by 1, 2
--> 1 | 11
--> 2 | NULL
--> 3 | NULL

select a.id from a left join b on a.id = b.a_id where a.id = b.id(+)
--> error 42601 25156

## Pivots

create table s (p varchar2(5), q int, v int)

insert into s values ('x', 1, 10)
--> count 1

insert into s values ('x', 2, 20)
--> count 1

insert into s values ('y', 1, 30)
--> count 1

insert into s values ('y', 1, 5)
--> count 1

insert into s values ('z', null, 7)
--> count 1

select * from s pivot (sum(v) for q in (1, 2)) order by p
--> x | 10 | 20
--> y | 35 | NULL
--> z | NULL | NULL

select * from s pivot (sum(v) for q in (1 as one, 2 as "Two")) order by p
--> x | 10 | 20
--> y | 35 | NULL
--> z | NULL | NULL

select * from s pivot (sum(v) s, count(*) c for q in (1 as one, 2 as two)) order by p
--> x | 10 | 1 | 20 | 1
--> y | 35 | 2 | NULL | 0
--> z | NULL | 0 | NULL | 0

select * from (select p, v from s) pivot (max(v) for p in ('x', 'y'))
--> 20 | 30

select "'x'" from (select p, v from s) pivot (max(v) for p in ('x', 'y'))
--> 20

select * from s pivot (sum(v) for (p, q) in (('x', 1) as x1, ('y', 1) as y1))
--> 10 | 35

create table u (id int, a int, b int, c int)

insert into u values (1, 10, 20, null)
--> count 1

insert into u values (2, 1, 2, 3)
--> count 1

select * from u unpivot (v for k in (a, b, c)) order by id, k
--> 1 | A | 10
--> 1 | B | 20
--> 2 | A | 1
--> 2 | B | 2
--> 2 | C | 3

select * from u unpivot include nulls (v for k in (a as 'one', b as 'two', c as 'three')) order by id, k
--> 1 | one | 10
--> 1 | three | NULL
--> 1 | two | 20
--> 2 | one | 1
--> 2 | three | 3
--> 2 | two | 2

select * from u unpivot ((v1, v2) for k in ((a, b) as 'ab', (b, c) as 'bc')) order by id, k
--> 1 | ab | 10 | 20
--> 1 | bc | 20 | NULL
--> 2 | ab | 1 | 2
--> 2 | bc | 2 | 3

## KEEP

create table k (d int, h int, s int)

insert into k values (1, 1, 100)
--> count 1

insert into k values (1, 2, 300)
--> count 1

insert into k values (1, 2, 200)
--> count 1

insert into k values (2, 5, 50)
--> count 1

select d, max(s) keep (dense_rank first order by h), min(s) keep (dense_rank last order by h), sum(s) keep (dense_rank last order by h) from k group by d order by d
--> 1 | 100 | 200 | 500
--> 2 | 50 | 50 | 50

select min(s) keep (dense_rank first order by h desc, s) from k
--> 50

select d, s, max(s) keep (dense_rank first order by h) over (partition by d) m from k order by d, s
--> 1 | 100 | 100
--> 1 | 200 | 100
--> 1 | 300 | 100
--> 2 | 50 | 50

## Rows and percent

select d from k order by s fetch first 50 percent rows only
--> error 42P01 942

select column_value from dual
--> error 42703 904

create table m (id int, v int)

insert into m select level, mod(level, 3) from dual connect by level <= 10
--> count 10

select id from m order by id fetch first 25 percent rows only
--> 1
--> 2
--> 3

select id from m order by id offset 8 rows
--> 9
--> 10

select x.id, y.v from m x cross apply (select max(v) v from m where id < x.id) y where x.id < 4 order by 1
--> 1 | NULL
--> 2 | 1
--> 3 | 2

select x.id, y.v from m x outer apply (select v from m where id = x.id - 1) y where x.id < 4 order by 1
--> 1 | NULL
--> 2 | 1
--> 3 | 2
