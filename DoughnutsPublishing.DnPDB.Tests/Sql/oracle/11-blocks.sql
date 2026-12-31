## Blocks

begin null; end;

begin dbms_output.put_line('hello'); dbms_output.put_line(12.50); dbms_output.put('a'); dbms_output.put('b'); dbms_output.new_line; end;
--> ! hello
--> ! 12.5
--> ! ab

declare
  a number := 3;
  b varchar2(10) default 'x';
  c constant number := a * 2;
  d date := date '2024-01-31';
  e boolean := a > 2;
  f pls_integer;
begin
  dbms_output.put_line(a || b || c || d);
  if e then dbms_output.put_line('yes'); elsif a = 3 then dbms_output.put_line('no'); else null; end if;
  if f is null then dbms_output.put_line('null'); end if;
  a := a + 1;
  dbms_output.put_line(to_char(a, '990.0'));
end;
--> ! 3x631-JAN-24
--> ! yes
--> ! null
--> !    4.0

declare c constant number := 1; begin c := 2; end;
--> error 42601 6550

declare a number not null := 1; begin a := null; end;
--> error 42601 6550

declare a number(3) := 1; begin a := 1000; end;
--> error 22000 6502

declare a varchar2(3); begin a := 'abcd'; end;
--> error 22000 6502

declare a number; begin a := 'x'; end;
--> error 22000 6502

declare a number; begin a := 1/0; end;
--> error 22012 1476

begin x := 1; end;
--> error 42601 6550

begin nothing(1); end;
--> error 42601 6550

begin if 1 = 1 then null; end; end;
--> error 42601 6550

declare a number begin null; end;
--> error 42601 6550

begin select 1; end;
--> error 42601 6550

begin
  for i in 1..3 loop dbms_output.put_line(i); end loop;
  for i in reverse 1..3 loop dbms_output.put_line('r' || i); end loop;
  for i in 3..1 loop dbms_output.put_line('never'); end loop;
end;
--> ! 1
--> ! 2
--> ! 3
--> ! r3
--> ! r2
--> ! r1

declare i number := 0;
begin
  loop i := i + 1; exit when i > 2; continue when i = 1; dbms_output.put_line(i); end loop;
  while i < 5 loop i := i + 1; end loop;
  dbms_output.put_line(i);
  <<outer>> for a in 1..3 loop for b in 1..3 loop exit outer when a = 2 and b = 2; dbms_output.put_line(a || '-' || b); end loop; end loop outer;
end;
--> ! 2
--> ! 5
--> ! 1-1
--> ! 1-2
--> ! 1-3
--> ! 2-1

declare n number := 2;
begin
  case n when 1 then dbms_output.put_line('one'); when 2 then dbms_output.put_line('two'); else null; end case;
  case when n > 5 then null; when n > 1 then dbms_output.put_line('big'); end case;
  dbms_output.put_line(case n when 2 then 'T' else 'F' end);
  case n when 7 then null; end case;
end;
--> error 20000 6592

begin
  dbms_output.put_line('a');
  goto done;
  dbms_output.put_line('b');
  <<done>>
  dbms_output.put_line('c');
end;
--> ! a
--> ! c

<<b1>> declare x number := 1; begin declare x number := 2; begin dbms_output.put_line(x || b1.x); end; end b1;
--> ! 21

begin dbms_output.put_line(null); dbms_output.put_line(''); dbms_output.put_line('  x '); end;
--> ! 
--> ! 
--> !   x 

declare a number; b a%type := 5; begin dbms_output.put_line(b); end;
--> ! 5

declare b boolean; begin if b then dbms_output.put_line('t'); elsif not b then dbms_output.put_line('f'); else dbms_output.put_line('n'); end if; b := null; b := 1 = 1 and (2 > 1 or null); if b then dbms_output.put_line('t'); end if; end;
--> ! n
--> ! t

declare s varchar2(5) := ''; begin if s is null then dbms_output.put_line('empty'); end if; dbms_output.put_line(length(s) || 'x' || nvl(s, 'nn')); end;
--> ! empty
--> ! xnn

