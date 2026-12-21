# Phase 3 review package

No scripts run on startup. QA_Actual_Schema.sql is an ignored SSMS reference only. Do not execute it. Production_Schema_Clean.sql is historical and cannot establish production state.

1. Select db42454 in SSMS and run **01_QA_Assessment.sql** alone. Requires metadata visibility and table SELECT. Counts and catalog results only. Missing-index DMV evidence is optional. The schema-only export contains no proof about row quality or live query rates. Aggregation scans can block writers, so run off peak.
2. Review Comparison.md. Install the API before the UI. Verify writer compatibility and test default replacement before considering any unique index. Stop if actual conflicts exist. Identify rows privately with the data owner and approve any cleanup separately.
3. **02_Conditional_Uniqueness.sql** is a separate manual proposal. Obtain approval, verify a backup, stop writers and use a dedicated db_owner session. Verify table definitions against the environment, including SQL Server filtered index SET options for every writer. Use the following two session statements only after independently confirming the database and maintenance state.

        EXEC sys.sp_set_session_context N'DellyDatabase', N'db42454';
        EXEC sys.sp_set_session_context N'DellyWritersStopped', 1;

   Production needs its own export and separate review. The proposal accepts db52430 only with its matching explicit session value. Index creation scans and sorts tables and may take schema modification locks. The transaction creates neither index if either table conflicts. Existing active unique key sets are detected independently of name, order or included columns. Unrecognized custom filter expressions require separate DBA inspection. No existing index is removed.
4. Re-run the assessment on QA and verify active unique indexes, zero duplicate counts and application writes. The address index ensures at most one default, not a required default. The QA wishlist index should be skipped.
5. **03_Rollback.sql** uses the same session safeguards. It removes only matching marked proposal indexes, preserving all records and unrelated indexes. Check its messages for skipped objects. Roll back the new address index before reverting to older writers. Revert UI before API. Do not use the Phase 2 archive script.

Local regression entry points from API: dotnet run --project DellyBelly.IntegrationTests -c Release -- --phase3, --runtime-qa and --sql-qa (one switch per run). LocalDB 17 fixtures create separate instances. The Phase 3 runner generates a disposable EF schema, installs the external permission model locally and substitutes only its unique synthetic database name in the QA guards. No migration or exported schema is used.

Known boundaries: Profile Address and CustomerAddresses coexist. Do not merge them without a canonical-address decision. The catalogue previously relied on unspecified database order. Menu mode orders ties by Id, preserves unavailable cards and keeps the legacy available-only endpoint default. Verify multilingual and whitespace searches against target collation. For wishlists exceeding 96 entries the previous complete list fallback preserves recommendations. Email and OTP files are outside SQL transactions. Delivery failures require resend, not replay of account creation. Authentication, identity checks, audit retention and authorization policies are unchanged.
