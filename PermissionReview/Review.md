# Individual grants on SQL Server

The existing AdminUsers integer key identifies the recipient. PermissionDefinition has a unique case-sensitive code. AdminPermission joins those keys with a composite primary key, so grants cannot repeat. Only extras are stored. Role defaults and the allowed delegation list stay in application code. Grantor IDs and history actor/target IDs are historical values, intentionally independent of account deletion. History references the permanent catalogue and is append-only for the non-owner runtime role. Never give that principal DDL or owner rights. Preserve identity sequences and backups.

## Operational requirements
Run isolated QA from API with 'dotnet run --project DellyBelly.IntegrationTests -- --sql-qa' (LocalDB 17). It creates a unique instance and database without using application settings.

Both scripts require a dedicated owner session in the intended database, a pre-existing non-owner application user with ordinary business table access, verified backups and stopped writers. Set session context in that session with independently checked literal values. Synthetic example only:

    EXEC sys.sp_set_session_context N'DellyDatabase', N'ExampleDisposable';
    EXEC sys.sp_set_session_context N'DellyRuntimeUser', N'ExampleRuntime';
    EXEC sys.sp_set_session_context N'DellyWritersStopped', 1;

Deploy.sql enrolls the user and verifies effective rights. Start all nodes with Permissions:Enabled=true together. Permanent deletion stays role-only. Changes check actor, role and history revision transactionally. Account removal, deactivation, email or role change clears extras.

Mode changes require stopping all instances. Starting disabled permanently revokes extras before serving requests (history actor 0). Confirm startup succeeded before enabling again. Never mix modes. For archival rollback stop all writers and run Rollback.sql before starting disabled. Record the returned DBA archive schema. Fresh deployment starts without grants.

Re-enabling after a disabled startup preserves inherited defaults and history but never restores extras. For temporary downtime stop writers and leave the mode unchanged. For recovery review the latest grants, revocations and resets in history or the DBA archive against current account identities, roles and active status. Reapprove and regrant eligible extras through CMS with a fresh revision. Never bulk replay archived rows. An older API cannot enforce extras. Roll back the UI and API together after archival and validate role-only sign-in before reopening traffic. Preserve JWT signing settings, issuer and audience for compatible unexpired sessions.

For Google mailbox verification configure Mailbox:Directory outside the web root on persistent private storage with exclusive file locks shared by all instances. Protect the directory and Data Protection keys with service-only ACLs and encrypted storage. Default local profile storage supports single-host operation. Outstanding in-memory codes require reissue on upgrade.

## Sample usage in isolated QA
As an authorized admin, GET /api/admin-users/42/permissions for a synthetic staff user. If the revision is 0, PUT the same URL with the complete desired extras.

    {"role":"staff","revision":0,"extras":["Gallery.View","Gallery.Create"]}

Read again before editing. To revoke creation, submit only Gallery.View with the returned revision. For reset submit the latest revision, role, empty extras and "reset":true. Inherited role defaults survive both operations. A super admin can grant PermissionHistory.View to an admin through the same API. GET /api/admin-users/42/permissions/history requires that capability. Never write grant rows manually.

    SELECT h.Id,h.ActorId,h.TargetId,p.Code,h.[Action],h.ChangedUtc
    FROM dbo.PermissionHistory h LEFT JOIN dbo.PermissionDefinition p ON p.Id=h.PermissionId
    WHERE h.TargetId=42 ORDER BY h.Id DESC;
