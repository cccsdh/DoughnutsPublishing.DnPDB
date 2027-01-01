## JSON in a text and as a type

create table j (id int primary key, d clob check (d is json))

create table n (id int, d json)

insert into j values (1, '{"name":"Ann","age":30,"tags":["a","b"],"addr":{"city":"Rome","zip":null},"ok":true}')
--> count 1

insert into j values (2, '{"name":"Bob","items":[{"n":1,"p":2.5},{"n":2,"p":3}]}')
--> count 1

insert into j values (3, 'nothing')
--> error 23513 2290

insert into n select id, json(d) from j
--> count 2

select json_value(d, '$.name'), json_value(d, '$.age' returning number), json_value(d, '$.addr.city'), json_value(d, '$.ok'), json_value(d, '$.none') from j order by id
--> Ann | 30 | Rome | true | NULL
--> Bob | NULL | NULL | NULL | NULL

select json_value(d, '$.tags') from j where id = 1
--> NULL

select json_value(d, '$.tags' error on error) from j where id = 1
--> error 2203F 40456

select json_value(d, '$.none' default 'x' on empty), json_value(d, '$.tags[0]'), json_value(d, '$.tags[1]'), json_value(d, '$.age' returning varchar2(10)) from j where id = 1
--> x | a | b | 30

select json_query(d, '$.tags'), json_query(d, '$.addr'), json_query(d, '$.name'), json_query(d, '$.name' with wrapper), json_query(d, '$.tags[*]' with wrapper) from j where id = 1
--> ["a","b"] | {"city":"Rome","zip":null} | "Ann" | ["Ann"] | ["a","b"]

select id from j where json_exists(d, '$.addr') order by id
--> 1

select id from j where json_exists(d, '$.items[*]?(@.n == 2)')
--> 2

select id from j where json_exists(d, '$?(@.age > 20)')
--> 1

select id from j where json_exists(d, '$.name?(@ == $x)' passing 'Bob' as "x")
--> 2

select n.d.name, n.d.addr.city from n order by id
--> error 42703 904

select n.d.tags[0], n.d.age from n where id = 1
--> error 42703 904

select j.d.name from j order by id
--> error 42703 904

select t.* from j, json_table(d, '$' columns (name varchar2(10) path '$.name', age number path '$.age', city varchar2(10) path '$.addr.city')) t order by 1
--> Ann | 30 | Rome
--> Bob | NULL | NULL

select j.id, t.* from j, json_table(j.d, '$.items[*]' columns (rn for ordinality, n number path '$.n', p number path '$.p', x varchar2(5) exists path '$.p')) t order by 1, 2
--> 2 | 1 | 1 | 2.5 | true
--> 2 | 2 | 2 | 3 | true

select t.* from j, json_table(j.d, '$' columns (name path '$.name', nested path '$.items[*]' columns (n number path '$.n'))) t order by 1, 2
--> Ann | NULL
--> Bob | 1
--> Bob | 2

select t.* from j, json_table(j.d, '$' columns (name, age number)) t order by 1
--> Ann | 30
--> Bob | NULL

select json_object('c' value null absent on null), json_array(1, 'a', null, 2.5), json_array(1, null null on null), json_object('d' value json_array(1, 2)), json_object('t' value date '2024-01-02') from dual
--> {} | [1,"a",2.5] | [1,null] | {"d":[1,2]} | {"t":"2024-01-02T00:00:00"}

select json_arrayagg(id order by id desc), json_objectagg('k' || id value id) from j
--> [2,1] | {"k1":1,"k2":2}

select json_arrayagg(json_object('id' value id, 'n' value json_value(d, '$.name')) order by id) from j
--> [{"id":1,"n":"Ann"},{"id":2,"n":"Bob"}]

select json_object(*) from (select 1 a, 'x' b from dual)
--> {"A":1,"B":"x"}

select json_serialize('{"a":[1,2]}' pretty) from dual
--> {
-->   "a" :
-->   [
-->     1,
-->     2
-->   ]
--> }

