# Phase 4D Encrypted Archival & Restore Procedure (Zero Additional Cost)

> **Important:** Actual log deletion in `dbo.sp_PurgeLogBatch` is **hard-disabled in Phase 4D** (`@DryRun <> 1` throws error `51003`). Do **not** execute `@DryRun = 0` during Phase 4D.

1. **Preflight & dry-run:** Run `01-Preflight-ReadOnly.sql` and `03-Validate.sql` to inspect exact candidate counts (`ApiLogs` > 30 days, `EmailLogs` > 90 days) without modifying data.
2. **Export closed IST ranges** (read-only SSMS export) to CSV/JSONL.
3. **Manifest:** Record `table`, `cutoffIst`, `minId`, `maxId`, `rowCount`, and `SHA-256` checksum of the plaintext file.
4. **Encrypt:** Compress & encrypt with **7-Zip AES-256** (`7z a -t7z -mhe=on -p`) or **GPG/age**. Store encrypted archive in restricted private storage off the web host. Never store passphrases in Git or `appsettings`.
5. **Restore test:** Decrypt into a temporary local SQL Server / LocalDB database and confirm `COUNT(*)` matches manifest `rowCount` exactly.
6. **Future deletion phase (requires separate explicit approval):** Enabling deletion requires a separately reviewed procedure update implementing database-verified archive reconciliation. `PermissionHistory` is preserved indefinitely.
