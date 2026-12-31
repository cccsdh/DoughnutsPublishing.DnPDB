## Packages

create table t (id number primary key, s varchar2(20), n number)

insert into t select level, 's' || level, level * 10 from dual connect by level <= 5
--> count 5

create or replace package pk as
  c constant number := 7;
  v number := 1;
  type rec is record (a number, b varchar2(20));
  type list is table of rec index by pls_integer;
  cursor cur (p number) is select id, s from t where id > p order by id;
  bad exception;
  pragma exception_init(bad, -20123);
  procedure add (x number);
  function get return number;
  function twice (x number) return number;
  function twice (x varchar2) return varchar2;
  procedure fail;
end pk;

begin pk.add(1); end;
--> error HY000 4067

create or replace package body pk as
  hidden number := 5;
  function helper (x number) return number is begin return x + hidden; end;
  procedure add (x number) is begin v := v + x; hidden := hidden + 1; end;
  function get return number is begin return helper(v); end;
  function twice (x number) return number is begin return x * 2; end;
  function twice (x varchar2) return varchar2 is begin return x || x; end twice;
  procedure fail is begin raise_application_error(-20123, 'bad thing'); end;
begin
  hidden := 100;
end pk;

begin pk.add(1); dbms_output.put_line(pk.v || ' ' || pk.get || ' ' || pk.c); end;
--> ! 2 103 7

begin pk.v := pk.v + 10; dbms_output.put_line(pk.v || ' ' || pk.get); end;
--> ! 12 113

select pk.get, pk.twice(4), pk.twice('a') from dual
--> 113 | 8 | aa

begin dbms_output.put_line(pk.hidden); end;
--> error 42601 6550

begin dbms_output.put_line(pk.helper(1)); end;
--> error 42601 6550

begin pk.fail; exception when pk.bad then dbms_output.put_line(sqlerrm); end;
--> ! ORA-20123: bad thing

declare r pk.rec; l pk.list; begin r.a := 1; l(1) := r; l(5).b := 'x'; dbms_output.put_line(l.count || l(1).a || l(5).b); for x in pk.cur(3) loop dbms_output.put_line(x.s); end loop; open pk.cur(4); dbms_output.put_line(case when pk.cur%isopen then 'open' end); close pk.cur; end;
--> ! 21x
--> ! s4
--> ! s5
--> ! open

select pk.v from dual
--> error 42601 6553

select pk.c from dual
--> error 42601 6553

begin dbms_output.put_line(pk.v || ' ' || pk.get); end;
--> ! 12 113

select object_name, object_type, status from user_objects where object_name = 'PK' order by object_type
--> PK | PACKAGE | VALID
--> PK | PACKAGE BODY | VALID

select object_name, procedure_name, object_type, subprogram_id, overload from user_procedures order by object_name, subprogram_id
--> PK | ADD | PACKAGE | 2 | NULL
--> PK | GET | PACKAGE | 3 | NULL
--> PK | TWICE | PACKAGE | 4 | 1
--> PK | TWICE | PACKAGE | 5 | 2
--> PK | FAIL | PACKAGE | 6 | NULL

select object_name, package_name, argument_name, position, sequence, data_type, in_out, overload, subprogram_id, data_level, type_name from user_arguments order by subprogram_id, sequence
--> ADD | PK | X | 1 | 1 | NUMBER | IN | NULL | 2 | 0 | NULL
--> GET | PK | NULL | 0 | 1 | NUMBER | OUT | NULL | 3 | 0 | NULL
--> TWICE | PK | NULL | 0 | 1 | NUMBER | OUT | 1 | 4 | 0 | NULL
--> TWICE | PK | X | 1 | 2 | NUMBER | IN | 1 | 4 | 0 | NULL
--> TWICE | PK | NULL | 0 | 1 | VARCHAR2 | OUT | 2 | 5 | 0 | NULL
--> TWICE | PK | X | 1 | 2 | VARCHAR2 | IN | 2 | 5 | 0 | NULL

select type, line, rtrim(text, chr(10)) from user_source where name = 'PK' and line < 4 order by type, line
--> PACKAGE | 1 | package pk as
--> PACKAGE | 2 |   c constant number := 7;
--> PACKAGE | 3 |   v number := 1;
--> PACKAGE BODY | 1 | package body pk as
--> PACKAGE BODY | 2 |   hidden number := 5;
--> PACKAGE BODY | 3 |   function helper (x number) return number is begin return x + hidden; end;

create or replace package body pk as procedure add (x number) is begin null; end; end;