select json_mergepatch('{"a":1,"b":2}', '{"b":null,"c":3}'), json_transform('{"a":1}', set '$.b' = 2), json_transform('{"a":1,"b":2}', remove '$.a') from dual
--> {"a":1,"c":3} | {"a":1,"b":2} | {"b":2}

select case when 'x' is json then 1 else 0 end, case when '{"a":1}' is json then 1 else 0 end, case when '[1]' is not json then 1 else 0 end, case when '{a:1}' is json strict then 1 else 0 end from dual
--> 0 | 1 | 0 | 0

select d from n where id = 1
--> {"name":"Ann","age":30,"tags":["a","b"],"addr":{"city":"Rome","zip":null},"ok":true}

select count(*) from n where json_value(d, '$.name') = 'Ann'
--> 1

update j set d = json_transform(d, set '$.age' = 31) where id = 1
--> count 1

select json_value(d, '$.age') from j where id = 1
--> 31

## JSON by names

create table n (id int, d json, t varchar2(100) check (t is json))

insert into n values (1, '{"name":"Ann","age":30,"tags":["a","b"],"addr":{"city":"Rome","zip":null},"ok":true}', '{"x":{"y":5},"l":[1,2]}')
--> count 1

insert into n values (2, '{"name":"Bob","items":[{"n":1,"p":2.5},{"n":2,"p":3}]}', '{"x":7}')
--> count 1

select a.d.name, a.d.addr.city, a.t.x from n a order by id
--> "Ann" | "Rome" | {"y":5}
--> "Bob" | NULL | 7

select a.d.tags[0], a.d.age, a.d.tags, a.d.addr, a.d.ok, a.t.l[1] from n a where id = 1
--> "a" | 30 | ["a","b"] | {"city":"Rome","zip":null} | true | 2

select a.d.age.number() + 1, a.d.name.string(), a.d.items.n from n a order by id
--> 31 | Ann | NULL
--> NULL | Bob | [1,2]

select a.id from n a where a.d.name = 'Ann'
--> 1

select a.id from n a where a.d.age > 5
--> 1

select a.d.nothing, a.d."name" from n a where id = 1
--> NULL | "Ann"

select json_object('a' value 1, 'b' value 'x', 'c' value null), json_object('a': 1, 'b': 'y'), json_object(key 'k' value 5), json_object('b' value true) from dual
--> {"a":1,"b":"x","c":null} | {"a":1,"b":"y"} | {"k":5} | {"b":true}

select json_value('{"a":"2024-01-02"}', '$.a' returning date), json_value('{"a":[1,2,3]}', '$.a.size()'), json_value('{"a":1.50}', '$.a'), json_value('{"a":"b"}', '$.a' returning number) from dual
--> 2024-01-02 00:00:00 | 3 | 1.5 | NULL

select json_value('{"a":"b"}', '$.b' error on error) from dual
--> error 22035 40462

select json_value('{"a":"b"}', '$.b' null on empty error on error), json_value('nope', '$.b') from dual
--> NULL | NULL

select json_query('{"a":[1,2]}', '$.a[*]'), json_query('{"a":[1,2]}', '$.a[*]' with conditional wrapper), json_query('{"a":[1,2]}', '$.a[last]'), json_query('{"a":1}', '$.b' empty object on empty) from dual
--> NULL | [1,2] | 2 | {}

select json_query('{"a":[1,2]}', '$.a' pretty) from dual
--> [
-->   1,
-->   2
--> ]

select json_query('{"a":{"b":1},"c":{"b":2}}', '$.*.b' with array wrapper), json_query('{"a":{"b":1},"c":{"b":2}}', '$..b' with wrapper) from dual
--> [1,2] | [1,2]

select json_array(select level from dual connect by level < 4) from dual
--> [1,2,3]

select json_object('x' value '{"a":1}' format json, 'y' value json_query('[1]', '$')) from dual
--> {"x":{"a":1},"y":[1]}

