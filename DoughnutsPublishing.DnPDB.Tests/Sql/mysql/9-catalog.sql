## Showing
CREATE TABLE customers (id INT UNSIGNED NOT NULL AUTO_INCREMENT, email VARCHAR(100) NOT NULL, name VARCHAR(50) COLLATE utf8mb4_bin DEFAULT NULL, kind ENUM('new','old') NOT NULL DEFAULT 'new', flags SET('a','b') DEFAULT NULL, active TINYINT(1) NOT NULL DEFAULT '1', created TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP, changed DATETIME(3) DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3), seen TIMESTAMP NULL, PRIMARY KEY (id), UNIQUE KEY uq_email (email), KEY ix_name (name(10))) ENGINE=InnoDB COMMENT='People who buy'

CREATE TABLE orders (id BIGINT NOT NULL AUTO_INCREMENT, customer_id INT UNSIGNED NOT NULL, total DECIMAL(10,2) NOT NULL DEFAULT 0, note TEXT, data JSON, picture BLOB, bits BIT(4) DEFAULT b'101', y YEAR, t TIME, d DATE COMMENT 'the ''day''', big BIGINT UNSIGNED, f DOUBLE, g FLOAT DEFAULT -1.5, code CHAR(36) DEFAULT (uuid()), PRIMARY KEY (id), KEY ix_c (customer_id, d DESC), UNIQUE KEY two (y, t), CONSTRAINT fk_c FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE CASCADE ON UPDATE SET NULL) AUTO_INCREMENT=100
--> error HY000 1830

CREATE TABLE orders (id BIGINT NOT NULL AUTO_INCREMENT, customer_id INT UNSIGNED NOT NULL, total DECIMAL(10,2) NOT NULL DEFAULT 0, note TEXT, data JSON, picture BLOB, bits BIT(4) DEFAULT b'101', y YEAR, t TIME, d DATE COMMENT 'the ''day''', big BIGINT UNSIGNED, f DOUBLE, g FLOAT DEFAULT -1.5, code CHAR(36) DEFAULT (uuid()), PRIMARY KEY (id), KEY ix_c (customer_id, d DESC), UNIQUE KEY two (y, t), CONSTRAINT fk_c FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE CASCADE) AUTO_INCREMENT=100

CREATE TABLE plain (a INT, b VARCHAR(5) DEFAULT '', c INT DEFAULT 5, d DATETIME(2) DEFAULT '2024-01-02 03:04:05', KEY (a), CHECK (c > 0))

CREATE VIEW v AS SELECT a, b FROM plain

SHOW TABLES
--> customers
--> orders
--> plain
--> v

SHOW TABLES LIKE '%s'
--> customers
--> orders

SHOW FULL TABLES WHERE Table_type = 'VIEW'
--> v | VIEW

SHOW COLUMNS FROM customers
--> id | int unsigned | NO | PRI | NULL | auto_increment
--> email | varchar(100) | NO | UNI | NULL | 
--> name | varchar(50) | YES | MUL | NULL | 
--> kind | enum('new','old') | NO |  | new | 
--> flags | set('a','b') | YES |  | NULL | 
--> active | tinyint(1) | NO |  | 1 | 
--> created | timestamp | NO |  | CURRENT_TIMESTAMP | DEFAULT_GENERATED
--> changed | datetime(3) | YES |  | CURRENT_TIMESTAMP(3) | DEFAULT_GENERATED on update CURRENT_TIMESTAMP(3)
--> seen | timestamp | YES |  | NULL | 

SHOW FULL COLUMNS FROM customers WHERE Field = 'name'
--> name | varchar(50) | utf8mb4_bin | YES | MUL | NULL |  | select,insert,update,references | 

