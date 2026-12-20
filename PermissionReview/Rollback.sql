-- Run as database owner in a dedicated session, with writers stopped.
-- See Review.md for mandatory session context. Never run inside an existing transaction.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT <> 0 THROW 51000, 'An independent session is required', 1;
BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @runtime sysname = CONVERT(sysname, SESSION_CONTEXT(N'DellyRuntimeUser')),
            @lock int, @sql nvarchar(max);
    IF DB_ID() <= 4 OR ISNULL(CONVERT(nvarchar(128),SESSION_CONTEXT(N'DellyDatabase')),N'') <> DB_NAME()
       OR ISNULL(TRY_CONVERT(int,SESSION_CONTEXT(N'DellyWritersStopped')),0) <> 1
       OR DATABASEPROPERTYEX(DB_NAME(), 'Updateability') <> 'READ_WRITE'
       OR ISNULL(IS_MEMBER('db_owner'),0) <> 1
        THROW 51001, 'Check database, owner and maintenance configuration', 1;
    EXEC @lock = sys.sp_getapplock @Resource='DellyPermissionLifecycle', @LockMode='Exclusive',
        @LockOwner='Transaction', @LockTimeout=10000;
    IF @lock < 0 THROW 51002, 'Permission maintenance is busy', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name=@runtime AND type IN ('S','U','E') AND principal_id>4)
       OR IS_ROLEMEMBER('db_owner', @runtime) = 1 OR IS_ROLEMEMBER('db_securityadmin', @runtime) = 1
       OR IS_ROLEMEMBER('db_ddladmin', @runtime) = 1
        THROW 51003, 'A dedicated unprivileged application user is required', 1;
    IF ISNULL(IS_ROLEMEMBER('DellyPermissionWriter',@runtime),0)<>1
       OR OBJECT_ID('dbo.FK_AdminPermission_AdminUsers','F') IS NULL
       OR OBJECT_ID('dbo.PermissionHistory','U') IS NULL OR OBJECT_ID('dbo.PermissionDefinition','U') IS NULL
       OR EXISTS(SELECT 1 FROM sys.database_role_members WHERE role_principal_id=DATABASE_PRINCIPAL_ID('DellyPermissionWriter')
           AND member_principal_id<>DATABASE_PRINCIPAL_ID(@runtime))
        THROW 51010, 'Unexpected objects or role membership', 1;
    DECLARE @archive sysname = N'DellyPermissionArchive_' + REPLACE(CONVERT(nvarchar(36), NEWID()),'-','');
    DECLARE @schema nvarchar(258) = QUOTENAME(@archive);
    ALTER TABLE dbo.AdminPermission DROP CONSTRAINT FK_AdminPermission_AdminUsers;
    SET @sql = N'CREATE SCHEMA ' + @schema + N' AUTHORIZATION dbo;';
    EXEC sys.sp_executesql @sql;
    SET @sql = N'ALTER SCHEMA ' + @schema + N' TRANSFER dbo.PermissionHistory;
        ALTER SCHEMA ' + @schema + N' TRANSFER dbo.AdminPermission;
        ALTER SCHEMA ' + @schema + N' TRANSFER dbo.PermissionDefinition;
        DENY SELECT, INSERT, UPDATE, DELETE, ALTER, TAKE OWNERSHIP, VIEW DEFINITION ON SCHEMA::'
        + @schema + N' TO ' + QUOTENAME(@runtime) + N';
        ALTER ROLE DellyPermissionWriter DROP MEMBER ' + QUOTENAME(@runtime) + N';';
    EXEC sys.sp_executesql @sql;
    DROP ROLE DellyPermissionWriter;
    SELECT @archive AS ArchiveSchema;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