select json_equal('{"a":1,"b":2}', '{"b":2, "a":1}') from dual
--> TRUE

select json_scalar(5), json('{"a" : 1}'), treat('{"a":1}' as json) from dual
--> 5 | {"a":1} | {"a":1}

select json_transform('{"a":1,"l":[1]}', append '$.l' = 2, rename '$.a' = 'z'), json_transform('{"a":1}', replace '$.b' = 5, insert '$.c' = 'q') from dual
--> {"l":[1,2],"z":1} | {"a":1,"c":"q"}

select * from json_table('[1,2,3]', '$[*]' columns (v number path '$'))
--> 1
--> 2
--> 3

select * from json_table('{"a":[{"b":1,"c":[5,6]},{"b":2}]}', '$.a[*]' columns (i for ordinality, b number path '$.b', nested path '$.c[*]' columns (c number path '$')))
--> 1 | 1 | 5
--> 1 | 1 | 6
--> 2 | 2 | NULL

select * from json_table('{"a":"x"}', '$' columns (a number path '$.a' default 5 on error, b varchar2(5) path '$.b' default 'q' on empty, c varchar2(20) format json path '$.a', d number exists path '$.a'))
--> 5 | q | "x" | 1

select * from json_table('nope', '$' columns (a number path '$.a'))
--> none

select * from json_table('nope', '$' error on error columns (a number path '$.a'))
--> error 22032 40441

select t.d.name from (select d from n) t order by 1
--> "Ann"
--> "Bob"

select json_value(d, '$.addr.city'), n.id from n where json_exists(d, '$.addr?(@.city starts with "Ro")')
--> Rome | 1

select json_exists('{"a":1}', '$.a'), json_exists('{"a":[1,5]}', '$.a[*]?(@ > 3 && @ < 9)') from dual
--> TRUE | TRUE

update n a set a.d = '{"name":"Cid"}' where a.d.name = 'Bob'
--> count 1

select a.d.name from n a order by 1
--> "Ann"
--> "Cid"

insert into n (id, t) values (9, '{bad')
--> error 23513 2290

insert into n (id, d) values (9, '{bad')
--> error 22032 40441

select json_serialize(d), cast(d as varchar2(200)) from n where id = 2
--> {"name":"Cid"} | {"name":"Cid"}

select json_arrayagg(id), json_arrayagg(null), json_arrayagg(null null on null) from n
--> [1,2] | [] | [null,null]

## Details of JSON

create table n (id int, name varchar2(10), d json, t varchar2(200) check (t is json))

insert into n values (1, 'Al', '{"name" : "Ann","age":30.50,"n":null,"b":true, "When":"2024-01-02T03:04:05"}', '{"name":"Ann","n":null,"b":true,"l":[1,{"q":"z"}],"s":"12"}')
--> count 1

select a.t.name, a.t.n, a.t.b, a.t.l, a.t.l.q, a.t.s from n a
--> Ann | NULL | true | [1,{"q":"z"}] | z | 12

select a.t.name.string(), a.t.s.number(), a.t.name.number() from n a
--> Ann | 12 | NULL

select a.t.name.upper(), a.t.l.size(), a.d."When".date(), a.d.age.type() from n a
--> ANN | 2 | 2024-01-02 00:00:00 | number

select a.d.Name, a.d.NAME, a.d.n, a.d.b, a.d from n a
--> NULL | NULL | null | true | {"name":"Ann","age":30.5,"n":null,"b":true,"When":"2024-01-02T03:04:05"}

select a.id from n a where a.t.s = 12
--> 1

select d.name from n
--> error 42703 904

select n.t.name from n
--> error 42703 904

select a.name.x from n a
--> error 42703 904

select a.id from n a where a.t.name like 'A%'
--> 1

select upper(a.d.name) from n a
--> ANN

select length(a.t.name), a.t.name || '!' from n a
--> 3 | Ann!

