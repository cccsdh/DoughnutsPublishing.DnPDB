## What there is
CREATE TABLE A(Id INT IDENTITY(5,2) CONSTRAINT PK_A PRIMARY KEY, S NVARCHAR(20) NOT NULL CONSTRAINT UQ_A UNIQUE, D DECIMAL(9,2) CONSTRAINT DF_A_D DEFAULT 1.5, M VARCHAR(MAX), W AS Id * 2, T DATETIME2(3), C CHAR(5) CONSTRAINT CK_A CHECK (C <> 'x'))

CREATE TABLE B(Id INT NOT NULL, A INT CONSTRAINT FK_B_A REFERENCES A(Id) ON DELETE SET NULL, X BIT DEFAULT 0, INDEX IX_B(A))

CREATE VIEW V AS SELECT Id, S FROM A

SELECT name, type, type_desc FROM sys.objects WHERE is_ms_shipped = 0 AND type <> 'D' ORDER BY name
--> A | U  | USER_TABLE
--> B | U  | USER_TABLE
--> CK_A | C  | CHECK_CONSTRAINT
--> FK_B_A | F  | FOREIGN_KEY_CONSTRAINT
--> PK_A | PK | PRIMARY_KEY_CONSTRAINT
--> UQ_A | UQ | UNIQUE_CONSTRAINT
--> V | V  | VIEW

SELECT name FROM sys.tables ORDER BY name
--> A
--> B

SELECT s.name, t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id ORDER BY t.name
--> dbo | A
--> dbo | B

SELECT c.name, c.column_id, t.name, c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.A') ORDER BY c.column_id
--> Id | 1 | int | 4 | 10 | 0 | FALSE | TRUE | FALSE
--> S | 2 | nvarchar | 40 | 0 | 0 | FALSE | FALSE | FALSE
--> D | 3 | decimal | 5 | 9 | 2 | TRUE | FALSE | FALSE
--> M | 4 | varchar | -1 | 0 | 0 | TRUE | FALSE | FALSE
--> W | 5 | int | 4 | 10 | 0 | TRUE | FALSE | TRUE
--> T | 6 | datetime2 | 7 | 23 | 3 | TRUE | FALSE | FALSE
--> C | 7 | char | 5 | 0 | 0 | TRUE | FALSE | FALSE

SELECT name, index_id, type_desc, is_unique, is_primary_key, is_unique_constraint FROM sys.indexes WHERE object_id = OBJECT_ID('A') ORDER BY index_id
--> PK_A | 1 | CLUSTERED | TRUE | TRUE | FALSE
--> UQ_A | 2 | NONCLUSTERED | TRUE | FALSE | TRUE

SELECT i.name, c.name, ic.key_ordinal FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE i.object_id IN (OBJECT_ID('A'), OBJECT_ID('B')) ORDER BY i.name
--> IX_B | A | 1
--> PK_A | Id | 1
--> UQ_A | S | 1

SELECT f.name, OBJECT_NAME(f.parent_object_id), OBJECT_NAME(f.referenced_object_id), COL_NAME(k.parent_object_id, k.parent_column_id), COL_NAME(k.referenced_object_id, k.referenced_column_id), f.delete_referential_action_desc FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id = f.object_id
--> FK_B_A | B | A | A | Id | SET_NULL

SELECT name, definition FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('A')
--> DF_A_D | ((1.5))

SELECT name, type FROM sys.key_constraints ORDER BY name
--> PK_A | PK
--> UQ_A | UQ

SELECT name, seed_value, increment_value FROM sys.identity_columns WHERE object_id = OBJECT_ID('A')
--> Id | 5 | 2

SELECT CASE WHEN OBJECT_ID('A') IS NULL THEN 0 ELSE 1 END, OBJECT_ID('Nope'), CASE WHEN OBJECT_ID(N'[dbo].[A]', N'U') IS NULL THEN 0 ELSE 1 END, OBJECT_ID('A', 'V'), OBJECT_NAME(OBJECT_ID('dbo.V')), CASE WHEN OBJECT_ID('FK_B_A', 'F') > 0 THEN 1 END
--> 1 | NULL | 1 | NULL | V | 1

SELECT COL_LENGTH('A', 'S'), COL_LENGTH('dbo.A', 'Nope'), COL_LENGTH('A', 'M'), SCHEMA_ID('dbo'), SCHEMA_NAME(1), SCHEMA_ID('x'), TYPE_NAME(56), OBJECTPROPERTY(OBJECT_ID('A'), 'IsUserTable'), COLUMNPROPERTY(OBJECT_ID('A'), 'Id', 'IsIdentity'), OBJECTPROPERTY(OBJECT_ID('A'), 'TableHasIdentity')
--> 40 | NULL | -1 | 1 | dbo | NULL | int | 1 | 1 | 1

SELECT COUNT(*) FROM sysobjects WHERE name = 'A' AND xtype = 'U'
--> 1

SELECT IDENT_CURRENT('A'), IDENT_SEED('A'), IDENT_INCR('A'), SCHEMA_NAME(), USER_NAME()
--> 5 | 5 | 2 | dbo | dbo

INSERT INTO A(S) VALUES ('a'), ('b')

SELECT IDENT_CURRENT('A'), SCOPE_IDENTITY(), @@IDENTITY
--> 7 | 7 | 7

SELECT SUM(rows) FROM sys.partitions WHERE object_id = OBJECT_ID('A') AND index_id IN (0, 1)
--> 2

SELECT COLUMN_NAME, ORDINAL_POSITION, COLUMN_DEFAULT, IS_NULLABLE, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, NUMERIC_SCALE, DATETIME_PRECISION FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'A' ORDER BY ORDINAL_POSITION
--> Id | 1 | NULL | NO | int | NULL | 10 | 0 | NULL
--> S | 2 | NULL | NO | nvarchar | 20 | NULL | NULL | NULL
--> D | 3 | ((1.5)) | YES | decimal | NULL | 9 | 2 | NULL
--> M | 4 | NULL | YES | varchar | -1 | NULL | NULL | NULL
--> W | 5 | NULL | YES | int | NULL | 10 | 0 | NULL
--> T | 6 | NULL | YES | datetime2 | NULL | NULL | NULL | 3
--> C | 7 | NULL | YES | char | 5 | NULL | NULL | NULL

SELECT TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES ORDER BY TABLE_NAME
--> A | BASE TABLE
--> B | BASE TABLE
--> V | VIEW

SELECT CONSTRAINT_NAME, CONSTRAINT_TYPE FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS ORDER BY CONSTRAINT_NAME
--> CK_A | CHECK
--> FK_B_A | FOREIGN KEY
--> PK_A | PRIMARY KEY
--> UQ_A | UNIQUE

SELECT CONSTRAINT_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE ORDER BY CONSTRAINT_NAME
--> FK_B_A | A
--> PK_A | Id
--> UQ_A | S
