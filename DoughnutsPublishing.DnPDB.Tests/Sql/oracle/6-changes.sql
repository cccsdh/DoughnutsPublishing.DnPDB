## INSERT ALL

create table t1 (a int, b varchar2(5))

create table t2 (a int, c int default 7)

create table src (x int, y varchar2(5))

insert into src values (1, 'one')
--> count 1

insert into src values (2, 'two')
--> count 1

insert into src values (3, null)
--> count 1

insert all into t1 values (x, y) into t2 (a) values (x * 10) select x, y from src
--> count 6

select * from t1 order by a
--> 1 | one
--> 2 | two
--> 3 | NULL

select * from t2 order by a
--> 10 | 7
--> 20 | 7
--> 30 | 7

insert all when x > 1 then into t1 (a) values (x + 100) when x > 2 then into t2 values (x, x) into t1 values (x, 'n') else into t1 (b) values ('else') select x from src
--> count 5

select * from t1 order by a, b
--> 1 | one
--> 2 | two
--> 3 | n
--> 3 | NULL
--> 102 | NULL
--> 103 | NULL
--> NULL | else

select * from t2 order by a
--> 3 | 3
--> 10 | 7
--> 20 | 7
--> 30 | 7

insert first when x = 1 then into t1 values (1000, 'f') when x < 3 then into t1 values (2000, 'g') else into t2 values (3000, 1) select x from src
--> count 3

select * from t1 where a >= 1000 or b = 'g' order by a
--> 1000 | f
--> 2000 | g

insert all into t1 values (5, 'm') into t1 values (6, 'm') select * from dual
--> count 2

select count(*) from t1
--> 11

insert all into t2 select x, x from src
--> error 42702 918

select count(*) from t2
--> 5

insert into t1 (a, b) values (1, 'toolong')
--> error 22001 12899

insert into t1 (a) select x from src where x = 1
--> count 1

insert into t1 values (1)
--> error 42601 947

insert into t1 values (1, 'a', 3)
--> error 42601 913

insert into t1 (a, a) values (1, 2)
--> error 42701 957

## MERGE

create table d (id int primary key, v int, s varchar2(5))

create table n (id int, v int)

insert into d values (1, 10, 'a')
--> count 1

insert into d values (2, 20, 'b')
--> count 1

insert into d values (3, 30, 'c')
--> count 1

insert into n values (2, 200)
--> count 1

insert into n values (3, 300)
--> count 1

insert into n values (4, 400)
--> count 1

insert into n values (5, null)
--> count 1

merge into d using n on (d.id = n.id) when matched then update set d.v = n.v where n.v < 300 when not matched then insert (id, v) values (n.id, n.v) where n.v is not null
--> count 2

select * from d order by id
--> 1 | 10 | a
--> 2 | 200 | b
--> 3 | 30 | c
--> 4 | 400 | NULL

merge into d x using (select 1 id from dual union all select 2 from dual) y on (x.id = y.id) when matched then update set v = v + 1 delete where v > 100
--> count 2

select * from d order by id
--> 1 | 11 | a
--> 3 | 30 | c
--> 4 | 400 | NULL

merge into d using n on (d.id = n.id) when matched then update set d.id = 9
--> error 42809 38104

merge into d using (select 4 id from dual union all select 4 from dual) n on (d.id = n.id) when matched then update set d.v = 1
--> error 21000 30926

merge into d using dual on (d.id = 77) when not matched then insert values (77, 1, 'z')
--> count 1

select count(*) from d
--> 4

## UPDATE and DELETE

create table e (id int primary key, dept int, sal int)

create table p (id int primary key, name varchar2(5), bonus int)

insert into e values (1, 1, 100)
--> count 1

insert into e values (2, 1, 200)
--> count 1

insert into e values (3, 2, 300)
--> count 1

insert into p values (1, 'one', 5)
--> count 1

insert into p values (2, 'two', 6)
--> count 1

update e set (dept, sal) = (select id + 10, bonus from p where p.id = e.dept) where id < 3
--> count 2

select * from e order by id
--> 1 | 11 | 5
--> 2 | 11 | 5
--> 3 | 2 | 300

update (select e.sal, p.bonus from e join p on e.dept = p.id) set sal = bonus
--> count 1

select * from e order by id
--> 1 | 11 | 5
--> 2 | 11 | 5
--> 3 | 2 | 6

update (select sal from e where id = 1) set sal = 1
--> count 1

delete from (select * from e where id = 1)
--> count 1

select * from e order by id
--> 2 | 11 | 5
--> 3 | 2 | 6

update e set sal = (select bonus from p where id = 99) where id = 2
--> count 1

update e set sal = default where id = 3
--> count 1

