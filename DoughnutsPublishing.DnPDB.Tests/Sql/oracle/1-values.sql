## Values and columns
create table t (id number(9) primary key, n number, s varchar2(10), c char(5), d date, ts timestamp, f binary_double, b boolean, r raw(4), i int, m number(5,2), z timestamp with time zone, l clob, fl float, ch varchar2(3 char))

insert into t (id, n, s, c, d, ts, f, b, r, i, m) values (1, 1/3, '', 'ab', date '2024-01-31', timestamp '2024-01-31 10:11:12.345678', 1.5, true, 'FF00', 2.5, 1.005)
--> count 1

select id, n, s, c, d, ts, f, b, r, i, m from t
--> 1 | 0.3333333333333333333333333333 | NULL | ab    | 2024-01-31 00:00:00 | 2024-01-31 10:11:12.345678 | 1.5 | TRUE | X'FF00' | 3 | 1.01

select 1/3, 2/3, 100/3, 1/7, 0.1+0.2, 1e3, 1.50, 10/4, 5/5 from dual
--> 0.3333333333333333333333333333 | 0.6666666666666666666666666667 | 33.33333333333333333333333333 | 0.1428571428571428571428571429 | 0.3 | 1000 | 1.5 | 2.5 | 1

select 1 || '', 'a' || null, null || null, 0.5 || 'x' from dual
--> 1 | a | NULL | .5x

select '5' + 1, '5' * '2', 1 + ' 7 ' from dual
--> 6 | 10 | 8

select 'x' + 1 from dual
--> error 22018 1722

select 1 from dual where '10' > 9
--> 1

select 1 from dual where 'a' = 'a  '
--> 1

select 1 from t where c = 'ab'
--> 1

select 1 from t where c = 'ab   '
--> 1

select 1 from t where c = cast('ab' as varchar2(5))
--> none

select length(c), c || '|' from t
--> 5 | ab   |

select date '2024-01-31' + 1, date '2024-01-31' + 1/24, 1 + date '2024-01-31' from dual
--> 2024-02-01 00:00:00 | 2024-01-31 01:00:00 | 2024-02-01 00:00:00

select date '2024-01-31' + interval '1' month from dual
--> error 22008 1839

select date '2024-01-31' + interval '1' hour, timestamp '2024-01-31 00:00:00.5' + 1 from dual
--> 2024-01-31 01:00:00 | 2024-02-01 00:00:00

select date '2024-01-31' + timestamp '2024-01-31 00:00:00' from dual
--> error 42804 30087

select '31-JAN-24' from dual where date '2024-01-31' = '31-JAN-24'
--> 31-JAN-24

select 1 from dual where date '2024-01-31' = '2024-01-31'
--> error 22007 1861

insert into t (id, d) values (2, '01-FEB-2024')
--> count 1

select d || '', ts || '' from t where id < 3 order by id
--> 31-JAN-24 | 31-JAN-24 10.11.12.345678 AM
--> 01-FEB-24 | NULL

alter session set nls_date_format = 'YYYY-MM-DD HH24:MI:SS'

select d || '', to_char(d), cast(d as varchar2(30)) from t where id = 1
--> 2024-01-31 00:00:00 | 2024-01-31 00:00:00 | 2024-01-31 00:00:00

select 1 from dual where date '2024-01-31' = '2024-01-31'
--> 1

insert into t (id, s) values (3, 12345678901)
--> error 22001 12899

insert into t (id, m) values (4, 1000)
--> error 22003 1438

insert into t (id) values (null)
--> error 23502 1400

insert into t (id) values (1)
--> error 23505 1

insert into t (id, ch) values (5, 'äöüß')
--> error 22001 12899

select cast('abcdef' as varchar2(3)), cast(2.5 as int), cast(2.567 as number(5,2)), cast('' as char(3)), cast('a' as char(3)) from dual
--> abc | 3 | 2.57 | NULL | a  

select cast(12345 as varchar2(3)) from dual
--> error 22001 25137

select 1/0 from dual
--> error 22012 1476

select nope from t
--> error 42703 904

select 1 from nope
--> error 42P01 942

select nope(1) from dual
--> error 42883 904

selec 1
--> error 42601 900

select 1 from
--> error 42601 903

insert into t (id, id) values (1, 2)
--> error 42701 957

create table t (a int)
--> error 42P07 955

select true, 1 = 1, null from dual
--> TRUE | TRUE | NULL

select 5, -5, 9999999999, 1.0 from dual
--> 5 | -5 | 9999999999 | 1