DESCRIBE orders
--> id | bigint | NO | PRI | NULL | auto_increment
--> customer_id | int unsigned | NO | MUL | NULL | 
--> total | decimal(10,2) | NO |  | 0.00 | 
--> note | text | YES |  | NULL | 
--> data | json | YES |  | NULL | 
--> picture | blob | YES |  | NULL | 
--> bits | bit(4) | YES |  | b'101' | 
--> y | year | YES | MUL | NULL | 
--> t | time | YES |  | NULL | 
--> d | date | YES |  | NULL | 
--> big | bigint unsigned | YES |  | NULL | 
--> f | double | YES |  | NULL | 
--> g | float | YES |  | -1.5 | 
--> code | char(36) | YES |  | uuid() | DEFAULT_GENERATED

DESC plain b
--> b | varchar(5) | YES |  |  | 

SHOW COLUMNS FROM v
--> a | int | YES |  | NULL | 
--> b | varchar(5) | YES |  |  | 

SHOW CREATE TABLE customers
--> customers | CREATE TABLE `customers` (
-->   `id` int unsigned NOT NULL AUTO_INCREMENT,
-->   `email` varchar(100) NOT NULL,
-->   `name` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL,
-->   `kind` enum('new','old') NOT NULL DEFAULT 'new',
-->   `flags` set('a','b') DEFAULT NULL,
-->   `active` tinyint(1) NOT NULL DEFAULT '1',
-->   `created` timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP,
-->   `changed` datetime(3) DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3),
-->   `seen` timestamp NULL DEFAULT NULL,
-->   PRIMARY KEY (`id`),
-->   UNIQUE KEY `uq_email` (`email`),
-->   KEY `ix_name` (`name`(10))
--> ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='People who buy'

SHOW CREATE TABLE orders
--> orders | CREATE TABLE `orders` (
-->   `id` bigint NOT NULL AUTO_INCREMENT,
-->   `customer_id` int unsigned NOT NULL,
-->   `total` decimal(10,2) NOT NULL DEFAULT '0.00',
-->   `note` text,
-->   `data` json DEFAULT NULL,
-->   `picture` blob,
-->   `bits` bit(4) DEFAULT b'101',
-->   `y` year DEFAULT NULL,
-->   `t` time DEFAULT NULL,
-->   `d` date DEFAULT NULL COMMENT 'the ''day''',
-->   `big` bigint unsigned DEFAULT NULL,
-->   `f` double DEFAULT NULL,
-->   `g` float DEFAULT '-1.5',
-->   `code` char(36) DEFAULT (uuid()),
-->   PRIMARY KEY (`id`),
-->   UNIQUE KEY `two` (`y`,`t`),
-->   KEY `ix_c` (`customer_id`,`d` DESC),
-->   CONSTRAINT `fk_c` FOREIGN KEY (`customer_id`) REFERENCES `customers` (`id`) ON DELETE CASCADE
--> ) ENGINE=InnoDB AUTO_INCREMENT=100 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci

SHOW CREATE TABLE nope
--> error 42S02 1146

SHOW CREATE VIEW plain
--> error HY000 1347

SHOW TABLES FROM nope
--> error 42000 1049

SHOW COLUMNS FROM nope
--> error 42S02 1146

SHOW VARIABLES LIKE 'sql_mod%'
--> sql_mode | ONLY_FULL_GROUP_BY,STRICT_TRANS_TABLES,NO_ZERO_IN_DATE,NO_ZERO_DATE,ERROR_FOR_DIVISION_BY_ZERO,NO_ENGINE_SUBSTITUTION

SHOW VARIABLES WHERE Variable_name IN ('autocommit', 'lower_case_nope', 'foreign_key_checks')
--> autocommit | ON
--> foreign_key_checks | ON