begin dbms_output.put_line(2 ** 3 || ' ' || mod(7, 3) || ' ' || upper('x') || ' ' || instr('abc', 'c')); end;
--> ! 8 1 X 3

declare subtype t is number(3); a t := 5; begin a := 9999; end;
--> error 22000 6502

declare a pls_integer := 7; b simple_integer := 1; begin a := a / 2; dbms_output.put_line(a); a := 2147483647; a := a + 1; end;
--> error 22003 1426

begin return; end;

begin return 1; end;
--> error 42601 6550

declare d timestamp := timestamp '2024-01-02 03:04:05.6'; i interval day to second := interval '1' day; begin dbms_output.put_line(d + i); dbms_output.put_line(extract(year from d)); end;
--> ! 03-JAN-24 03.04.05.600000000 AM
--> ! 2024

## SQL in blocks

create table t (id number primary key, s varchar2(10), n number(5,1))

begin insert into t values (1, 'a', 1.5); insert into t values (2, 'b', 2.5); dbms_output.put_line(sql%rowcount); update t set n = n + 1; dbms_output.put_line(sql%rowcount); end;
--> ! 1
--> ! 2

declare a number; b varchar2(10); begin select id, s into a, b from t where id = 1; dbms_output.put_line(a || b || sql%rowcount); end;
--> ! 1a1

declare a number; begin select id into a from t where id = 99; end;
--> error 02000 1403

declare a number; begin select id into a from t; end;
--> error 21000 1422

declare a number; begin select id, s into a from t where id = 1; end;
--> error 42601 6550

declare id number := 2; c number; begin select count(*) into c from t where id = id; dbms_output.put_line(c); select count(*) into c from t where t.id = 2; dbms_output.put_line(c); end;
--> ! 2
--> ! 1

declare r t%rowtype; begin select * into r from t where id = 1; dbms_output.put_line(r.id || r.s || r.n); r.id := 5; r.s := 'new'; insert into t values r; update t set row = r where id = 5; dbms_output.put_line(sql%rowcount); end;
--> ! 1a2.5
--> ! 1

select * from t order by id
--> 1 | a | 2.5
--> 2 | b | 3.5
--> 5 | new | 2.5

declare v t.s%type; begin v := 'abcdefghijkl'; end;
--> error 22000 6502

begin for r in (select id, s from t order by id) loop dbms_output.put_line(r.id || ':' || r.s); end loop; end;
--> ! 1:a
--> ! 2:b
--> ! 5:new

declare cursor c is select id, s from t order by id; r c%rowtype;
begin
  open c; dbms_output.put_line(c%rowcount); fetch c into r; dbms_output.put_line(r.s || c%rowcount); if c%found and not c%notfound and c%isopen then dbms_output.put_line('ok'); end if;
  loop fetch c into r; exit when c%notfound; dbms_output.put_line(r.id); end loop; dbms_output.put_line(r.id || ' ' || c%rowcount);
  close c; if not c%isopen then dbms_output.put_line('closed'); end if;
end;
--> ! 0
--> ! a1
--> ! ok
--> ! 2
--> ! 5
--> ! 5 3
--> ! closed

declare cursor c (p number, q varchar2 default 'a') is select id from t where id >= p order by id; begin for r in c(2) loop dbms_output.put_line(r.id); end loop; for r in c(p => 5) loop dbms_output.put_line('x' || r.id); end loop; end;
--> ! 2
--> ! 5
--> ! x5

declare cursor c is select 1 x from dual; n number; begin fetch c into n; end;
--> error 24000 1001

declare cursor c is select 1 x from dual; begin open c; open c; end;
--> error 24000 6511

declare cursor c is select 1 x from dual; begin close c; end;
--> error 24000 1001

declare cursor c is select 1 x from dual; begin if c%found then null; end if; end;
--> error 24000 1001