select * from e order by id
--> 2 | 11 | NULL
--> 3 | 2 | NULL

update e a set a.sal = (select max(b.sal) + 1 from e b where b.dept = a.dept)
--> count 2

update e set nothere = 1
--> error 42703 904

update e set sal = (select id from p)
--> error 21000 1427

truncate table e

select count(*) from e
--> 0

update p set name = 'x' where id = 1 returning name into :v
--> error 07001 1008

insert into p (id) values ('a')
--> error 22018 1722

select * from p where id = 1 for update
--> 1 | one | 5

select * from p where id = 1 for update of name nowait
--> 1 | one | 5

select * from p order by id for update skip locked
--> 1 | one | 5
--> 2 | two | 6

lock table p in exclusive mode

select /*+ full(p) */ count(*) from p sample (99.99)
--> 2

select count(*) from scott.p
--> error 42P01 942

select id from p where name = any ('two', 'x') order by id
--> 2

select id from p where bonus > all (4, 5)
--> 2

select id from p where (id, name) in ((2, 'two'), (3, 'x'))
--> 2

select id from p where (id, bonus) = ((2, 6))
--> 2

select p.id, count(*) over () from p order by id
--> 1 | 2
--> 2 | 2

select id, name from p group by id
--> error 42803 979

select count(distinct name), count(all id) from p
--> 2 | 2

select listagg(name, ',') within group (order by id) from p
--> one,two

select grouping(id), id, sum(bonus) from p group by rollup(id) order by 1, 2
--> 0 | 1 | 5
--> 0 | 2 | 6
--> 1 | NULL | 11

select id from p where exists (select 1 from dual) intersect select 2 from dual
--> 2

(select id from p) minus (select 1 from dual)
--> 2

select 1 a from dual union select 2 from dual order by a desc
--> 2
--> 1

## Trees with more

create table org (id int primary key, up int, name varchar2(10), pay number(8,2))

create table loc (id int, city varchar2(10))

insert into org values (1, null, 'top', 100)
--> count 1

insert into org values (2, 1, 'left', 50)
--> count 1

insert into org values (3, 1, 'right', 60)
--> count 1

insert into org values (4, 2, 'll', 10)
--> count 1

insert into org values (5, 2, 'lr', 20)
--> count 1

insert into org values (6, 3, 'rl', 30)
--> count 1

insert into loc values (2, 'Rome')
--> count 1

insert into loc values (3, 'Paris')
--> count 1

insert into loc values (4, 'Oslo')
--> count 1

select o.name, l.city, level from org o, loc l where o.id = l.id start with o.id = 2 connect by prior o.id = o.up order by o.id
--> left | Rome | 1
--> ll | Oslo | 2

select o.name, l.city, level from org o left join loc l on o.id = l.id start with o.up is null connect by prior o.id = o.up order by o.id
--> top | NULL | 1
--> left | Rome | 2
--> right | Paris | 2
--> ll | Oslo | 3
--> lr | NULL | 3
--> rl | NULL | 3

select o.name, l.city from org o join loc l on o.id = l.id where l.city <> 'Oslo' start with o.id = 2 connect by prior o.id = o.up
--> left | Rome

select connect_by_root name r, sum(pay) from org start with up = 1 connect by prior id = up group by connect_by_root name order by 1
--> left | 80
--> right | 90

select level, max(prior name) from org start with id = 1 connect by prior id = up group by level having count(*) > 1 order by 1
--> 2 | top
--> 3 | right

select name, rownum, level from org start with id = 1 connect by prior id = up order siblings by pay desc
--> top | 1 | 1
--> right | 2 | 2
--> rl | 3 | 3
--> left | 4 | 2
--> lr | 5 | 3
--> ll | 6 | 3

select * from (select name, rownum r from org start with id = 1 connect by prior id = up order siblings by name) where r <= 3
--> top | 1
--> left | 2
--> ll | 3

select name from org start with id in (select id from org where up = 1) connect by prior id = up and level <= 2 order by id
--> left
--> right
--> ll
--> lr
--> rl

select name, (select count(*) from org b start with b.id = a.id connect by prior b.id = b.up) - 1 below from org a order by id
--> top | 5
--> left | 2
--> right | 1
--> ll | 0
--> lr | 0
--> rl | 0

select name, sys_connect_by_path(id, '>') p from org where connect_by_isleaf = 1 start with id = 1 connect by prior id = up order by p
--> ll | >1>2>4
--> lr | >1>2>5
--> rl | >1>3>6

select level from org
--> error 42601 1788

select prior name from org
--> error 42601 1788

select connect_by_iscycle from org connect by prior id = up
--> error 42601 30930

