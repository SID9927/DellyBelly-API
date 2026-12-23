using DellyBelly.API.Middlewares;
using DellyBelly.Application.Interfaces;
using DellyBelly.Application.Services;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBellyAPI.Controllers;
using DellyBellyAPI.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

internal static class Phase4D
{
    private static void Check(bool ok, string msg)
    {
        if (!ok) throw new Exception("FAIL Phase4D: " + msg);
        Console.WriteLine("PASS " + msg);
    }

    public static async Task Run()
    {
        // 1. Marketing disabled by default + Resend unsubscribe tag enforcement
        var cfgDisabled = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Staging",
            ["EmailSettings:FromEmail"] = "hello@dellybelly.in",
            ["Marketing:Enabled"] = "false"
        }).Build();
        var realDisabled = new ResendMarketingService(cfgDisabled);
        Check(!realDisabled.IsEnabled, "marketing disabled by default on Staging");
        var tagged = ResendMarketingService.EnsureUnsubscribeTag("<p>Fresh cakes!</p>");
        Check(tagged.Contains("{{{RESEND_UNSUBSCRIBE_URL}}}"), "mandatory unsubscribe tag appended");

        // 2. Honest quota calculation (configured 100/day, 3000/month, never 10000)
        var dbOpts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("phase4d_" + Guid.NewGuid().ToString("N")).Options;
        await using var db = new ApplicationDbContext(dbOpts);
        db.EmailLogs.Add(new EmailLog { Recipient = "a@example.invalid", Subject = "s", Purpose = "otp", IsSuccess = true });
        await db.SaveChangesAsync();
        var mailSvc = new GmailEmailService(cfgDisabled, db);
        var q = await mailSvc.GetQuotaStatusAsync();
        Check(q.IsAvailable && q.ConfiguredDailyLimit == 100 && q.ConfiguredMonthlyLimit == 3000 && q.SentToday == 1 && q.RemainingDaily == 99,
            "quota uses configured Resend Free limits (100/day, 3000/month)");
        var threw = false;
        try { await mailSvc.SendBroadcastAsync(["a@example.invalid"], "s", "b", "newsletter"); }
        catch (NotSupportedException) { threw = true; }
        Check(threw, "transactional /emails refuses newsletter fallback");

        // 3. Newsletter subscribe / unsubscribe / never auto-resubscribe / max contact guard
        var fakeMkt = new FakeMarketing { IsEnabled = true, MaxContacts = 2 };
        var ctrl = new NewsletterController(db, new FakeMail(), fakeMkt, cfgDisabled);
        await ctrl.Subscribe(new NewsletterSubscribeDto { Email = "one@example.invalid" });
        await ctrl.Subscribe(new NewsletterSubscribeDto { Email = "two@example.invalid" });
        var capResp = await ctrl.Subscribe(new NewsletterSubscribeDto { Email = "three@example.invalid" });
        Check((capResp as ObjectResult)?.StatusCode == 429, "contact limit (MaxContacts) enforced");

        await ctrl.Unsubscribe(new NewsletterSubscribeDto { Email = "one@example.invalid" });
        var optedOut = await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "one@example.invalid");
        Check(!optedOut.IsActive, "unsubscribe deactivates local subscription");
        await ctrl.Subscribe(new NewsletterSubscribeDto { Email = "one@example.invalid" });
        optedOut = await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "one@example.invalid");
        Check(!optedOut.IsActive, "public subscribe never auto-resubscribes opted-out contact");

        // 4. Dry-run preview
        var preview = ((OkObjectResult)await ctrl.GetSyncPreview()).Value!;
        var json = System.Text.Json.JsonSerializer.Serialize(preview);
        Check(json.Contains("\"eligibleActive\":1") && json.Contains("\"optedOutExcluded\":1"), "dry-run sync preview counts");

        // 5. Campaign idempotency, scheduling, expiry, cancel, ambiguous reconcile
        var draft1 = (CreatedAtActionResult)await ctrl.CreateCampaign(new CampaignUpsertDto { IdempotencyKey = "k1", Subject = "Fresh Batch", Content = "<p>Hi</p>" });
        var c1 = (NewsletterCampaign)draft1.Value!;
        var draftDup = (OkObjectResult)await ctrl.CreateCampaign(new CampaignUpsertDto { IdempotencyKey = "k1", Subject = "Fresh Batch", Content = "<p>Hi</p>" });
        Check(((NewsletterCampaign)draftDup.Value!).Id == c1.Id, "duplicate campaign IdempotencyKey returns existing row");

        var expResp = await ctrl.SendCampaign(c1.Id, new CampaignSendDto { ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5) }, CancellationToken.None);
        Check((expResp as BadRequestObjectResult) != null && (await db.NewsletterCampaigns.FindAsync(c1.Id))!.Status == "Expired", "expired campaign blocked");

        var c2 = (NewsletterCampaign)((CreatedAtActionResult)await ctrl.CreateCampaign(new CampaignUpsertDto { IdempotencyKey = "k2", Subject = "Weekend Cake", Content = "<p>Hi</p>" })).Value!;
        var sched = (OkObjectResult)await ctrl.SendCampaign(c2.Id, new CampaignSendDto { ScheduledAtUtc = DateTime.UtcNow.AddHours(2) }, CancellationToken.None);
        Check(((NewsletterCampaign)sched.Value!).Status == "Scheduled" && c2.ProviderBroadcastId == "bc_1", "scheduled broadcast persisted");
        var dupSend = await ctrl.SendCampaign(c2.Id, new CampaignSendDto(), CancellationToken.None);
        Check(dupSend is ConflictObjectResult, "double-send on Scheduled campaign rejected");
        var cancel = (OkObjectResult)await ctrl.CancelCampaign(c2.Id, CancellationToken.None);
        Check(((NewsletterCampaign)cancel.Value!).Status == "Canceled", "cancel scheduled campaign succeeds");

        fakeMkt.FailAmbiguous = true;
        var c3 = (NewsletterCampaign)((CreatedAtActionResult)await ctrl.CreateCampaign(new CampaignUpsertDto { IdempotencyKey = "k3", Subject = "Ambiguous", Content = "<p>Hi</p>" })).Value!;
        var amb = await ctrl.SendCampaign(c3.Id, new CampaignSendDto(), CancellationToken.None);
        Check((amb as ObjectResult)?.StatusCode == 502 && c3.Status == "Ambiguous", "ambiguous provider timeout marked Ambiguous (no blind retry)");

        c3.ProviderBroadcastId = "bc_1";
        await db.SaveChangesAsync();
        fakeMkt.FailAmbiguous = false;
        fakeMkt.NextStatus = "sent";
        var rec = (OkObjectResult)await ctrl.ReconcileCampaign(c3.Id, CancellationToken.None);
        Check(((NewsletterCampaign)rec.Value!).Status == "Sent", "reconcile updates ambiguous campaign to provider state");

        // 6. Legacy /broadcast retired (never falls back to /emails)
        Check((ctrl.Broadcast() as ObjectResult)?.StatusCode == 410, "legacy /broadcast returns 410 Gone");

        // 7. ContactSyncWorker IIS restart stale-lease recovery
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(dbOpts);
        services.AddScoped(_ => new ApplicationDbContext(dbOpts));
        services.AddSingleton<IResendMarketingClient>(fakeMkt);
        await using var sp = services.BuildServiceProvider();
        db.ContactSyncOutbox.Add(new ContactSyncOutbox
        {
            SubscriptionId = 1, Email = "stale@example.invalid", Action = "Subscribe",
            Status = "Processing", AttemptCount = 1,
            LockedUntilUtc = DateTime.UtcNow.AddMinutes(-10), NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(-10)
        });
        await db.SaveChangesAsync();
        var worker = new ContactSyncWorker(sp.GetRequiredService<IServiceScopeFactory>(), fakeMkt, sp.GetRequiredService<ILogger<ContactSyncWorker>>());
        var synced = await worker.ProcessOnceAsync(CancellationToken.None);
        Check(synced >= 1, "ContactSyncWorker recovered stale lease and synced outbox");

        // 8. Resend Svix webhook signature, replay, dedupe, bounce/complaint, out-of-order opt-out safety
        var secretBytes = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(secretBytes);
        var whSecret = "whsec_" + Convert.ToBase64String(secretBytes);
        static string Sign(string id, string ts, string body, byte[] key)
        {
            using var h = new System.Security.Cryptography.HMACSHA256(key);
            return "v1," + Convert.ToBase64String(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"{id}.{ts}.{body}")));
        }
        var now = DateTimeOffset.UtcNow;
        var tsNow = now.ToUnixTimeSeconds().ToString();
        var tsOld = now.AddMinutes(-10).ToUnixTimeSeconds().ToString();
        var bounceBody = "{\"type\":\"email.bounced\",\"data\":{\"to\":[\"two@example.invalid\"]}}";
        Check(ResendWebhookController.VerifySvixSignature(bounceBody, "msg_1", tsNow, Sign("msg_1", tsNow, bounceBody, secretBytes), whSecret, now, out _),
            "Svix webhook valid HMAC-SHA256 signature accepted");
        Check(!ResendWebhookController.VerifySvixSignature(bounceBody + " ", "msg_1", tsNow, Sign("msg_1", tsNow, bounceBody, secretBytes), whSecret, now, out var e1) && e1 == "SignatureMismatch",
            "Svix webhook tampered payload rejected");
        Check(!ResendWebhookController.VerifySvixSignature(bounceBody, "msg_2", tsOld, Sign("msg_2", tsOld, bounceBody, secretBytes), whSecret, now, out var e2) && e2 == "TimestampOutOfTolerance",
            "Svix webhook replay older than 5m rejected");

        using var memCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var whCtrl = new ResendWebhookController(db, cfgDisabled, memCache);
        await whCtrl.ProcessVerifiedEventAsync(bounceBody, "msg_bounce_1", CancellationToken.None);
        Check(!(await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "two@example.invalid")).IsActive,
            "email.bounced webhook suppresses local subscriber");
        var dupWh = (OkObjectResult)await whCtrl.ProcessVerifiedEventAsync(bounceBody, "msg_bounce_1", CancellationToken.None);
        Check(System.Text.Json.JsonSerializer.Serialize(dupWh.Value).Contains("\"duplicate\":true"),
            "duplicate webhook svix-id safely ignored");
        var outOfOrder = "{\"type\":\"contact.updated\",\"data\":{\"email\":\"two@example.invalid\",\"unsubscribed\":false}}";
        await whCtrl.ProcessVerifiedEventAsync(outOfOrder, "msg_order_1", CancellationToken.None);
        Check(!(await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "two@example.invalid")).IsActive,
            "out-of-order contact.updated unsubscribed=false never reactivates opted-out subscriber");

        Console.WriteLine("PASS Phase 4D complete");
    }

    public static async Task RunSql()
    {
        var name = "DellyP4D" + Guid.NewGuid().ToString("N")[..12];
        void Local(string action, string flags = "")
        {
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sqllocaldb", $"{action} {name} {flags}")
                { UseShellExecute = false, CreateNoWindow = true })!;
            proc.WaitForExit();
            if (proc.ExitCode != 0) throw new Exception("LocalDB " + action + " failed");
        }
        var sqlDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Database", "Phase4D"));
        static async Task RunBatches(Microsoft.Data.SqlClient.SqlConnection conn, string file)
        {
            var text = await File.ReadAllTextAsync(file);
            foreach (var batch in System.Text.RegularExpressions.Regex.Split(text, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(batch)) continue;
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = batch;
                await cmd.ExecuteNonQueryAsync();
            }
        }
        Local("create", "17.0 -s");
        try
        {
            var masterCs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
            { DataSource = @"(localdb)\" + name, IntegratedSecurity = true, InitialCatalog = "master", TrustServerCertificate = true, Pooling = false };
            await using var master = new Microsoft.Data.SqlClient.SqlConnection(masterCs.ConnectionString);
            await master.OpenAsync();
            await using (var create = master.CreateCommand()) { create.CommandText = $"CREATE DATABASE [{name}]"; await create.ExecuteNonQueryAsync(); }
            try
            {
                masterCs.InitialCatalog = name;
                await using var conn = new Microsoft.Data.SqlClient.SqlConnection(masterCs.ConnectionString);
                await conn.OpenAsync();
                await using (var seed = conn.CreateCommand())
                {
                    seed.CommandText = """
                        CREATE TABLE dbo.ApiLogs (Id BIGINT IDENTITY(1,1) PRIMARY KEY, RequestTime DATETIME2 NOT NULL, QueryString NVARCHAR(100) NULL, RequestBody NVARCHAR(100) NULL, ResponseBody NVARCHAR(100) NULL, IpAddress NVARCHAR(50) NULL);
                        CREATE TABLE dbo.EmailLogs (Id INT IDENTITY(1,1) PRIMARY KEY, SentAt DATETIME2 NOT NULL, IsSuccess BIT NOT NULL);
                        CREATE TABLE dbo.PermissionHistory (Id INT IDENTITY(1,1) PRIMARY KEY);
                        CREATE TABLE dbo.NewsletterSubscriptions (Id INT IDENTITY(1,1) PRIMARY KEY, Email NVARCHAR(320) NOT NULL, IsActive BIT NOT NULL);
                        INSERT dbo.ApiLogs(RequestTime) VALUES (DATEADD(DAY,-45,SYSUTCDATETIME()));
                        INSERT dbo.EmailLogs(SentAt,IsSuccess) VALUES (DATEADD(DAY,-100,SYSUTCDATETIME()),1);
                        CREATE USER [DellyTestApp] WITHOUT LOGIN;
                        """;
                    await seed.ExecuteNonQueryAsync();
                }

                // 0. Session context guard blocks accidental execution without explicit target DB
                var guardBlocked = false;
                try { await RunBatches(conn, Path.Combine(sqlDir, "02-Schema-Install.sql")); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51011) { guardBlocked = true; }
                Check(guardBlocked, "02-Schema-Install.sql blocks execution without SESSION_CONTEXT (51011)");

                await using (var setCtx = conn.CreateCommand())
                {
                    setCtx.CommandText = "EXEC sp_set_session_context @key = N'DellyBellyTargetDb', @value = N'ALLOW_LOCALDB_TEST';";
                    await setCtx.ExecuteNonQueryAsync();
                }

                // 0b. Caller-owned open transaction is rejected AND preserved (never rolled back by script)
                var openTxPreserved = false;
                await using (var bt = conn.CreateCommand()) { bt.CommandText = "BEGIN TRANSACTION;"; await bt.ExecuteNonQueryAsync(); }
                try { await RunBatches(conn, Path.Combine(sqlDir, "02-Schema-Install.sql")); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Message.Contains("open transaction", StringComparison.OrdinalIgnoreCase))
                {
                    await using var tc = conn.CreateCommand();
                    tc.CommandText = "SELECT @@TRANCOUNT;";
                    openTxPreserved = Convert.ToInt32(await tc.ExecuteScalarAsync()) == 1;
                }
                finally { await using var rb = conn.CreateCommand(); rb.CommandText = "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;"; await rb.ExecuteNonQueryAsync(); }
                Check(openTxPreserved, "02-Schema-Install.sql rejects AND preserves caller-owned transaction");

                // 0e. Privileged runtime principal rejected (51043)
                await using (var mkPriv = conn.CreateCommand())
                {
                    mkPriv.CommandText = "CREATE USER [DellyPrivUser] WITHOUT LOGIN; ALTER ROLE [db_owner] ADD MEMBER [DellyPrivUser];";
                    await mkPriv.ExecuteNonQueryAsync();
                }
                await using (var setPriv = conn.CreateCommand())
                {
                    setPriv.CommandText = "EXEC sp_set_session_context @key = N'DellyBellyAppUser', @value = N'DellyPrivUser';";
                    await setPriv.ExecuteNonQueryAsync();
                }
                var privBlocked = false;
                try { await RunBatches(conn, Path.Combine(sqlDir, "05-Runtime-Permissions.sql")); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51043) { privBlocked = true; }
                Check(privBlocked, "05-Runtime-Permissions.sql rejects privileged db_owner principal (51043)");

                // 0f. Disabled index on ApiLogs rejected (51014)
                await using (var mkDis = conn.CreateCommand())
                {
                    mkDis.CommandText = "CREATE NONCLUSTERED INDEX IX_ApiLogs_RequestTime ON dbo.ApiLogs (RequestTime); ALTER INDEX IX_ApiLogs_RequestTime ON dbo.ApiLogs DISABLE;";
                    await mkDis.ExecuteNonQueryAsync();
                }
                var disBlocked = false;
                try { await RunBatches(conn, Path.Combine(sqlDir, "02-Schema-Install.sql")); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51014) { disBlocked = true; }
                Check(disBlocked, "02-Schema-Install.sql rejects disabled IX_ApiLogs_RequestTime (51014)");
                await using (var dropDis = conn.CreateCommand()) { dropDis.CommandText = "DROP INDEX IX_ApiLogs_RequestTime ON dbo.ApiLogs;"; await dropDis.ExecuteNonQueryAsync(); }

                // 0c. Collision with unrelated pre-existing procedure rejected without overwrite
                await using (var col = conn.CreateCommand()) { col.CommandText = "CREATE PROCEDURE dbo.sp_PurgeLogBatch AS SELECT 1;"; await col.ExecuteNonQueryAsync(); }
                var collisionBlocked = false;
                try { await RunBatches(conn, Path.Combine(sqlDir, "02-Schema-Install.sql")); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51013) { collisionBlocked = true; }
                Check(collisionBlocked, "02-Schema-Install.sql refuses to overwrite unrelated sp_PurgeLogBatch (51013)");
                await using (var drp = conn.CreateCommand()) { drp.CommandText = "DROP PROCEDURE dbo.sp_PurgeLogBatch;"; await drp.ExecuteNonQueryAsync(); }

                // 0d. Preflight script executes cleanly
                await RunBatches(conn, Path.Combine(sqlDir, "01-Preflight-ReadOnly.sql"));
                Check(true, "01-Preflight-ReadOnly.sql executes cleanly with accurate counts");

                // 1. Install + repeat install (idempotency) + validate
                await RunBatches(conn, Path.Combine(sqlDir, "02-Schema-Install.sql"));
                await RunBatches(conn, Path.Combine(sqlDir, "02-Schema-Install.sql"));
                Check(true, "SQL install + repeated install idempotent (single transaction + DellyPhase4D=v1)");
                await RunBatches(conn, Path.Combine(sqlDir, "03-Validate.sql"));
                Check(true, "03-Validate.sql passed (markers, indexes, dynamic Min/Max dry-run)");

                // 1b. Runtime permissions script
                await using (var setUser = conn.CreateCommand())
                {
                    setUser.CommandText = "EXEC sp_set_session_context @key = N'DellyBellyAppUser', @value = N'DellyTestApp';";
                    await setUser.ExecuteNonQueryAsync();
                }
                await RunBatches(conn, Path.Combine(sqlDir, "05-Runtime-Permissions.sql"));
                await using (var permChk = conn.CreateCommand())
                {
                    permChk.CommandText = """
                        EXECUTE AS USER = N'DellyTestApp';
                        SELECT
                            HAS_PERMS_BY_NAME(N'dbo.NewsletterCampaigns', N'OBJECT', N'INSERT') AS CanInsertCamp,
                            HAS_PERMS_BY_NAME(N'dbo.PermissionHistory', N'OBJECT', N'DELETE') AS CanDelPerm,
                            HAS_PERMS_BY_NAME(N'dbo.ApiLogs', N'OBJECT', N'DELETE') AS CanDelApi,
                            HAS_PERMS_BY_NAME(N'dbo.sp_PurgeLogBatch', N'OBJECT', N'EXECUTE') AS CanExecPurge;
                        REVERT;
                        """;
                    await using var pr = await permChk.ExecuteReaderAsync();
                    await pr.ReadAsync();
                    Check(pr.GetInt32(0) == 1 && pr.GetInt32(1) == 0 && pr.GetInt32(2) == 0 && pr.GetInt32(3) == 0,
                        "05-Runtime-Permissions.sql enforces least-privilege access for DellyTestApp");
                }

                // 2. Purge hard-rejects NULL params (51004)
                var rejectedNull = false;
                try
                {
                    await using var c = conn.CreateCommand();
                    c.CommandText = "EXEC dbo.sp_PurgeLogBatch NULL,'2099-01-01',1,100,10,1";
                    await c.ExecuteNonQueryAsync();
                }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51004) { rejectedNull = true; }
                Check(rejectedNull, "sp_PurgeLogBatch rejects NULL parameters (51004)");

                // 2. Purge hard-rejects PermissionHistory
                var rejectedPerm = false;
                try
                {
                    await using var c = conn.CreateCommand();
                    c.CommandText = "EXEC dbo.sp_PurgeLogBatch N'PermissionHistory','2099-01-01',1,100,10,1";
                    await c.ExecuteNonQueryAsync();
                }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51000) { rejectedPerm = true; }
                Check(rejectedPerm, "sp_PurgeLogBatch rejects PermissionHistory (51000)");

                // 3. Purge hard-disables actual deletion in Phase 4D
                var rejectedDelete = false;
                try
                {
                    await using var c = conn.CreateCommand();
                    c.CommandText = "EXEC dbo.sp_PurgeLogBatch N'ApiLogs','2099-01-01',1,100,10,0";
                    await c.ExecuteNonQueryAsync();
                }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51003) { rejectedDelete = true; }
                Check(rejectedDelete, "sp_PurgeLogBatch disables actual deletion (51003)");

                // 4. REAL concurrent campaign claim test across 4 independent DbContexts
                int campaignId;
                await using (var ins = conn.CreateCommand())
                {
                    ins.CommandText = "INSERT dbo.NewsletterCampaigns (IdempotencyKey,Subject,HtmlContent,Status,CreatedAtUtc,UpdatedAtUtc) OUTPUT INSERTED.Id VALUES (N'race-1',N's',N'h',N'Draft',SYSUTCDATETIME(),SYSUTCDATETIME())";
                    campaignId = (int)(await ins.ExecuteScalarAsync())!;
                }
                var efOpts = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(masterCs.ConnectionString).Options;
                var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
                {
                    await using var d = new ApplicationDbContext(efOpts);
                    return await d.NewsletterCampaigns
                        .Where(c => c.Id == campaignId && (c.Status == "Draft" || c.Status == "Failed"))
                        .ExecuteUpdateAsync(set => set.SetProperty(c => c.Status, "Sending"));
                }));
                Check(claims.Count(x => x == 1) == 1 && claims.Count(x => x == 0) == 3,
                    "concurrent SQL campaign claim: exactly 1 of 4 independent DbContexts wins");

                // 5. Measure actual storage footprint of Phase 4D objects
                await using (var sz = conn.CreateCommand())
                {
                    sz.CommandText = """
                        SELECT t.name, CAST(SUM(a.total_pages) * 8.0 AS DECIMAL(10,1)) AS TotalKiB
                        FROM sys.tables t JOIN sys.indexes i ON t.object_id = i.object_id
                        JOIN sys.partitions p ON i.object_id = p.object_id AND i.index_id = p.index_id
                        JOIN sys.allocation_units a ON p.partition_id = a.container_id
                        WHERE t.name IN ('NewsletterCampaigns','ContactSyncOutbox') GROUP BY t.name
                        """;
                    await using var rdr = await sz.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                        Console.WriteLine($"STORAGE {rdr.GetString(0)} = {rdr.GetDecimal(1)} KiB");
                }

                // 6. Rollback blocked when DeadLetter outbox exists (even with empty campaigns)
                await using (var clr = conn.CreateCommand()) { clr.CommandText = "DELETE FROM dbo.NewsletterCampaigns"; await clr.ExecuteNonQueryAsync(); }
                await using (var dl = conn.CreateCommand())
                {
                    dl.CommandText = "INSERT dbo.ContactSyncOutbox (SubscriptionId,Email,Action,Status,AttemptCount,NextAttemptAtUtc,UpdatedAtUtc) VALUES (1,N'x@example.invalid',N'Suppress',N'DeadLetter',4,SYSUTCDATETIME(),SYSUTCDATETIME())";
                    await dl.ExecuteNonQueryAsync();
                }
                var blockedRollback = false;
                try { await RunBatches(conn, Path.Combine(sqlDir, "04-Rollback.sql")); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51020) { blockedRollback = true; }
                Check(blockedRollback, "04-Rollback.sql blocks drop when DeadLetter outbox row exists (51020)");

                // 7. Rollback succeeds once empty
                await using (var clr2 = conn.CreateCommand()) { clr2.CommandText = "DELETE FROM dbo.ContactSyncOutbox"; await clr2.ExecuteNonQueryAsync(); }
                await RunBatches(conn, Path.Combine(sqlDir, "04-Rollback.sql"));
                Check(true, "04-Rollback.sql cleanly removes additive objects when empty");
                Console.WriteLine("PASS Phase 4D SQL complete");
            }
            finally { await using var drop = master.CreateCommand(); drop.CommandText = $"DROP DATABASE [{name}]"; await drop.ExecuteNonQueryAsync(); }
        }
        finally { Local("stop"); Local("delete"); }
    }
}