begin pk.add(1); end;
--> error 42601 4063

select status from user_objects where object_name = 'PK' order by object_type
--> VALID
--> INVALID

drop package body pk

begin dbms_output.put_line(pk.v); end;
--> ! 1

begin pk.add(1); end;
--> error HY000 4067

drop package pk

select count(*) from user_objects where object_name = 'PK'
--> 0

create or replace package body nospec as procedure a is begin null; end; end;

select type, line, position, text from user_errors where name = 'NOSPEC' order by sequence
--> PACKAGE BODY | 1 | 14 | PLS-00201: identifier 'NOSPEC' must be declared
--> PACKAGE BODY | 1 | 14 | PLS-00304: cannot compile body of 'NOSPEC' without its specification
--> PACKAGE BODY | 0 | 0 | PL/SQL: Compilation unit analysis terminated

create or replace package only_const as max_rows constant pls_integer := 100; name constant varchar2(10) := 'abc'; end;

declare n number; begin select count(*) into n from t where id <= only_const.max_rows; dbms_output.put_line(n || only_const.name); end;
--> ! 5abc

select only_const.max_rows from dual
--> error 42601 6553

create or replace package st as procedure p (a number, b number default 2); procedure p (a varchar2); end;

create or replace package body st as procedure p (a number, b number default 2) is begin dbms_output.put_line('n' || a || b); end; procedure p (a varchar2) is begin dbms_output.put_line('v' || a); end; end;

begin st.p(1); st.p('1'); st.p(1, 3); st.p(b => 5, a => 4); st.p(date '2024-01-01'); end;
--> ! n12
--> ! v1
--> ! n13
--> ! n45
--> ! v01-JAN-24

begin st.p; end;
--> error 42601 6550

begin st.q; end;
--> error 42601 6550

call st.p(9)
--> ! n92

alter package st compile

alter package st compile body

## Collections

create table t (id number primary key, s varchar2(20), n number)

insert into t select level, 's' || level, level * 10 from dual connect by level <= 5
--> count 5

declare type a is table of varchar2(10) index by varchar2(10); x a; k varchar2(10); begin x('b') := 'two'; x('a') := 'one'; x('c') := 'three'; k := x.first; while k is not null loop dbms_output.put_line(k || '=' || x(k)); k := x.next(k); end loop; x.delete('b'); dbms_output.put_line(x.count || x.last || x.prior('c')); if x.exists('b') then dbms_output.put_line('b'); else dbms_output.put_line('gone'); end if; dbms_output.put_line(x('zz')); exception when no_data_found then dbms_output.put_line('no ' || sqlerrm); end;
--> ! a=one
--> ! b=two
--> ! c=three
--> ! 2ca
--> ! gone
--> ! no ORA-01403: no data found

declare type a is table of number; x a := a(1, 2, 3); y a; begin x.extend; x(4) := 9; x.extend(2, 1); dbms_output.put_line(x.count || ' ' || x(5) || ' ' || x.last); x.delete(2); dbms_output.put_line(x.count || ' ' || x.next(1)); x.trim; dbms_output.put_line(x.count); y := x; y(1) := 100; dbms_output.put_line(x(1) || ' ' || y(1)); if y is not null then dbms_output.put_line('set'); end if; end;
--> ! 6 1 6
--> ! 5 3
--> ! 4
--> ! 1 100
--> ! set

declare type a is table of number; x a; begin x(1) := 1; exception when collection_is_null then dbms_output.put_line(sqlerrm); end;
--> ! ORA-06531: Reference to uninitialized collection

declare type a is table of number; x a := a(); begin x(1) := 1; exception when subscript_beyond_count then dbms_output.put_line(sqlerrm); end;
--> ! ORA-06533: Subscript beyond count

declare type a is varray(2) of number; x a := a(1, 2); begin dbms_output.put_line(x.limit); x.extend; exception when subscript_outside_limit then dbms_output.put_line(sqlerrm); end;
--> ! 2
--> ! ORA-06532: subscript outside of limit

declare type a is table of number index by pls_integer; x a; begin x(-5) := 1; x(10) := 2; dbms_output.put_line(x.first || ' ' || x.last); dbms_output.put_line(x(3)); end;
--> error 02000 1403

declare type a is table of t%rowtype; x a; begin select * bulk collect into x from t order by id; dbms_output.put_line(x.count || x(2).s || sql%rowcount); for i in 1 .. x.count loop x(i).n := x(i).n + 1; end loop; forall i in 1 .. x.count update t set n = x(i).n where id = x(i).id; dbms_output.put_line(sql%rowcount || ' ' || sql%bulk_rowcount(2)); end;
--> ! 5s25
--> ! 5 1

