# Phase 3 schema comparison

SSMS QA schema only, historical Production_Schema_Clean.sql and SQL Server DDL generated from the local runtime model. No production inspection. Identity ID means seed 1 and increment 1. datetime2 without scale means datetime2(7). Keys compared by columns and action, not generated names. The runtime model includes the local ClientCascade correction. Historical snapshots and migrations remain untouched.

| Object | Actual QA | SQL Script | EF Core | Difference | Risk | Recommended correction |
|---|---|---|---|---|---|---|
| Tables | 23 | 19 | 19 business entities | SQL includes migration history, QA adds hero and three permission tables to legacy export | High bootstrap drift | Keep permission deployment separate and verify hero migration before any baseline |
| Business PKs | Id except ProductIngredients pair | Same for shared tables | Same | None | Low | Preserve |
| Permission tables | Definition smallint identity, unique Code. History bigint identity. AdminPermission composite PK | Absent | Explicit SQL outside EF | Intentional external ownership | High if recreated | Retain Deploy.sql safeguards and existing grants |
| Permission checks | Different actor and target on grants/history plus event validation | Absent | Managed outside EF | Three checks | Audit integrity | Preserve all three, retain historical actor IDs |
| Foreign keys | 14 | 11 | 11 business | QA adds three non-cascading permission FKs | Orphan risk if skipped | Verify trusted FK metadata |
| Category image | No action | No action | Snapshot cascade, current ClientCascade | Two SQL cascade paths under snapshot | SQL error 1785 | Explicit existing image removal preserved, review next snapshot separately |
| Identity | 20 identity columns | 16 | 18 | Extra objects only | Low | Never reseed |
| Triggers | None scripted | None scripted | None configured | Export settings can omit triggers | Unknown | Verify sys.triggers |
| Prices and spend | decimal(18,2) | Same | Same | No mapped coupon or discount entity | Low | Preserve precision |
| Addresses | Nonunique CustomerId | Same | Same | Multiple defaults possible | High | Review conditional filtered uniqueness after conflict checks |
| Wishlist | Unique UserId + ProductId | Same | Single-column indexes | Pair absent in snapshot | High if bootstrapped from EF alone | Preserve existing unique index, skip equivalent definitions |
| PermissionHistory.Target | TargetId ASC, Id DESC with ActorId, PermissionId, Action, ChangedUtc included | Absent | External | Covers history | Low | Preserve |
| Text collation | Not independently established by export | Not established | Permission deployment requests BIN2 Code | Script intent is not proof | Medium | Verify collation_name in assessment |
| Column AdminPermission.AdminUserId | int NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column AdminPermission.GrantedBy | int NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column AdminPermission.GrantedUtc | datetime2(3) NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column AdminPermission.PermissionId | smallint NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column ApiLogs.IpAddress | nvarchar(max) NULL | nvarchar(max) NULL | nvarchar(45) NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ApiLogs.Method | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(10) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ApiLogs.Path | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(256) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ApiLogs.RequestTime | datetime2 NOT NULL | datetime2 NOT NULL | datetime2(3) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ApiLogs.ResponseTime | datetime2 NOT NULL | datetime2 NOT NULL | datetime2(3) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ContactMessages.Email | nvarchar(255) NOT NULL | nvarchar(255) NOT NULL | nvarchar(max) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ContactMessages.FullName | nvarchar(255) NOT NULL | nvarchar(255) NOT NULL | nvarchar(max) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ContactMessages.PhoneNumber | nvarchar(50) NULL | nvarchar(50) NULL | nvarchar(max) NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column ContactMessages.SubmittedAt | datetime NOT NULL | datetime NOT NULL | datetime2 NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column CustomerAddresses.Type | nvarchar(50) NOT NULL | nvarchar(50) NOT NULL | nvarchar(max) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column Customers.PasswordResetTokenExpiry | datetime NULL | datetime NULL | datetime2 NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column Customers.UpdatedAt | datetime NULL | datetime NULL | datetime2 NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column Customers.UpdatedBy | nvarchar(255) NULL | nvarchar(255) NULL | nvarchar(max) NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column FeedbackCategories.CreatedAt | datetime NULL | datetime NULL | datetime2 NOT NULL | Nullability | High | Profile null counts before alignment |
| Column FeedbackCategories.Description | nvarchar(500) NULL | nvarchar(500) NULL | nvarchar(500) NOT NULL | Nullability | High | Profile null counts before alignment |
| Column FeedbackCategories.IsActive | bit NULL | bit NULL | bit NOT NULL | Nullability | High | Profile null counts before alignment |
| Column Feedbacks.IsApproved | bit NULL | bit NULL | bit NOT NULL | Nullability | High | Profile null counts before alignment |
| Column Feedbacks.SubmittedAt | datetime NULL | datetime NULL | datetime2 NOT NULL | Nullability | High | Profile null counts before alignment |
| Column Galleries.ContentType | nvarchar(100) NULL | nvarchar(100) NULL | nvarchar(max) NOT NULL | Nullability | High | Profile null counts before alignment |
| Column Galleries.Data | varbinary(max) NULL | varbinary(max) NULL | varbinary(max) NOT NULL | Nullability | High | Profile null counts before alignment |
| Column Galleries.FileName | nvarchar(255) NULL | nvarchar(255) NULL | nvarchar(max) NOT NULL | Nullability | High | Profile null counts before alignment |
| Column Galleries.UploadedAt | datetime2 NULL | datetime2 NULL | datetime2 NOT NULL | Nullability | High | Profile null counts before alignment |
| Column HomeHeroImages.ContentType | nvarchar(50) NOT NULL | absent | nvarchar(50) NOT NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.Data | varbinary(max) NOT NULL | absent | varbinary(max) NOT NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.FileName | nvarchar(255) NOT NULL | absent | nvarchar(255) NOT NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.Id | int NOT NULL ID | absent | int NOT NULL ID | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.Label | nvarchar(120) NOT NULL | absent | nvarchar(120) NOT NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.SlotOrder | int NOT NULL | absent | int NOT NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.UpdatedAt | datetime2 NOT NULL | absent | datetime2 NOT NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column HomeHeroImages.UpdatedBy | nvarchar(120) NULL | absent | nvarchar(120) NULL | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Column NewsletterSubscriptions.Email | nvarchar(255) NOT NULL | nvarchar(255) NOT NULL | nvarchar(max) NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column NewsletterSubscriptions.SubscribedAt | datetime NOT NULL | datetime NOT NULL | datetime2 NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column PermissionDefinition.Code | varchar(80) NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionDefinition.CreatedUtc | datetime2(3) NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionDefinition.Id | smallint NOT NULL ID | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionHistory.Action | varchar(8) NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionHistory.ActorId | int NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionHistory.ChangedUtc | datetime2(3) NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionHistory.Id | bigint NOT NULL ID | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionHistory.PermissionId | smallint NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column PermissionHistory.TargetId | int NOT NULL | absent | absent | External SQL | High | Preserve Phase 2 |
| Column SiteSettings.Address | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.AnnouncementVisibility | nvarchar(50) NOT NULL | nvarchar(50) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.BusinessHoursJson | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.Email | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.MagicPinUrl | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.Phone | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.StoreName | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.SwiggyUrl | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.Tagline | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.UpdatedBy | nvarchar(255) NULL | nvarchar(255) NULL | nvarchar(max) NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| Column SiteSettings.WhatsApp | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column SiteSettings.ZomatoUrl | nvarchar(max) NOT NULL | nvarchar(max) NOT NULL | nvarchar(max) NULL | Nullability | High | Profile null counts before alignment |
| Column Wishlists.AddedAt | datetime NOT NULL | datetime NOT NULL | datetime2 NOT NULL | Type or length | Medium | Validate ranges before mapping, avoid narrowing |
| PK AdminPermission | AdminUserId,PermissionId | absent | absent | External SQL | High | Preserve Phase 2 |
| PK HomeHeroImages | Id | absent | Id | Legacy gap | Medium | Verify 20261128095502, skip if present |
| PK PermissionDefinition | Id | absent | absent | External SQL | High | Preserve Phase 2 |
| PK PermissionHistory | Id | absent | absent | External SQL | High | Preserve Phase 2 |
| FK AdminPermission.AdminUserId | AdminUsers.Id | absent | absent | External SQL | High | Preserve Phase 2 |
| FK AdminPermission.PermissionId | PermissionDefinition.Id | absent | absent | External SQL | High | Preserve Phase 2 |
| FK PermissionHistory.PermissionId | PermissionDefinition.Id | absent | absent | External SQL | High | Preserve Phase 2 |
| Default AdminPermission.GrantedUtc | sysutcdatetime | absent | absent | External SQL | High | Preserve Phase 2 |
| Default AdminUsers.CreatedAt | absent | absent | getutcdate | Default drift | Medium | Review omitted values and UTC semantics |
| Default AdminUsers.IsActive | 1 | 1 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default AdminUsers.IsEmailVerified | 0 | 0 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default ContactMessages.IsRead | 0 | 0 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default CustomerAddresses.CreatedAt | getutcdate | getutcdate | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default CustomerAddresses.IsDefault | 0 | 0 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default CustomerAddresses.Type | home | home | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default Customers.IsEmailVerified | 0 | 0 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default Customers.PasswordHash | empty string | empty string | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default Feedbacks.Rating | 5 | 5 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default Galleries.ContentType | image/webp | image/webp | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default Images.Source | empty string | empty string | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default NewsletterSubscriptions.IsActive | 1 | 1 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default PermissionDefinition.CreatedUtc | sysutcdatetime | absent | absent | External SQL | High | Preserve Phase 2 |
| Default PermissionHistory.ChangedUtc | sysutcdatetime | absent | absent | External SQL | High | Preserve Phase 2 |
| Default SiteSettings.AnnouncementEnabled | 0 | 0 | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default SiteSettings.AnnouncementVisibility | both | both | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Default SiteSettings.UpdatedAt | getdate | getdate | absent | Default drift | Medium | Review omitted values and UTC semantics |
| Index IX_AdminPermission_Permission | AdminPermission(PermissionId,AdminUserId) | absent | absent | External SQL | High | Preserve Phase 2 |
| Index IX_Feedbacks_CategoryId | absent | absent | Feedbacks(CategoryId) | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_Feedbacks_UserId | absent | absent | Feedbacks(UserId) | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_HomeHeroImages_SlotOrder | UNIQUE HomeHeroImages(SlotOrder) | absent | UNIQUE HomeHeroImages(SlotOrder) | Legacy gap | Medium | Verify 20261128095502, skip if present |
| Index IX_Images_Source | Images(Source) | Images(Source) | absent | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_NewsletterSubscriptions_Email | UNIQUE NewsletterSubscriptions(Email) | UNIQUE NewsletterSubscriptions(Email) | absent | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_PermissionHistory_Actor | PermissionHistory(ActorId,IdDESC) | absent | absent | External SQL | High | Preserve Phase 2 |
| Index IX_PermissionHistory_Target | PermissionHistory(TargetId,IdDESC)INCLUDE(ActorId,PermissionId,Action,ChangedUtc) | absent | absent | External SQL | High | Preserve Phase 2 |
| Index IX_Products_IsAvailable | Products(IsAvailable) | Products(IsAvailable) | absent | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_Products_IsBestSeller | Products(IsBestSeller) | Products(IsBestSeller) | absent | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_Products_IsRecommended | Products(IsRecommended) | Products(IsRecommended) | absent | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_Wishlists_ProductId | absent | absent | Wishlists(ProductId) | Index drift | Medium | Check real usage and existing coverage before DDL |
| Index IX_Wishlists_User_Product | UNIQUE Wishlists(UserId,ProductId) | UNIQUE Wishlists(UserId,ProductId) | absent | Index drift | Medium | Check real usage and existing coverage before DDL |

