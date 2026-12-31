## Strings

select instr('corporate floor', 'or'), instr('corporate floor', 'or', 3, 2), instr('corporate floor', 'or', -3, 2), instr('abc', 'z'), instr('abc', null), instr('abcabc', 'c', -1) from dual
--> 2 | 14 | 2 | 0 | NULL | 6

select substr('abcdef', 2, 3), substr('abcdef', -3, 2), substr('abcdef', 0, 2), substr('abcdef', 10), substr('abcdef', 2, 0), substr('abcdef', 2.7, 1.9) from dual
--> bcd | de | ab | NULL | NULL | b

select lpad('abc', 6, '*'), rpad('abc', 6, 'xy'), lpad('abc', 2), lpad('abc', 5), rpad('abc', 0), lpad(null, 3, 'x'), lpad('a', 3, null) from dual
--> ***abc | abcxyx | ab |   abc | NULL | NULL | NULL

select ltrim('xxabcxx', 'x'), rtrim('xyabcxy', 'xy'), trim('x' from 'xxabcxx'), trim('  a '), trim(leading '0' from '00120'), trim(both from '  b  '), ltrim('  a') from dual
--> abcxx | xyabc | abc | a | 120 | b | a

select replace('abcabc', 'b', 'X'), replace('abcabc', 'b'), replace('abc', null, 'x'), translate('2KRW229', '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ', '9999999999XXXXXXXXXXXXXXXXXXXXXXXXXX'), translate('abc', 'ab', 'x'), translate('a-b', 'x-', 'x') from dual
--> aXcaXc | acac | abc | 9XXX999 | xc | ab

select initcap('the soap OPERA o''neil a_b x1y'), upper('aé'), lower('ÀB'), reverse('abc') from dual
--> The Soap Opera O'Neil A_B X1y | AÉ | àb | cba

select concat('a', 'b'), concat('a', null), concat('a', 'b', 'c'), ascii('A'), ascii('ab'), chr(65), ascii(chr(10)) from dual
--> ab | a | abc | 65 | 97 | A | 10


select length('abc'), lengthb('é'), length(null), length('  '), soundex('Smith'), soundex('SMYTHE') from dual
--> 3 | 2 | NULL | 2 | S530 | S530

select 'a' || chr(9) || 'b', nvl('', 'x'), coalesce('', null, 'y'), nullif('a', 'b') from dual
--> a	b | x | y | a

select regexp_like('abc', 'b') from dual
--> TRUE

select 1 from dual where regexp_like('Steven', '^Ste(v|ph)en$')
--> 1

select 1 from dual where regexp_like('ABC', 'b', 'i')
--> 1

select regexp_replace('500   Oracle     Parkway', '( ){2,}', ' '), regexp_replace('John Smith', '(.*) (.*)', '\2, \1'), regexp_replace('abcabc', 'b', 'X', 1, 2), regexp_replace('abc', 'b'), regexp_replace('aBc', 'b', 'x', 1, 0, 'i') from dual
--> 500 Oracle Parkway | Smith, John | abcaXc | ac | axc

select regexp_substr('500 Oracle Parkway, Redwood', ',[^,]+'), regexp_substr('a,b,c', '[^,]+', 1, 2), regexp_substr('1234567890', '(123)(4(56)(78))', 1, 1, 'i', 4), regexp_substr('abc', 'z') from dual
--> , Redwood | b | 78 | NULL

select regexp_instr('500 Oracle Parkway', '[^ ]+', 1, 2), regexp_instr('abcabc', 'c', 1, 1, 1), regexp_instr('abc', 'z'), regexp_count('123123123', '123'), regexp_count('Abca', 'a', 1, 'i') from dual
--> 5 | 4 | 0 | 3 | 2

select regexp_substr('foo123bar', '[[:digit:]]+'), regexp_replace('a1b2', '[[:alpha:]]', ''), regexp_substr('x y', '\w+$'), regexp_replace('a.b', '\.', '-'), regexp_substr('aaa', 'a{2}'), regexp_substr('abab', '(ab)\1') from dual
--> 123 | 12 | y | a-b | aa | abab

select 'x' from dual where 'a_b' like 'a\_b' escape '\'
--> x

select standard_hash('abc', 'MD5'), standard_hash('abc') from dual
--> X'900150983CD24FB0D6963F7D28E17F72' | X'A9993E364706816ABA3E25717850C26C9CD0D89D'

select asciistr('aé'), unistr('a\00e9'), to_single_byte('a'), nls_upper('abc'), nlssort('a', 'NLS_SORT=BINARY') from dual
--> a\00E9 | aé | a | ABC | X'6100'

select to_char(nvl2(null, 1, 2)), decode(2, 1, 'one', 2, 'two', 'other'), decode(null, null, 'n', 'x'), decode(3, 1, 'one') from dual
--> 2 | two | n | NULL

select greatest('b', 'a', 'c'), least(3, 1, 2), greatest(1, null) from dual
--> c | 1 | NULL

select vsize('abc'), userenv('LANG'), sys_context('USERENV', 'SESSION_USER') || 'x', sys_context('userenv', 'nls_date_format'), sys_context('USERENV', 'NOTHING') from dual
--> error 22023 2003

select lnnvl(1 = 2), lnnvl(1 = 1) from dual
--> TRUE | FALSE

select 1 from dual where lnnvl(null = 1)
--> 1

## Numbers and aggregates

select abs(-3.5), ceil(2.1), ceil(-2.1), floor(2.9), floor(-2.1), sign(-4), sign(0), mod(11, 4), mod(-11, 4), mod(5, 0), remainder(11, 4), remainder(-5, 3) from dual
--> 3.5 | 3 | -2 | 2 | -3 | -1 | 0 | 3 | -3 | 5 | -1 | 1

select round(125.315, 2), round(125.315), round(-2.5), round(155, -1), trunc(125.815, 1), trunc(-125.815), trunc(155, -1), round(2.5), round(null) from dual
--> 125.32 | 125 | -3 | 160 | 125.8 | -125 | 150 | 3 | NULL

