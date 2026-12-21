-- SSMS, read-only. Run only in production. Requires catalog visibility and SELECT on the business tables.
SET NOCOUNT ON;
IF DB_NAME()<>N'db52430' THROW 52110,'Select the production database first',1;
SELECT SCHEMA_NAME(t.schema_id) AS SchemaName,t.name AS TableName,c.name AS ColumnName,
    TYPE_NAME(c.user_type_id) AS SqlType,c.max_length AS MaxBytes,c.precision,c.scale,c.is_nullable,
    c.collation_name,c.is_identity,ic.seed_value,ic.increment_value,dc.name AS DefaultName,
    CASE WHEN TYPE_NAME(c.user_type_id) IN ('varchar','nvarchar','char','nchar') THEN NULL ELSE dc.definition END AS NonTextDefault
FROM sys.tables t JOIN sys.columns c ON t.object_id=c.object_id
LEFT JOIN sys.identity_columns ic ON c.object_id=ic.object_id AND c.column_id=ic.column_id
LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
ORDER BY SchemaName,TableName,c.column_id;
SELECT OBJECT_SCHEMA_NAME(i.object_id) AS SchemaName,OBJECT_NAME(i.object_id) AS TableName,i.name,i.type_desc,
    i.is_primary_key,i.is_unique_constraint,i.is_unique,i.is_disabled,i.has_filter,i.filter_definition,
    COL_NAME(i.object_id,c.column_id) AS ColumnName,c.key_ordinal,c.is_descending_key,c.is_included_column
FROM sys.indexes i JOIN sys.index_columns c ON i.object_id=c.object_id AND i.index_id=c.index_id
JOIN sys.tables t ON t.object_id=i.object_id ORDER BY TableName,i.index_id,c.index_column_id;
SELECT f.name,OBJECT_NAME(f.parent_object_id) AS Child,COL_NAME(f.parent_object_id,k.parent_column_id) AS ChildColumn,
    OBJECT_NAME(f.referenced_object_id) AS Parent,COL_NAME(f.referenced_object_id,k.referenced_column_id) AS ParentColumn,
    f.delete_referential_action_desc,f.update_referential_action_desc,f.is_disabled,f.is_not_trusted
FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON f.object_id=k.constraint_object_id;
SELECT OBJECT_NAME(parent_object_id) AS TableName,name,definition,is_disabled,is_not_trusted FROM sys.check_constraints;
SELECT OBJECT_NAME(parent_id) AS TableName,name,is_disabled,is_instead_of_trigger FROM sys.triggers WHERE parent_class=1;
SELECT SCHEMA_NAME(t.schema_id) AS SchemaName,t.name,SUM(p.rows) AS ApproximateRows FROM sys.tables t
JOIN sys.partitions p ON t.object_id=p.object_id AND p.index_id IN(0,1) GROUP BY t.schema_id,t.name;
-- Differences from the current SQL Server EF model. External permission tables are managed separately.
WITH expected(tbl,col,typ,nullable,ident) AS (SELECT * FROM (VALUES
('AdminUsers','Id','int',0,1),
('AdminUsers','FullName','nvarchar(150)',0,0),
('AdminUsers','Email','nvarchar(200)',0,0),
('AdminUsers','MobileNumber','nvarchar(20)',0,0),
('AdminUsers','PasswordHash','nvarchar(500)',0,0),
('AdminUsers','Role','nvarchar(50)',0,0),
('AdminUsers','IsActive','bit',0,0),
('AdminUsers','IsEmailVerified','bit',0,0),
('AdminUsers','OTP','nvarchar(max)',1,0),
('AdminUsers','OTPExpiry','datetime2',1,0),
('AdminUsers','PasswordResetToken','nvarchar(500)',1,0),
('AdminUsers','PasswordResetTokenExpiry','datetime2',1,0),
('AdminUsers','CreatedAt','datetime2',0,0),
('AdminUsers','LastLoginAt','datetime2',1,0),
('ApiLogs','Id','bigint',0,1),
('ApiLogs','RequestTime','datetime2(3)',0,0),
('ApiLogs','ResponseTime','datetime2(3)',0,0),
('ApiLogs','Duration','nvarchar(20)',1,0),
('ApiLogs','Method','nvarchar(10)',0,0),
('ApiLogs','Path','nvarchar(256)',0,0),
('ApiLogs','QueryString','nvarchar(4000)',1,0),
('ApiLogs','RequestBody','nvarchar(4000)',1,0),
('ApiLogs','ResponseBody','nvarchar(4000)',1,0),
('ApiLogs','StatusCode','int',0,0),
('ApiLogs','IpAddress','nvarchar(45)',1,0),
('Categories','Id','int',0,1),
('Categories','Name','nvarchar(100)',0,0),
('Categories','Description','nvarchar(500)',0,0),
('Categories','IsActive','bit',0,0),
('Categories','CreatedAt','datetime2',0,0),
('ContactMessages','Id','int',0,1),
('ContactMessages','FullName','nvarchar(max)',0,0),
('ContactMessages','Email','nvarchar(max)',0,0),
('ContactMessages','PhoneNumber','nvarchar(max)',1,0),
('ContactMessages','Message','nvarchar(max)',0,0),
('ContactMessages','SubmittedAt','datetime2',0,0),
('ContactMessages','IsRead','bit',0,0),
('Customers','Id','int',0,1),
('Customers','FullName','nvarchar(100)',0,0),
('Customers','Email','nvarchar(100)',0,0),
('Customers','PhoneNumber','nvarchar(15)',0,0),
('Customers','Address','nvarchar(255)',0,0),
('Customers','TotalSpent','decimal(18,2)',0,0),
('Customers','PasswordHash','nvarchar(max)',0,0),
('Customers','Gender','nvarchar(max)',1,0),
('Customers','DateOfBirth','datetime2',1,0),
('Customers','IsEmailVerified','bit',0,0),
('Customers','OTP','nvarchar(max)',1,0),
('Customers','OTPExpiry','datetime2',1,0),
('Customers','PasswordResetToken','nvarchar(max)',1,0),
('Customers','PasswordResetTokenExpiry','datetime2',1,0),
('Customers','CreatedAt','datetime2',0,0),
('Customers','UpdatedAt','datetime2',1,0),
('Customers','UpdatedBy','nvarchar(max)',1,0),
('EmailLogs','Id','int',0,1),
('EmailLogs','Recipient','nvarchar(max)',0,0),
('EmailLogs','Subject','nvarchar(max)',0,0),
('EmailLogs','Purpose','nvarchar(max)',0,0),
('EmailLogs','SentAt','datetime2',0,0),
('EmailLogs','IsSuccess','bit',0,0),
('Employees','Id','int',0,1),
('Employees','FullName','nvarchar(100)',0,0),
('Employees','Email','nvarchar(100)',0,0),
('Employees','PasswordHash','nvarchar(max)',0,0),
('Employees','Role','nvarchar(50)',0,0),
('Employees','CreatedAt','datetime2',0,0),
('FeedbackCategories','Id','int',0,1),
('FeedbackCategories','Name','nvarchar(100)',0,0),
('FeedbackCategories','Description','nvarchar(500)',0,0),
('FeedbackCategories','IsActive','bit',0,0),
('FeedbackCategories','CreatedAt','datetime2',0,0),
('Galleries','Id','int',0,1),
('Galleries','IsActive','bit',0,0),
('Galleries','FileName','nvarchar(max)',0,0),
('Galleries','ContentType','nvarchar(max)',0,0),
('Galleries','Data','varbinary(max)',0,0),
('Galleries','UploadedAt','datetime2',0,0),
('HomeHeroImages','Id','int',0,1),
('HomeHeroImages','SlotOrder','int',0,0),
('HomeHeroImages','Label','nvarchar(120)',0,0),
('HomeHeroImages','FileName','nvarchar(255)',0,0),
('HomeHeroImages','ContentType','nvarchar(50)',0,0),
('HomeHeroImages','Data','varbinary(max)',0,0),
('HomeHeroImages','UpdatedAt','datetime2',0,0),
('HomeHeroImages','UpdatedBy','nvarchar(120)',1,0),
('NewsletterSubscriptions','Id','int',0,1),
('NewsletterSubscriptions','Email','nvarchar(max)',0,0),
('NewsletterSubscriptions','SubscribedAt','datetime2',0,0),
('NewsletterSubscriptions','IsActive','bit',0,0),
('SiteSettings','Id','int',0,1),
('SiteSettings','StoreName','nvarchar(max)',1,0),
('SiteSettings','Tagline','nvarchar(max)',1,0),
('SiteSettings','Email','nvarchar(max)',1,0),
('SiteSettings','Phone','nvarchar(max)',1,0),
('SiteSettings','WhatsApp','nvarchar(max)',1,0),
('SiteSettings','Address','nvarchar(max)',1,0),
('SiteSettings','SwiggyUrl','nvarchar(max)',1,0),
('SiteSettings','ZomatoUrl','nvarchar(max)',1,0),
('SiteSettings','MagicPinUrl','nvarchar(max)',1,0),
('SiteSettings','BusinessHoursJson','nvarchar(max)',1,0),
('SiteSettings','AnnouncementEnabled','bit',0,0),
('SiteSettings','AnnouncementText','nvarchar(max)',1,0),
('SiteSettings','AnnouncementVisibility','nvarchar(max)',1,0),
('SiteSettings','UpdatedAt','datetime2',0,0),
('SiteSettings','UpdatedBy','nvarchar(max)',1,0),
('Ingredients','Id','int',0,1),
('Ingredients','Name','nvarchar(100)',0,0),
('Ingredients','IsAllergen','bit',0,0),
('Ingredients','IsActive','bit',0,0),
('Ingredients','CreatedAt','datetime2',0,0),
('Ingredients','CategoryId','int',0,0),
('Products','Id','int',0,1),
('Products','Name','nvarchar(100)',0,0),
('Products','Description','nvarchar(500)',0,0),
('Products','Price','decimal(18,2)',0,0),
('Products','Stock','int',0,0),
('Products','IsAvailable','bit',0,0),
('Products','CreatedAt','datetime2',0,0),
('Products','CategoryId','int',0,0),
('Products','IsBestSeller','bit',0,0),
('Products','IsRecommended','bit',0,0),
('CustomerAddresses','Id','int',0,1),
('CustomerAddresses','CustomerId','int',0,0),
('CustomerAddresses','Type','nvarchar(max)',0,0),
('CustomerAddresses','AddressText','nvarchar(max)',0,0),
('CustomerAddresses','IsDefault','bit',0,0),
('CustomerAddresses','CreatedAt','datetime2',0,0),
('Feedbacks','Id','int',0,1),
('Feedbacks','UserId','int',0,0),
('Feedbacks','CategoryId','int',0,0),
('Feedbacks','Subject','nvarchar(255)',0,0),
('Feedbacks','Comment','nvarchar(max)',0,0),
('Feedbacks','Rating','int',0,0),
('Feedbacks','IsApproved','bit',0,0),
('Feedbacks','SubmittedAt','datetime2',0,0),
('Images','Id','int',0,1),
('Images','FileName','nvarchar(255)',0,0),
('Images','ContentType','nvarchar(50)',0,0),
('Images','Data','varbinary(max)',0,0),
('Images','UploadedAt','datetime2',0,0),
('Images','Source','nvarchar(50)',0,0),
('Images','ProductId','int',1,0),
('Images','CategoryId','int',1,0),
('ProductIngredients','ProductId','int',0,0),
('ProductIngredients','IngredientId','int',0,0),
('Wishlists','Id','int',0,1),
('Wishlists','UserId','int',0,0),
('Wishlists','ProductId','int',0,0),
('Wishlists','AddedAt','datetime2',0,0)
) AS model(t,c,s,n,i)), actual AS (
SELECT t.name AS tbl,c.name AS col,c.is_nullable AS nullable,c.is_identity AS ident,
    TYPE_NAME(c.user_type_id)+CASE WHEN TYPE_NAME(c.user_type_id) IN ('nvarchar','varchar','varbinary')
    THEN '('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CONVERT(varchar(6),c.max_length/CASE WHEN TYPE_NAME(c.user_type_id)='nvarchar' THEN 2 ELSE 1 END) END+')'
    WHEN TYPE_NAME(c.user_type_id)='datetime2' AND c.scale<>7 THEN '('+CONVERT(varchar(2),c.scale)+')'
    WHEN TYPE_NAME(c.user_type_id)='decimal' THEN '('+CONVERT(varchar(3),c.precision)+','+CONVERT(varchar(3),c.scale)+')'
    ELSE '' END AS typ
FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id WHERE t.schema_id=SCHEMA_ID('dbo')
AND t.name NOT IN ('AdminPermission','PermissionDefinition','PermissionHistory','__EFMigrationsHistory'))
SELECT COALESCE(e.tbl,a.tbl) AS TableName,COALESCE(e.col,a.col) AS ColumnName,
    e.typ AS ExpectedType,a.typ AS ActualType,e.nullable AS ExpectedNullable,a.nullable AS ActualNullable,
    e.ident AS ExpectedIdentity,a.ident AS ActualIdentity
