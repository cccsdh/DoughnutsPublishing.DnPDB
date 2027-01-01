## Procedures and functions

create table t (id number primary key, s varchar2(10))

create or replace procedure p1 as begin dbms_output.put_line('p1'); end;

begin p1; p1(); end;
--> ! p1
--> ! p1

call p1()
--> ! p1

create procedure p1 is begin null; end;
--> error 42710 955

create or replace procedure p2 (a in number, b out varchar2, c in out number, d number default 5) is begin b := 'b' || a; c := c + d; end p2;

declare x varchar2(10); y number := 1; begin p2(1, x, y); dbms_output.put_line(x || y); p2(a => 2, c => y, b => x, d => 10); dbms_output.put_line(x || y); p2(3, x, d => 1, c => y); dbms_output.put_line(x || y); end;
--> ! b16
--> ! b216
--> ! b317

declare y number := 1; begin p2(1, 'x', y); end;
--> error 42601 6550

declare x varchar2(10); begin p2(1, x); end;
--> error 42601 6550

declare x varchar2(10); y number; begin p2(1, x, y, zz => 1); end;
--> error 42601 6550

create or replace function f1 (a number) return number is begin return a * 2; end;

select f1(4), f1(null), f1(a => 5) from dual
--> 8 | NULL | 10

begin dbms_output.put_line(f1(3)); end;
--> ! 6

begin f1(3); end;
--> error 42601 6550

create or replace function f2 (a varchar2) return varchar2 deterministic is r varchar2(100); begin select max(s) into r from t where s like a || '%'; return r; exception when no_data_found then return 'none'; end;

insert into t values (1, 'abc')
--> count 1

select f2('a'), f2('zz') from dual
--> abc | NULL

create or replace function f3 return number is begin null; end;

select f3 from dual
--> error 2F005 6503

begin dbms_output.put_line(f3); end;
--> error 2F005 6503

create or replace function f4 (n number) return number is begin if n <= 1 then return 1; end if; return n * f4(n - 1); end;

select f4(10) from dual
--> 3628800

create or replace function f5 return number is begin insert into t values (99, 'x'); return 1; end;

select f5 from dual
--> error 2F002 14551

declare n number; begin n := f5; dbms_output.put_line(n); end;
--> ! 1

select count(*) from t
--> 2

create or replace function f6 (n number) return number is begin raise_application_error(-20010, 'no ' || n); end;

select f6(1) from dual
--> error 45000 20010

create or replace function f7 return number is n number; begin select id into n from t where id = 12345; return n; end;

select f7 from dual
--> NULL

select nvl(f7, 7) from dual
--> 7

create or replace procedure bad is begin x := 1; end;

select name, type, line, position, text from user_errors order by sequence
--> BAD | PROCEDURE | 1 | 24 | PLS-00201: identifier 'X' must be declared
--> BAD | PROCEDURE | 1 | 24 | PL/SQL: Statement ignored

begin bad; end;
--> error 42601 6550

select object_name, object_type, status from user_objects where object_type in ('PROCEDURE', 'FUNCTION') order by object_name
--> BAD | PROCEDURE | INVALID
--> F1 | FUNCTION | VALID
--> F2 | FUNCTION | VALID
--> F3 | FUNCTION | VALID
--> F4 | FUNCTION | VALID
--> F5 | FUNCTION | VALID
--> F6 | FUNCTION | VALID
--> F7 | FUNCTION | VALID
--> P1 | PROCEDURE | VALID
--> P2 | PROCEDURE | VALID

create or replace procedure bad is begin null; end;

begin bad; end;

select count(*) from user_errors
--> 0

create or replace procedure uses_missing is n number; begin select count(*) into n from later; dbms_output.put_line(n); end;

begin uses_missing; end;
--> error 42601 6550

create table later (a number)

begin uses_missing; end;
--> ! 0

alter procedure uses_missing compile

drop table later

begin uses_missing; end;
--> error 42601 6550

create or replace procedure swallow is begin insert into t values (200, 'x'); insert into t values (200, 'y'); exception when others then dbms_output.put_line('sw ' || sqlcode); end;

begin swallow; end;
--> ! sw -1

select count(*) from t where id = 200
--> 1

drop procedure p1

begin p1; end;
--> error 42601 6550

drop procedure p1
--> error 42883 4043

drop function p2
--> error 42883 4043

select name, type, line, text from user_source where name = 'F4' order by line
--> F4 | FUNCTION | 1 | function f4 (n number) return number is begin if n <= 1 then return 1; end if; return n * f4(n - 1); end;