select json_object(id, name), json_object(n.id, 'x' value name), json_object(*) from n
--> {"id":1,"name":"Al"} | {"id":1,"x":"Al"} | {"ID":1,"NAME":"Al","D":{"name":"Ann","age":30.5,"n":null,"b":true,"When":"2024-01-02T03:04:05"},"T":{"name":"Ann","n":null,"b":true,"l":[1,{"q":"z"}],"s":"12"}}

select json_object('a' value .5, 'b' value date '2024-01-02', 'c' value timestamp '2024-01-02 03:04:05.5', 'd' value hextoraw('FF'), 'e' value '', 'f' value 'a"b\c/é') from dual
--> {"a":0.5,"b":"2024-01-02T00:00:00","c":"2024-01-02T03:04:05.500000","d":"FF","e":null,"f":"a\"b\\c/é"}

select json_object('a' value timestamp '2024-01-02 03:04:05 +02:00', 'b' value interval '1' day, 'c' value cast(1.5 as binary_double)) from dual
--> {"a":"2024-01-02T03:04:05.000000+02:00","b":"P1D","c":1.5}

select json_object('a' value 1 returning clob), json_object('a' value 1 returning json), json_array(1 returning varchar2(20)), json_array() , json_object() from dual
--> {"a":1} | {"a":1} | [1] | [] | {}

select json_object('a' value null null on null), json_objectagg(key 'a' value null absent on null) from dual
--> {"a":null} | {}

select json_object('a' value 1, 'a' value 2 with unique keys) from dual
--> error 22030 40473

select case when '{a:1}' is json then 1 else 0 end, case when '{''a'':1}' is json then 1 else 0 end, case when '5' is json then 1 else 0 end, case when '{"a":1,"a":2}' is json with unique keys then 1 else 0 end, case when '[1,]' is json then 1 else 0 end, case when null is json then 1 else 0 end from dual
--> 1 | 1 | 1 | 0 | 1 | 0

select case when '{"a":1}' is json object then 1 else 0 end, case when '[1]' is json (array) then 1 else 0 end, case when '{"a":TRUE}' is json then 1 else 0 end, case when '' is not json then 1 else 0 end from dual
--> error 42804 61763

select json_value('{a:1}', '$.a'), json_value('{"a b":1}', '$."a b"'), json_value('{"a":5}', '$.a.type()'), json_value('{"a":"x"}', '$.a.upper()'), json_value('{"a":[1,2,3]}', '$.a[last-1]') from dual
--> 1 | 1 | number | X | 2

select json_query('{"a":[1,2,3,4]}', '$.a[0,2 to 3]' with wrapper), json_query('{"a":[1,2,3,4]}', '$.a[*]?(@ > 2)' with wrapper), json_value('{"a":[1,2]}', '$.a[*]' error on error) from dual
--> error 22034 40470

select json_value('{"a":[1,2]}', '$.a[*]' error on error) from dual
--> error 22034 40470

select json_value('{"a":"abcdef"}', '$.a' returning varchar2(3)), json_value('{"a":"abcdef"}', '$.a' returning varchar2(3) truncate) from dual
--> NULL | abc

select json_value('{"a":"abcdef"}', '$.a' returning varchar2(3) error on error) from dual
--> error 22001 61723

select json_value('{"a":true}', '$.a' returning boolean), json_value('{"a":true}', '$.a' returning number), json_value('{"a":"12"}', '$.a' returning number), json_value('{"a":"2024-01-02T03:04:05"}', '$.a' returning timestamp) from dual
--> TRUE | NULL | 12 | 2024-01-02 03:04:05

select json_value('{"a":1}', 'a.b') from dual
--> error 42601 40597

select json_value('{"a":1}', '$.a' default 7 on error), json_value('{"a":"q"}', '$.a' returning number default -1 on error) from dual
--> error 42804 40452

select json_exists('{"a":1}', '$.a?(@ == 1 || @ == 2)'), json_exists('{"a":"abc"}', '$?(@.a like "a%")'), json_exists('{"a":"abc"}', '$?(@.a has substring "b")'), json_exists('{"a":1}', '$?(exists(@.a))'), json_exists('{"a":1}', '$?(!exists(@.b))'), json_exists('{"a":3}', '$?(@.a in (1,3))') from dual
--> TRUE | TRUE | TRUE | TRUE | TRUE | TRUE

