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
    IF DATABASE_PRINCIPAL_ID('DellyPermissionWriter') IS NOT NULL
        OR OBJECT_ID('dbo.PermissionDefinition') IS NOT NULL OR OBJECT_ID('dbo.AdminPermission') IS NOT NULL
        OR OBJECT_ID('dbo.PermissionHistory') IS NOT NULL
        OR EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID('dbo')
            AND (name LIKE '%[_]AdminPermission%' OR name LIKE '%[_]PermissionDefinition%' OR name LIKE '%[_]PermissionHistory%'))
        THROW 51004, 'Existing or partial permission deployment detected', 1;
    DECLARE @users int = OBJECT_ID('dbo.AdminUsers','U');
    IF NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id=@users AND c.name='Id'
        AND c.user_type_id=TYPE_ID('int') AND c.is_nullable=0 AND c.is_computed=0
        AND EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON i.object_id=k.object_id AND i.index_id=k.index_id
            WHERE i.object_id=@users AND i.is_primary_key=1 AND i.is_disabled=0 AND k.column_id=c.column_id
            AND k.key_ordinal=1 AND NOT EXISTS(SELECT 1 FROM sys.index_columns x WHERE x.object_id=@users
                AND x.index_id=i.index_id AND x.key_ordinal>1)))
        OR (SELECT COUNT(*) FROM sys.columns WHERE object_id=@users AND
           ((name IN ('Role','Email') AND system_type_id IN (167,231)) OR
            (name IN ('IsActive','IsEmailVerified') AND system_type_id=104))) <> 4
        THROW 51005, 'Incompatible dbo.AdminUsers identity or authentication columns', 1;
    IF (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID()) < 130
        THROW 51006, 'Database compatibility level 130 or higher required', 1;

    CREATE TABLE dbo.PermissionDefinition (
        Id smallint IDENTITY(1,1) CONSTRAINT PK_PermissionDefinition PRIMARY KEY,
        Code varchar(80) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT UQ_PermissionDefinition_Code UNIQUE,
        CreatedUtc datetime2(3) NOT NULL CONSTRAINT DF_PermissionDefinition_CreatedUtc DEFAULT SYSUTCDATETIME()
    );
    INSERT dbo.PermissionDefinition(Code) VALUES
        ('PermissionHistory.View'), ('Products.View'), ('Products.Create'), ('Products.Edit'),
        ('Categories.View'), ('Categories.Create'), ('Categories.Edit'),
        ('Ingredients.View'), ('Ingredients.Create'), ('Ingredients.Edit'),
        ('Gallery.View'), ('Gallery.Create'), ('Gallery.Publish'),
        ('FeedbackCategories.Create'), ('FeedbackCategories.Edit'), ('Feedback.View'), ('Feedback.Approve');

    CREATE TABLE dbo.AdminPermission (
        AdminUserId int NOT NULL CONSTRAINT FK_AdminPermission_AdminUsers REFERENCES dbo.AdminUsers(Id),
        PermissionId smallint NOT NULL CONSTRAINT FK_AdminPermission_Definition REFERENCES dbo.PermissionDefinition(Id),
        GrantedBy int NOT NULL,
        GrantedUtc datetime2(3) NOT NULL CONSTRAINT DF_AdminPermission_GrantedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_AdminPermission PRIMARY KEY (AdminUserId, PermissionId),
        CONSTRAINT CK_AdminPermission_Different CHECK (AdminUserId <> GrantedBy)
    );
    CREATE INDEX IX_AdminPermission_Permission ON dbo.AdminPermission(PermissionId,AdminUserId);

    -- Actor/target are historical snapshots. Actor 0 represents a system revocation.
    CREATE TABLE dbo.PermissionHistory (
        Id bigint IDENTITY(1,1) CONSTRAINT PK_PermissionHistory PRIMARY KEY,
        ActorId int NOT NULL, TargetId int NOT NULL,
        PermissionId smallint NULL CONSTRAINT FK_PermissionHistory_Definition REFERENCES dbo.PermissionDefinition(Id),
        [Action] varchar(8) NOT NULL,
        ChangedUtc datetime2(3) NOT NULL CONSTRAINT DF_PermissionHistory_ChangedUtc DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_PermissionHistory_Different CHECK (ActorId <> TargetId),
        CONSTRAINT CK_PermissionHistory_Event CHECK (
            ([Action] IN ('Grant','Revoke') AND PermissionId IS NOT NULL)
            OR ([Action]='Reset' AND PermissionId IS NULL))
    );
    CREATE INDEX IX_PermissionHistory_Target ON dbo.PermissionHistory(TargetId, Id DESC)
        INCLUDE (ActorId, PermissionId, [Action], ChangedUtc);
    CREATE INDEX IX_PermissionHistory_Actor ON dbo.PermissionHistory(ActorId, Id DESC);

    CREATE ROLE DellyPermissionWriter AUTHORIZATION dbo;
    GRANT SELECT ON dbo.PermissionDefinition TO DellyPermissionWriter;
    DENY INSERT, UPDATE, DELETE, ALTER, REFERENCES, TAKE OWNERSHIP, VIEW DEFINITION ON dbo.PermissionDefinition TO DellyPermissionWriter;
    GRANT SELECT, INSERT, DELETE ON dbo.AdminPermission TO DellyPermissionWriter;
    DENY UPDATE, ALTER, TAKE OWNERSHIP ON dbo.AdminPermission TO DellyPermissionWriter;
    GRANT SELECT, INSERT ON dbo.PermissionHistory TO DellyPermissionWriter;
    DENY UPDATE, DELETE, ALTER, TAKE OWNERSHIP ON dbo.PermissionHistory TO DellyPermissionWriter;
    SET @sql = N'ALTER ROLE DellyPermissionWriter ADD MEMBER ' + QUOTENAME(@runtime);
    EXEC sys.sp_executesql @sql;
    -- Keep archived data inaccessible even to a different runtime user after redeployment.
    SET @sql = (SELECT N'DENY SELECT, INSERT, UPDATE, DELETE, ALTER, TAKE OWNERSHIP ON SCHEMA::'
        + QUOTENAME(name) + N' TO DellyPermissionWriter;' FROM sys.schemas
        WHERE name LIKE N'DellyPermissionArchive[_]%' FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)');
    IF @sql IS NOT NULL EXEC sys.sp_executesql @sql;
    EXECUTE AS USER = @runtime;
    DECLARE @unsafe bit = 0;
    IF NOT EXISTS (SELECT 1 FROM sys.fn_my_permissions('dbo.PermissionDefinition','OBJECT') WHERE permission_name='SELECT')
        OR EXISTS (SELECT 1 FROM sys.fn_my_permissions('dbo.PermissionDefinition','OBJECT') WHERE permission_name<>'SELECT')
        OR ISNULL(HAS_PERMS_BY_NAME('dbo.PermissionHistory','OBJECT','INSERT'),0)<>1
        OR ISNULL(HAS_PERMS_BY_NAME('dbo.AdminPermission','OBJECT','DELETE'),0)<>1
        OR HAS_PERMS_BY_NAME('dbo.PermissionHistory','OBJECT','UPDATE')=1
        OR HAS_PERMS_BY_NAME('dbo.PermissionHistory','OBJECT','DELETE')=1
        OR HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL')=1
        SET @unsafe=1;
    REVERT;
    IF @unsafe=1 THROW 51007, 'Effective runtime permissions are incompatible', 1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