select sum(n) from t
--> 155

declare type ids is table of t.id%type; type ss is table of t.s%type; i ids; s ss; cursor c is select id, s from t order by id; begin open c; loop fetch c bulk collect into i, s limit 2; dbms_output.put_line(i.count); exit when c%notfound; end loop; close c; end;
--> ! 2
--> ! 2
--> ! 1

declare type ids is table of number index by pls_integer; x ids; begin x(1) := 10; x(2) := 1; x(3) := 11; forall k in 1 .. 3 save exceptions insert into t (id, s) values (x(k), 'f' || x(k)); exception when others then dbms_output.put_line(sqlcode || ' ' || sql%bulk_exceptions.count || ' ' || sql%bulk_exceptions(1).error_index || ' ' || sql%bulk_exceptions(1).error_code); dbms_output.put_line(sqlerrm); end;
--> ! -24381 1 2 1
--> ! ORA-24381: error(s) in array DML

select id from t order by id
--> 1
--> 2
--> 3
--> 4
--> 5
--> 10
--> 11

declare type ids is table of number index by pls_integer; x ids; r ids; begin x(1) := 10; x(5) := 11; forall k in indices of x delete from t where id = x(k) returning id bulk collect into r; dbms_output.put_line(r.count || ' ' || sql%rowcount); end;
--> ! 2 2

declare type ids is table of pls_integer; x ids := ids(3, 1); type nn is table of number; y nn := nn(1, 2, 3); begin forall k in values of x update t set n = 0 where id = y(k); dbms_output.put_line(sql%rowcount); end;
--> ! 2

declare type nn is table of number; x nn; begin update t set n = n + 1 where id > 3 returning n bulk collect into x; dbms_output.put_line(x.count || ' ' || x(1)); end;
--> ! 2 42

declare type nn is table of number; x nn; begin select id bulk collect into x from t where 1 = 0; dbms_output.put_line(x.count); end;
--> ! 0

create or replace type nums as table of number

create or replace type names as varray(3) of varchar2(10)

create or replace type pt as object (x number, y number)

create or replace type pts as table of pt

select column_value from table(nums(3, 1, 2)) order by 1
--> 1
--> 2
--> 3

select * from table(nums(3, 1, 2))
--> 3
--> 1
--> 2

select t.x, t.y from table(pts(pt(1, 2), pt(3, 4))) t where t.x > 1
--> 3 | 4

declare a nums := nums(1, 2, 3); n number; begin select sum(column_value) into n from table(a); dbms_output.put_line(n); select count(*) into n from t where id in (select column_value from table(a)); dbms_output.put_line(n); select count(*) into n from t where id member of a; dbms_output.put_line(n); end;
--> ! 6
--> ! 3
--> ! 3

declare p pt := pt(1, 2); q pt; begin p.x := 5; dbms_output.put_line(p.x + p.y); if q is null then dbms_output.put_line('null'); end if; dbms_output.put_line(q.x); q.x := 1; exception when access_into_null then dbms_output.put_line(sqlerrm); end;
--> ! 7
--> ! null
--> ! 
--> ! ORA-06530: Reference to uninitialized composite

declare a nums := nums(1, 2, 2, 3); b nums := nums(2, 5); c nums; begin c := a multiset union b; dbms_output.put_line(c.count); c := a multiset union distinct b; dbms_output.put_line(c.count); c := a multiset except b; dbms_output.put_line(c.count); c := a multiset intersect b; dbms_output.put_line(c.count); c := set(a); dbms_output.put_line(c.count || cardinality(a)); if 5 member of b then dbms_output.put_line('member'); end if; if nums(2) submultiset of a then dbms_output.put_line('sub'); end if; if a is a set then dbms_output.put_line('set'); else dbms_output.put_line('no set'); end if; if nums(1,2) = nums(2,1) then dbms_output.put_line('equal'); end if; if nums() is empty then dbms_output.put_line('empty'); end if; end;
--> ! 6
--> ! 4
--> ! 3
--> ! 1
--> ! 34
--> ! member
--> ! sub
--> ! no set
--> ! equal
--> ! empty

select column_value from table(select cast(collect(id) as nums) from t where id < 3) order by 1
--> 1
--> 2

create or replace function gen (n number) return nums pipelined is begin for i in 1 .. n loop pipe row (i * i); end loop; return; end;

select * from table(gen(3))
--> 1
--> 4
--> 9