select object_name, object_type, deterministic, authid from user_procedures where object_name in ('F2', 'P2') order by object_name
--> F2 | FUNCTION | YES | DEFINER
--> P2 | PROCEDURE | NO | DEFINER

select object_name, argument_name, position, sequence, data_type, in_out, defaulted from user_arguments where object_name in ('P2', 'F1') order by object_name, sequence
--> F1 | NULL | 0 | 1 | NUMBER | OUT | N
--> F1 | A | 1 | 2 | NUMBER | IN | N
--> P2 | A | 1 | 1 | NUMBER | IN | N
--> P2 | B | 2 | 2 | VARCHAR2 | OUT | N
--> P2 | C | 3 | 3 | NUMBER | IN/OUT | N
--> P2 | D | 4 | 4 | NUMBER | IN | Y

create or replace procedure nested_one (n number) is
  total number := 0;
  procedure add_it (x number) is begin total := total + x; end;
  function twice (x number) return number is begin return x * 2; end twice;
begin
  add_it(n); add_it(twice(n)); dbms_output.put_line(total);
end;

begin nested_one(5); end;
--> ! 15

declare procedure q (a number) is begin dbms_output.put_line('n' || a); end; procedure q (a varchar2) is begin dbms_output.put_line('s' || a); end; begin q(1); q('1'); end;
--> ! n1
--> ! s1

declare function later_one (n number) return number; function first_one (n number) return number is begin if n = 0 then return 0; end if; return later_one(n - 1); end; function later_one (n number) return number is begin return 1 + first_one(n); end; begin dbms_output.put_line(first_one(3)); end;
--> ! 3

create or replace procedure rc (c out sys_refcursor) is begin open c for select id, s from t order by id; end;

declare c sys_refcursor; i number; s varchar2(10); begin rc(c); loop fetch c into i, s; exit when c%notfound; dbms_output.put_line(i || s); end loop; close c; end;
--> ! 1abc
--> ! 99x
--> ! 200x

create or replace procedure auto_log (m varchar2) is pragma autonomous_transaction; begin insert into t values (500, m); commit; end;

begin insert into t values (501, 'x'); auto_log('kept'); rollback; end;

select id from t where id >= 500
--> 500

create or replace procedure no_commit is pragma autonomous_transaction; begin insert into t values (600, 'x'); end;

begin no_commit; end;
--> error 25000 6519

create or replace procedure defs (a number := 1, b varchar2 default 'z') is begin dbms_output.put_line(a || b); end;

begin defs; defs(2); defs(b => 'y'); end;
--> ! 1z
--> ! 2z
--> ! 1y

with function dbl (x number) return number is begin return x * 2; end; select dbl(id) from t where id = 1
--> 2

create or replace function fb (a number) return boolean is begin return a > 1; end;

begin if fb(2) then dbms_output.put_line('yes'); end if; end;
--> ! yes

create or replace procedure nocopy_test (a in out nocopy varchar2) authid current_user is begin a := a || '!'; end;

declare v varchar2(10) := 'hi'; begin nocopy_test(v); dbms_output.put_line(v); end;
--> ! hi!

create or replace procedure in_change (a in number) is begin a := 1; end;

create or replace function in_sql (p_id number) return varchar2 is v t.s%type; begin select s into v from t where id = p_id; return v; end;

select id, in_sql(id) from t order by id
--> 1 | abc
--> 99 | x
--> 200 | x
--> 500 | kept

create index t_f on t (f1(id))
--> error 42P17 30553

create index t_f2 on t (f2(s))

## Triggers

create table t (id number primary key, s varchar2(10), n number)

create table log (a varchar2(100))

create sequence sq

create or replace trigger t_bi before insert on t for each row when (new.id is null) begin select sq.nextval into :new.id from dual; end;

insert into t (s) values ('a')
--> count 1

insert into t (id, s) values (50, 'b')
--> count 1

select * from t order by id
--> 1 | a | NULL
--> 50 | b | NULL

create or replace trigger t_bu before update of s on t for each row begin :new.n := nvl(:old.n, 0) + 1; :new.s := upper(:new.s); insert into log values (:old.s || '>' || :new.s); end;

update t set s = 'x' where id = 1
--> count 1

update t set n = 100 where id = 50
--> count 1

select * from t order by id
--> 1 | X | 1
--> 50 | b | 100

select * from log
--> a>X

create or replace trigger t_all after insert or update or delete on t for each row begin if inserting then insert into log values ('i' || :new.id || :old.id); elsif updating('S') then insert into log values ('us'); elsif updating then insert into log values ('u'); else insert into log values ('d' || :old.id || :new.id); end if; end;