declare c sys_refcursor; n number; begin open c for select id from t order by id; fetch c into n; dbms_output.put_line(n); close c; open c for 'select id from t where id > :1 order by id' using 1; fetch c into n; dbms_output.put_line(n); close c; end;
--> ! 1
--> ! 2

declare cursor c is select id, n from t where id = 1 for update; begin for r in c loop update t set n = 100 where current of c; end loop; dbms_output.put_line(sql%rowcount); end;
--> ! 1

select n from t where id = 1
--> 100

declare n number; s varchar2(10); begin execute immediate 'select count(*) from t' into n; dbms_output.put_line(n); execute immediate 'insert into t values (:a, :b, :c)' using 9, 'dyn', 1; dbms_output.put_line(sql%rowcount); execute immediate 'update t set s = ''u'' where id = :1 returning s into :2' using 9 returning into s; dbms_output.put_line(s); execute immediate 'begin :x := :y * 2; end;' using out n, 21; dbms_output.put_line(n); end;
--> ! 3
--> ! 1
--> ! u
--> ! 42

begin execute immediate 'create table dyn (a number)'; execute immediate 'insert into dyn values (1)'; end;

select * from dyn
--> 1

begin execute immediate 'nonsense'; end;
--> error 42601 900

declare i number; s varchar2(10); begin insert into t (id, s) values (20, 'ret') returning id, s into i, s; dbms_output.put_line(i || s); update t set s = 'zz' where id = 20 returning s into s; dbms_output.put_line(s); delete from t where id = 20 returning id into i; dbms_output.put_line(i); update t set s = 'q' where id = 777 returning s into s; dbms_output.put_line(sql%rowcount || nvl(s, '-')); end;
--> ! 20ret
--> ! zz
--> ! 20
--> ! 0zz

begin delete from t where id = 777; if sql%notfound then dbms_output.put_line('none'); end if; if sql%found then dbms_output.put_line('some'); end if; end;
--> ! none

begin create table no (a number); end;
--> error 42601 6550

create sequence sq

declare n number := sq.nextval; begin n := sq.nextval; dbms_output.put_line(n || ' ' || sq.currval); end;
--> ! 2 2

declare type rec is record (a number := 7, b varchar2(5), c t%rowtype); r rec; q rec; begin dbms_output.put_line(r.a); r.b := 'x'; r.c.s := 'deep'; q := r; dbms_output.put_line(q.b || q.c.s); select id, s into r.a, r.b from t where id = 2; dbms_output.put_line(r.a || r.b); end;
--> ! 7
--> ! xdeep
--> ! 2b

merge into t using dual on (t.id = 1) when matched then update set s = 'm'
--> count 1

begin merge into t using dual on (t.id = 1) when matched then update set s = 'm'; dbms_output.put_line(sql%rowcount); end;
--> ! 1

declare n number; begin select max(id) into n from t where 1 = 0; dbms_output.put_line(nvl(to_char(n), 'null')); end;
--> ! null

## Exceptions

create table t (id number primary key, s varchar2(10) not null)

begin raise no_data_found; exception when no_data_found then dbms_output.put_line(sqlcode || ' ' || sqlerrm); end;
--> ! 100 ORA-01403: no data found

declare n number; begin n := 1/0; exception when zero_divide then dbms_output.put_line(sqlcode || ' ' || sqlerrm); end;
--> ! -1476 ORA-01476: divisor is equal to zero

declare n number; begin n := 'x'; exception when value_error then dbms_output.put_line(sqlcode || ' ' || sqlerrm); end;
--> ! -6502 ORA-06502: PL/SQL: value or conversion error: character to number conversion error

declare n varchar2(2); begin n := 'xxx'; exception when others then dbms_output.put_line(sqlcode || ' ' || sqlerrm); end;
--> ! -6502 ORA-06502: PL/SQL: value or conversion error: character string buffer too small

begin insert into t values (1, 'a'); insert into t values (1, 'b'); exception when dup_val_on_index then dbms_output.put_line(sqlcode); end;
--> ! -1