SELECT COLUMN_NAME, ORDINAL_POSITION, COLUMN_DEFAULT, IS_NULLABLE, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, NUMERIC_SCALE, DATETIME_PRECISION, COLLATION_NAME, COLUMN_TYPE, COLUMN_KEY, EXTRA, COLUMN_COMMENT FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME IN ('customers', 'orders') ORDER BY TABLE_NAME, ORDINAL_POSITION
--> id | 1 | NULL | NO | int | NULL | 10 | 0 | NULL | NULL | int unsigned | PRI | auto_increment | 
--> email | 2 | NULL | NO | varchar | 100 | NULL | NULL | NULL | utf8mb4_0900_ai_ci | varchar(100) | UNI |  | 
--> name | 3 | NULL | YES | varchar | 50 | NULL | NULL | NULL | utf8mb4_bin | varchar(50) | MUL |  | 
--> kind | 4 | new | NO | enum | 3 | NULL | NULL | NULL | utf8mb4_0900_ai_ci | enum('new','old') |  |  | 
--> flags | 5 | NULL | YES | set | 3 | NULL | NULL | NULL | utf8mb4_0900_ai_ci | set('a','b') |  |  | 
--> active | 6 | 1 | NO | tinyint | NULL | 3 | 0 | NULL | NULL | tinyint(1) |  |  | 
--> created | 7 | CURRENT_TIMESTAMP | NO | timestamp | NULL | NULL | NULL | 0 | NULL | timestamp |  | DEFAULT_GENERATED | 
--> changed | 8 | CURRENT_TIMESTAMP(3) | YES | datetime | NULL | NULL | NULL | 3 | NULL | datetime(3) |  | DEFAULT_GENERATED on update CURRENT_TIMESTAMP(3) | 
--> seen | 9 | NULL | YES | timestamp | NULL | NULL | NULL | 0 | NULL | timestamp |  |  | 
--> id | 1 | NULL | NO | bigint | NULL | 19 | 0 | NULL | NULL | bigint | PRI | auto_increment | 
--> customer_id | 2 | NULL | NO | int | NULL | 10 | 0 | NULL | NULL | int unsigned | MUL |  | 
--> total | 3 | 0.00 | NO | decimal | NULL | 10 | 2 | NULL | NULL | decimal(10,2) |  |  | 
--> note | 4 | NULL | YES | text | 65535 | NULL | NULL | NULL | utf8mb4_0900_ai_ci | text |  |  | 
--> data | 5 | NULL | YES | json | NULL | NULL | NULL | NULL | NULL | json |  |  | 
--> picture | 6 | NULL | YES | blob | 65535 | NULL | NULL | NULL | NULL | blob |  |  | 
--> bits | 7 | b'101' | YES | bit | NULL | 4 | NULL | NULL | NULL | bit(4) |  |  | 
--> y | 8 | NULL | YES | year | NULL | NULL | NULL | NULL | NULL | year | MUL |  | 
--> t | 9 | NULL | YES | time | NULL | NULL | NULL | 0 | NULL | time |  |  | 
--> d | 10 | NULL | YES | date | NULL | NULL | NULL | NULL | NULL | date |  |  | the 'day'
--> big | 11 | NULL | YES | bigint | NULL | 20 | 0 | NULL | NULL | bigint unsigned |  |  | 
--> f | 12 | NULL | YES | double | NULL | 22 | NULL | NULL | NULL | double |  |  | 
--> g | 13 | -1.5 | YES | float | NULL | 12 | NULL | NULL | NULL | float |  |  | 
--> code | 14 | uuid() | YES | char | 36 | NULL | NULL | NULL | utf8mb4_0900_ai_ci | char(36) |  | DEFAULT_GENERATED | 

SELECT table_name AS n, table_type, engine, table_collation, table_comment FROM information_schema.tables WHERE table_schema = DATABASE() ORDER BY n
--> customers | BASE TABLE | InnoDB | utf8mb4_0900_ai_ci | People who buy
--> orders | BASE TABLE | InnoDB | utf8mb4_0900_ai_ci | 
--> plain | BASE TABLE | InnoDB | utf8mb4_0900_ai_ci | 
--> v | VIEW | NULL | NULL | VIEW