select power(2, 10), power(2, -1), power(2, 0.5), sqrt(16), sqrt(2), exp(1), ln(10), log(10, 100), log(2, 8) from dual
--> 1024 | 0.5 | 1.414213562373095048801688724 | 4 | 1.414213562373095048801688724 | 2.718281828459045235360287471 | 2.302585092994045684017991455 | 2 | 3

select sin(0), cos(0), tan(0), asin(1), acos(1), atan(1), atan2(1, 1), sinh(1), cosh(1), tanh(1) from dual
--> 0 | 1 | 0 | 1.570796326794896619231321692 | 0 | 0.7853981633974483096156608458 | 0.7853981633974483096156608458 | 1.175201193643801456882381851 | 1.543080634815243778477905621 | 0.7615941559557648881194582826

select sqrt(-1) from dual
--> error 22003 1428

select ln(0) from dual
--> error 22003 1428

select power(-2, 0.5) from dual
--> error 22003 1428

select bitand(6, 3), width_bucket(5, 0, 10, 5), nanvl(1, 2), to_number('12.5') + 1, to_number('1e3') from dual
--> 2 | 3 | 1 | 13.5 | 1000

select to_number('$1,234.56', '$9,999.99'), to_number('1234', '9999'), to_number('-12', 'S99'), to_number('12-', '99MI'), to_number('ff', 'xx'), to_number('<12>', '99PR') from dual
--> 1234.56 | 1234 | -12 | -12 | 255 | -12

select to_number('12a') from dual
--> error 22018 1722

select to_number('123', '99') from dual
--> error 22018 1722

select '[' || to_char(1234.567, '9999.99') || ']', '[' || to_char(1234.567, '9,999.99') || ']', '[' || to_char(-5, '999') || ']', '[' || to_char(5, '000') || ']', '[' || to_char(0.5, '9.99') || ']', '[' || to_char(0.5, '0.99') || ']' from dual
--> [ 1234.57] | [ 1,234.57] | [  -5] | [ 005] | [  .50] | [ 0.50]

select '[' || to_char(1234.567, 'FM9999.999') || ']', '[' || to_char(5, 'FM999.00') || ']', '[' || to_char(5, 'FM999.99') || ']', '[' || to_char(5, 'FM000') || ']', '[' || to_char(0, 'FM999') || ']', '[' || to_char(0, '999') || ']' from dual
--> [1234.567] | [5.00] | [5.] | [005] | [0] | [   0]