delete from log
--> count 1

insert into t values (60, 'c', 1)
--> count 1

update t set n = 5 where id = 60
--> count 1

update t set s = 'd' where id = 60
--> count 1

delete from t where id = 60
--> count 1

create or replace trigger t_stmt after delete on t begin insert into log values ('stmt ' || sql%rowcount); end;

delete from log
--> count 5

delete from t where id = 12345
--> error 42601 4098

select * from log
--> none

create or replace trigger t_mut after update on t for each row declare c number; begin select count(*) into c from t; end;

update t set n = 1
--> error 27000 4091

drop trigger t_mut

create or replace trigger t_ck before insert on t for each row begin if :new.n < 0 then raise_application_error(-20100, 'negative'); end if; end;

insert into t values (70, 'x', -1)
--> error 45000 20100

select count(*) from t where id = 70
--> 0

alter trigger t_ck disable

insert into t values (70, 'x', -1)
--> count 1

alter trigger t_ck enable

alter table t disable all triggers

insert into t values (71, 'x', -1)
--> count 1

alter table t enable all triggers

insert into t values (72, 'x', -1)
--> error 45000 20100

create view v as select id, s from t

create or replace trigger v_io instead of insert on v for each row begin insert into t (id, s) values (:new.id + 1000, :new.s); end;

insert into v values (1, 'vw')
--> count 1

select s from t where id = 1001
--> vw

update v set s = 'n' where id = 1001
--> count 1

create or replace trigger t_cp for insert or update on t compound trigger
  cnt number := 0;
  before statement is begin cnt := 100; end before statement;
  before each row is begin cnt := cnt + 1; end before each row;
  after each row is begin null; end after each row;
  after statement is begin insert into log values ('cnt ' || cnt); end after statement;
end t_cp;

delete from log
--> count 4

insert into t select id + 2000, 's', 1 from t where id in (1, 50)
--> count 2

select * from log where a like 'cnt%'
--> cnt 102

drop trigger t_cp

create or replace trigger t_new before insert on t for each row begin :old.id := 1; end;
--> error 42601 4085

select text from user_errors where name = 'T_NEW'
--> none

insert into t values (80, 'x', 1)
--> count 1

drop trigger t_new
--> error 42704 4080

create or replace trigger t_ai after insert on t for each row begin :new.s := 'x'; end;
--> error 42601 4084

drop trigger t_ai
--> error 42704 4080

create or replace trigger t_ref before insert on t referencing new as n old as o for each row begin :n.s := 'ref'; end;

insert into t values (81, 'x', 1)
--> count 1

select s from t where id = 81
--> ref

select trigger_name, trigger_type, triggering_event, table_name, base_object_type, status, when_clause, description, trigger_body from user_triggers order by trigger_name
--> T_ALL | AFTER EACH ROW | INSERT OR UPDATE OR DELETE | T | TABLE | ENABLED | NULL | t_all after insert or update or delete on t for each row  | begin if inserting then insert into log values ('i' || :new.id || :old.id); elsif updating('S') then insert into log values ('us'); elsif updating then insert into log values ('u'); else insert into log values ('d' || :old.id || :new.id); end if; end;
--> T_BI | BEFORE EACH ROW | INSERT | T | TABLE | ENABLED | new.id is null | t_bi before insert on t for each row  | begin select sq.nextval into :new.id from dual; end;
--> T_BU | BEFORE EACH ROW | UPDATE | T | TABLE | ENABLED | NULL | t_bu before update of s on t for each row  | begin :new.n := nvl(:old.n, 0) + 1; :new.s := upper(:new.s); insert into log values (:old.s || '>' || :new.s); end;
--> T_CK | BEFORE EACH ROW | INSERT | T | TABLE | ENABLED | NULL | t_ck before insert on t for each row  | begin if :new.n < 0 then raise_application_error(-20100, 'negative'); end if; end;
--> T_REF | BEFORE EACH ROW | INSERT | T | TABLE | ENABLED | NULL | t_ref before insert on t referencing new as n old as o for each row  | begin :n.s := 'ref'; end;
--> T_STMT | AFTER STATEMENT | DELETE | T | TABLE | ENABLED | NULL | t_stmt after delete on t  | begin insert into log values ('stmt ' || sql%rowcount); end;
--> V_IO | INSTEAD OF | INSERT | V | VIEW | ENABLED | NULL | v_io instead of insert on v for each row  | begin insert into t (id, s) values (:new.id + 1000, :new.s); end;