SELECT TABLE_NAME, INDEX_NAME, NON_UNIQUE, SEQ_IN_INDEX, COLUMN_NAME, COLLATION, SUB_PART, NULLABLE FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX
--> customers | ix_name | 1 | 1 | name | A | 10 | YES
--> customers | PRIMARY | 0 | 1 | id | A | NULL | 
--> customers | uq_email | 0 | 1 | email | A | NULL | 
--> orders | ix_c | 1 | 1 | customer_id | A | NULL | 
--> orders | ix_c | 1 | 2 | d | D | NULL | YES
--> orders | PRIMARY | 0 | 1 | id | A | NULL | 
--> orders | two | 0 | 1 | y | A | NULL | YES
--> orders | two | 0 | 2 | t | A | NULL | YES
--> plain | a | 1 | 1 | a | A | NULL | YES

SELECT CONSTRAINT_NAME, TABLE_NAME, COLUMN_NAME, ORDINAL_POSITION, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME, CONSTRAINT_NAME, ORDINAL_POSITION
--> PRIMARY | customers | id | 1 | NULL | NULL
--> uq_email | customers | email | 1 | NULL | NULL
--> fk_c | orders | customer_id | 1 | customers | id
--> PRIMARY | orders | id | 1 | NULL | NULL
--> two | orders | y | 1 | NULL | NULL
--> two | orders | t | 2 | NULL | NULL

SELECT CONSTRAINT_NAME, TABLE_NAME, CONSTRAINT_TYPE, ENFORCED FROM information_schema.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME, CONSTRAINT_NAME
--> PRIMARY | customers | PRIMARY KEY | YES
--> uq_email | customers | UNIQUE | YES
--> fk_c | orders | FOREIGN KEY | YES
--> PRIMARY | orders | PRIMARY KEY | YES
--> two | orders | UNIQUE | YES
--> plain_chk_1 | plain | CHECK | YES

SELECT CONSTRAINT_NAME, UNIQUE_CONSTRAINT_NAME, MATCH_OPTION, UPDATE_RULE, DELETE_RULE, TABLE_NAME, REFERENCED_TABLE_NAME FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE()
--> fk_c | PRIMARY | NONE | NO ACTION | CASCADE | orders | customers

SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'nope'
--> 0

SELECT nope FROM information_schema.TABLES
--> error 42S22 1054

## Databases
DROP DATABASE IF EXISTS dnp_other

CREATE DATABASE dnp_other CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci

CREATE DATABASE dnp_other
--> error HY000 1007

CREATE DATABASE IF NOT EXISTS dnp_other

CREATE TABLE dnp_other.t (id INT PRIMARY KEY, a INT)

CREATE TABLE mine (id INT PRIMARY KEY)

INSERT INTO dnp_other.t VALUES (1, 2)

SELECT dnp_other.t.a, t.id FROM dnp_other.t
--> 2 | 1

SELECT * FROM t
--> error 42S02 1146

SHOW TABLES FROM dnp_other
--> t

SHOW DATABASES LIKE 'dnp_oth%'
--> dnp_other

SHOW CREATE DATABASE dnp_other
--> dnp_other | CREATE DATABASE `dnp_other` /*!40100 DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci */ /*!80016 DEFAULT ENCRYPTION='N' */

USE dnp_other

SELECT DATABASE()
--> dnp_other

SELECT * FROM t
--> 1 | 2

SELECT * FROM mine
--> error 42S02 1146

DROP DATABASE dnp_other

DROP DATABASE dnp_other
--> error HY000 1008

DROP DATABASE IF EXISTS dnp_other

USE nope
--> error 42000 1049

## Statements without an effect
CREATE TABLE t (id INT PRIMARY KEY)

START TRANSACTION

INSERT INTO t VALUES (1)

LOCK TABLES t WRITE

ROLLBACK

UNLOCK TABLES

SELECT * FROM t
--> 1

FLUSH TABLES

/*!40000 ALTER TABLE t DISABLE KEYS */

/*!99999 SELECT 1 */ SELECT 2
--> 2

/*!40101 SET @old = @@sql_mode, sql_mode = 'NO_AUTO_VALUE_ON_ZERO' */

SELECT @@sql_mode
--> NO_AUTO_VALUE_ON_ZERO

SET sql_mode = @old

SELECT @@sql_mode = @old
--> 1

SET @@SESSION.SQL_LOG_BIN = 0

SET GLOBAL max_connections = 151
