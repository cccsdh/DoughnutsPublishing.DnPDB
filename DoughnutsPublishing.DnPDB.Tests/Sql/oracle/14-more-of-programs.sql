## More of programs

create table t (id number primary key, s varchar2(20), n number)

insert into t select level, 's' || level, level * 10 from dual connect by level <= 5
--> count 5

create table log (id number generated always as identity, what varchar2(100))

with function dbl(x number) return number is begin return x * 2; end; select dbl(n) from t where id < 3 order by id
--> 20
--> 40

with function a(x number) return number is begin return x + 1; end; function b(x number) return number is begin return a(x) * 2; end; q as (select b(id) v from t) select sum(v) from q
--> 40

with procedure p(x in out number) is begin x := x + 1; end; function f(x number) return number is y number := x; begin p(y); return y; end; select f(1) from dual
--> 2

create or replace procedure note(s varchar2) is pragma autonomous_transaction; begin insert into log(what) values (s); commit; end;

begin insert into t values (6, 'six', 60); note('a'); rollback; end;

select count(*) from t
--> 5

select what from log order by id
--> a

create or replace procedure bad_auto is pragma autonomous_transaction; begin insert into log(what) values ('x'); end;

begin bad_auto; exception when others then dbms_output.put_line(sqlcode); end;
--> ! -6519

select count(*) from log
--> 1

declare procedure p(n number) is procedure q(m number) is begin dbms_output.put_line('q' || (n + m)); if m > 0 then q(m - 1); end if; end; begin q(n); end; begin p(2); end;
--> ! q4
--> ! q3
--> ! q2

declare function later(x number) return number; function first(x number) return number is begin return later(x) + 1; end; function later(x number) return number is begin return x * 10; end; begin dbms_output.put_line(first(3)); end;
--> ! 31

declare n number; begin execute immediate 'create table dyn (a number)'; execute immediate 'insert into dyn values (:1)' using 4; execute immediate 'select a from dyn' into n; dbms_output.put_line(n); execute immediate 'drop table dyn'; end;
--> ! 4

declare type tt is table of t%rowtype; x tt; begin execute immediate 'select * from t where n > :n order by id' bulk collect into x using 20; dbms_output.put_line(x.count || x(1).s); end;
--> ! 3s3

declare c sys_refcursor; r t%rowtype; begin open c for 'select * from t where id >= :a order by id' using 4; loop fetch c into r; exit when c%notfound; dbms_output.put_line(r.s); end loop; close c; end;
--> ! s4
--> ! s5

declare n number; begin execute immediate 'select id from t where id = 99' into n; exception when no_data_found then dbms_output.put_line('none'); end;
--> ! none

declare n number; begin execute immediate 'selec 1 from dual' into n; exception when others then dbms_output.put_line(sqlcode); end;
--> ! -900

declare type ids is table of number; x ids; begin update t set n = n + 1 returning id bulk collect into x; dbms_output.put_line(x.count); rollback; end;
--> ! 5

create or replace trigger comp for insert or update on t compound trigger
  total number := 0;
  before statement is begin note('bs'); end before statement;
  before each row is begin :new.s := upper(:new.s); end before each row;
  after each row is begin total := total + :new.n; end after each row;
  after statement is begin insert into log(what) values ('total ' || total); end after statement;
end comp;

update t set s = 'x' || id, n = n where id <= 2
--> count 2

select what from log order by id
--> a
--> bs
--> total 30

select s from t where id = 1
--> X1

drop trigger comp

create or replace trigger upd before update of n on t for each row when (new.n > old.n) begin :new.s := 'up'; end;

update t set n = n + 1 where id = 3
--> count 1

update t set n = n - 5 where id = 4
--> count 1

select s from t where id in (3, 4) order by id
--> up
--> s4

create or replace view v as select id, s from t

create or replace trigger vi instead of insert or delete on v for each row begin if inserting then insert into t(id, s, n) values (:new.id, :new.s, 0); else delete from t where id = :old.id; end if; end;

insert into v values (20, 'viaview')
--> count 1

delete from v where id = 5
--> count 1

select id, s, n from t order by id
--> 1 | X1 | 10
--> 2 | X2 | 20
--> 3 | up | 31
--> 4 | s4 | 35
--> 20 | viaview | 0

begin for r in (select id, n from t for update) loop if mod(r.id, 2) = 0 then update t set n = -1 where id = r.id; end if; end loop; end;

select sum(n) from t
--> 38

declare x number := 5; s varchar2(20); begin s := case x when 1 then 'one' when 5 then 'five' else 'other' end; dbms_output.put_line(s); case when x > 10 then dbms_output.put_line('big'); else dbms_output.put_line('small'); end case; end;
--> ! five
--> ! small

declare x number := 5; begin case x when 1 then null; end case; end;
--> error 20000 6592

<<outer>> declare x number := 1; begin declare x number := 2; begin dbms_output.put_line(outer.x || x); end; end;
--> ! 12

begin <<a>> for i in 1 .. 3 loop for j in 1 .. 3 loop continue a when j = 2; exit a when i = 3; dbms_output.put_line(i || j); end loop; end loop; end;
--> ! 11
--> ! 21

declare n number := 0; begin <<again>> n := n + 1; if n < 3 then goto again; end if; dbms_output.put_line(n); end;
--> ! 3

