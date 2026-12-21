# Phase 3 production operator checklist

Review only. No production access or execution until explicitly authorized. The API supports either index state. Release the compatible API first and verify it before considering the optional index. Keep the UI on its previous version until API checks pass.

## Configuration and release gates

Confirm a restorable backup, current approved rollback artifacts, a maintenance window and all writers. Check ASPNETCORE_ENVIRONMENT=Production, Permissions__Enabled=true, Mailbox__Directory=../Mailbox and persistent shared Data Protection keys with matching application identity. Keep JWT issuer, audience, signing material, Google client and email settings unchanged. Use ConnectionStrings__DefaultConnection with server db52430.databaseasp.net, database db52430, login db52430_siddharth, Encrypt=True, TrustServerCertificate=False and Persist Security Info=False. Keep the restricted role and existing grants. Never place secrets in SQL or Git.

Review the six ImageSharp advisories, hosted .NET servicing and outstanding QA write tests before approving release. Keep deletion cascades unchanged. Verify the production site and branch separately before any promotion. Do not run EF migrations, baseline scripts or Phase 2 installers.

## SSMS preflight after authorization

1. Connect directly to db52430 with catalog visibility and read access. Run the complete 04_Production_Preflight.sql in SSMS. Save the aggregate results securely. Stop on any error, incomplete metadata, unexpected drift, disabled or untrusted constraints, duplicate groups, orphans, null violations, missing defaults, multiple defaults or unexpected changes to the 17 permission definitions. Do not clean up data automatically.
2. Run this block before and after installation. Confirm the existing active unique unfiltered wishlist pair has exactly UserId and ProductId as keys, IGNORE_DUP_KEY off. Preserve IX_Wishlists_UserId. Stop if the pair is absent or altered. If a valid filtered unique customer index already exists, skip installation. Stop for any ambiguous equivalent, name conflict or pre-existing Phase 3 wishlist marker.

```sql
IF DB_NAME()<>N'db52430' OR @@TRANCOUNT<>0 THROW 52110,'Check session',1;
SELECT OBJECT_NAME(i.object_id) AS TableName,i.name,i.is_unique,i.is_disabled,
 i.is_hypothetical,i.ignore_dup_key,i.has_filter,i.filter_definition,
 c.key_ordinal,COL_NAME(c.object_id,c.column_id) AS ColumnName,c.is_included_column,
 CONVERT(nvarchar(32),e.value) AS Phase3Marker
FROM sys.indexes i JOIN sys.index_columns c
 ON c.object_id=i.object_id AND c.index_id=i.index_id
LEFT JOIN sys.extended_properties e ON e.class=7 AND e.major_id=i.object_id
 AND e.minor_id=i.index_id AND e.name=N'DellyPhase3'
WHERE i.object_id IN (OBJECT_ID(N'dbo.Wishlists'),OBJECT_ID(N'dbo.CustomerAddresses'))
ORDER BY TableName,i.name,c.key_ordinal;
SELECT COUNT_BIG(*) AS DuplicatePairs FROM
 (SELECT UserId,ProductId FROM dbo.Wishlists GROUP BY UserId,ProductId HAVING COUNT_BIG(*)>1) x;
SELECT COUNT_BIG(*) AS InvalidDefaultGroups FROM
 (SELECT CustomerId FROM dbo.CustomerAddresses GROUP BY CustomerId
 HAVING SUM(CONVERT(bigint,IsDefault))<>1) x;
SELECT COUNT_BIG(*) AS Addresses FROM dbo.CustomerAddresses;
SELECT COUNT_BIG(*) AS Favourites FROM dbo.Wishlists;
SELECT COUNT_BIG(*) AS ExtraGrants FROM dbo.AdminPermission;
SELECT COUNT_BIG(*) AS HistoryRows FROM dbo.PermissionHistory;
```

## Optional installation after separate DDL approval

3. Stop every writer including jobs and API instances. In a dedicated db_owner window on db52430 repeat both preflight checks while writes are paused. Record counts. Use an operator account only. Never elevate the API user.
4. In that same window execute the following block alone. Stop on error. These session flags attest to the maintenance state and do not stop writers themselves.

```sql
IF DB_NAME()<>N'db52430' OR @@TRANCOUNT<>0 OR ISNULL(IS_MEMBER('db_owner'),0)<>1
 THROW 52110,'Check target, session and owner',1;
EXEC sys.sp_set_session_context @key=N'DellyDatabase',@value=N'db52430';
EXEC sys.sp_set_session_context @key=N'DellyWritersStopped',@value=1;
```

5. Paste and execute the complete unmodified 02_Conditional_Uniqueness.sql in that same window, without an outer transaction. Expect Equivalent Wishlists protection present. Stop on any error and inspect actual state before retrying.
6. Repeat the validation block and 04 preflight. Require unchanged counts, zero conflicts, unchanged wishlist indexes and only UX_Phase3_DefaultAddress added, unique, enabled, non-hypothetical, IGNORE_DUP_KEY off, sole key CustomerId, filter IsDefault=1, DellyPhase3=v1. Close the session. Resume writers only after validation. Check HTTPS health and public catalogue and review application errors.

## Recovery

For ordinary application rollback restore the previous compatible UI then API artifacts, preserving configuration, mailbox and keys. Never run database rollback for an ordinary application issue. If the previous API cannot safely replace defaults under the index, keep address writes paused until a compatible fix or separately approved index removal. Preserve permission grants when disabled.

For separately authorized index rollback, verify ownership, definition and baseline first. 03_Rollback.sql can remove BOTH marked indexes. Stop if a marked wishlist pair exists or ownership is unclear. With all writers stopped use a new dedicated owner session, repeat steps 3 and 4, then execute 03_Rollback.sql in the same window instead of 02. Repeat both checks and compare with the saved pre-install baseline before resuming. Never drop an existing business index manually.