select * from t
--> 1 | a

begin insert into t values (2, 'a'); insert into t values (1, 'b'); end;
--> error 23505 1

select count(*) from t
--> 1

declare e exception; begin raise e; exception when e then dbms_output.put_line(sqlcode || ' ' || sqlerrm); end;
--> ! 1 User-Defined Exception

declare e exception; begin raise e; end;
--> error 45000 6510

declare e exception; pragma exception_init(e, -1400); begin insert into t values (5, null); exception when e then dbms_output.put_line('mine ' || sqlcode); end;
--> ! mine -1400

begin raise_application_error(-20001, 'My error'); end;
--> error 45000 20001

begin raise_application_error(-20001, 'My error'); exception when others then dbms_output.put_line(sqlcode || ' ' || sqlerrm); raise; end;
--> error 45000 20001

begin raise_application_error(-1, 'My error'); end;
--> error 45000 21000

declare e exception; pragma exception_init(e, -20005); begin raise_application_error(-20005, 'five'); exception when e then dbms_output.put_line(sqlerrm); end;
--> ! ORA-20005: five

begin begin raise too_many_rows; exception when no_data_found then dbms_output.put_line('no'); end; exception when too_many_rows or zero_divide then dbms_output.put_line('outer'); end;
--> ! outer

begin begin raise no_data_found; exception when no_data_found then raise_application_error(-20002, 'wrapped'); end; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-20002: wrapped

begin dbms_output.put_line(sqlcode || ' ' || sqlerrm); dbms_output.put_line(sqlerrm(-1403)); dbms_output.put_line(sqlerrm(-20001)); dbms_output.put_line(sqlerrm(100)); dbms_output.put_line(sqlerrm(-1)); end;
--> ! 0 ORA-0000: normal, successful completion
--> ! ORA-01403: no data found
--> ! ORA-20001: 
--> ! ORA-01403: no data found
--> ! ORA-00001: unique constraint (.) violated on table . columns ()

declare x number := 'a'; begin null; exception when others then dbms_output.put_line('not here'); end;
--> error 22000 6502

begin declare x number := 'a'; begin null; end; exception when others then dbms_output.put_line('here'); end;
--> ! here

begin raise; end;
--> error 42601 6550

begin insert into t values (30, 'x'); begin insert into t values (31, 'x'); insert into t values (31, 'x'); exception when others then dbms_output.put_line('caught'); end; end;
--> ! caught

select id from t order by id
--> 1
--> 30
--> 31

begin insert into t values (40, 'x'); savepoint a; insert into t values (41, 'x'); rollback to a; insert into t values (42, 'x'); commit; insert into t values (43, 'x'); rollback; end;

select id from t order by id
--> 1
--> 30
--> 31
--> 40
--> 42

begin rollback to nowhere; end;
--> error 3B001 1086

begin insert into t values (50, 'x'); commit; insert into t values (50, 'x'); end;
--> error 23505 1

select id from t order by id
--> 1
--> 30
--> 31
--> 40
--> 42
--> 50

declare n number; begin select 1 into n from dual where 1 = 0; exception when others then case sqlcode when 100 then dbms_output.put_line('100'); else dbms_output.put_line('other'); end case; end;
--> ! 100

begin null; exception when others then null; when no_data_found then null; end;
--> error 42601 6550

begin raise nothing; end;
--> error 42601 6550

declare a number; begin a := to_number('1x'); exception when invalid_number then dbms_output.put_line('invalid'); when value_error then dbms_output.put_line('value'); end;
--> ! value

declare a number; begin select to_number('1x') into a from dual; exception when invalid_number then dbms_output.put_line('invalid'); when value_error then dbms_output.put_line('value'); end;
--> ! invalid

begin dbms_output.put_line(dbms_utility.format_error_stack || '.'); raise no_data_found; exception when others then dbms_output.put_line(rtrim(dbms_utility.format_error_stack, chr(10))); end;
--> ! .
--> ! ORA-01403: no data found
