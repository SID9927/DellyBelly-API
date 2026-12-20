# Individual grants on SQL Server

The existing AdminUsers integer key identifies the recipient. PermissionDefinition has a unique case-sensitive code. AdminPermission joins those keys with a composite primary key, so grants cannot repeat. Only extras are stored. Role defaults and the allowed delegation list stay in application code. Grantor IDs and history actor/target IDs are historical values, intentionally independent of account deletion. History references the permanent catalogue and is append-only for the non-owner runtime role. Never give that principal DDL or owner rights. Preserve identity sequences and backups.

## Operational requirements
Run isolated QA from API with 'dotnet run --project DellyBelly.IntegrationTests -- --sql-qa' (LocalDB 17). It creates a unique instance and database without using application settings.

Both scripts require a dedicated owner session in the intended database, a pre-existing non-owner application user with ordinary business table access, verified backups and stopped writers. Set session context in that session with independently checked literal values. Synthetic example only:

    EXEC sys.sp_set_session_context N'DellyDatabase', N'ExampleDisposable';
    EXEC sys.sp_set_session_context N'DellyRuntimeUser', N'ExampleRuntime';
    EXEC sys.sp_set_session_context N'DellyWritersStopped', 1;

Deploy.sql enrolls the user and verifies effective rights. Start all nodes with Permissions:Enabled=true together. Permanent deletion stays role-only. Changes check actor, role and history revision transactionally. Account removal, deactivation, email or role change clears extras.

Mode changes require a coordinated restart of all instances. Permissions__Enabled=false suspends extras and their management. Startup never modifies grants. Account deletion, role or email changes and deactivation still revoke extras transactionally while suspended. Both modes require the deployed tables. Reactivation restores only remaining extras. Keep identity changes within the API.

For application rollback leave SQL intact. Stop traffic, restore a compatible UI/API pair and verify sign-in and role boundaries before reopening. Never start checkpoint 39fbe0f disabled against deployed tables because that build purges grants. Avoid older writers that bypass identity invalidation. Rollback.sql is a separate DBA archival procedure and is not part of application rollback.

For hosted deployments use private per-site ConnectionStrings__DefaultConnection, Jwt__Secret and Mailbox__Directory settings. Use Permissions__Enabled=true for normal operation. Keep the connection encrypted with certificate verification and use the environment-specific restricted account. The runtime-only synthetic LocalDB test uses --runtime-qa without either maintenance script.

For hosted Google mailbox verification set Mailbox__Directory=../Mailbox relative to the API content root or use an absolute private directory. Pre-create it alongside wwwroot and grant the API list, read, write and delete access including the keys subdirectory. Keep storage outside deployment targets on persistent private storage with exclusive file locks shared by all instances. Protect the directory and Data Protection keys with service-only ACLs and encrypted storage. Default local profile storage supports single-host operation. Outstanding in-memory codes require reissue on upgrade.

## Sample usage in isolated QA
As an authorized admin, GET /api/admin-users/42/permissions for a synthetic staff user. If the revision is 0, PUT the same URL with the complete desired extras.

    {"role":"staff","revision":0,"extras":["Gallery.View","Gallery.Create"]}

Read again before editing. To revoke creation, submit only Gallery.View with the returned revision. For reset submit the latest revision, role, empty extras and "reset":true. Inherited role defaults survive both operations. A super admin can grant PermissionHistory.View to an admin through the same API. GET /api/admin-users/42/permissions/history requires that capability. Never write grant rows manually.

    SELECT h.Id,h.ActorId,h.TargetId,p.Code,h.[Action],h.ChangedUtc
    FROM dbo.PermissionHistory h LEFT JOIN dbo.PermissionDefinition p ON p.Id=h.PermissionId
    WHERE h.TargetId=42 ORDER BY h.Id DESC;
