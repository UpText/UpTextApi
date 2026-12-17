-- Run in SSMS on a development instance. See docs/crud-demo.md.
-- Set REPLACE_ME in the password assignment if creating a new upservice login.
-- Reruns replace the five demo procedures but preserve existing customer rows.
USE master;
GO

IF DB_ID('UpTextApiDemo') IS NULL
BEGIN
    CREATE DATABASE UpTextApiDemo;
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = 'upservice')
BEGIN
    DECLARE @password nvarchar(128) = N'REPLACE_ME';
    IF @password = N'REPLACE_ME'
        THROW 50000, 'Choose a unique password for upservice before running the demo.', 1;

    DECLARE @createLogin nvarchar(500) =
        N'CREATE LOGIN [upservice] WITH PASSWORD = ' + QUOTENAME(@password, NCHAR(39)) + N';';
    EXEC sys.sp_executesql @createLogin;
END;
GO

USE UpTextApiDemo;
GO

IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = 'api')
BEGIN
    EXEC('CREATE SCHEMA api AUTHORIZATION dbo;');
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = 'upservice')
BEGIN
    CREATE USER upservice FOR LOGIN upservice;
END;
GO

GRANT CONNECT TO upservice;
GRANT EXECUTE ON SCHEMA::[api] TO upservice;
GO

IF OBJECT_ID(N'dbo.customers', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.customers
    (
        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Name nvarchar(100) NOT NULL,
        Email nvarchar(200) NULL,
        City nvarchar(100) NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_customers_CreatedAt DEFAULT SYSUTCDATETIME()
    );

    INSERT INTO dbo.customers (Name, Email, City)
    VALUES
        ('Ada Lovelace', 'ada@example.com', 'London'),
        ('Grace Hopper', 'grace@example.com', 'New York'),
        ('Linus Torvalds', 'linus@example.com', 'Helsinki');
END;
GO

CREATE OR ALTER PROCEDURE api.customers_get
    @Id varchar(max) = NULL,
    @first_row int = NULL,
    @last_row int = NULL,
    @sort_field nvarchar(128) = NULL,
    @sort_order nvarchar(4) = NULL,
    @filter nvarchar(max) = NULL,
    @total_rows int OUTPUT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @IdInt int = TRY_CAST(@Id AS int);
    IF @Id IS NOT NULL AND @IdInt IS NULL RETURN 400;
    DECLARE @SortField nvarchar(128) = LOWER(COALESCE(@sort_field, 'id'));
    DECLARE @SortOrder nvarchar(4) = UPPER(COALESCE(@sort_order, 'ASC'));
    DECLARE @Offset int = CASE WHEN @first_row IS NULL OR @first_row < 0 THEN 0 ELSE @first_row END;
    DECLARE @Fetch int = CASE
        WHEN @last_row IS NULL OR @last_row < @Offset THEN 2147483647
        ELSE (@last_row - @Offset) + 1
    END;

    SELECT @total_rows = COUNT(*)
    FROM dbo.customers
    WHERE (@IdInt IS NULL OR Id = @IdInt)
      AND (
            @filter IS NULL
            OR Name LIKE '%' + @filter + '%'
            OR Email LIKE '%' + @filter + '%'
            OR City LIKE '%' + @filter + '%'
          );

    SELECT
        Id,
        Name,
        Email,
        City,
        CreatedAt
    FROM dbo.customers
    WHERE (@IdInt IS NULL OR Id = @IdInt)
      AND (
            @filter IS NULL
            OR Name LIKE '%' + @filter + '%'
            OR Email LIKE '%' + @filter + '%'
            OR City LIKE '%' + @filter + '%'
          )
    ORDER BY
        CASE WHEN @SortField = 'name' AND @SortOrder = 'ASC' THEN Name END ASC,
        CASE WHEN @SortField = 'name' AND @SortOrder = 'DESC' THEN Name END DESC,
        CASE WHEN @SortField = 'email' AND @SortOrder = 'ASC' THEN Email END ASC,
        CASE WHEN @SortField = 'email' AND @SortOrder = 'DESC' THEN Email END DESC,
        CASE WHEN @SortField = 'city' AND @SortOrder = 'ASC' THEN City END ASC,
        CASE WHEN @SortField = 'city' AND @SortOrder = 'DESC' THEN City END DESC,
        CASE WHEN @SortField = 'createdat' AND @SortOrder = 'ASC' THEN CreatedAt END ASC,
        CASE WHEN @SortField = 'createdat' AND @SortOrder = 'DESC' THEN CreatedAt END DESC,
        CASE WHEN @SortField = 'id' AND @SortOrder = 'DESC' THEN Id END DESC,
        Id ASC
    OFFSET @Offset ROWS
    FETCH NEXT @Fetch ROWS ONLY;

    RETURN 200;
END;
GO

CREATE OR ALTER PROCEDURE api.customers_post
    @Name nvarchar(100),
    @Email nvarchar(200) = NULL,
    @City nvarchar(100) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    INSERT INTO dbo.customers (Name, Email, City)
    VALUES (@Name, @Email, @City);

    DECLARE @NewId int = SCOPE_IDENTITY();

    DECLARE @total_rows int;
    EXEC api.customers_get @Id = @NewId, @total_rows = @total_rows OUTPUT;
    RETURN 200;
END;
GO

CREATE OR ALTER PROCEDURE api.customers_put
    @Id varchar(max),
    @Name nvarchar(100) = NULL,
    @Email nvarchar(200) = NULL,
    @City nvarchar(100) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @IdInt int = TRY_CAST(@Id AS int);

    IF @IdInt IS NULL OR NOT EXISTS (SELECT 1 FROM dbo.customers WHERE Id = @IdInt)
    BEGIN
        RAISERROR('Unknown customer', 1, 1);
        RETURN 404;
    END;

    UPDATE dbo.customers
    SET
        Name = COALESCE(@Name, Name),
        Email = COALESCE(@Email, Email),
        City = COALESCE(@City, City)
    WHERE Id = @IdInt;

    DECLARE @total_rows int;
    EXEC api.customers_get @Id = @IdInt, @total_rows = @total_rows OUTPUT;
    RETURN 200;
END;
GO

CREATE OR ALTER PROCEDURE api.customers_delete
    @Id varchar(max)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @IdInt int = TRY_CAST(@Id AS int);

    IF @IdInt IS NULL OR NOT EXISTS (SELECT 1 FROM dbo.customers WHERE Id = @IdInt)
    BEGIN
        RAISERROR('Unknown customer', 1, 1);
        RETURN 404;
    END;

    DELETE FROM dbo.customers
    WHERE Id = @IdInt;

    RETURN 200;
END;
GO

CREATE OR ALTER PROCEDURE api.customers_openapi
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        operation,
        class,
        name,
        property,
        value
    FROM (VALUES
        ('get',    'operation', '',           'summary',     'Get one customer or a paged list of customers'),
        ('post',   'operation', '',           'summary',     'Create a customer'),
        ('put',    'operation', '',           'summary',     'Update a customer'),
        ('delete', 'operation', '',           'summary',     'Delete a customer'),
        ('*',      'parameter', 'Id',         'description', 'Customer id from the route'),
        ('get',    'parameter', 'filter',     'description', 'Searches Name, Email, and City'),
        ('get',    'parameter', 'sort',       'description', 'Example: [\"Name\",\"ASC\"]'),
        ('get',    'parameter', 'range',      'description', 'Example: [0,24] for server-side paging'),
        ('*',      'response',  '404',        'description', 'Customer not found')
    ) AS Data(operation, class, name, property, value);
END;
GO