select sys_connect_by_path(name, '/') from org
--> error 42601 1788

select name, row_number() over (order by level desc, name) n from org start with id = 1 connect by prior id = up order by n
--> ll | 1
--> lr | 2
--> rl | 3
--> left | 4
--> right | 5
--> top | 6

select distinct level from org start with id = 1 connect by prior id = up order by 1
--> 1
--> 2
--> 3

select count(*) from org where level < 3 start with id = 1 connect by prior id = up
--> 3

with t (id, up, name, d) as (select id, up, name, 1 from org where up is null union all select o.id, o.up, o.name, t.d + 1 from org o join t on o.up = t.id) select name, d from t order by id
--> top | 1
--> left | 2
--> right | 2
--> ll | 3
--> lr | 3
--> rl | 3

select rownum n, x.* from (select level l from dual connect by level < 4) x where l > 1
--> 1 | 2
--> 2 | 3

select to_char(date '2024-01-29' + rownum, 'YYYY-MM-DD') d from dual connect by rownum <= 3
--> 2024-01-30
--> 2024-01-31
--> 2024-02-01

select name from org where rownum = 1 order by pay desc
--> top

select name from (select name from org order by pay desc) where rownum = 1
--> top

select sum(pay) from org where rownum <= 2
--> 150

select count(*) from org a, org b where rownum <= 7
--> 7

select rownum from org group by rownum having rownum < 3 order by rownum
--> 1
--> 2

select name from org where rownum <= 2 or id = 6
--> top
--> left
--> rl

select case when rownum = 1 then 'first' else 'other' end from org where id < 3
--> first
--> other

update org set pay = pay + 1 where id in (select id from (select id from org order by pay) where rownum <= 2)
--> count 2

select id, pay from org order by id
--> 1 | 100
--> 2 | 50
--> 3 | 60
--> 4 | 11
--> 5 | 21
--> 6 | 30

update (select o.pay, l.city from org o, loc l where o.id = l.id) set pay = 0 where city = 'Rome'
--> count 1

select id, pay from org order by id
--> 1 | 100
--> 2 | 0
--> 3 | 60
--> 4 | 11
--> 5 | 21
--> 6 | 30

update (select l.city, o.pay from org o, loc l where o.up = l.id) set city = 'x'
--> error 21000 30926

delete from (select o.* from org o where o.id = 6)
--> count 1

select count(*) from org
--> 5

delete org where id = 5
--> count 1

update org o set (name, pay) = (select city, 7 from loc l where l.id = o.id) where exists (select 1 from loc l where l.id = o.id)
--> count 3

select * from org order by id
--> 1 | NULL | top | 100
--> 2 | 1 | Rome | 7
--> 3 | 1 | Paris | 7
--> 4 | 2 | Oslo | 7

update org set name = default, pay = null where id = 4
--> count 1

select * from org where id = 4
--> 4 | 2 | NULL | NULL

## Outer joins and more

create table a (id int, k int)

create table b (id int, k int, s varchar2(3))

insert into a select level, mod(level, 3) from dual connect by level <= 4
--> count 4

insert into b values (1, 1, 'x')
--> count 1

insert into b values (2, 5, null)
--> count 1

select a.id, b.s from a, b where a.k = b.k(+) and nvl(b.s(+), 'x') = 'x' order by 1
--> 1 | x
--> 2 | NULL
--> 3 | NULL
--> 4 | x

select a.id, b.s from a, b where a.k = b.k(+) and nvl(b.s, 'none') = 'none' order by 1
--> 2 | NULL
--> 3 | NULL

select a.id, c.n from a, (select k, count(*) n from b group by k) c where a.k = c.k(+) order by 1
--> 1 | 1
--> 2 | NULL
--> 3 | NULL
--> 4 | 1

select x.id, y.id from a x, a y where x.id = y.id(+) - 1 order by 1
--> 1 | 2
--> 2 | 3
--> 3 | 4
--> 4 | NULL

select a.id, b.id, c.id from a, b, a c where a.k = b.k(+) and a.id = c.id(+) and c.k(+) > 0 order by 1
--> 1 | 1 | 1
--> 2 | NULL | 2
--> 3 | NULL | NULL
--> 4 | 1 | 4

select a.id from a, b where a.id = b.id(+) and b.id(+) = a.k order by 1
--> 1
--> 2
--> 3
--> 4

select a.id, (select max(b.s) from b where b.k(+) = a.k) from a order by 1
--> 1 | x
--> 2 | NULL
--> 3 | NULL
--> 4 | x

select a.id from a, b where b.k(+) = 1 and a.id < 3 order by 1
--> 1
--> 2