## Manual QA reconciliation (db42454)

The manual count of 24 includes dbo.sysdiagrams. The 23 scripted tables above exclude that tooling table. All nine inspected null violation counts were zero. Preserve current nullability and deletion behaviour. There were zero duplicate wishlist groups, zero customers with multiple defaults and zero address groups without a default. These figures describe the assessment point only.

IX_Wishlists_User_Product(UserId, ProductId) is active, unique, unfiltered and has IGNORE_DUP_KEY off. Keep it and IX_Wishlists_UserId. No wishlist DDL is needed. The filtered unique CustomerAddresses(CustomerId) WHERE IsDefault=1 index is absent. Consider only that index in a separate maintenance window after application verification. No production conclusions follow from this assessment.

## Migration reconciliation

The legacy image FK correction references Categories.ImageId, while later definitions use Images.CategoryId. The saved baseline omits the HomeHeroImages migration and its unique SlotOrder index. The February performance migrations and both SQL exports contain flag and image source indexes that the snapshot does not describe. The snapshot also omits SQL-enforced wishlist pair and newsletter email uniqueness. The standalone wishlist UserId index overlaps the leading composite key but can still be narrower. Do not drop or replay any of these automatically.

Use a versioned reviewed SQL baseline per environment, checked against a fresh metadata export and the generated EF model. Validate migration history before accepting a migration as applied. Keep manually managed objects in a separate manifest. Test a clean build and an upgrade in disposable SQL Server first. Apply approved delta scripts only by SSMS and re-export after verification. Do not bootstrap from the legacy file or auto-apply snapshot differences.

## Production export vs assessed QA

The exported CREATE TABLE and subsequent object definitions match after removing SSMS header comments, whitespace and the final database-specific READ_WRITE directive. Both contain 23 scripted tables, 20 explicit secondary indexes and 14 foreign keys. No exported differences in columns, precision, nullability, defaults, checks, identities or cascade actions. Tooling tables and current data cannot be inferred. The EF differences listed above apply to both exports.

The manual QA update adds UX_Phase3_DefaultAddress on CustomerAddresses(CustomerId) filtered to IsDefault=1, marked DellyPhase3=v1. Production export lacks this index. Wishlist pair uniqueness exists in both. Preserve IX_Wishlists_UserId. Run 04_Production_Preflight.sql manually in db52430 off peak with SELECT and metadata visibility. Check all conflicts and runtime compatibility before any separate approval. The existing conditional installer should skip the wishlist pair and the rollback checks its ownership marker. No schema changes are required for application compatibility.