FROM expected e FULL JOIN actual a ON e.tbl=a.tbl AND e.col=a.col
WHERE e.col IS NULL OR a.col IS NULL OR e.typ<>a.typ OR e.nullable<>a.nullable OR e.ident<>a.ident;
SELECT COUNT_BIG(*) AS DuplicateWishlistGroups FROM
    (SELECT UserId,ProductId FROM dbo.Wishlists GROUP BY UserId,ProductId HAVING COUNT_BIG(*)>1) d;
SELECT COUNT_BIG(*) AS MultipleDefaultCustomers FROM
    (SELECT CustomerId FROM dbo.CustomerAddresses WHERE IsDefault=1 GROUP BY CustomerId HAVING COUNT_BIG(*)>1) d;
SELECT 'Customers' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT Email FROM dbo.Customers GROUP BY Email HAVING COUNT_BIG(*)>1) d;
SELECT 'AdminUsers' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT Email FROM dbo.AdminUsers GROUP BY Email HAVING COUNT_BIG(*)>1) d;
SELECT 'Employees' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT Email FROM dbo.Employees GROUP BY Email HAVING COUNT_BIG(*)>1) d;
SELECT 'Ingredients' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT CategoryId,Name FROM dbo.Ingredients GROUP BY CategoryId,Name HAVING COUNT_BIG(*)>1) d;
SELECT 'NewsletterSubscriptions' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT Email FROM dbo.NewsletterSubscriptions GROUP BY Email HAVING COUNT_BIG(*)>1) d;
SELECT 'HomeHeroImages' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT SlotOrder FROM dbo.HomeHeroImages GROUP BY SlotOrder HAVING COUNT_BIG(*)>1) d;
SELECT 'ProductIngredients' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT ProductId,IngredientId FROM dbo.ProductIngredients GROUP BY ProductId,IngredientId HAVING COUNT_BIG(*)>1) d;
SELECT 'AdminPermission' AS TableName,COUNT_BIG(*) AS DuplicateGroups FROM (SELECT AdminUserId,PermissionId FROM dbo.AdminPermission GROUP BY AdminUserId,PermissionId HAVING COUNT_BIG(*)>1) d;
SELECT 'AdminPermission.AdminUserId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.AdminPermission c WHERE c.AdminUserId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.AdminUsers p WHERE p.Id=c.AdminUserId);
SELECT 'AdminPermission.PermissionId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.AdminPermission c WHERE c.PermissionId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.PermissionDefinition p WHERE p.Id=c.PermissionId);
SELECT 'CustomerAddresses.CustomerId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.CustomerAddresses c WHERE c.CustomerId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Customers p WHERE p.Id=c.CustomerId);
SELECT 'Feedbacks.CategoryId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Feedbacks c WHERE c.CategoryId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.FeedbackCategories p WHERE p.Id=c.CategoryId);
SELECT 'Feedbacks.UserId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Feedbacks c WHERE c.UserId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Customers p WHERE p.Id=c.UserId);
SELECT 'Images.CategoryId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Images c WHERE c.CategoryId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Categories p WHERE p.Id=c.CategoryId);
SELECT 'Images.ProductId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Images c WHERE c.ProductId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products p WHERE p.Id=c.ProductId);
SELECT 'Ingredients.CategoryId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Ingredients c WHERE c.CategoryId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Categories p WHERE p.Id=c.CategoryId);
SELECT 'PermissionHistory.PermissionId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.PermissionHistory c WHERE c.PermissionId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.PermissionDefinition p WHERE p.Id=c.PermissionId);
SELECT 'ProductIngredients.IngredientId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.ProductIngredients c WHERE c.IngredientId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Ingredients p WHERE p.Id=c.IngredientId);
SELECT 'ProductIngredients.ProductId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.ProductIngredients c WHERE c.ProductId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products p WHERE p.Id=c.ProductId);
SELECT 'Products.CategoryId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Products c WHERE c.CategoryId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Categories p WHERE p.Id=c.CategoryId);
SELECT 'Wishlists.UserId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Wishlists c WHERE c.UserId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Customers p WHERE p.Id=c.UserId);
SELECT 'Wishlists.ProductId' AS Relationship,COUNT_BIG(*) AS Orphans FROM dbo.Wishlists c WHERE c.ProductId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Products p WHERE p.Id=c.ProductId);
SELECT COUNT_BIG(*) AS AddressesWithoutDefaultGroups FROM
 (SELECT CustomerId FROM dbo.CustomerAddresses GROUP BY CustomerId HAVING MAX(CONVERT(int,IsDefault))=0) d;