create or replace trigger a_first before insert on t for each row begin insert into log values ('first'); end;

create or replace trigger a_second before insert on t for each row follows t_ref begin insert into log values ('second ' || :new.s); end;

delete from log
--> count 5

insert into t values (82, 'x', 1)
--> count 1

select * from log
--> first
--> second ref
--> i82

create or replace trigger bad_t before insert on t for each row begin nothing; end;

insert into t values (83, 'x', 1)
--> error 42601 4098

drop trigger bad_t

create trigger c_t before insert on t for each row begin commit; end;

insert into t values (84, 'x', 1)
--> error 2D000 4092

drop trigger c_t

drop trigger nothing
--> error 42704 4080

drop table t

select count(*) from user_triggers
--> 1

## Built-in packages

begin dbms_output.disable; dbms_output.put_line('no'); dbms_output.enable; dbms_output.put_line('yes'); end;
--> ! yes

declare n number; begin n := dbms_random.value; if n >= 0 and n < 1 then dbms_output.put_line('ok'); end if; n := dbms_random.value(5, 6); if n >= 5 and n < 6 then dbms_output.put_line('ok'); end if; dbms_output.put_line(length(dbms_random.string('U', 8))); dbms_random.seed(1); end;
--> ! ok
--> ! ok
--> ! 8

select length(dbms_random.string('x', 5)), sign(dbms_random.value(1, 2)) from dual
--> 5 | 1

declare c clob := 'hello world'; n integer := 5; b varchar2(20); begin dbms_output.put_line(dbms_lob.getlength(c) || dbms_lob.substr(c, 5, 7) || dbms_lob.instr(c, 'o')); dbms_lob.append(c, '!!'); dbms_lob.writeappend(c, 3, 'abc'); dbms_output.put_line(c); dbms_lob.read(c, n, 1, b); dbms_output.put_line(b || n); dbms_lob.trim(c, 4); dbms_output.put_line(c); dbms_lob.createtemporary(c, true); dbms_output.put_line(dbms_lob.getlength(c)); dbms_lob.freetemporary(c); end;
--> ! 11world5
--> ! hello world!!abc
--> ! hello5
--> ! hell
--> ! 0

select dbms_lob.getlength(to_clob('abc')), dbms_lob.substr(to_clob('abcdef'), 3, 2) from dual
--> 3 | bcd

select utl_raw.cast_to_raw('abc'), utl_raw.cast_to_varchar2(hextoraw('616263')), utl_raw.length(hextoraw('0102')) from dual
--> X'616263' | abc | 2

select utl_raw.concat(hextoraw('01'), hextoraw('02')), utl_raw.substr(hextoraw('010203'), 2, 1), utl_raw.bit_and(hextoraw('0F'), hextoraw('03')) from dual
--> X'0102' | X'02' | X'03'

select utl_i18n.string_to_raw('ä', 'AL32UTF8'), utl_i18n.raw_to_char(hextoraw('C3A4'), 'AL32UTF8') from dual
--> X'C3A4' | ä

select utl_raw.cast_to_varchar2(utl_encode.base64_encode(utl_raw.cast_to_raw('hello'))) from dual
--> aGVsbG8=

select dbms_utility.get_hash_value('a', 0, 1024) - dbms_utility.get_hash_value('a', 0, 1024) from dual
--> 0

declare n number; begin n := dbms_utility.get_time; if n is not null then dbms_output.put_line('time'); end if; dbms_session.set_nls('nls_date_format', '''YYYY'''); dbms_output.put_line(date '2024-01-01'); end;
--> ! time
--> ! 2024

declare c sys_refcursor; begin open c for select 1 a, 'x' b from dual; dbms_sql.return_result(c); end;
--> 1 | x

begin dbms_application_info.set_module('a', 'b'); dbms_application_info.set_client_info('c'); end;

begin dbms_stats.gather_table_stats(user, 'X'); end;
--> error 45000 20000

begin dbms_output.put_line(standard_hash('a', 'MD5')); end;
--> error 42601 6550

select standard_hash('a', 'MD5') from dual
--> X'0CC175B9C0F1B6A831C399E269772661'

begin dbms_nothing.go; end;
--> error 42601 6550

begin dbms_output.nothing('x'); end;
--> error 42601 6550

select sys_context('userenv', 'sessionid') - sys_context('userenv', 'sessionid') from dual
--> 0

begin dbms_output.put_line(user || nvl(sys_context('x', 'y'), 'null')); end;
--> ! MAINnull