select count(*) from a, b where a.k = b.k(+) group by a.id having count(b.id) > 0 order by 1
--> 1
--> 1

select a.id from a, b where a.id(+) = b.id and b.id(+) = a.id
--> error 42601 1416

select 1 from a full join b on a.id = b.id where rownum = 1
--> 1

select * from a natural join b
--> 1 | 1 | x

select id, k from a join b using (id, k)
--> 1 | 1

select a.id from a inner join b on a.id = b.id cross join b c order by 1
--> 1
--> 1
--> 2
--> 2

select a.id, v.column_value from a, lateral (select 5 column_value from dual) v where a.id = 1
--> 1 | 5

## Pivots and more

create table s (y int, m varchar2(3), v number)

insert into s values (2023, 'jan', 1.5)
--> count 1

insert into s values (2023, 'feb', 2)
--> count 1

insert into s values (2024, 'jan', 3)
--> count 1

insert into s values (2024, null, 4)
--> count 1

select * from s pivot (sum(v) for m in ('jan' jan, 'feb' as feb, 'mar' mar)) order by y
--> 2023 | 1.5 | 2 | NULL
--> 2024 | 3 | NULL | NULL

select y, jan_total, "FEB_N" from s pivot (sum(v) as total, count(v) n for m in ('jan' jan, 'feb' feb)) p order by p.y
--> 2023 | 1.5 | 1
--> 2024 | 3 | 0

select * from (select y, m, v from s) pivot (max(v) as mx, min(v) as mn for (m) in ('jan')) order by 1
--> 2023 | 1.5 | 1.5
--> 2024 | 3 | 3

select * from (select m, v from s) pivot (listagg(v, '+') within group (order by v) for m in ('jan' j, 'feb' f))
--> 1.5+3 | 2

select * from s pivot (v for m in ('jan'))
--> error 42601 56902

select k, x from (select 1 a, 'q' b from dual) unpivot (x for k in (a, b))
--> error 42804 1790

select * from (select 1 a, null b from dual) unpivot (x for k in (a as 1, b as 2))
--> 1 | 1

select * from (select 1 a, 2 b, 'n' c from dual) unpivot (x for (k, l) in (a as ('a', 1), b as ('b', 2)))
--> n | a | 1 | 1
--> n | b | 2 | 2

## Merges and more

create table d (id int primary key, v varchar2(5), n int default 3)

create sequence sq

insert into d (id, v) values (1, 'a')
--> count 1

merge into d using (select 1 id, 'z' v from dual union all select 2, 'y' from dual) s on (d.id = s.id) when not matched then insert (id, v, n) values (s.id, s.v, default) when matched then update set v = s.v, n = default
--> count 2

select * from d order by id
--> 1 | z | 3
--> 2 | y | 3

merge into d t using dual on (t.id = 5) when matched then update set v = 'q' when not matched then insert (id, v) values (5, 'new')
--> count 1

merge into d t using dual on (t.id = 5) when matched then update set v = 'q' when not matched then insert (id, v) values (5, 'new')
--> count 1

select * from d order by id
--> 1 | z | 3
--> 2 | y | 3
--> 5 | q | 3

merge into d t using dual on (1 = 2) when not matched then insert (id, v) values (sq.nextval + 10, 'long value')
--> error 22001 12899

merge into d t using dual on (1 = 2) when not matched then insert (t.id, t.v) values (sq.nextval + 10, 'v')
--> count 1

merge into d t using d s on (t.id = s.id) when matched then update set t.v = s.v || 'x' where s.id = 1 delete where t.v = 'zx'
--> count 1

merge into d using dual on d.id = 1 when matched then update set v = 'k'
--> error 42601 969

create table p1 (id int primary key, t varchar2(3))

create table c1 (id int primary key, p int references p1, t varchar2(3))

insert all into p1 values (sq.nextval, 'p') into c1 values (sq.currval, sq.currval, 'c') select 1 from dual
--> count 2

select p1.id - c1.p, c1.id - p1.id from p1, c1
--> 0 | 0

insert all when a = 1 then into p1 (id) values (a * 100) into c1 (id) values (a * 100) when a = 9 then into p1 values (0, 'x') select level a from dual connect by level < 3
--> count 2

select count(*) from p1
--> 2

insert into c1 values (5, 77, 'c')
--> error 23503 2291

insert into p1 select * from p1
--> error 23505 1

insert into p1 (id, t) select id + 1000, t from p1
--> count 2

select count(*) from p1
--> 4

insert into p1 (p1.id) values (7)
--> count 1

insert into p1 x (id) values (8)
--> count 1

insert into p1 values (9, 'x'), (10, 'y')
--> count 2

select count(*) from p1
--> 8