select '[' || to_char(12345, '999') || ']', '[' || to_char(-5, '999MI') || ']', '[' || to_char(5, '999MI') || ']', '[' || to_char(-5, '999PR') || ']', '[' || to_char(5, 'S999') || ']', '[' || to_char(-5, '999S') || ']' from dual
--> [####] | [  5-] | [  5 ] | [  <5>] | [  +5] | [  5-]

select '[' || to_char(1234, '$9,999') || ']', '[' || to_char(1234, 'L9,999') || ']', '[' || to_char(1234, '9G999D00') || ']', '[' || to_char(1234567, '9.99EEEE') || ']', '[' || to_char(255, 'XX') || ']', '[' || to_char(255, 'xxxx') || ']' from dual
--> [ $1,234] | [          $1,234] | [ 1,234.00] | [  1.23E+06] | [ FF] | [   ff]

select '[' || to_char(485, 'RN') || ']', '[' || to_char(485, 'FMRN') || ']', '[' || to_char(485, 'fmrn') || ']', '[' || to_char(12.5, '99V99') || ']', '[' || to_char(0, 'B999') || ']', '[' || to_char(1.5, 'TM') || ']', '[' || to_char(1.5, 'TM9') || ']' from dual
--> [        CDLXXXV] | [CDLXXXV] | [cdlxxxv] | [ 1250] | [    ] | [1.5] | [1.5]

select '[' || to_char(1234.5, '999G999D99') || ']', '[' || to_char(.5, 'FM0.099') || ']', '[' || to_char(12, '09999') || ']', '[' || to_char(-1.555, '9.99') || ']', '[' || to_char(99.995, '99.99') || ']', '[' || to_char(1234, 'FM$99,999.00') || ']' from dual
--> [   1,234.50] | [0.5] | [ 00012] | [-1.56] | [######] | [$1,234.00]

select to_char(1, 'abc') from dual
--> error 22007 1481

select to_char(10, '9.9.9') from dual
--> error 22007 1481

select count(*), sum(x), avg(x), min(x), max(x), median(x), stddev(x), variance(x), stats_mode(x) from (select level x from dual connect by level <= 4)
--> 4 | 10 | 2.5 | 1 | 4 | 2.5 | 1.290994448735805628393088467 | 1.666666666666666666666666667 | 1

select stddev_pop(x), var_pop(x), stddev_samp(x), var_samp(x), stddev(distinct x) from (select level x from dual connect by level <= 4)
--> 1.118033988749894848204586834 | 1.25 | 1.290994448735805628393088467 | 1.666666666666666666666666667 | 1.290994448735805628393088467

select stddev(x), variance(x), stddev_samp(x), median(x), avg(x) from (select 5 x from dual)
--> 0 | 0 | NULL | 5 | 5

select corr(x, y), covar_pop(x, y), covar_samp(x, y), regr_slope(x, y), regr_intercept(x, y), regr_count(x, y), regr_r2(x, y) from (select level x, level * level y from dual connect by level <= 4)
--> 0.9843740386976972199408958719 | 6.25 | 8.333333333333333333333333333 | 0.1937984496124031007751937984 | 1.046511627906976744186046512 | 4 | 0.9689922480620155038759689922

select percentile_cont(0.5) within group (order by x), percentile_disc(0.5) within group (order by x), percentile_cont(0.25) within group (order by x desc) from (select level x from dual connect by level <= 4)
--> 2.5 | 2 | 3.25

select listagg(x, ', ') within group (order by x desc), listagg(distinct mod(x, 2), ',') within group (order by mod(x, 2)), listagg(x) from (select level x from dual connect by level <= 4)
--> 4, 3, 2, 1 | 0,1 | 1234

select rank(3) within group (order by x), dense_rank(3) within group (order by x), percent_rank(3) within group (order by x), cume_dist(3) within group (order by x) from (select level x from dual connect by level <= 4)
--> 3 | 3 | 0.5 | 0.8

select x, ratio_to_report(x) over () r, ntile(2) over (order by x) n, lag(x, 1, 0) over (order by x) l, lead(x) over (order by x) d, nth_value(x, 2) over (order by x) v from (select level x from dual connect by level <= 4) order by x
--> 1 | 0.1 | 1 | 0 | 2 | NULL
--> 2 | 0.2 | 1 | 1 | 3 | 2
--> 3 | 0.3 | 2 | 2 | 4 | 2
--> 4 | 0.4 | 2 | 3 | NULL | 2

select x, last_value(x) ignore nulls over (order by x) a, first_value(x ignore nulls) over (order by x desc) b, sum(x) over (order by x rows between 1 preceding and current row) c, median(x) over () m, listagg(x, ',') within group (order by x) over () g from (select level x from dual connect by level <= 3) order by x
--> 1 | 1 | 3 | 1 | 2 | 1,2,3
--> 2 | 2 | 3 | 3 | 2 | 1,2,3
--> 3 | 3 | 3 | 5 | 2 | 1,2,3

select approx_count_distinct(x), any_value(1), count(distinct x), bit_and_agg(x), bit_or_agg(x), bit_xor_agg(x) from (select level x from dual connect by level <= 3)
--> 3 | 1 | 3 | 0 | 3 | 0

select group_id(), grouping_id(x), x from (select 1 x from dual) group by cube(x) order by 2
--> 0 | 0 | 1
--> 0 | 1 | NULL

## Dates

select add_months(date '2024-01-31', 1), add_months(date '2024-02-29', 12), add_months(date '2024-03-15', -1), add_months(date '2023-02-28', 12), add_months(date '2024-01-15', 1.9) from dual
--> 2024-02-29 00:00:00 | 2025-02-28 00:00:00 | 2024-02-15 00:00:00 | 2024-02-29 00:00:00 | 2024-02-15 00:00:00

select months_between(date '2024-03-31', date '2024-02-29'), months_between(date '2024-03-15', date '2024-01-01'), months_between(date '2024-01-15', date '2024-03-15'), months_between(date '2024-02-01', date '2024-01-15') from dual
--> 1 | 2.451612903225806451612903226 | -2 | 0.5483870967741935483870967742

select last_day(date '2024-02-05'), last_day(to_date('2023-02-05 13:14:15', 'YYYY-MM-DD HH24:MI:SS')), next_day(date '2024-01-15', 'FRIDAY'), next_day(date '2024-01-15', 'mon'), next_day(date '2024-01-19', 'fri') from dual
--> 2024-02-29 00:00:00 | 2023-02-28 13:14:15 | 2024-01-19 00:00:00 | 2024-01-22 00:00:00 | 2024-01-26 00:00:00

select next_day(date '2024-01-15', 'foo') from dual
--> error 22007 1846

select trunc(d), trunc(d, 'MM'), trunc(d, 'YYYY'), trunc(d, 'Q'), trunc(d, 'HH24'), trunc(d, 'MI'), trunc(d, 'DAY') from (select to_date('2024-08-15 13:44:45', 'YYYY-MM-DD HH24:MI:SS') d from dual)
--> 2024-08-15 00:00:00 | 2024-08-01 00:00:00 | 2024-01-01 00:00:00 | 2024-07-01 00:00:00 | 2024-08-15 13:00:00 | 2024-08-15 13:44:00 | 2024-08-11 00:00:00

select trunc(d, 'IW'), trunc(d, 'WW'), trunc(d, 'W'), trunc(d, 'IYYY'), trunc(d, 'CC'), trunc(d, 'DDD'), trunc(d, 'MONTH'), trunc(d, 'YEAR') from (select to_date('2024-08-15 13:44:45', 'YYYY-MM-DD HH24:MI:SS') d from dual)
--> 2024-08-12 00:00:00 | 2024-08-12 00:00:00 | 2024-08-15 00:00:00 | 2024-01-01 00:00:00 | 2001-01-01 00:00:00 | 2024-08-15 00:00:00 | 2024-08-01 00:00:00 | 2024-01-01 00:00:00

select round(d), round(d, 'MM'), round(d, 'YYYY'), round(d, 'Q'), round(d, 'HH24'), round(d, 'MI'), round(d, 'DAY'), round(d, 'IW') from (select to_date('2024-08-15 13:44:45', 'YYYY-MM-DD HH24:MI:SS') d from dual)
--> 2024-08-16 00:00:00 | 2024-08-01 00:00:00 | 2025-01-01 00:00:00 | 2024-07-01 00:00:00 | 2024-08-15 14:00:00 | 2024-08-15 13:45:00 | 2024-08-18 00:00:00 | 2024-08-19 00:00:00

select round(date '2024-08-16', 'MM'), round(date '2024-07-01', 'YYYY'), round(date '2024-05-15', 'Q'), round(date '2024-05-16', 'Q'), round(date '2024-08-14', 'DAY'), round(date '2024-08-15', 'DAY') from dual
--> 2024-09-01 00:00:00 | 2025-01-01 00:00:00 | 2024-04-01 00:00:00 | 2024-07-01 00:00:00 | 2024-08-11 00:00:00 | 2024-08-18 00:00:00

select trunc(date '2024-08-15', 'XX') from dual
--> error 22007 1821

select trunc(timestamp '2024-08-15 13:44:45.123', 'HH'), trunc(timestamp '2024-08-15 13:44:45.123'), round(timestamp '2024-08-15 13:44:45.623') from dual
--> 2024-08-15 13:00:00 | 2024-08-15 00:00:00 | 2024-08-16 00:00:00

select extract(day from date '2024-08-15'), extract(hour from timestamp '2024-08-15 13:44:45.5'), extract(second from timestamp '2024-08-15 13:44:45.5'), extract(timezone_hour from timestamp '2024-08-15 13:44:45 +02:00') from dual
--> 15 | 13 | 45.5 | 2

select extract(hour from date '2024-08-15') from dual
--> error 42804 30076

select numtodsinterval(90, 'MINUTE'), numtoyminterval(14, 'MONTH'), to_dsinterval('1 02:03:04'), to_yminterval('01-02') from dual
--> 01:30:00 | 14 | 1.02:03:04 | 14

select date '2024-01-01' + numtodsinterval(36, 'HOUR'), date '2024-01-31' + interval '1' day, extract(day from numtodsinterval(100, 'HOUR')) from dual
--> 2024-01-02 12:00:00 | 2024-02-01 00:00:00 | 4

select extract(minute from (timestamp '2024-01-01 10:30:00' - timestamp '2024-01-01 09:15:00')), date '2024-03-01' - date '2024-02-01' from dual
--> 15 | 29

select new_time(date '2024-01-01', 'EST', 'PST'), tz_offset('+03:00'), cast(timestamp '2024-01-01 10:00:00.6' as date) from dual
--> 2023-12-31 21:00:00 | +03:00 | 2024-01-01 10:00:00

select to_char(date '2024-08-15', 'DD Mon YYYY'), to_char(date '2024-08-15', 'fmDay, Month DD'), to_char(date '2024-08-15', 'D DDD WW IW Q'), to_char(date '2024-08-05', 'DDth "of" MONTH'), to_char(date '2024-08-05', 'fmDdspth') from dual
--> 15 Aug 2024 | Thursday, August 15 | 5 228 33 33 3 | 05TH of AUGUST    | Fifth

select to_char(timestamp '2024-08-15 13:44:45.123456', 'HH:MI:SS.FF3 AM'), to_char(timestamp '2024-08-15 13:44:45.123456', 'SSSSS'), to_char(timestamp '2024-08-15 13:44:45.123456', 'YYYYMMDDHH24MISSFF') from dual
--> 01:44:45.123 PM | 49485 | 20240815134445123456000

select to_char(numtodsinterval(90, 'MINUTE')), to_char(interval '1-2' year to month) from dual
--> +000000000 01:30:00.000000000 | +01-02

select to_char(date '2024-08-15', 'J'), to_date('2460538', 'J'), to_char(date '2024-08-15', 'RM'), to_char(date '2024-08-15', 'CC SYYYY'), to_char(date '2024-08-15', 'YEAR') from dual
--> 2460538 | 2024-08-15 00:00:00 | VIII | 21  2024 | TWENTY TWENTY-FOUR

select to_char(to_date('15-AUG-24', 'DD-MON-RR'), 'YYYY'), to_char(to_date('15-AUG-74', 'DD-MON-RR'), 'YYYY'), to_date('20240815', 'YYYYMMDD'), to_date('2024/8/5', 'YYYY-MM-DD') from dual
--> 2024 | 1974 | 2024-08-15 00:00:00 | 2024-08-05 00:00:00

select validate_conversion('abc' as number), validate_conversion('12' as number), validate_conversion('2024-13-01' as date, 'YYYY-MM-DD') from dual
--> 0 | 1 | 0

select to_number('abc' default -1 on conversion error), to_date('x' default null on conversion error, 'YYYY'), cast('zz' as number default 0 on conversion error) from dual
--> -1 | NULL | 0

select to_date('2024-02-30', 'YYYY-MM-DD') from dual
--> error 22007 1839

select case when sysdate > date '2024-01-01' then 'later' end, case when systimestamp > timestamp '2024-01-01 00:00:00' then 'later' end, trunc(sysdate) - trunc(current_date) from dual
--> later | later | 0

select date '2024-01-31' + 1/24, date '2024-01-31' - 1/86400, (date '2024-02-01' - date '2024-01-31') * 24 from dual
--> 2024-01-31 01:00:00 | 2024-01-30 23:59:59 | 24

## More functions

select length(sys_guid()), length(rawtohex(sys_guid())) from dual
--> 32 | 32

select to_char(1234.5, '9999D99', 'NLS_NUMERIC_CHARACTERS = '',.''') from dual
-->  1234,50

select round(1234.5678, 2.9), round(cast(2.5 as binary_double)), round(cast(-2.5 as binary_double), 0), trunc(cast(2.57 as binary_double), 1) from dual
--> 1234.57 | 2 | -3 | 2.5

select ceil(date '2024-01-01' - date '2023-12-30' + 0.5), greatest(date '2024-01-01', date '2024-02-01'), least('b', 'a') from dual
--> 3 | 2024-02-01 00:00:00 | a

select avg(d - date '2024-01-01') from (select date '2024-01-05' d from dual)
--> 4

select sum(null), avg(null), max(null), count(null) from dual
--> NULL | NULL | NULL | 0

select sum('5'), max('b'), min(date '2024-01-01') from dual
--> 5 | b | 2024-01-01 00:00:00

select wm_concat('a') from dual
--> error 42883 904

select cast('12.50' as number(5,1)), cast(12.345 as number(4,1)), cast(sysdate as varchar2(3)) from dual
--> error 22001 1801

select nls_initcap('abc def'), nls_lower('ABC'), convert('a', 'US7ASCII'), compose('a'), rpad('x', 3) || '|' from dual
--> Abc Def | abc | a | a | x  |

select length2('abc'), lengthc('abc'), instrb('abc', 'c'), substrb('abc', 2) from dual
--> 3 | 3 | 3 | bc

select chr(8364) from dual
-->  �

select 5 / 0 from dual
--> error 22012 1476

select mod(5.5, 2), mod(-5, -3), mod(7, 2.5) from dual
--> 1.5 | -2 | 2

select to_char(sysdate, 'YYYY') - extract(year from sysdate) from dual
--> 0

select interval '5' day * 2, interval '1' hour / 2, interval '3' month + interval '1' year from dual
--> 10.00:00:00 | 00:30:00 | 15

select extract(day from interval '5 04:03:02.5' day to second), extract(second from interval '5 04:03:02.5' day to second), extract(year from interval '3-2' year to month) from dual
--> 5 | 2.5 | 3

select to_timestamp('2024-01-02 03:04:05.678', 'YYYY-MM-DD HH24:MI:SS.FF'), to_timestamp_tz('2024-01-02 03:04:05 +01:30', 'YYYY-MM-DD HH24:MI:SS TZH:TZM') from dual
--> 2024-01-02 03:04:05.678 | 2024-01-02 03:04:05+01:30

select current_timestamp - systimestamp < interval '1' minute from dual
--> TRUE

select localtimestamp - current_date < interval '1' minute from dual
--> TRUE

select dbtimezone, sessiontimezone from dual
--> +00:00 | +00:00

select sum(x) keep (dense_rank first order by x) from (select level x from dual connect by level < 4)
--> 1

select nothing(1) from dual
--> error 42883 904

select substr('abc') from dual
--> error 42883 938

select upper() from dual
--> error 42883 909

select nvl(1) from dual
--> error 42883 909

select round(1, 2, 3) from dual
--> error 42883 939

select round('abc') from dual
--> error 22018 1722

select trunc('2024-01-01', 'MM') from dual
--> error 22018 1722

select ascii(null), chr(null), instr(null, 'a'), replace(null, 'a', 'b') from dual
--> NULL | NULL | NULL | NULL

select sum(x) over (order by x range between 1 preceding and 1 following), count(*) over (partition by mod(x, 2)), avg(x) over () from (select level x from dual connect by level < 5) order by 1
--> 3 | 2 | 2.5
--> 6 | 2 | 2.5
--> 7 | 2 | 2.5
--> 9 | 2 | 2.5

select x, rank() over (order by mod(x, 2)), dense_rank() over (order by mod(x, 2)), percent_rank() over (order by x), cume_dist() over (order by x) from (select level x from dual connect by level < 5) order by x
--> 1 | 3 | 2 | 0 | 0.25
--> 2 | 1 | 1 | 0.3333333333333333333333333333 | 0.5
--> 3 | 3 | 2 | 0.6666666666666666666666666667 | 0.75
--> 4 | 1 | 1 | 1 | 1

select x, lag(x ignore nulls) over (order by x), lead(x, 2, -1) over (order by x) from (select level x from dual connect by level < 5) order by x
--> 1 | NULL | 3
--> 2 | 1 | 4
--> 3 | 2 | -1
--> 4 | 3 | -1

select listagg(x, ',' on overflow truncate) within group (order by x) from (select level x from dual connect by level < 5)
--> 1,2,3,4

select max(x) over (partition by mod(x, 2) order by x) m, min(x) over (order by x desc) n from (select level x from dual connect by level < 5) order by m, n
--> 1 | 1
--> 2 | 2
--> 3 | 3
--> 4 | 4

## Formats and others

select to_char(1234567.891, '9,999,999.99'), to_char(-1234.5, 'FM9,999.00'), to_char(0, 'FM0.00'), to_char(0.004, 'FM0.99'), to_char(12, 'FM9.9'), to_char(-0.4, '9'), to_char(-0.4, 'FM90') from dual
-->  1,234,567.89 | -1,234.50 | 0.00 | 0. | #### | -0 | -0

select '[' || to_char(1.5, 'S9.9') || ']', '[' || to_char(1.5, '9.9S') || ']', '[' || to_char(-1.5, 'FM9.9MI') || ']', '[' || to_char(1.5, 'FM9.9PR') || ']', '[' || to_char(12, 'C99') || ']', '[' || to_char(1234, 'U9999') || ']', '[' || to_char(1234, '9999$') || ']' from dual
--> [+1.5] | [1.5+] | [1.5-] | [1.5] | [     USD12] | [          $1234] | [ $1234]

select '[' || to_char(0.00012, '9.9EEEE') || ']', '[' || to_char(-12345, 'FM9.999EEEE') || ']', '[' || to_char(255, 'FM0XXX') || ']', '[' || to_char(-255, 'XXX') || ']', '[' || to_char(4000, 'RN') || ']', '[' || to_char(1e20, 'TM9') || ']', '[' || to_char(123, 'TME') || ']' from dual
--> [  1.2E-04] | [-1.235E+04] | [00FF] | [####] | [###############] | [100000000000000000000] | [1.23E+02]

select '[' || to_char(null, '999') || ']', '[' || to_char('12.5', '99.99') || ']', '[' || to_char(cast(1.25 as binary_double), '9.9') || ']', '[' || to_char(5, '9') || ']', '[' || to_char(1234.5, '9999') || ']', '[' || to_char(0.5, '99') || ']', '[' || to_char(0.4, '99') || ']', '[' || to_char(0.4, '.9') || ']' from dual
--> [] | [ 12.50] | [ 1.3] | [ 5] | [ 1235] | [  1] | [  0] | [ .4]

select '[' || to_char(1234, '0,000,000') || ']', '[' || to_char(1234, '9,999,999') || ']', '[' || to_char(12, '9,999') || ']', '[' || to_char(5, 'FM09.90') || ']', '[' || to_char(1234, 'FML9,999.00') || ']', '[' || to_char(12, '$0999') || ']', '[' || to_char(-12, '$999') || ']', '[' || to_char(-12, '$999PR') || ']' from dual
--> [ 0,001,234] | [     1,234] | [    12] | [05.00] | [$1,234.00] | [ $0012] | [ -$12] | [ <$12>]

select to_number('1,234', '9,999'), to_number('1234.5', '9999D99'), to_number(' 12 ', '99'), to_number('.5', '9.9'), to_number('-$12', '$99'), to_number('+5', 'S9'), to_number('1.234,5', '9G999D9', 'NLS_NUMERIC_CHARACTERS='',.''') from dual
--> error 22018 1722

select to_number('1,234') from dual
--> error 22018 1722

select to_number('12.345', '99.99') from dual
--> error 22018 1722

select to_number('1E3', '9EEEE'), to_number('XII', 'RN') from dual
--> error 22018 1722

select ascii('é'), chr(233 using nchar_cs), lengthb('€'), rpad('é', 3, 'x'), lpad('12', 5, 0), substr(12345, 2, 2), instr(12345, 34) from dual
--> 50089 | é | 3 | éxx | 00012 | 23 | 3

select regexp_substr('a.b.c', '[^.]+', 1, level) from dual connect by level <= regexp_count('a.b.c', '\.') + 1
--> a
--> b
--> c

select regexp_replace('abc', '(b)', '[\1\\]'), regexp_replace('aaa', 'a*?', 'x'), regexp_replace('a b', '\s'), regexp_replace('abc', '', 'x'), regexp_substr('a' || chr(10) || 'b', '^b', 1, 1, 'm'), regexp_substr('ab', 'A', 1, 1, 'ic'), regexp_replace('hello', '(l)(l)', '\2-\1') from dual
--> a[b\]c | xaxaxax | ab | abc | b | NULL | hel-lo

select regexp_substr('x[y]', '[]y]+'), regexp_substr('a\d5', '[\d]+'), regexp_substr('a-b_c', '[a-z_-]+'), regexp_substr('tel 555-1234', '\d{3}-\d{4}'), regexp_substr('AbC', '[[:upper:]]{1}'), regexp_replace('a,b', ',', chr(10)) from dual
--> y] | \d | a-b_c | 555-1234 | A | a
--> b

select regexp_substr('abc', '(') from dual
--> error 2201B 12725

select regexp_substr('abc', '[a') from dual
--> error 2201B 12726

select regexp_replace('abc', 'b', 'x', 0) from dual
--> error 22003 1428

select nullif(1, 1), nullif('a', null), trim('ab' from 'abc') from dual
--> error 22027 30001

select standard_hash('abc', 'SHA256'), standard_hash('abc', 'nope') from dual
--> error 22023 3052

select initcap('ÉCOLE d''été mc-donald 3rd'), soundex('Robert'), soundex(''), soundex('Tymczak'), soundex('Pfister'), soundex('Ashcraft') from dual
--> École D'Été Mc-Donald 3rd | R163 | NULL | T522 | P236 | A226

select trunc(sysdate, 'SYYYY') - trunc(sysdate, 'YY'), last_day(null), add_months(null, 1), trunc(to_date('2024-01-01', 'YYYY-MM-DD'), 'J') from dual
--> 0 | NULL | NULL | 2024-01-01 00:00:00

select add_months('31-JAN-24', 1), last_day('05-FEB-24'), months_between('01-MAR-24', '01-FEB-24') from dual
--> 2024-02-29 00:00:00 | 2024-02-29 00:00:00 | 1

select add_months(timestamp '2024-01-31 10:00:00.5', 1), last_day(timestamp '2024-01-05 10:00:00.5'), add_months(date '2024-01-31', '1') from dual
--> 2024-02-29 10:00:00 | 2024-01-31 10:00:00 | 2024-02-29 00:00:00

select extract(month from '01-JAN-24') from dual
--> error 42804 30076

select extract(year from timestamp '2024-01-01 00:00:00'), extract(day from interval '1-2' year to month) from dual
--> error 42804 30076

select numtodsinterval(1.5, 'day'), numtodsinterval(90, 'second'), numtoyminterval(1.5, 'year'), to_dsinterval('P1DT2H'), to_yminterval('P1Y2M') from dual
--> 1.12:00:00 | 00:01:30 | 18 | 1.02:00:00 | 14

select numtodsinterval(1, 'WEEK') from dual
--> error 22023 1760

select cast('2024-01-02' as date, 'YYYY-MM-DD'), cast('x' as date default '01-JAN-24' on conversion error), cast('5' as number default null on conversion error) from dual
--> 2024-01-02 00:00:00 | 2024-01-01 00:00:00 | 5

select approx_count_distinct(x), max(x) keep (dense_rank last order by x), median(d), percentile_cont(0.5) within group (order by d), percentile_disc(0.3) within group (order by s) from (select level x, date '2024-01-01' + level d, chr(64 + level) s from dual connect by level <= 4)
--> 4 | 4 | 2024-01-03 12:00:00 | 2024-01-03 12:00:00 | B

select median(s) from (select 'a' s from dual)
--> error 42804 30495

select listagg(rpad('x', 1500, 'x'), ',') from dual connect by level <= 3
--> error 22001 1489

select length(listagg(rpad('x', 1500, 'x'), ',' on overflow truncate) within group (order by 1)), substr(listagg(rpad('x', 1500, 'x'), ',' on overflow truncate '!' with count) within group (order by 1), 1500) from dual connect by level <= 3
--> 3008 | x,xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx,!(1)

select stats_mode(x), count(distinct x), regr_avgx(x, y), regr_avgy(x, y), regr_sxx(x, y), regr_syy(x, y), regr_sxy(x, y) from (select mod(level, 3) x, level y from dual connect by level <= 5)
--> 1 | 3 | 3 | 1.2 | 10 | 2.8 | 1

select grouping_id(a, b), group_id(), sum(1) from (select 1 a, 2 b from dual) group by grouping sets ((a), (a), (a, b), ()) order by 1, 2
--> 0 | 0 | 1
--> 1 | 0 | 1
--> 1 | 1 | 1
--> 3 | 0 | 1

select sys_context('USERENV', 'SID') - sys_context('USERENV', 'SID'), sys_context('USERENV', 'LANGUAGE'), sys_context('USERENV', 'INSTANCE_NAME'), sys_context('USERENV', 'HOST') - 0 from dual
--> error 22018 1722

## Conversions of columns

create table t (id int, s varchar2(20), n number, d date)

insert into t values (1, '12', 0, date '2024-08-15')
--> count 1

insert into t values (2, 'abc', -7.25, to_date('2024-12-31 23:59:59', 'YYYY-MM-DD HH24:MI:SS'))
--> count 1

insert into t values (3, null, 1234567.891, null)
--> count 1

select id, to_number(s default -1 on conversion error), validate_conversion(s as number), cast(s as number default null on conversion error) from t order by id
--> 1 | 12 | 1 | 12
--> 2 | -1 | 0 | NULL
--> 3 | NULL | 1 | NULL

select id, to_date(s default '2024' on conversion error, 'YYYY') - to_date('2024', 'YYYY') from t where id > 1 order by id
--> 2 | 0
--> 3 | NULL

select id, '[' || to_char(n, 'FM999.99') || ']', '[' || to_char(n, '999.99') || ']', '[' || to_char(n, 'FM9999990.00') || ']', '[' || to_char(n, 'FM9999999.9') || ']' from t order by id
--> 1 | [0.] | [    .00] | [0.00] | [0.]
--> 2 | [-7.25] | [  -7.25] | [-7.25] | [-7.3]
--> 3 | [#######] | [#######] | [1234567.89] | [1234567.9]

select id, trunc(d, 'IYYY'), round(d, 'IYYY'), round(d, 'CC'), round(d, 'WW'), round(d, 'W'), round(d, 'MI'), round(d, 'HH') from t where d is not null order by id
--> 1 | 2024-01-01 00:00:00 | 2024-12-30 00:00:00 | 2001-01-01 00:00:00 | 2024-08-12 00:00:00 | 2024-08-15 00:00:00 | 2024-08-15 00:00:00 | 2024-08-15 00:00:00
--> 2 | 2024-12-30 00:00:00 | 2025-12-29 00:00:00 | 2001-01-01 00:00:00 | 2024-12-30 00:00:00 | 2024-12-29 00:00:00 | 2025-01-01 00:00:00 | 2025-01-01 00:00:00

select id, initcap(s), upper(s), nvl(s, '-'), lpad(s, 5, '.'), length(s) from t order by id
--> 1 | 12 | 12 | 12 | ...12 | 2
--> 2 | Abc | ABC | abc | ..abc | 3
--> 3 | NULL | NULL | - | NULL | NULL

select id from t where to_char(d, 'YYYY-MM') = '2024-08'
--> 1

select id from t where trunc(d) = date '2024-12-31'
--> 2

select id from t where regexp_like(s, '^\d+$')
--> 1

select median(n), sum(n), round(stddev(n), 4), listagg(s, '/') within group (order by id) from t
--> 0 | 1234560.641 | 712780.1971 | 12/abc

select mod(id, 2), median(n), max(s) keep (dense_rank first order by id) from t group by mod(id, 2) order by 1
--> 0 | -7.25 | abc
--> 1 | 617283.9455 | 12

select id, ratio_to_report(id) over (), round(percent_rank() over (order by id), 3) from t order by id
--> 1 | 0.1666666666666666666666666667 | 0
--> 2 | 0.3333333333333333333333333333 | 0.5
--> 3 | 0.5 | 1

select extract(hour from d) from t
--> error 42804 30076

select extract(year from d), extract(month from d), extract(day from d) from t where id = 2
--> 2024 | 12 | 31

select to_char(d, 'fmMonth DD, YYYY'), to_char(d, 'HH24:MI:SS'), to_char(d) from t where id = 2
--> December 31, 2024 | 23:59:59 | 31-DEC-24

select id from t where upper(s) = 'ABC'
--> 2

select id, case when s is null then 'none' else s end, coalesce(s, to_char(n)) from t order by id
--> 1 | 12 | 12
--> 2 | abc | abc
--> 3 | none | 1234567.891

select to_char(d, 'Q') q, count(*) from t group by to_char(d, 'Q') order by q nulls first
--> NULL | 1
--> 3 | 1
--> 4 | 1

select u from t order by id
--> error 42703 904

update t set s = lower(replace(s, 'c', 'C')) where id = 2
--> count 1

select u, s from t where id = 2
--> error 42703 904

## Formats of numbers

select '[' || to_char(0, 'FM999.99') || ']', '[' || to_char(0, 'FM.99') || ']', '[' || to_char(0, '.99') || ']', '[' || to_char(0, 'FM990.99') || ']', '[' || to_char(1, 'FM.99') || ']', '[' || to_char(0, '9,999') || ']', '[' || to_char(0, 'FM9,999') || ']' from dual
--> [0.] | [.] | [ .00] | [0.] | [####] | [     0] | [0]

select '[' || to_char(-0.001, '9.99') || ']', '[' || to_char(-0.001, 'FM90.00') || ']', '[' || to_char(100, 'FM999D') || ']', '[' || to_char(0.1, 'FM9.0') || ']', '[' || to_char(0, 'S9') || ']', '[' || to_char(0, '9MI') || ']', '[' || to_char(0, '9PR') || ']' from dual
--> [ -.00] | [-0.00] | [100.] | [.1] | [+0] | [0 ] | [ 0 ]

select '[' || to_char(1234.5, '9G999D99') || ']', '[' || to_char(99.5, '99') || ']', '[' || to_char(1000000, '9,99,999') || ']', '[' || to_char(15, 'B99.9') || ']', '[' || to_char(0, 'B99.9') || ']', '[' || to_char(0, 'FMB99') || ']', '[' || to_char(1.005, '9.99') || ']' from dual
--> [ 1,234.50] | [###] | [#########] | [ 15.0] | [     ] | [] | [ 1.01]

select '[' || to_char(0, '9.9EEEE') || ']', '[' || to_char(9.99, '9.9EEEE') || ']', '[' || to_char(0, 'X') || ']', '[' || to_char(15.6, 'XX') || ']', '[' || to_char(1, 'RN') || ']', '[' || to_char(1.5, 'FMRN') || ']', '[' || to_char(0, 'RN') || ']', '[' || to_char(-1, 'FMRN') || ']' from dual
--> [   .0E+00] | [  1.0E+01] | [ 0] | [ 10] | [              I] | [II] | [###############] | [###############]

select '[' || to_char(-1234, 'L9999') || ']', '[' || to_char(-1234, 'FML9999MI') || ']', '[' || to_char(1234, 'L9999', 'NLS_CURRENCY=EUR') || ']', '[' || to_char(1234.5, 'FM9G999D00', 'NLS_NUMERIC_CHARACTERS='',.'' NLS_CURRENCY=''x''') || ']' from dual
--> [         -$1234] | [$1234-] | [        EUR1234] | [1.234,50]

select to_number('1234', '9,999') from dual
--> error 22018 1722

select to_number('12,34', '9,999') from dual
--> error 22018 1722

select to_number('1,234', '9999') from dual
--> 1234

select to_number('', '9'), to_number('0012', '9999'), to_number('12.50', '99.99'), to_number('12', '99.99'), to_number('12.', '99.99'), to_number('$12', 'L99'), to_number('12', '$99') from dual
--> error 22018 1722

select to_number('12') + to_number('  12'), to_number('12 ') from dual
--> 24 | 12

select to_number('12', '$99') from dual
--> error 22018 1722

select to_number('$12', 'L99') from dual
--> 12

select to_number('12.', '99.99') from dual
--> 12

select to_number('12', '99.99') from dual
--> 12

select to_number('$12', '$99') from dual
--> 12

select to_number('1,234,567', '9G999G999'), to_number('234', '9,999'), to_number('5', '9,999') from dual
--> 1234567 | 234 | 5

select to_number('1,23', '9999') from dual
--> 123

select to_number('0,234', '9,999') from dual
--> 234

select to_number('-5', '9'), to_number('-5', '9MI') from dual
--> error 22018 1722

select to_number('5', '9MI'), to_number('5', '9PR'), to_number('5', 'S9') from dual
--> error 22018 1722

select to_date('2024-02-30' default '2024-01-01' on conversion error, 'YYYY-MM-DD'), to_timestamp('x' default null on conversion error, 'YYYY') from dual
--> 2024-01-01 00:00:00 | NULL

select to_number('5', '9MI') from dual
--> error 22018 1722

select to_number('5 ', '9MI') from dual
--> 5

select to_number('5-', '9MI') from dual
--> -5

select to_number('5', '9PR') from dual
--> 5

select to_number('<5>', '9PR') from dual
--> -5

select to_number('5', 'S9') from dual
--> error 22018 1722

select to_number('5', '9S') from dual
--> error 22018 1722

select to_number('-5', '9PR') from dual
--> error 22018 1722

select to_number('12', 'L99') from dual
--> error 22018 1722

select to_number('12', 'C99') from dual
--> error 22018 1722

## Exact numbers

select exp(0), exp(-1), exp(10), exp(0.5), ln(2), ln(0.5), ln(1), log(2, 1024), log(10, 0.001), log(3, 5) from dual
--> 1 | 0.3678794411714423215955237702 | 22026.46579480671651695790065 | 1.648721270700128146848650788 | 0.6931471805599453094172321215 | -0.6931471805599453094172321215 | 0 | 10 | -3 | 1.464973520717927167197040408

select power(3, 40), power(1.5, 2.5), power(-2, 3), power(-2, -2), power(0, 0), power(10, -5), power(2, 0.1), power(9, 0.5) from dual
--> 12157665459056928801 | 2.755675960631075360471944584 | -8 | 0.25 | 1 | 0.00001 | 1.071773462536293164213006325 | 3

select sin(1), cos(1), tan(1), sin(100), cos(-3), asin(0.5), acos(0.5), atan(10), atan(-0.5), atan2(-1, -1), atan2(1, 0) from dual
--> 0.8414709848078965066525023216 | 0.5403023058681397174009366074 | 1.557407724654902230506974807 | -0.5063656411097587936565576105 | -0.9899924966004454572715727947 | 0.5235987755982988730771072305 | 1.047197551196597746154214461 | 1.471127674303734591852875572 | -0.4636476090008061162142562315 | -2.356194490192344928846982537 | 1.570796326794896619231321692

select sinh(0.1), cosh(2), tanh(0.5), sqrt(0), sqrt(0.0001), sqrt(123456789), sin(3.141592653589793238462643383) from dual
--> 0.1001667500198440258237293835 | 3.762195691083631459562213478 | 0.4621171572600097585023184836 | 0 | 0.01 | 11111.11106055555544054166614 | 0.0000000000000000000000000003

select asin(2) from dual
--> error 22003 1428

select log(0, 5) from dual
--> error 22003 1428

select atan2(0, 0) from dual
--> error 22003 1426

select sum(x), avg(x), stddev(x) from (select 0.1 x from dual union all select 0.2 from dual union all select 0.4 from dual)
--> 0.7 | 0.2333333333333333333333333333 | 0.1527525231651946668862682398

select avg(x), variance(x) from (select 1 x from dual union all select 2 from dual union all select 2 from dual)
--> 1.666666666666666666666666667 | 0.3333333333333333333333333333

select width_bucket(-1, 0, 10, 5), width_bucket(10, 0, 10, 5), width_bucket(3, 10, 0, 5), width_bucket(0, 0, 10, 5), width_bucket(9.99, 0, 10, 5) from dual
--> 0 | 6 | 4 | 1 | 5

select remainder(10, 0) from dual
--> error 22012 1476

select remainder(7, 2), remainder(5, 2), remainder(2.5, 1), remainder(-7, 3), trunc(5.999, 2), trunc(-0.5), round(-1234.5, -2), round(0.5), round(1.45, 1) from dual
--> -1 | 1 | 0.5 | -1 | 5.99 | 0 | -1200 | 1 | 1.5

## More dates

select next_day(date '2024-01-15', 2), next_day(date '2024-01-15', 'Monday'), next_day(date '2024-01-15', 'MONTAG') from dual
--> 2024-01-22 00:00:00 | 2024-01-22 00:00:00 | 2024-01-22 00:00:00

select months_between(to_date('2024-03-15 12:00', 'YYYY-MM-DD HH24:MI'), date '2024-01-01'), months_between(date '2024-02-29', date '2024-01-31'), months_between(date '2024-02-28', date '2024-01-31') from dual
--> 2.467741935483870967741935484 | 1 | 0.9032258064516129032258064516