select count(*), sum(id), avg(id), max(d) from t
--> 2 | 3 | 1.5 | 2024-02-01 00:00:00

## Conversions, formats and operators
select timestamp '2024-01-31 10:11:12.5' || '', timestamp '2024-01-31 10:11:12' || '' from dual
--> 31-JAN-24 10.11.12.500000000 AM | 31-JAN-24 10.11.12.000000000 AM

select timestamp '2024-01-31 10:11:12.5 +02:00' || '' from dual
--> 31-JAN-24 10.11.12.500000000 AM +02:00

select cast(timestamp '2024-01-31 10:11:12.123456' as timestamp(3)) || '', cast(timestamp '2024-01-31 10:11:12.999' as date) - date '2024-01-31' from dual
--> 31-JAN-24 10.11.12.123 AM | 0.4244444444444444444444444444

select cast(timestamp '2024-01-31 10:11:12.126' as timestamp(2)) || '' from dual
--> 31-JAN-24 10.11.12.13 AM

select interval '1' day || '', interval '1-2' year to month || '', interval '-1 02:03:04.5' day to second || '' from dual
--> +01 00:00:00 | +01-02 | -01 02:03:04.500000

select hextoraw('ff0a') || '' from dual
--> FF0A

select 1 from dual where hextoraw('FF') = 'ff'
--> none

select to_date('1-feb-24') from dual
--> 2024-02-01 00:00:00

select to_date('01/FEB/2024') from dual
--> 2024-02-01 00:00:00

select to_date('01FEB24') from dual
--> 2024-02-01 00:00:00

select to_date('01-FEB-2024 10:00') from dual
--> error 22007 1830

select to_date('01-FEB-99'), to_date('01-FEB-49'), to_date('01-FEB-50') from dual
--> 1999-02-01 00:00:00 | 2049-02-01 00:00:00 | 1950-02-01 00:00:00

select to_date('01-02-2024') from dual
--> error 22007 1843

select to_date('32-JAN-24') from dual
--> error 22007 1847

select to_date('31-FEB-24') from dual
--> error 22007 1839

select to_date('') from dual
--> NULL

select to_date('2024-01-31','YYYY-MM-DD'), to_date('2024/1/3','YYYY-MM-DD'), to_date('20240131','YYYYMMDD') from dual
--> 2024-01-31 00:00:00 | 2024-01-03 00:00:00 | 2024-01-31 00:00:00

select to_date('2024-01-31 13:14:15','YYYY-MM-DD HH24:MI:SS'), to_date('01:02 PM 2024-01-31','HH:MI AM YYYY-MM-DD') from dual
--> 2024-01-31 13:14:15 | 2024-01-31 13:02:00

select to_date('2024-01','YYYY-MM'), to_date('January 5, 2024','Month DD, YYYY') from dual
--> 2024-01-01 00:00:00 | 2024-01-05 00:00:00

select to_date('2024-13-01','YYYY-MM-DD') from dual
--> error 22007 1843

select to_date('2024-01-31x','YYYY-MM-DD') from dual
--> error 22007 1830

select to_date('abc','YYYY-MM-DD') from dual
--> error 22007 1841

select to_date('25:00','HH24:MI') from dual
--> error 22007 1850

select to_date('10:61','HH24:MI') from dual
--> error 22007 1851

select to_date('13:00','HH:MI') from dual
--> error 22007 1849

select to_date('2024-01-31','QQQ') from dual
--> error 22007 1820

select to_date('2024-01-31 10:11:12.5','YYYY-MM-DD HH24:MI:SS.FF') from dual
--> error 22007 1821

select to_timestamp('2024-01-31 10:11:12.5','YYYY-MM-DD HH24:MI:SS.FF') || '' from dual
--> 31-JAN-24 10.11.12.500000000 AM

select to_char(date '2024-02-05','YYYY-MM-DD HH24:MI:SS'), to_char(date '2024-02-05','Day, DD Month YYYY')||'|', to_char(date '2024-02-05','fmDay, DD Month YYYY') from dual
--> 2024-02-05 00:00:00 | Monday   , 05 February  2024| | Monday, 5 February 2024

select to_char(date '2024-02-05'+0.55,'HH HH12 HH24 MI SS SSSSS AM PM a.m. A.D. BC') from dual
--> 01 01 13 12 00 47520 PM PM p.m. A.D. AD

select to_char(date '2024-02-05','DDth ddspth Ddsp DDTH YYYY"year"MM'), to_char(date '2024-02-05','Year YEAR RM rm')||'|' from dual
--> 05TH fifth Five 05TH 2024year02 | Twenty Twenty-Four TWENTY TWENTY-FOUR II   ii  |