select column_value c from gen(4) where column_value > 1
--> 4
--> 9
--> 16

select t.id, g.column_value from t, table(gen(t.id)) g where t.id <= 2 order by 1, 2
--> 1 | 1
--> 2 | 1
--> 2 | 4

create or replace package pp as type r is record (a number, b varchar2(5)); type rs is table of r; function f return rs pipelined; end;

create or replace package body pp as function f return rs pipelined is x r; begin x.a := 1; x.b := 'a'; pipe row (x); x.a := 2; pipe row (x); end; end;

select a, b from table(pp.f)
--> 1 | a
--> 2 | a

create or replace function lst return nums is begin return nums(4, 5); end;

select column_value from table(lst)
--> 4
--> 5

select type_name, typecode, attributes, methods, predefined from user_types order by type_name
--> NAMES | COLLECTION | 0 | 0 | NO
--> NUMS | COLLECTION | 0 | 0 | NO
--> PT | OBJECT | 2 | 0 | NO
--> PTS | COLLECTION | 0 | 0 | NO

select type_name, attr_name, attr_type_name, attr_no from user_type_attrs order by type_name, attr_no
--> PT | X | NUMBER | 1
--> PT | Y | NUMBER | 2

select type_name, coll_type, upper_bound, elem_type_name from user_coll_types order by type_name
--> NAMES | VARYING ARRAY | 3 | VARCHAR2
--> NUMS | TABLE | NULL | NUMBER
--> PTS | TABLE | NULL | PT

drop type pt
--> error 2BP01 2303

drop type pts

drop type nums

begin for i in 1 .. 10 by 4 loop dbms_output.put_line(i); end loop; end;
--> ! 1
--> ! 5
--> ! 9

begin for i in 1, 5, 7 .. 8 loop dbms_output.put_line(i); end loop; end;
--> ! 1
--> ! 5
--> ! 7
--> ! 8

declare type a is table of varchar2(5) index by pls_integer; x a := a(1 => 'a', 5 => 'e'); begin for i, v in pairs of x loop dbms_output.put_line(i || v); end loop; for v in values of x loop dbms_output.put_line(v); end loop; for i in indices of x loop dbms_output.put_line(i); end loop; end;
--> ! 1a
--> ! 5e
--> ! a
--> ! e
--> ! 1
--> ! 5

declare type r is record (a number, b varchar2(5)); x r := r(1, 'z'); y r := r(b => 'q', a => 2); begin dbms_output.put_line(x.b || y.b || y.a); end;
--> ! zq2

declare type inner is table of number; type outr is table of inner index by varchar2(5); x outr; begin x('a') := inner(1, 2); x('a').extend; x('a')(3) := 7; dbms_output.put_line(x('a').count || x('a')(3)); end;
--> ! 37

declare x sys.odcinumberlist := sys.odcinumberlist(1, 2); n number; begin select sum(column_value) into n from table(x); dbms_output.put_line(n); end;
--> ! 3

select column_value from table(sys.odcivarchar2list('a', 'b'))
--> a
--> b

declare d timestamp := timestamp '2024-01-02 03:04:05.6'; begin dbms_output.put_line(d); dbms_output.put_line(d - interval '1' day); end;
--> ! 02-JAN-24 03.04.05.600000 AM
--> ! 01-JAN-24 03.04.05.600000000 AM

begin dbms_output.put_line(nvl2(1, 'a', 'b')); end;
--> ! a

begin dbms_output.put_line(decode(1, 1, 'a', 'b')); end;
--> error 42601 6550

begin dbms_output.put_line(greatest(1, 2) || coalesce(null, 'c') || nullif(1, 2) || substr('abc', 2)); end;
--> ! 2c1bc

declare n number; begin insert into t (id) values (null); exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-01400: cannot insert NULL into ("MAIN"."T"."ID")

declare n number; begin update t set s = 'abcdefghijklmnopqrstuvwxyz' where id = 1; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-12899: value too large for column "MAIN"."T"."S" (actual: 26, maximum: 20)

declare n number; begin select (select id from t) into n from dual; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-01427: single-row subquery returns more than one row

declare n number(3); begin n := 1000; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-06502: PL/SQL: value or conversion error: number precision too large

begin execute immediate 'select * from nope'; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-00942: table or view "MAIN"."NOPE" does not exist

begin execute immediate 'select x from t'; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-00904: "X": invalid identifier

begin execute immediate 'create table t (a number)'; exception when others then dbms_output.put_line(sqlerrm); end;
--> ! ORA-00955: name is already used by an existing object
