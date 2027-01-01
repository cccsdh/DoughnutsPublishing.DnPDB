## Questions
SELECT * FROM customers ORDER BY id
--> 1 | a@x.org | Änn O'Neil | old | a,b | TRUE | 2024-01-02 03:04:05 | 2024-01-02 03:04:05.678
--> 2 | b@x.org | NULL | new | NULL | FALSE | 2024-01-02 03:04:05 | NULL

SELECT * FROM orders ORDER BY id
--> 100 | 1 | 10.50 | line1
--> line2 \ "q" | {"a": [1, "ü"]} | X'00FF27' | 5 | 2024 | -10:11:12 | 2024-02-29 | 12.50 | 18446744073709551615 | 15000000000
--> 101 | 1 | 3.00 | NULL | NULL | NULL | 5 | NULL | NULL | NULL | 3.57 | NULL | NULL

SELECT * FROM totals ORDER BY id
--> 1 | a@x.org | 13.50
--> 2 | b@x.org | NULL

SELECT * FROM log
--> none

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
-->   PRIMARY KEY (`id`),
-->   UNIQUE KEY `uq_email` (`email`),
-->   KEY `ix_name` (`name`(10))
--> ) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='People who buy'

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
-->   `gross` decimal(12,2) GENERATED ALWAYS AS ((`total` * 1.19)) STORED,
-->   `big` bigint unsigned DEFAULT NULL,
-->   `f` double DEFAULT NULL,
-->   PRIMARY KEY (`id`),
-->   KEY `ix_c` (`customer_id`,`d` DESC),
-->   CONSTRAINT `fk_c` FOREIGN KEY (`customer_id`) REFERENCES `customers` (`id`) ON DELETE CASCADE,
-->   CONSTRAINT `ck` CHECK ((`total` >= 0))
--> ) ENGINE=InnoDB AUTO_INCREMENT=102 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci

SHOW INDEX FROM nope
--> error 42S02 1146

SHOW FULL TABLES
--> customers | BASE TABLE
--> log | BASE TABLE
--> orders | BASE TABLE
--> totals | VIEW

DESCRIBE log
--> id | int | NO | PRI | NULL | auto_increment
--> what | varchar(100) | YES |  | NULL | 

SELECT @@foreign_key_checks, @@unique_checks, @@sql_mode
--> 1 | 1 | ONLY_FULL_GROUP_BY,STRICT_TRANS_TABLES,NO_ZERO_IN_DATE,NO_ZERO_DATE,ERROR_FOR_DIVISION_BY_ZERO,NO_ENGINE_SUBSTITUTION

SELECT trigger_name, action_timing, event_manipulation, event_object_table FROM information_schema.triggers WHERE trigger_schema = DATABASE() ORDER BY 1
--> orders_ai | AFTER | INSERT | orders
--> orders_bu | BEFORE | UPDATE | orders

SELECT routine_name, routine_type, dtd_identifier, is_deterministic FROM information_schema.routines WHERE routine_schema = DATABASE() ORDER BY 1
--> add_order | PROCEDURE | NULL | NO
--> with_tax | FUNCTION | decimal(12,2) | YES

SELECT with_tax(100), with_tax(NULL)
--> 119.00 | NULL

CALL add_order(1, 9.99, @id)

SELECT @id
--> 102

SELECT total, gross, note FROM orders WHERE id = @id
--> 9.99 | 11.89 | NULL

UPDATE orders SET total = 20 WHERE id = @id
--> count 1

SELECT total, gross, note FROM orders WHERE id = @id
--> 20.00 | 23.80 | *

SELECT id, what FROM log ORDER BY id
--> 1 | order 102

CALL add_order(77, 1, @id)
--> error 45000 1644

SELECT with_tax(total) FROM orders WHERE id = @id
--> 23.80

INSERT INTO orders (customer_id, total, d) VALUES (9, 1, '2024-01-01')
--> error 23000 1452

INSERT INTO orders (customer_id, total) VALUES (1, -1)
--> error HY000 3819

INSERT INTO customers (email) VALUES ('A@X.ORG')
--> error 23000 1062