SELECT COUNT_BIG(*) AS PermissionDefinitions FROM dbo.PermissionDefinition;
-- Confirm any pre-existing protection and provenance before scheduling a change.
SELECT OBJECT_NAME(i.object_id) AS TableName, i.name, i.is_unique, i.is_disabled, i.ignore_dup_key,
       i.has_filter, i.filter_definition, CASE WHEN CONVERT(nvarchar(32),ep.value)=N'v1' THEN 1 ELSE 0 END AS Phase3V1
FROM sys.indexes i LEFT JOIN sys.extended_properties ep ON ep.class=7 AND ep.major_id=i.object_id
 AND ep.minor_id=i.index_id AND ep.name=N'DellyPhase3'
WHERE i.object_id IN (OBJECT_ID(N'dbo.CustomerAddresses'),OBJECT_ID(N'dbo.Wishlists'));
SELECT COUNT_BIG(*) AS DuplicatePermissionCodes FROM
 (SELECT Code FROM dbo.PermissionDefinition GROUP BY Code HAVING COUNT_BIG(*)>1) d;
-- Nullable in SQL, required by EF. Count violations without returning values.
SELECT COUNT_BIG(CASE WHEN [CreatedAt] IS NULL THEN 1 END) AS [FeedbackCategories_CreatedAt_Nulls],
       COUNT_BIG(CASE WHEN [Description] IS NULL THEN 1 END) AS [FeedbackCategories_Description_Nulls],
       COUNT_BIG(CASE WHEN [IsActive] IS NULL THEN 1 END) AS [FeedbackCategories_IsActive_Nulls]
FROM dbo.FeedbackCategories;
SELECT COUNT_BIG(CASE WHEN [IsApproved] IS NULL THEN 1 END) AS [Feedbacks_IsApproved_Nulls],
       COUNT_BIG(CASE WHEN [SubmittedAt] IS NULL THEN 1 END) AS [Feedbacks_SubmittedAt_Nulls]
FROM dbo.Feedbacks;
SELECT COUNT_BIG(CASE WHEN [ContentType] IS NULL THEN 1 END) AS [Galleries_ContentType_Nulls],
       COUNT_BIG(CASE WHEN [Data] IS NULL THEN 1 END) AS [Galleries_Data_Nulls],
       COUNT_BIG(CASE WHEN [FileName] IS NULL THEN 1 END) AS [Galleries_FileName_Nulls],
       COUNT_BIG(CASE WHEN [UploadedAt] IS NULL THEN 1 END) AS [Galleries_UploadedAt_Nulls]
FROM dbo.Galleries;
