## CSV files
SET TimeZone = 'UTC'

COPY (SELECT encode('id,name,d,ok,x
1,Ann,2024-01-02,true,1.5
2,"Bob, B",2024-02-03,false,
3,,,true,2')) TO '{dir}/a.csv' (FORMAT blob)
--> count 1

FROM '{dir}/a.csv'
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv')
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv_auto('{dir}/a.csv', header = true)
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

DESCRIBE FROM '{dir}/a.csv'
--> id | BIGINT | YES | NULL | NULL | NULL
--> name | VARCHAR | YES | NULL | NULL | NULL
--> d | DATE | YES | NULL | NULL | NULL
--> ok | BOOLEAN | YES | NULL | NULL | NULL
--> x | DOUBLE | YES | NULL | NULL | NULL

SELECT * FROM read_csv('{dir}/a.csv', all_varchar = true)
--> 1 | Ann | 2024-01-02 | true | 1.5
--> 2 | Bob, B | 2024-02-03 | false | NULL
--> 3 | NULL | NULL | true | 2

SELECT * FROM read_csv('{dir}/a.csv', header = false)
--> id | name | d | ok | x
--> 1 | Ann | 2024-01-02 | true | 1.5
--> 2 | Bob, B | 2024-02-03 | false | NULL
--> 3 | NULL | NULL | true | 2

SELECT * FROM read_csv('{dir}/a.csv', columns = {'id': 'BIGINT', 'n': 'VARCHAR', 'd': 'DATE', 'ok': 'BOOLEAN', 'x': 'DECIMAL(5,2)'})
--> 1 | Ann | 2024-01-02 | TRUE | 1.50
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2.00

SELECT * FROM read_csv('{dir}/a.csv', types = {'id': 'VARCHAR', 'x': 'VARCHAR'})
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv', dtypes = ['VARCHAR', 'VARCHAR'])
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv', names = ['a', 'b'])
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv', skip = 1)
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv', nullstr = 'Ann')
--> 1 | NULL | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | 
--> 3 |  |  | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv', nullstr = ['Ann', '2'])
--> 1 | NULL | 2024-01-02 | TRUE | 1.5
--> NULL | Bob, B | 2024-02-03 | FALSE | 
--> 3 |  |  | TRUE | NULL

SELECT * FROM read_csv('{dir}/a.csv', force_not_null = ['name'])
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 |  | NULL | TRUE | 2

SELECT id, filename LIKE '%a.csv' FROM read_csv('{dir}/a.csv', filename = true)
--> 1 | TRUE
--> 2 | TRUE
--> 3 | TRUE

SELECT count(*), sum(x) FROM '{dir}/a.csv' WHERE ok
--> 2 | 3.5

SELECT t.name FROM '{dir}/a.csv' t ORDER BY t.id DESC
--> NULL
--> Bob, B
--> Ann

SELECT a.id FROM '{dir}/a.csv'
--> 1
--> 2
--> 3

SELECT * FROM read_csv('{dir}/a.csv') AS q(one, two)
--> 1 | Ann | 2024-01-02 | TRUE | 1.5
--> 2 | Bob, B | 2024-02-03 | FALSE | NULL
--> 3 | NULL | NULL | TRUE | 2

SELECT * FROM read_csv('{dir}/a.csv', nope = 1)
--> error 42703 Binder Error: Invalid named parameter "nope" for function read_csv

SELECT * FROM read_csv('{dir}/none.csv')
--> error 58P01 IO Error: No files found that match the pattern "{dir}/none.csv"

SELECT * FROM '{dir}/none.csv'
--> error 58P01 IO Error: No files found that match the pattern "{dir}/none.csv"

SELECT * FROM read_csv()
--> error 42883 Binder Error: No function matches the given name and argument types 'read_csv()'. You might need to add explicit type casts.

SELECT * FROM read_csv(5)
--> error 42883 Binder Error: No function matches the given name and argument types 'read_csv(INTEGER_LITERAL)'. You might need to add explicit type casts.

COPY (SELECT encode('a;b|c
1;2
3;4')) TO '{dir}/b.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a\tb
1\tx
2\ty')) TO '{dir}/tab.tsv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a|b
1|x
2|y')) TO '{dir}/pipe.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('1,a
2,b
3,c')) TO '{dir}/noh.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('x,y
a,b
c,d')) TO '{dir}/strs.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('n
1
2')) TO '{dir}/one.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('5
6')) TO '{dir}/onen.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('')) TO '{dir}/empty.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b')) TO '{dir}/hdr.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('v,w,t,ts,z,b,u
1,1,10:00:00,2024-01-01 10:00:00,007,yes,550e8400-e29b-41d4-a716-446655440000
x,2.5,11:30,2024-01-02T11:00:00,008,no,550e8400-e29b-41d4-a716-446655440001')) TO '{dir}/mix.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('i,j,k
2147483648,1e5,+5
1,2,-3')) TO '{dir}/big.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b
"x ""y"" z","line1
line2"
 p , q ')) TO '{dir}/quo.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b\r
1,2\r
3,4\r
')) TO '{dir}/crlf.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('# hello
a,b
1,2
# x
3,4')) TO '{dir}/com.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b
''x,y'',2')) TO '{dir}/sq.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b,c
1,2
3,4,5')) TO '{dir}/ragged.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b
1,2
3,4,5')) TO '{dir}/more.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,a,A,,b b
1,2,3,4,5')) TO '{dir}/dup.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('d,e,f
31/12/2024,12-31-2024,2024/12/31
01/02/2024,01-02-2024,2024/01/02')) TO '{dir}/dates.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a
2024-01-01 10:00:00+02
2024-01-01 10:00:00+00')) TO '{dir}/tstz.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b
1,2
x,4')) TO '{dir}/bad.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a;b
1,5;x
2,5;y')) TO '{dir}/eur.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a
{"x": 1}
[1, 2]')) TO '{dir}/js.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b
NULL,1
null,2')) TO '{dir}/nul.csv' (FORMAT blob)
--> count 1

COPY (SELECT encode('a,b,c
true,T,1
false,F,0')) TO '{dir}/bool.csv' (FORMAT blob)
--> count 1

FROM '{dir}/b.csv'
--> 1 | 2
--> 3 | 4

FROM '{dir}/tab.tsv'
--> 1\tx
--> 2\ty

FROM '{dir}/pipe.csv'
--> 1 | x
--> 2 | y

FROM '{dir}/noh.csv'
--> 1 | a
--> 2 | b
--> 3 | c

FROM '{dir}/strs.csv'
--> a | b
--> c | d

FROM '{dir}/one.csv'
--> 1
--> 2

FROM '{dir}/onen.csv'
--> 5
--> 6

FROM '{dir}/empty.csv'
--> none

FROM '{dir}/hdr.csv'
--> none

FROM '{dir}/mix.csv'
--> 1 | 1 | 10:00:00 | 2024-01-01 10:00:00 | 007 | TRUE | 550e8400-e29b-41d4-a716-446655440000
--> x | 2.5 | 11:30:00 | 2024-01-02 11:00:00 | 008 | FALSE | 550e8400-e29b-41d4-a716-446655440001

FROM '{dir}/big.csv'
--> 2147483648 | 100000 | +5
--> 1 | 2 | -3

FROM '{dir}/quo.csv'
--> x "y" z | line1
--> line2
-->  p  |  q 

FROM '{dir}/crlf.csv'
--> 1 | 2\r
--> 3 | 4\r

FROM '{dir}/com.csv'
--> 1 | 2
--> 3 | 4

FROM '{dir}/sq.csv'
--> x,y | 2

FROM '{dir}/ragged.csv'
--> 1,2
--> 3,4,5

FROM '{dir}/more.csv'
--> 3 | 4 | 5

FROM '{dir}/dup.csv'
--> 1 | 2 | 3 | 4 | 5

FROM '{dir}/dates.csv'
--> 2024-12-31 | 12-31-2024 | 2024-12-31 00:00:00
--> 2024-02-01 | 01-02-2024 | 2024-01-02 00:00:00

FROM '{dir}/tstz.csv'
--> 2024-01-01 08:00:00+00:00
--> 2024-01-01 10:00:00+00:00

FROM '{dir}/blank.csv'
--> error 58P01 IO Error: No files found that match the pattern "{dir}/blank.csv"

FROM '{dir}/bad.csv'
--> 1 | 2
--> x | 4

FROM '{dir}/eur.csv'
--> 1,5 | x
--> 2,5 | y

FROM '{dir}/js.csv'
--> none

FROM '{dir}/nul.csv'
--> NULL | 1
--> null | 2

FROM '{dir}/bool.csv'
--> TRUE | TRUE | 1
--> FALSE | FALSE | 0

SELECT * FROM read_csv('{dir}/ragged.csv', null_padding = true)
--> 1 | 2 | NULL
--> 3 | 4 | 5

SELECT * FROM read_csv('{dir}/more.csv', ignore_errors = true)
--> 1 | 2

SELECT * FROM read_csv('{dir}/bad.csv', columns = {'a': 'INTEGER', 'b': 'INTEGER'})
--> error 22018 Conversion Error: CSV Error on Line: 3

SELECT * FROM read_csv('{dir}/bad.csv', columns = {'a': 'INTEGER', 'b': 'INTEGER'}, ignore_errors = true)
--> 1 | 2

SELECT * FROM read_csv('{dir}/eur.csv', decimal_separator = ',')
--> 1.5 | x
--> 2.5 | y

SELECT * FROM read_csv('{dir}/eur.csv', delim = ';', columns = {'a': 'VARCHAR', 'b': 'VARCHAR'}, header = true)
--> 1,5 | x
--> 2,5 | y

SELECT * FROM read_csv('{dir}/eur.csv', delim = ';', header = false)
--> a | b
--> 1,5 | x
--> 2,5 | y

SELECT * FROM read_csv('{dir}/sq.csv', quote = '''')
--> x,y | 2

SELECT * FROM read_csv('{dir}/com.csv', comment = '#')
--> 1 | 2
--> 3 | 4

SELECT * FROM read_csv('{dir}/dates.csv', dateformat = '%d/%m/%Y')
--> 2024-12-31 | 12-31-2024 | 2024-12-31 00:00:00
--> 2024-02-01 | 01-02-2024 | 2024-01-02 00:00:00

SELECT * FROM read_csv('{dir}/noh.csv', names = ['n', 'c'])
--> 1 | a
--> 2 | b
--> 3 | c

SELECT * FROM read_csv('{dir}/dup.csv', normalize_names = true)
--> 1 | 2 | 3 | 4 | 5

SELECT * FROM read_csv('{dir}/strs.csv', header = true)
--> a | b
--> c | d

SELECT * FROM read_csv(['{dir}/one.csv', '{dir}/onen.csv'], union_by_name = true)
--> 1 | NULL
--> 2 | NULL
--> NULL | 5
--> NULL | 6

SELECT * FROM read_csv(['{dir}/noh.csv', '{dir}/noh.csv'])
--> 1 | a
--> 2 | b
--> 3 | c
--> 1 | a
--> 2 | b
--> 3 | c

SELECT * FROM read_csv('{dir}/on*.csv', columns = {'n': 'VARCHAR'}) ORDER BY ALL
--> 1
--> 2
--> 6

SELECT delimiter, quote, escape, newlinedelimiter, skiprows, hasheader, columns FROM sniff_csv('{dir}/a.csv')
--> , | " | (empty) | \n | 0 | TRUE | {{name=id,type=BIGINT},{name=name,type=VARCHAR},{name=d,type=DATE},{name=ok,type=BOOLEAN},{name=x,type=DOUBLE}}

## JSON files
SET TimeZone = 'UTC'

COPY (SELECT encode('[{"a": 1, "b": "x", "c": [1, 2], "d": {"e": 1.5}}, {"a": 2, "b": null, "f": true}]')) TO '{dir}/a.json' (FORMAT blob)
--> count 1

COPY (SELECT encode('{"a": 1, "b": "2024-01-01"}
{"a": 2, "b": "2024-02-01"}')) TO '{dir}/n.ndjson' (FORMAT blob)
--> count 1

COPY (SELECT encode('{"a": 1, "b": "2024-01-01"}
{"a": 2.5, "b": "x"}
')) TO '{dir}/n.jsonl' (FORMAT blob)
--> count 1

COPY (SELECT encode('[1, 2, "x"]')) TO '{dir}/s.json' (FORMAT blob)
--> count 1

COPY (SELECT encode('[{"a": {"k1": 1}}, {"a": {"k2": 2}}]')) TO '{dir}/m.json' (FORMAT blob)
--> count 1

COPY (SELECT encode('{"a": 1} {"a": 2}')) TO '{dir}/u.json' (FORMAT blob)
--> count 1

COPY (SELECT encode('{"a": 1')) TO '{dir}/bad.json' (FORMAT blob)
--> count 1

COPY (SELECT encode('[{"t": "2024-01-01T10:00:00Z", "u": "550e8400-e29b-41d4-a716-446655440000", "h": "10:00:00", "n": null, "l": [], "big": 99999999999, "neg": -1, "e": 1e3}]')) TO '{dir}/t.json' (FORMAT blob)
--> count 1

FROM '{dir}/a.json'
--> 1 | x | {1,2} | {e=1.5} | NULL
--> 2 | NULL | NULL | NULL | TRUE

FROM '{dir}/n.ndjson'
--> 1 | 2024-01-01
--> 2 | 2024-02-01

FROM '{dir}/n.jsonl'
--> 1 | 2024-01-01
--> 2.5 | x

FROM '{dir}/s.json'
--> 1
--> 2
--> "x"

FROM '{dir}/m.json'
--> {k1=1,k2=NULL}
--> {k1=NULL,k2=2}

FROM '{dir}/u.json'
--> 1
--> 2

FROM '{dir}/bad.json'
--> error 22032 Invalid Input Error: Malformed JSON in file "{dir}/bad.json", at byte 8 in record/value 2: unexpected end of data.

FROM '{dir}/t.json'
--> 2024-01-01 10:00:00+00:00 | 550e8400-e29b-41d4-a716-446655440000 | 10:00:00 | NULL | {} | 99999999999 | -1 | 1000

DESCRIBE FROM '{dir}/a.json'
--> a | BIGINT | YES | NULL | NULL | NULL
--> b | VARCHAR | YES | NULL | NULL | NULL
--> c | BIGINT[] | YES | NULL | NULL | NULL
--> d | STRUCT(e DOUBLE) | YES | NULL | NULL | NULL
--> f | BOOLEAN | YES | NULL | NULL | NULL

DESCRIBE FROM '{dir}/n.ndjson'
--> a | BIGINT | YES | NULL | NULL | NULL
--> b | DATE | YES | NULL | NULL | NULL

DESCRIBE FROM '{dir}/n.jsonl'
--> a | DOUBLE | YES | NULL | NULL | NULL
--> b | VARCHAR | YES | NULL | NULL | NULL

DESCRIBE FROM '{dir}/s.json'
--> json | JSON | YES | NULL | NULL | NULL

DESCRIBE FROM '{dir}/m.json'
--> a | STRUCT(k1 BIGINT, k2 BIGINT) | YES | NULL | NULL | NULL

DESCRIBE FROM '{dir}/t.json'
--> t | TIMESTAMP WITH TIME ZONE | YES | NULL | NULL | NULL
--> u | UUID | YES | NULL | NULL | NULL
--> h | TIME | YES | NULL | NULL | NULL
--> n | "NULL" | YES | NULL | NULL | NULL
--> l | JSON[] | YES | NULL | NULL | NULL
--> big | BIGINT | YES | NULL | NULL | NULL
--> neg | BIGINT | YES | NULL | NULL | NULL
--> e | DOUBLE | YES | NULL | NULL | NULL

SELECT d.e, c[1] FROM '{dir}/a.json'
--> 1.5 | 1
--> NULL | NULL

SELECT * FROM read_json('{dir}/a.json')
--> 1 | x | {1,2} | {e=1.5} | NULL
--> 2 | NULL | NULL | NULL | TRUE

SELECT * FROM read_json_auto('{dir}/a.json')
--> 1 | x | {1,2} | {e=1.5} | NULL
--> 2 | NULL | NULL | NULL | TRUE

SELECT * FROM read_json('{dir}/a.json', columns = {'a': 'VARCHAR', 'zz': 'INTEGER', 'd': 'JSON'})
--> 1 | NULL | {"e":1.5}
--> 2 | NULL | NULL

SELECT * FROM read_json('{dir}/n.ndjson', format = 'newline_delimited')
--> 1 | 2024-01-01
--> 2 | 2024-02-01

SELECT * FROM read_json('{dir}/n.ndjson', format = 'array')
--> error 22032 Invalid Input Error: Expected top-level JSON array with format='array', but first character is '{' in file "{dir}/n.ndjson".

SELECT * FROM read_json('{dir}/a.json', format = 'array')
--> 1 | x | {1,2} | {e=1.5} | NULL
--> 2 | NULL | NULL | NULL | TRUE

SELECT * FROM read_json('{dir}/a.json', records = false)
--> {a=1,b=x,c={1,2},d={e=1.5},f=NULL}
--> {a=2,b=NULL,c=NULL,d=NULL,f=TRUE}

SELECT * FROM read_json('{dir}/s.json', records = false)
--> 1
--> 2
--> "x"

SELECT * FROM read_json('{dir}/s.json', records = true)
--> error 42804 Binder Error: json_read expected records, but got non-record JSON instead.

SELECT * FROM read_json('{dir}/a.json', maximum_depth = 1)
--> 1 | "x" | [1,2] | {"e":1.5} | NULL
--> 2 | NULL | NULL | NULL | true

SELECT * FROM read_ndjson('{dir}/n.ndjson')
--> 1 | 2024-01-01
--> 2 | 2024-02-01

SELECT * FROM read_ndjson_auto('{dir}/n.ndjson')
--> 1 | 2024-01-01
--> 2 | 2024-02-01

SELECT * FROM read_json_objects('{dir}/a.json')
--> {"a": 1, "b": "x", "c": [1, 2], "d": {"e": 1.5}}
--> {"a": 2, "b": null, "f": true}

SELECT * FROM read_ndjson_objects('{dir}/n.ndjson')
--> {"a": 1, "b": "2024-01-01"}
--> {"a": 2, "b": "2024-02-01"}

SELECT json->>'a' FROM read_json_objects('{dir}/a.json')
--> 1
--> 2

SELECT * FROM read_json('{dir}/n.ndjson', filename = true, dateformat = '%Y-%m-%d') LIMIT 0
--> none

SELECT * FROM read_json('{dir}/none.json')
--> error 58P01 IO Error: No files found that match the pattern "{dir}/none.json"

SELECT * FROM read_json('{dir}/n.jsonl', ignore_errors = true)
--> 1 | 2024-01-01
--> 2.5 | x

SELECT * FROM read_json('{dir}/a.json', nope = 1)
--> error 42703 Binder Error: Invalid named parameter "nope" for function read_json

SELECT replace(content, chr(10), '/'), size, filename LIKE '%n.ndjson' FROM read_text('{dir}/n.ndjson')
--> {"a": 1, "b": "2024-01-01"}/{"a": 2, "b": "2024-02-01"} | 55 | TRUE

SELECT content, size FROM read_blob('{dir}/u.json')
--> X'7B2261223A20317D207B2261223A20327D' | 17

SELECT filename LIKE '%u.json' FROM read_text(['{dir}/u.json', '{dir}/s.json'])
--> TRUE
--> FALSE

SELECT replace(replace(file, '{dir}', ''), chr(92), '/') FROM glob('{dir}/*.json') ORDER BY 1
--> /a.json
--> /bad.json
--> /m.json
--> /s.json
--> /t.json
--> /u.json

SELECT * FROM glob('{dir}/zz*')
--> none

SELECT * FROM read_text('{dir}/none.txt')
--> none

SELECT * FROM 'x.unknown'
--> error 42P01 Catalog Error: Table with name x.unknown does not exist!

SELECT * FROM "x.csv"
--> error 58P01 IO Error: No files found that match the pattern "x.csv"

## COPY
SET TimeZone = 'UTC'

CREATE TABLE t(i INTEGER, s VARCHAR, d DECIMAL(5,2), dt DATE, ts TIMESTAMP, b BOOLEAN, l INTEGER[], st STRUCT(a INTEGER, b VARCHAR), bl BLOB, f DOUBLE, j JSON)

INSERT INTO t VALUES (1, 'a,b', 1.5, '2024-01-02', '2024-01-02 10:00:00.5', true, [1, 2], {'a': 1, 'b': 'x"y'}, 'ab\xFF', 1.0, '{"k": [1]}'), (2, 'say "hi"', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL), (3, '', 0, NULL, NULL, false, [], NULL, '', 1e20, 'null'), (4, ' sp ', 2, NULL, NULL, false, [NULL], NULL, NULL, 'nan', NULL), (5, 'two
lines', 2, NULL, NULL, false, [NULL], NULL, NULL, 'inf', NULL), (6, 'NULL', 3, NULL, NULL, NULL, NULL, NULL, NULL, 0.1, NULL)
--> count 6

COPY t TO '{dir}/t.csv'
--> count 6

SELECT content FROM read_text('{dir}/t.csv')
--> i,s,d,dt,ts,b,l,st,bl,f,j
--> 1,"a,b",1.50,2024-01-02,2024-01-02 10:00:00.5,true,"[1, 2]","{'a': 1, 'b': 'x""y'}",ab\xFF,1.0,"{""k"": [1]}"
--> 2,"say ""hi""",,,,,,,,,
--> 3,"",0.00,,,false,[],,"",1e+20,null
--> 4, sp ,2.00,,,false,[NULL],,,nan,
--> 5,"two
--> lines",2.00,,,false,[NULL],,,inf,
--> 6,NULL,3.00,,,,,,,0.1,
--> 

COPY t TO '{dir}/t2.csv' (HEADER false, DELIMITER ';')
--> count 6

SELECT content FROM read_text('{dir}/t2.csv')
--> 1;a,b;1.50;2024-01-02;2024-01-02 10:00:00.5;true;[1, 2];"{'a': 1, 'b': 'x""y'}";ab\xFF;1.0;"{""k"": [1]}"
--> 2;"say ""hi""";;;;;;;;;
--> 3;"";0.00;;;false;[];;"";1e+20;null
--> 4; sp ;2.00;;;false;[NULL];;;nan;
--> 5;"two
--> lines";2.00;;;false;[NULL];;;inf;
--> 6;NULL;3.00;;;;;;;0.1;
--> 

COPY t(i, s) TO '{dir}/t3.csv' (HEADER, DELIM '|', NULL 'nil', QUOTE '''', FORCE_QUOTE (s))
--> count 6

SELECT content FROM read_text('{dir}/t3.csv')
--> i|'s'
--> 1|'a,b'
--> 2|'say ""hi""'
--> 3|''
--> 4|' sp '
--> 5|'two
--> lines'
--> 6|'NULL'
--> 

COPY (SELECT i, s FROM t WHERE i < 3) TO '{dir}/t4.tsv' WITH (FORMAT csv, SEP '\t', ESCAPE '\')
--> count 2

SELECT content FROM read_text('{dir}/t4.tsv')
--> i	s
--> 1	a,b
--> 2	"say \"hi\""
--> 

COPY t TO '{dir}/t5.csv' (FORCE_QUOTE *)
--> count 6

SELECT content FROM read_text('{dir}/t5.csv')
--> "i","s","d","dt","ts","b","l","st","bl","f","j"
--> "1","a,b","1.50","2024-01-02","2024-01-02 10:00:00.5","true","[1, 2]","{'a': 1, 'b': 'x""y'}","ab\xFF","1.0","{""k"": [1]}"
--> "2","say ""hi""",,,,,,,,,
--> "3","","0.00",,,"false","[]",,"","1e+20","null"
--> "4"," sp ","2.00",,,"false","[NULL]",,,"nan",
--> "5","two
--> lines","2.00",,,"false","[NULL]",,,"inf",
--> "6","NULL","3.00",,,,,,,"0.1",
--> 

COPY (SELECT dt, ts FROM t LIMIT 1) TO '{dir}/t6.csv' (DATEFORMAT '%d.%m.%Y', TIMESTAMPFORMAT '%H:%M', PREFIX '>', SUFFIX '<')
--> count 1

COPY (SELECT dt, ts FROM t LIMIT 1) TO '{dir}/t6.csv' (DATEFORMAT '%d.%m.%Y', TIMESTAMPFORMAT '%H:%M')
--> count 1

SELECT content FROM read_text('{dir}/t6.csv')
--> dt,ts
--> 02.01.2024,10:00
--> 

COPY t TO '{dir}/t.json'
--> count 6

COPY t TO '{dir}/ta.json' (ARRAY true)
--> count 6

COPY t TO '{dir}/t.out' (FORMAT json)
--> count 6

COPY t TO '{dir}/t.txt'
--> count 6

SELECT content FROM read_text('{dir}/t.txt')
--> i,s,d,dt,ts,b,l,st,bl,f,j
--> 1,"a,b",1.50,2024-01-02,2024-01-02 10:00:00.5,true,"[1, 2]","{'a': 1, 'b': 'x""y'}",ab\xFF,1.0,"{""k"": [1]}"
--> 2,"say ""hi""",,,,,,,,,
--> 3,"",0.00,,,false,[],,"",1e+20,null
--> 4, sp ,2.00,,,false,[NULL],,,nan,
--> 5,"two
--> lines",2.00,,,false,[NULL],,,inf,
--> 6,NULL,3.00,,,,,,,0.1,
--> 

COPY t TO '{dir}/x.csv' (FORMAT nope)
--> error 42883 Catalog Error: Copy Function with name nope does not exist!

COPY t TO '{dir}/x.csv' (NOPE 1)
--> error 0A000 Not implemented Error: Unrecognized option "nope" for csv

COPY nope TO '{dir}/x.csv'
--> error 42P01 Catalog Error: Table with name nope does not exist!

COPY t(nope) TO '{dir}/x.csv'
--> error 42703 Binder Error: Referenced column "nope" not found in FROM clause!

COPY t TO '{dir}/no/such/x.csv'
--> error 58P01 IO Error: Cannot open file "{dir}\no\such\x.csv": The system cannot find the path specified.

COPY (SELECT 1 AS a) TO '{dir}/r.csv' (RETURN_FILES true)
--> 1 | {{dir}/r.csv}

CREATE TABLE u(i INTEGER, s VARCHAR)

COPY (FROM (VALUES (1, 'a'), (2, NULL)) v(i, s)) TO '{dir}/u.csv'
--> count 2

COPY u FROM '{dir}/u.csv'
--> count 2

SELECT * FROM u
--> 1 | a
--> 2 | NULL

COPY u FROM '{dir}/u.csv' (HEADER false)
--> error 22018 Conversion Error: CSV Error on Line: 1

COPY u FROM '{dir}/u.csv' (HEADER true, AUTO_DETECT false)
--> count 2

COPY u(s, i) FROM '{dir}/u.csv'
--> error 22018 Conversion Error: CSV Error on Line: 2

COPY (SELECT 'x' AS s, 9 AS i) TO '{dir}/rev.csv'
--> count 1

COPY u(s, i) FROM '{dir}/rev.csv'
--> count 1

COPY u(s) FROM '{dir}/rev.csv'
--> count 1

SELECT * FROM u ORDER BY ALL
--> 1 | a
--> 1 | a
--> 2 | NULL
--> 2 | NULL
--> 9 | x
--> NULL | x,9

COPY u TO '{dir}/u.json'
--> count 6

COPY u FROM '{dir}/u.json'
--> count 6

SELECT count(*) FROM u
--> 12

COPY nope FROM '{dir}/u.csv'
--> error 42P01 Catalog Error: Table with name nope does not exist!

COPY u FROM '{dir}/none.csv'
--> error 58P01 IO Error: No files found that match the pattern "{dir}/none.csv"

COPY u FROM '{dir}/u.csv' (NOPE 3)
--> error 0A000 Not implemented Error: Unrecognized option "nope" for csv

CREATE TABLE bad(i INTEGER)

COPY (SELECT 'x' AS i UNION ALL SELECT '5') TO '{dir}/bad.csv'
--> count 2

COPY bad FROM '{dir}/bad.csv'
--> error 22018 Conversion Error: CSV Error on Line: 2

COPY bad FROM '{dir}/bad.csv' (IGNORE_ERRORS)
--> count 1

SELECT * FROM bad
--> 5

CREATE TABLE nn(i INTEGER NOT NULL, j INTEGER DEFAULT 7)

COPY nn(i) FROM '{dir}/rev.csv'
--> error 22018 Conversion Error: CSV Error on Line: 2

COPY (SELECT 1 AS i) TO '{dir}/i.csv'
--> count 1

COPY nn(i) FROM '{dir}/i.csv'
--> count 1

SELECT * FROM nn
--> 1 | 7

COPY u FROM '{dir}/u.csv' (COLUMNS {'i': 'INTEGER', 's': 'VARCHAR'})
--> error 0A000 Not implemented Error: Unrecognized option "columns" for csv

CREATE TABLE fromf AS FROM '{dir}/u.csv'

INSERT INTO u SELECT * FROM '{dir}/u.csv'
--> count 2

INSERT INTO u BY NAME SELECT s FROM '{dir}/rev.csv'
--> count 1

CREATE VIEW vf AS SELECT * FROM '{dir}/u.csv'

SELECT * FROM vf
--> 1 | a
--> 2 | NULL

COPY (SELECT 1 AS a, 2 AS b) TO '{dir}/part' (PARTITION_BY (a))
--> count 1

SELECT * FROM '{dir}/part/*/*.csv'
--> 2 | 1

SELECT * FROM read_csv('{dir}/part/**/*.csv', hive_partitioning = true)
--> 2 | 1

COPY (SELECT 'abc' AS a) TO '{dir}/b.txt' (FORMAT blob)
--> error 42601 Binder Error: "COPY (FORMAT BLOB)" only supports a single BLOB column

COPY (SELECT 1 AS a) TO '{dir}/z.csv.gz'
--> count 1

FROM '{dir}/z.csv.gz'
--> 1

COPY (SELECT 1 AS a) TO '{dir}/z2.csv' (COMPRESSION gzip)
--> count 1

SELECT * FROM read_csv('{dir}/z2.csv', compression = 'gzip')
--> 1

## What files can look like
SET TimeZone = 'UTC'

COPY (SELECT 'a,b' AS x, 'q"r' AS y, NULL AS z, '' AS e) TO '{dir}/a.csv'
--> count 1

SELECT content FROM read_text('{dir}/a.csv')
--> x,y,z,e
--> "a,b","q""r",,""
--> 

SELECT * FROM '{dir}/a.csv'
--> a,b | q"r | NULL | NULL

COPY (SELECT 'id;v' || chr(10) || '1;2,5' || chr(10) || '2;3,5' AS c) TO '{dir}/semi.csv' (HEADER false, QUOTE '')
--> count 1

SELECT * FROM '{dir}/semi.csv'
--> 1 | 2,5
--> 2 | 3,5

SELECT * FROM read_csv('{dir}/semi.csv', delim = ';', decimal_separator = ',')
--> 1 | 2.5
--> 2 | 3.5

COPY (SELECT 'name' || chr(9) || 'n' || chr(10) || 'a b' || chr(9) || '1' AS c) TO '{dir}/t.tsv' (HEADER false, QUOTE '')
--> count 1

SELECT * FROM '{dir}/t.tsv'
--> a b | 1

COPY (SELECT 'a,b' || chr(10) || '1,x' || chr(10) || 'oops,y' || chr(10) || '3,z' AS c) TO '{dir}/bad.csv' (HEADER false, QUOTE '')
--> count 1

SELECT * FROM read_csv('{dir}/bad.csv', types = {'a': 'INTEGER'}, ignore_errors = true)
--> 1 | x
--> 3 | z

SELECT count(*) FROM read_csv('{dir}/bad.csv')
--> 3

COPY (SELECT 'a,b' || chr(10) || '1,x,9' || chr(10) || '2,y' AS c) TO '{dir}/wide.csv' (HEADER false, QUOTE '')
--> count 1

SELECT * FROM read_csv('{dir}/wide.csv', null_padding = true)
--> 1 | x | 9
--> 2 | y | NULL

SELECT * FROM read_csv('{dir}/wide.csv', header = true, columns = {'a': 'INTEGER', 'b': 'VARCHAR'}, ignore_errors = true)
--> 2 | y

COPY (SELECT '# note' || chr(10) || 'a,b' || chr(10) || '1,2' AS c) TO '{dir}/note.csv' (HEADER false, QUOTE '')
--> count 1

SELECT * FROM '{dir}/note.csv'
--> 1 | 2

SELECT * FROM read_csv('{dir}/note.csv', skip = 1)
--> 1 | 2

COPY (SELECT 'd,t,b,big' || chr(10) || '2024-01-02,10:11:12,true,99999999999999999999' || chr(10) || '2024-02-03,01:02:03,false,5' AS c) TO '{dir}/ty.csv' (HEADER false, QUOTE '')
--> count 1

SELECT * FROM '{dir}/ty.csv'
--> 2024-01-02 | 10:11:12 | TRUE | 99999999999999999999
--> 2024-02-03 | 01:02:03 | FALSE | 5

DESCRIBE SELECT * FROM '{dir}/ty.csv'
--> d | DATE | YES | NULL | NULL | NULL
--> t | TIME | YES | NULL | NULL | NULL
--> b | BOOLEAN | YES | NULL | NULL | NULL
--> big | HUGEINT | YES | NULL | NULL | NULL

SELECT * FROM read_csv('{dir}/ty.csv', all_varchar = true)
--> 2024-01-02 | 10:11:12 | true | 99999999999999999999
--> 2024-02-03 | 01:02:03 | false | 5

SELECT * FROM read_csv('{dir}/ty.csv', names = ['one', 'two'])
--> 2024-01-02 | 10:11:12 | TRUE | 99999999999999999999
--> 2024-02-03 | 01:02:03 | FALSE | 5

SELECT * FROM read_csv('{dir}/ty.csv', header = false)
--> d | t | b | big
--> 2024-01-02 | 10:11:12 | true | 99999999999999999999
--> 2024-02-03 | 01:02:03 | false | 5

COPY (SELECT {'a': 1, 'b': [1, 2]} AS s, MAP {'k': 2} AS m, [NULL, 1] AS l) TO '{dir}/n.json'
--> count 1

SELECT content FROM read_text('{dir}/n.json')
--> {"s":{"a":1,"b":[1,2]},"m":{"k":2},"l":[null,1]}
--> 

SELECT s.b[2], m FROM '{dir}/n.json'
--> 2 | {k=2}

COPY (SELECT range AS i FROM range(3)) TO '{dir}/arr.json' (ARRAY true)
--> count 3

SELECT sum(i) FROM '{dir}/arr.json'
--> 3

SELECT json FROM read_json_objects('{dir}/arr.json')
--> {"i":0}
--> {"i":1}
--> {"i":2}

SELECT * FROM read_json('{dir}/arr.json', columns = {'i': 'VARCHAR', 'k': 'DATE'})
--> 0 | NULL
--> 1 | NULL
--> 2 | NULL

SELECT filename LIKE '%n.json', content FROM read_text('{dir}/n.json')
--> TRUE | {"s":{"a":1,"b":[1,2]},"m":{"k":2},"l":[null,1]}
--> 

SELECT octet_length(content), size FROM read_blob('{dir}/n.json')
--> 49 | 49

SELECT count(*) FROM glob('{dir}/*.json')
--> 2

PREPARE q AS SELECT i FROM '{dir}/arr.json' WHERE i >= $1 ORDER BY i

EXECUTE q(1)
--> 1
--> 2

SET VARIABLE file = '{dir}/arr.json'

SELECT count(*) FROM read_json(getvariable('file'))
--> 3

WITH f AS (SELECT * FROM '{dir}/arr.json') SELECT max(i) FROM f
--> 2

SELECT (SELECT count(*) FROM '{dir}/arr.json') AS n
--> 3

CREATE TABLE k(a INTEGER NOT NULL, b VARCHAR DEFAULT 'z', g INTEGER GENERATED ALWAYS AS (a + 1))

COPY k FROM '{dir}/bad.csv'
--> error 22018 Conversion Error: CSV Error on Line: 3

COPY k FROM '{dir}/bad.csv' (IGNORE_ERRORS true)
--> count 2

SELECT * FROM k
--> 1 | x | 2
--> 3 | z | 4

COPY k(a) FROM '{dir}/arr.json' (FORMAT json)
--> error 23502 Constraint Error: NOT NULL constraint failed: k.a

BEGIN

COPY k FROM '{dir}/bad.csv' (IGNORE_ERRORS true)
--> count 2

ROLLBACK

SELECT count(*) FROM k
--> 2

SET enable_external_access = false

SELECT * FROM '{dir}/a.csv'
--> error 42501 Permission Error: Cannot access file "{dir}/a.csv" - file system operations are disabled by configuration

COPY k TO '{dir}/k.csv'
--> error 42501 Permission Error: Cannot access file "{dir}/k.csv" - file system operations are disabled by configuration

SET enable_external_access = true
--> error 42501 Invalid Input Error: Cannot enable external access while database is running