select json_exists('{"a":"abc"}', '$?(@.a like_regex "^ab")'), json_exists('{"a":5}', '$?(@.a > $v)' passing 4 as "v"), json_exists('{"a":5}', '$?(@.a.number() == 5)') from dual
--> TRUE | TRUE | TRUE

select json_serialize('[1,{"a":[]},{}]' pretty), json_serialize('{"a" : 1}'), json_serialize('{"a":1}' returning clob) from dual
--> [
-->   1,
-->   {
-->     "a" :
-->     [
-->     ]
-->   },
-->   {
-->   }
--> ] | {"a":1} | {"a":1}

select json_transform('{"a":1,"b":{"c":2}}', set '$.b.c' = 'x', set '$.b.d' = '[1]' format json, remove '$.zz'), json_transform('{"a":1,"b":2,"c":3}', keep '$.a', '$.c') from dual
--> {"a":1,"b":{"c":"x","d":[1]}} | {"a":1,"c":3}

select json_transform('{"a":1}', insert '$.a' = 5) from dual
--> error 22030 40763

select json_transform('{"a":[1,2]}', prepend '$.a' = 0, set '$.a[1]' = 9, set '$.n' = null), json_transform('{"a":1}', set '$.x.y' = 1) from dual
--> {"a":[0,9,2],"n":null} | {"a":1}

select json_arrayagg(id), json_arrayagg(id returning clob), json_objectagg(name value id), json_objectagg(name : id) from n
--> error 42601 2000

select json_arrayagg(id) from n where 1 = 0
--> NULL

select json_objectagg('x' value id) from n where 1 = 0
--> NULL

select json_query(d, '$'), json_query(t, '$') from n
--> {"name":"Ann","age":30.5,"n":null,"b":true,"When":"2024-01-02T03:04:05"} | {"name":"Ann","n":null,"b":true,"l":[1,{"q":"z"}],"s":"12"}

select json_array(1, 'a' format json) from dual
--> [1,a]

select json_array('a', (select 5 from dual), json_object('z' value 1), json('[3]')) from dual
--> ["a",5,{"z":1},[3]]

select json_value('{"a":1e5}', '$.a'), json_value('{"a":0.50}', '$.a'), json_query('{"a":0.50}', '$.a'), json_query('{"a" : [1, 2 ]}', '$.a') from dual
--> 100000 | 0.5 | 0.50 | [1,2]

select jt.* from json_table('{"a":{"b":1,"c":"x"},"l":[{"m":[1,2]},{"m":[3]}]}', '$' columns (a varchar2(30) format json path '$.a', b number path '$.a.b', nested '$.l[*]' columns (i for ordinality, nested path '$.m[*]' columns (m number path '$')))) jt
--> {"b":1,"c":"x"} | 1 | 1 | 1
--> {"b":1,"c":"x"} | 1 | 1 | 2
--> {"b":1,"c":"x"} | 1 | 2 | 3

select * from json_table('{"a":1,"b":[1,2]}', '$' columns (a varchar2, "b" varchar2(20), c number path '$.b[0]'))
--> 1 | NULL | 1

select * from json_table('{"l":[1,2],"k":[8,9]}', '$' columns (nested path '$.l[*]' columns (l number path '$'), nested path '$.k[*]' columns (k number path '$')))
--> 1 | NULL
--> 2 | NULL
--> NULL | 8
--> NULL | 9

select a.id, j.v from n a left join json_table(a.t, '$.l[*]' columns (v varchar2(20) path '$.q')) j on 1 = 1
--> 1 | NULL
--> 1 | z

select a.id, j.* from n a, json_table(a.t.l[*] columns (v varchar2(20) path '$.q')) j
--> 1 | NULL
--> 1 | z
