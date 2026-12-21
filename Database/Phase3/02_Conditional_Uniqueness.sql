-- Manual review only. Set both session keys independently in the intended SSMS database.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF @@TRANCOUNT<>0 THROW 52100,'Use a dedicated session',1;
IF DB_NAME() NOT IN ('db42454','db52430')
    OR ISNULL(CONVERT(nvarchar(4000),SESSION_CONTEXT(N'DellyDatabase')),N'')<>DB_NAME()
    OR ISNULL(TRY_CONVERT(int,SESSION_CONTEXT(N'DellyWritersStopped')),0)<>1
    THROW 52101,'Check target and maintenance confirmation',1;
BEGIN TRY
    BEGIN TRAN;
    DECLARE @lock int;
    EXEC @lock=sys.sp_getapplock @Resource='DellyPhase3',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
    IF @lock<0 THROW 52102,'Maintenance lock unavailable',1;
    IF ISNULL(IS_MEMBER('db_owner'),0)<>1 THROW 52103,'Owner session required',1;
SELECT COUNT_BIG(*) AS DuplicateWishlistGroups FROM
    (SELECT UserId,ProductId FROM dbo.Wishlists GROUP BY UserId,ProductId HAVING COUNT_BIG(*)>1) d;
SELECT COUNT_BIG(*) AS MultipleDefaultCustomers FROM
    (SELECT CustomerId FROM dbo.CustomerAddresses WHERE IsDefault=1 GROUP BY CustomerId HAVING COUNT_BIG(*)>1) d;
    IF EXISTS(SELECT 1 FROM dbo.Wishlists GROUP BY UserId,ProductId HAVING COUNT_BIG(*)>1)
        OR EXISTS(SELECT 1 FROM dbo.CustomerAddresses WHERE IsDefault=1 GROUP BY CustomerId HAVING COUNT_BIG(*)>1)
        THROW 52104,'Conflicts require separate review',1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i
        WHERE i.object_id=OBJECT_ID(N'dbo.Wishlists') AND i.is_unique=1 AND i.is_disabled=0
        AND i.is_hypothetical=0 AND i.ignore_dup_key=0
        AND (SELECT COUNT(*) FROM sys.index_columns c WHERE c.object_id=i.object_id AND c.index_id=i.index_id AND c.key_ordinal>0)=2
        AND EXISTS(SELECT 1 FROM sys.index_columns c WHERE c.object_id=i.object_id AND c.index_id=i.index_id
            AND c.key_ordinal>0 AND COL_NAME(c.object_id,c.column_id)='UserId')
        AND EXISTS(SELECT 1 FROM sys.index_columns c WHERE c.object_id=i.object_id AND c.index_id=i.index_id
            AND c.key_ordinal>0 AND COL_NAME(c.object_id,c.column_id)='ProductId')
        AND i.has_filter=0)
    BEGIN
        IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.Wishlists') AND name='UX_Phase3_WishlistPair')
            THROW 52105,'Reserved index name in use',1;
        CREATE UNIQUE NONCLUSTERED INDEX UX_Phase3_WishlistPair ON dbo.Wishlists(UserId,ProductId);
        EXEC sys.sp_addextendedproperty @name=N'DellyPhase3',@value=N'v1',
            @level0type=N'SCHEMA',@level0name=N'dbo',@level1type=N'TABLE',@level1name=N'Wishlists',
            @level2type=N'INDEX',@level2name=N'UX_Phase3_WishlistPair';
    END
    ELSE PRINT 'Equivalent Wishlists protection present';
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i
        WHERE i.object_id=OBJECT_ID(N'dbo.CustomerAddresses') AND i.is_unique=1 AND i.is_disabled=0
        AND i.is_hypothetical=0 AND i.ignore_dup_key=0
        AND (SELECT COUNT(*) FROM sys.index_columns c WHERE c.object_id=i.object_id AND c.index_id=i.index_id AND c.key_ordinal>0)=1
        AND EXISTS(SELECT 1 FROM sys.index_columns c WHERE c.object_id=i.object_id AND c.index_id=i.index_id
            AND c.key_ordinal>0 AND COL_NAME(c.object_id,c.column_id)='CustomerId')
        AND i.has_filter=1 AND LOWER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
            i.filter_definition,'[',''),']',''),'(',''),')',''),' ',''),CHAR(9),'')) IN ('isdefault=1','1=isdefault','isdefault=convertbit,1'))
    BEGIN
        IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.CustomerAddresses') AND name='UX_Phase3_DefaultAddress')
            THROW 52105,'Reserved index name in use',1;
        CREATE UNIQUE NONCLUSTERED INDEX UX_Phase3_DefaultAddress ON dbo.CustomerAddresses(CustomerId) WHERE IsDefault=1;
        EXEC sys.sp_addextendedproperty @name=N'DellyPhase3',@value=N'v1',
            @level0type=N'SCHEMA',@level0name=N'dbo',@level1type=N'TABLE',@level1name=N'CustomerAddresses',
            @level2type=N'INDEX',@level2name=N'UX_Phase3_DefaultAddress';
    END
    ELSE PRINT 'Equivalent CustomerAddresses protection present';
    COMMIT;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK;
    THROW;
END CATCH;
