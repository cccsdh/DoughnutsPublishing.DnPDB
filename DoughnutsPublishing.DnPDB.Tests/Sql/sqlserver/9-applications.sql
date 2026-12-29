## A migration script of EF Core
IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO
BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20240101000000_First'
)
BEGIN
    CREATE TABLE [Blogs] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(max) NOT NULL,
        [Rating] int NOT NULL DEFAULT 3,
        [Url] nvarchar(450) NULL,
        [Created] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Blogs] PRIMARY KEY ([Id])
    );
    DECLARE @defaultSchema AS sysname;
    SET @defaultSchema = SCHEMA_NAME();
    DECLARE @description AS sql_variant;
END;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20240101000000_First'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Blogs_Url] ON [Blogs] ([Url]) WHERE [Url] IS NOT NULL');
END;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20240101000000_First'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20240101000000_First', N'10.0.0');
END;
COMMIT;
GO

DECLARE @var0 sysname;
SELECT @var0 = [d].[name]
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Blogs]') AND [c].[name] = N'Rating');
IF @var0 IS NOT NULL EXEC(N'ALTER TABLE [Blogs] DROP CONSTRAINT [' + @var0 + '];');
ALTER TABLE [Blogs] DROP COLUMN [Rating];

EXEC sp_rename N'[Blogs].[Name]', N'Title', 'COLUMN';

INSERT INTO [Blogs] ([Title], [Url]) OUTPUT INSERTED.[Id] VALUES (N'a', NULL), (N'b', NULL)
--> 1
--> 2

SET NOCOUNT ON;
INSERT INTO [Blogs] ([Title]) VALUES (N'c');
SELECT [Id] FROM [Blogs] WHERE @@ROWCOUNT = 1 AND [Id] = scope_identity();
--> 3

SET IMPLICIT_TRANSACTIONS OFF;
SET NOCOUNT ON;
MERGE [Blogs] USING (
VALUES (N'd', N'u1', 0),
(N'e', N'u2', 1)) AS i ([Title], [Url], _Position) ON 1=0
WHEN NOT MATCHED THEN
INSERT ([Title], [Url])
VALUES (i.[Title], i.[Url])
OUTPUT INSERTED.[Id], i._Position;
--> 4 | 0
--> 5 | 1

SELECT [Id], [Title], [Url] FROM [Blogs] ORDER BY [Id]
--> 1 | a | NULL
--> 2 | b | NULL
--> 3 | c | NULL
--> 4 | d | u1
--> 5 | e | u2

IF SCHEMA_ID(N'sales') IS NULL EXEC(N'CREATE SCHEMA [sales];');

DECLARE @defaultSchema AS sysname; SET @defaultSchema = SCHEMA_NAME(); EXEC(N'ALTER SCHEMA [sales] TRANSFER [' + @defaultSchema + N'].[Blogs];'); SELECT COUNT(*) FROM sales.Blogs
--> 5

IF EXISTS (SELECT * FROM [sys].[identity_columns] WHERE [name] IN (N'Id', N'Title') AND [object_id] = OBJECT_ID(N'[sales].[Blogs]'))
    SET IDENTITY_INSERT [sales].[Blogs] ON;
INSERT INTO [sales].[Blogs] ([Id], [Title]) VALUES (77, N'seed');
IF EXISTS (SELECT * FROM [sys].[identity_columns] WHERE [name] IN (N'Id', N'Title') AND [object_id] = OBJECT_ID(N'[sales].[Blogs]'))
    SET IDENTITY_INSERT [sales].[Blogs] OFF;
SELECT MAX(Id) FROM sales.Blogs
--> 77

## Procedures as they are written
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE dbo.Orders(Id INT IDENTITY PRIMARY KEY, Customer NVARCHAR(50) NOT NULL, Total MONEY NOT NULL, Status VARCHAR(10) NOT NULL DEFAULT 'new', Changed DATETIME NULL)
GO
/****** Object:  StoredProcedure [dbo].[GetOrders] ******/
-- =============================================
CREATE PROCEDURE [dbo].[GetOrders]
	@Customer NVARCHAR(50) = NULL,
	@Page INT = 1,
	@Size INT = 2,
	@Count INT = NULL OUTPUT