select to_char(timestamp '2024-02-05 01:02:03.456','FF FF1 FF3 FF9 SSXFF'), to_char(timestamp '2024-02-05 01:02:03.4 +05:30','TZH:TZM TZR') from dual
--> 456000000 4 456 456000000 03.456000000 | +05:30 +05:30

select to_char(date '2024-02-05','DS DL TS') from dual
--> 2/5/2024 Monday, February 05, 2024 12:00:00 AM

select to_char(date '2024-02-05','XYZ') from dual
--> error 22007 1821

select to_char(date '2024-02-05','IYYY-IW IYY IY I SYYYY') from dual
--> 2024-06 024 24 4  2024

select to_char(date '2024-02-05', 'FF') from dual
--> error 22007 1821

select 'x' || true from dual
--> xTRUE

select 1 + null, null || null, date '2024-01-01' + null from dual
--> NULL | NULL | NULL

select case when 1=1 then 1 else 'a' end from dual
--> error 42804 932

select case when 1=1 then 'a' else 1 end from dual
--> error 42804 932

select case when 1=1 then date '2024-01-01' else 'a' end from dual
--> error 42804 932

select nvl(1,'a') from dual
--> error 22018 1722

select nvl('a',1), nvl(1,'2'), nvl('','x'), coalesce('','y') from dual
--> a | 1 | x | y

select coalesce('a',1) from dual
--> error 42804 932

select 'a' from dual union all select 1 from dual
--> error 42804 1790

select date '2024-01-01' from dual union all select timestamp '2024-01-01 00:00:00' from dual
--> 2024-01-01 00:00:00
--> 2024-01-01 00:00:00

select * from dual
--> X

select 5 from dual where 'a' > 1
--> error 22018 1722

select 1 from dual where null = null
--> none

select 1 from dual where '' is null
--> 1

select 10 mod 3 from dual
--> error 42601 923

select date '2024-01-01' * 2 from dual
--> error 42804 932

select date '2024-01-01' + date '2024-01-01' from dual
--> error 42804 975

select sysdate + 'a' from dual
--> error 22018 1722

select date '2024-01-01' + '1' from dual
--> 2024-01-02 00:00:00

select date '2024-01-03' - '01-JAN-24' from dual
--> error 22018 1722

select -'5', +'5', - ('a') from dual
--> error 22018 1722

create table ct as select 'abc' c, 'a'||'b' v, 1 n, date '2024-01-01' d, 1/3 q, n'x' nn, count(*) k from dual

savepoint a

rollback to b
--> error 3B001 1086

alter session set nls_timestamp_format = 'YYYY-MM-DD HH24:MI:SS.FF3'

select timestamp '2024-01-31 10:11:12.5' || '' from dual
--> 2024-01-31 10:11:12.500

alter session set time_zone = '+02:00'

select to_char(cast(timestamp '2024-01-31 10:00:00' as timestamp with time zone),'YYYY-MM-DD HH24:MI TZR') from dual
--> 2024-01-31 10:00 +02:00

alter session set current_schema = nothere
--> error 3F000 1435

alter session set nls_foo = 1
--> error 42601 922

select 1 a from dual where 1 = 1 /* a /* b */ and 2 = 2
--> 1

select q'[it's]', q'!a!', Q'(b)', n'c', nq'{d}' from dual
--> it's | a | b | c | d

select 'a'
'b' from dual
--> error 42601 923

select "a" from (select 1 "a" from dual)
--> 1

select "A" from (select 1 a from dual)
--> 1

select 1 as "", 2 from dual
--> error 42601 1741

create table t#1$ (a_# int, "b c" int)

select t.*, 1 x from t#1$ t
--> none

select *, 1 from dual
--> error 42601 923

select 1e200 * 1e200 from dual
--> error 22003 1426

select .5, 5., 1.5e-3, 0x10 from dual
--> 0.5 | 5 | 0.0015 | 0

## What has fewer digits here
-- Oracle differs: it has up to 40 digits
select to_char(1/3) from dual
--> .3333333333333333333333333333

-- Oracle differs: a decimal of .NET ends at 7.9e28
select 1e30 from dual
--> error 22003 1426

-- Oracle differs: it has nine decimals of a second, .NET seven
select to_timestamp('2024-01-31 10:11:12.123456789','YYYY-MM-DD HH24:MI:SS.FF') || '' from dual
--> 31-JAN-24 10.11.12.123456800 AM

select timestamp '2024-01-02 00:00:00' - timestamp '2024-01-01 12:00:00' from dual
--> 12:00:00