declare d date := date '2024-02-29'; ts timestamp := timestamp '2024-01-01 10:00:00'; i interval day to second := interval '1 2:03:04' day to second; begin dbms_output.put_line(to_char(d + 1, 'YYYY-MM-DD') || ' ' || to_char(ts + i, 'YYYY-MM-DD HH24:MI:SS') || ' ' || extract(hour from i)); end;
--> ! 2024-03-01 2024-01-02 12:03:04 2

declare b boolean := true; begin if b and not (1 = 2) then dbms_output.put_line('yes'); end if; b := null; if b then null; else dbms_output.put_line('null is not true'); end if; end;
--> ! yes
--> ! null is not true

declare subtype small is pls_integer range 1 .. 10; x small; begin x := 11; exception when value_error then dbms_output.put_line('out'); end;
--> ! out

declare x pls_integer := 2147483647; begin x := x + 1; exception when others then dbms_output.put_line(sqlcode); end;
--> ! -1426

declare e exception; pragma exception_init(e, -1); begin insert into t values (1, 'x', 1); exception when e then dbms_output.put_line('dup ' || sqlcode); end;
--> ! dup -1

begin begin raise_application_error(-20001, 'inner'); exception when others then raise_application_error(-20002, 'outer', true); end; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-20002: outer

declare s varchar2(3); begin s := 'abcd'; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-06502: PL/SQL: value or conversion error: character string buffer too small

create or replace function pipe_rows(n number) return sys.odcinumberlist pipelined is begin for i in 1 .. n loop pipe row (i * i); end loop; return; end;

select column_value from table(pipe_rows(3))
--> 1
--> 4
--> 9

select t.id, p.column_value from t, table(pipe_rows(t.id)) p where t.id <= 2 order by 1, 2
--> 1 | 1
--> 2 | 1
--> 2 | 4

select count(*) from t where id member of sys.odcinumberlist(1, 2)
--> error 42804 932

select count(*) from t where id in (select column_value from table(sys.odcinumberlist(1, 2, 3)))
--> 3

create or replace function rec_fact(n number) return number is begin return case when n <= 1 then 1 else n * rec_fact(n - 1) end; end;

select rec_fact(5) from dual
--> 120

create or replace function side return number is begin insert into log(what) values ('side'); return 1; end;

select side from dual
--> error 2F002 14551

declare x number; begin x := side; dbms_output.put_line(x); end;
--> ! 1

insert into t (id, s, n) values (30, 'r', side)
--> count 1

update t set n = rec_fact(id) where id = 3
--> count 1

select n from t where id = 3
--> 6

create or replace function f_det(x number) return number deterministic result_cache is begin return x + 1; end;

create index t_f on t (f_det(id))

select id from t where f_det(id) = 3
--> 2

declare r t%rowtype; begin select * into r from t where id = 1; r.id := 40; insert into t values r returning s into r.s; dbms_output.put_line(r.s); end;
--> ! X1

declare cursor c is select id, s as name from t where id < 3 order by id; type l is table of c%rowtype; x l; begin open c; fetch c bulk collect into x limit 1; dbms_output.put_line(x.count || x(1).name); fetch c bulk collect into x limit 5; dbms_output.put_line(x.count); close c; end;
--> ! 1X1
--> ! 1

alter procedure note compile

drop function missing_one
--> error 42883 4043

select object_name, status from user_objects where object_type = 'FUNCTION' order by object_name
--> F_DET | VALID
--> PIPE_ROWS | VALID
--> REC_FACT | VALID
--> SIDE | VALID

## What is not there
create type pt as object (x number)

-- Oracle differs: columns can have types of objects and collections
create table tt (id number, p pt)
--> error 42704 902

## Refreshing a materialized view, and what an exported script has
create sequence sq minvalue 1 maxvalue 9999999999999999999999999999 increment by 1 start with 7 cache 20 noorder nocycle nokeep noscale global

create table t (id number primary key, s varchar2(5) not null)

create materialized view mv as select s, count(*) n from t group by s

insert into t values (sq.nextval, 'a')

select count(*) from mv
--> 0

begin dbms_mview.refresh('MV'); end;

select * from mv
--> a | 1

create view v as select s, max(id) m from t group by s

select column_name, nullable from user_tab_columns where table_name in ('V', 'MV') order by table_name, column_id
--> S | N
--> N | Y
--> S | N
--> M | Y

## Functions that SQL cannot call
create table t (a number)

create or replace package pk as function pub(n number) return number; procedure p; end;

create or replace package body pk as
  function priv(n number) return number is begin return n + 1; end;
  function pub(n number) return number is begin return n; end;
  procedure p is v number; begin select pub(1) into v from dual; insert into t values (priv(1)); end;
end;

select line, position, text from user_errors where name = 'PK' order by sequence fetch first 2 rows only
--> 4 | 88 | PLS-00231: function 'PRIV' may not be used in SQL
--> 4 | 88 | PL/SQL: ORA-03066: invalid PL/SQL expression

create or replace package body pk as
  function priv(n number) return number is begin return n + 1; end;
  function pub(n number) return number is begin return n; end;
  procedure p is v number; begin select pub(1) into v from dual; insert into t values (pub(2)); v := priv(2); end;
end;

begin pk.p; end;

select a from t
--> 2

declare v number; function loc(a number) return number is begin return a; end; begin select loc(1) into v from dual; end;
--> error 42601 6550

create or replace function fac(n number) return number is v number; begin if n < 2 then return 1; end if; select fac(n - 1) into v from dual; return n * v; end;

select fac(4) from dual
--> 24