WITH RECOMPILE
AS
BEGIN
	SET NOCOUNT ON;
	--
	SELECT @Count = COUNT(*) FROM dbo.Orders WHERE @Customer IS NULL OR Customer = @Customer;
	;WITH o AS (SELECT *, ROW_NUMBER() OVER (ORDER BY Id) AS n FROM dbo.Orders WHERE @Customer IS NULL OR Customer = @Customer)
	SELECT Id, Customer, Total FROM o WHERE n BETWEEN (@Page - 1) * @Size + 1 AND @Page * @Size ORDER BY Id;
END
GO

INSERT INTO Orders(Customer, Total) VALUES ('Ann', 10), ('Bob', 20.5), ('ann', 30), ('Cid', 40), ('Ann', 50)

DECLARE @c INT; EXEC dbo.GetOrders @Customer = N'ANN', @Page = 1, @Count = @c OUTPUT; SELECT @c
--> 1 | Ann | 10.0000
--> 3 | ann | 30.0000
--> 3

EXEC GetOrders @Page = 3
--> 5 | Ann | 50.0000

CREATE PROCEDURE dbo.SaveOrder @Id INT OUTPUT, @Customer NVARCHAR(50), @Total MONEY AS
BEGIN
  SET NOCOUNT, XACT_ABORT ON;
  BEGIN TRY
    BEGIN TRANSACTION
    IF @Total < 0 RAISERROR(N'Total %d is below zero for %s', 16, 1, -5, @Customer);
    UPDATE dbo.Orders SET Customer = @Customer, Total = @Total, Changed = GETDATE() WHERE Id = @Id
    IF @@ROWCOUNT = 0
    BEGIN
      INSERT dbo.Orders(Customer, Total) VALUES (@Customer, @Total)
      SELECT @Id = SCOPE_IDENTITY()
    END
    COMMIT TRANSACTION
    RETURN 0
  END TRY
  BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    DECLARE @m NVARCHAR(4000) = ERROR_MESSAGE(), @s INT = ERROR_SEVERITY(), @t INT = ERROR_STATE();
    RAISERROR(@m, @s, @t);
    RETURN 1
  END CATCH
END

DECLARE @id INT = 1, @r INT; EXEC @r = SaveOrder @id OUTPUT, N'Ann2', 11; SELECT @id, @r; SET @id = NULL; EXEC @r = SaveOrder @id OUTPUT, N'Eve', 60; SELECT @id, @r
--> 1 | 0
--> 6 | 0

DECLARE @id INT; EXEC SaveOrder @id OUTPUT, N'Eve', -1
--> error 42000

DECLARE @id INT, @r INT; BEGIN TRY EXEC @r = SaveOrder @id OUTPUT, N'Eve', -1 END TRY BEGIN CATCH SELECT ERROR_MESSAGE(), ERROR_PROCEDURE(), @r END CATCH
--> Total -5 is below zero for Eve | SaveOrder | NULL

SELECT COUNT(*), SUM(Total) FROM Orders
--> 6 | 211.5000

CREATE PROC dbo.Report @from INT, @sort SYSNAME = 'Id' AS
DECLARE @sql NVARCHAR(MAX), @total MONEY = 0, @row INT = 1, @rows INT
SELECT Id, Total, ROW_NUMBER() OVER(ORDER BY Id) AS rn INTO #r FROM Orders WHERE Id >= @from
SET @rows = @@ROWCOUNT
WHILE @row <= @rows
BEGIN
	SELECT @total = @total + Total FROM #r WHERE rn = @row
	SET @row += 1
END
SELECT @total AS Total, @rows AS N
SET @sql = N'SELECT TOP (2) Id FROM #r WHERE Id > @f ORDER BY ' + QUOTENAME(@sort) + N' DESC'
EXEC sp_executesql @sql, N'@f INT', @f = @from
DROP TABLE #r

EXEC Report 3; EXEC Report 1, 'Total'
--> 180.0000 | 4
--> 6
--> 5
--> 211.5000 | 6
--> 6
--> 5

UPDATE Orders SET Total = CASE WHEN Total > 20 THEN Total * 1.1 ELSE Total END, Status = 'x'; SELECT @@ROWCOUNT; SELECT Total FROM Orders ORDER BY Id
--> 6
--> 11.0000
--> 22.5500
--> 33.0000
--> 44.0000
--> 55.0000
--> 66.0000

DECLARE @done INT = 0; WHILE 1 = 1 BEGIN DELETE TOP (2) FROM Orders; IF @@ROWCOUNT = 0 BREAK; SET @done += 1 END; SELECT @done
--> 3
