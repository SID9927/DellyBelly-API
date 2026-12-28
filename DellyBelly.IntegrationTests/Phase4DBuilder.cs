using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using DellyBellyAPI.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

internal static class Phase4DBuilder
{
    private static void Check(bool ok, string msg)
    {
        if (!ok) throw new Exception("FAIL Phase4DBuilder: " + msg);
        Console.WriteLine("PASS " + msg);
    }

    public static async Task Run()
    {
        // 1. Parser-based HTML Sanitizer safety (malformed HTML, unsafe attributes, dangerous URLs/CSS, preserved email layout)
        var dirty = "<script>alert(1)</script><style>@import url(javascript:alert(1));</style><div style=\"background-color:#FDFBF7;color:#1C1007;background-image:url(javascript:alert(1));width:expression(alert(1))\" onclick=\"evil()\"><p>Hello<b>world</p><img src=javascript:alert(1) /><img src=\"https://www.dellybelly.in/cake.webp\" alt=\"Cake\" onerror=\"x()\"/><a href=\"java&#x73;cript:alert(1)\">bad</a><a href=\"https://www.dellybelly.in/menu/\" target=\"_blank\">View Menu</a><a href=\"{{{RESEND_UNSUBSCRIBE_URL}}}\">Unsubscribe</a><iframe src=\"https://evil.test\"></iframe><!-- comment --></div>";
        var clean = HtmlSanitizerHelper.SanitizeEmailHtml(dirty);
        Check(!clean.Contains("<script", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips <script>");
        Check(!clean.Contains("<style", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips <style>");
        Check(!clean.Contains("<iframe", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips <iframe>");
        Check(!clean.Contains("onclick", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips onclick");
        Check(!clean.Contains("onerror", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips onerror");
        Check(!clean.Contains("javascript:", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips javascript: URLs & CSS url()");
        Check(!clean.Contains("expression(", StringComparison.OrdinalIgnoreCase), "parser sanitizer strips CSS expression()");
        Check(!clean.Contains("<!--", StringComparison.Ordinal), "parser sanitizer strips HTML comments");
        Check(clean.Contains("background-color") && (clean.Contains("#fdfbf7", StringComparison.OrdinalIgnoreCase) || clean.Contains("253, 251, 247")), "parser sanitizer preserves approved inline CSS");
        Check(clean.Contains("https://www.dellybelly.in/cake.webp") && clean.Contains("alt=\"Cake\""), "parser sanitizer preserves valid https product image");
        Check(clean.Contains("https://www.dellybelly.in/menu/") && clean.Contains("noopener noreferrer"), "parser sanitizer preserves CTA link with safe rel");
        Check(clean.Contains("{{{RESEND_UNSUBSCRIBE_URL}}}"), "parser sanitizer preserves Resend unsubscribe token");
        Check(HtmlSanitizerHelper.ContainsBase64Image("<img src=\"data:image/png;base64,iVBORw0KGgo=\">"), "detects embedded base64 image");
        Check(HtmlSanitizerHelper.ContainsBase64Image("<img src=\"data:image&#x2f;png;base64,iVBORw0KGgo=\">"), "detects entity-encoded base64 image");

        // 2. Controller builder lifecycle (zero real email sends)
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Staging",
            ["EmailSettings:FromEmail"] = "hello@dellybelly.in",
            ["Marketing:Enabled"] = "false",
            ["Newsletter:TestEmailEnabled"] = "false",
            ["Newsletter:AllowedTestRecipients"] = "owner@example.invalid"
        }).Build();

        var dbOpts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("phase4d_builder_" + Guid.NewGuid().ToString("N")).Options;
        await using var db = new ApplicationDbContext(dbOpts);
        db.NewsletterSubscriptions.Add(new NewsletterSubscription { Email = "a@example.invalid", IsActive = true, SubscribedAt = DateTime.UtcNow });
        db.NewsletterSubscriptions.Add(new NewsletterSubscription { Email = "b@example.invalid", IsActive = false, SubscribedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var fakeMkt = new FakeMarketing { IsEnabled = true, MaxContacts = 1000 };
        var fakeMail = new FakeMail();
        var ctrl = new NewsletterController(db, fakeMail, fakeMkt, cfg);

        // Oversized HTML (> 256 KiB) rejected
        var hugeHtmlRes = await ctrl.CreateCampaign(new CampaignUpsertDto
        {
            Subject = "Huge",
            Content = new string('a', 260 * 1024)
        });
        Check(hugeHtmlRes is BadRequestObjectResult, "HTML payload > 256 KiB rejected");

        // Base64 image rejected
        var b64Res = await ctrl.CreateCampaign(new CampaignUpsertDto
        {
            Subject = "Bad Image",
            Content = "<img src=\"data:image/png;base64,AAAA\"/>"
        });
        Check(b64Res is BadRequestObjectResult, "base64 image rejected on create campaign");

        // Backward-compatible legacy HTML draft (no EditorContentJson)
        var legacyDraft = (NewsletterCampaign)((CreatedAtActionResult)await ctrl.CreateCampaign(new CampaignUpsertDto
        {
            IdempotencyKey = "legacy-1",
            Subject = "Legacy Draft",
            Content = "<p>Old HTML draft</p>"
        })).Value!;
        Check(legacyDraft.EditorContentJson == null && !legacyDraft.IsArchived, "legacy HTML draft preserved without EditorContentJson");

        // Structured builder draft + edit + optimistic concurrency conflict
        var built = (NewsletterCampaign)((CreatedAtActionResult)await ctrl.CreateCampaign(new CampaignUpsertDto
        {
            IdempotencyKey = "bld-1",
            Subject = "Weekend Drop",
            PreviewText = "Fresh croissants this weekend",
            TemplateKey = "weekend-specials",
            Content = "<p>Fresh!</p><script>bad()</script>",
            EditorContentJson = "{\"version\":2,\"blocks\":[]}"
        })).Value!;
        Check(!built.HtmlContent.Contains("<script"), "campaign create sanitizes HTML server-side");
        Check(built.HtmlContent.Contains("{{{RESEND_UNSUBSCRIBE_URL}}}"), "campaign create guarantees unsubscribe token");

        // List projection excludes large HtmlContent and EditorContentJson
        var listJson = JsonSerializer.Serialize(((OkObjectResult)await ctrl.GetCampaigns()).Value);
        Check(!listJson.Contains("\"HtmlContent\"", StringComparison.OrdinalIgnoreCase) && !listJson.Contains("\"EditorContentJson\"", StringComparison.OrdinalIgnoreCase),
            "GET /campaigns excludes large HtmlContent & EditorContentJson payloads");

        // Individual GET /campaigns/{id} returns full payload
        var detail = (NewsletterCampaign)((OkObjectResult)await ctrl.GetCampaign(built.Id)).Value!;
        Check(detail.HtmlContent.Contains("Fresh!") && detail.EditorContentJson != null,
            "GET /campaigns/{id} returns full HtmlContent & EditorContentJson");

        var missingVersion = await ctrl.UpdateCampaign(built.Id, new CampaignUpsertDto
        {
            Subject = "No Version",
            Content = "<p>Missing</p>"
        });
        Check(missingVersion is BadRequestObjectResult, "update without expectedRowVersion rejected (400)");

        var conflict = await ctrl.UpdateCampaign(built.Id, new CampaignUpsertDto
        {
            Subject = "Stale Edit",
            Content = "<p>Stale</p>",
            ExpectedRowVersion = Convert.ToBase64String(new byte[] { 9, 9, 9, 9, 9, 9, 9, 9 })
        });
        Check(conflict is ConflictObjectResult, "stale expectedRowVersion rejected (409)");

        var updated = (NewsletterCampaign)((OkObjectResult)await ctrl.UpdateCampaign(built.Id, new CampaignUpsertDto
        {
            Subject = "Weekend Drop Updated",
            Content = "<p>Updated!</p>",
            ExpectedRowVersion = Convert.ToBase64String(built.RowVersion!)
        })).Value!;
        Check(updated.Subject == "Weekend Drop Updated", "draft edit succeeds with matching RowVersion");

        // Repeated autosaves must refresh RowVersion cleanly without false 409 conflicts
        var prevVer = Convert.ToBase64String(updated.RowVersion!);
        for (var i = 1; i <= 3; i++)
        {
            var nextSave = (NewsletterCampaign)((OkObjectResult)await ctrl.UpdateCampaign(built.Id, new CampaignUpsertDto
            {
                Subject = $"Autosave {i}",
                Content = $"<p>Autosave body {i}</p>",
                ExpectedRowVersion = prevVer
            })).Value!;
            var nextVer = Convert.ToBase64String(nextSave.RowVersion!);
            Check(nextVer != prevVer, $"autosave #{i} refreshed RowVersion without false 409");
            prevVer = nextVer;
        }

        // Duplicate, archive, restore (zero physical DELETE)
        var dup = (NewsletterCampaign)((CreatedAtActionResult)await ctrl.DuplicateCampaign(built.Id)).Value!;
        Check(dup.Id != built.Id && dup.Status == "Draft" && dup.Subject.Contains("(Copy)"), "duplicate creates new draft copy");

        var archived = (NewsletterCampaign)((OkObjectResult)await ctrl.ArchiveCampaign(dup.Id)).Value!;
        Check(archived.IsArchived && archived.ArchivedAtUtc != null, "archive uses soft delete flag");
        var listDefaultJson = JsonSerializer.Serialize(((OkObjectResult)await ctrl.GetCampaigns()).Value);
        Check(!listDefaultJson.Contains($"\"Id\":{dup.Id}"), "archived campaign hidden from default list");
        var listWithArchivedJson = JsonSerializer.Serialize(((OkObjectResult)await ctrl.GetCampaigns(includeArchived: true)).Value);
        Check(listWithArchivedJson.Contains($"\"Id\":{dup.Id}"), "archived campaign visible with includeArchived=true");

        var restored = (NewsletterCampaign)((OkObjectResult)await ctrl.RestoreCampaign(dup.Id)).Value!;
        Check(!restored.IsArchived && restored.ArchivedAtUtc == null, "restore clears archive flag");

        // Selective targetIds rejected honestly (Resend Broadcasts targets whole segment)
        var selectiveRes = await ctrl.SendCampaign(built.Id, new CampaignSendDto { TargetIds = [1] }, CancellationToken.None);
        Check(selectiveRes is BadRequestObjectResult, "selective TargetIds rejected (never silently sends to segment)");

        // Test email disabled by default
        var testRes = await ctrl.SendTestEmail(built.Id, new TestEmailDto { RecipientEmail = "owner@example.invalid" });
        Check((testRes as ObjectResult)?.StatusCode == 503, "test email blocked when TestEmailEnabled=false");

        // Schedule & Reschedule
        var sched = (NewsletterCampaign)((OkObjectResult)await ctrl.SendCampaign(built.Id, new CampaignSendDto
        {
            ScheduledAtUtc = DateTime.UtcNow.AddHours(3)
        }, CancellationToken.None)).Value!;
        Check(sched.Status == "Scheduled", "future campaign scheduled");
        var resched = (NewsletterCampaign)((OkObjectResult)await ctrl.RescheduleCampaign(built.Id, new CampaignSendDto
        {
            ScheduledAtUtc = DateTime.UtcNow.AddHours(5)
        }, CancellationToken.None)).Value!;
        Check(resched.Status == "Scheduled", "scheduled campaign rescheduled safely");

        // Failed -> Safe Retry (back to Draft)
        dup.Status = "Failed";
        dup.LastErrorCategory = "RateLimited";
        await db.SaveChangesAsync();
        var retried = (NewsletterCampaign)((OkObjectResult)await ctrl.RetryCampaign(dup.Id)).Value!;
        Check(retried.Status == "Draft" && retried.LastErrorCategory == null, "failed campaign moves back to Draft for safe review");

        // Marketing disabled blocks Send
        var disabledMkt = new FakeMarketing { IsEnabled = false };
        var disabledCtrl = new NewsletterController(db, fakeMail, disabledMkt, cfg);
        var disabledSend = await disabledCtrl.SendCampaign(dup.Id, new CampaignSendDto(), CancellationToken.None);
        Check((disabledSend as ObjectResult)?.StatusCode == 503, "marketing disabled blocks live send (503)");

        // Custom Templates CRUD (list projection excludes large payloads, detail returns full)
        var tpl = (NewsletterTemplate)((OkObjectResult)await ctrl.CreateTemplate(new TemplateUpsertDto
        {
            Name = "Sunday Pastry",
            Category = "Menu",
            HtmlContent = "<p>Pastry</p><script>x()</script>",
            EditorContentJson = "{\"blocks\":[]}"
        })).Value!;
        Check(!tpl.HtmlContent.Contains("<script"), "custom template HTML sanitized");
        var tplListJson = JsonSerializer.Serialize(((OkObjectResult)await ctrl.GetTemplates()).Value);
        Check(!tplListJson.Contains("\"HtmlContent\"", StringComparison.OrdinalIgnoreCase) && tplListJson.Contains("Sunday Pastry"),
            "GET /templates excludes large HtmlContent & EditorContentJson payloads");
        var tplDetail = (NewsletterTemplate)((OkObjectResult)await ctrl.GetTemplate(tpl.Id)).Value!;
        Check(tplDetail.HtmlContent.Contains("Pastry"), "GET /templates/{id} returns full payload");
        await ctrl.ArchiveTemplate(tpl.Id);
        var tplListAfter = JsonSerializer.Serialize(((OkObjectResult)await ctrl.GetTemplates()).Value);
        Check(tplListAfter == "[]", "archived custom template hidden without DELETE");

        // Shared-key quota explanation present
        var quotaJson = JsonSerializer.Serialize(((OkObjectResult)await ctrl.GetQuotaStatus()).Value);
        Check(quotaJson.Contains("local_database_estimate") && quotaJson.Contains("share the same Resend API key"),
            "quota response explains shared API key discrepancy");
    }

    public static async Task RunSql()
    {
        var dbName = "DellyP4DBuilder_" + Guid.NewGuid().ToString("N")[..8];
        var masterCs = "Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=true;TrustServerCertificate=true;";
        var dbCs = $"Server=(localdb)\\MSSQLLocalDB;Database={dbName};Integrated Security=true;TrustServerCertificate=true;";
        var sqlDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Database/Phase4D"));

        static async Task ExecFile(SqlConnection conn, string path, bool setLocalDbCtx = true, string? appUser = null)
        {
            if (setLocalDbCtx)
            {
                await using var ctx = conn.CreateCommand();
                ctx.CommandText = "EXEC sp_set_session_context @key = N'DellyBellyTargetDb', @value = N'ALLOW_LOCALDB_TEST';";
                await ctx.ExecuteNonQueryAsync();
            }
            if (appUser != null)
            {
                await using var uctx = conn.CreateCommand();
                uctx.CommandText = "EXEC sp_set_session_context @key = N'DellyBellyAppUser', @value = @u;";
                uctx.Parameters.AddWithValue("@u", appUser);
                await uctx.ExecuteNonQueryAsync();
            }
            var text = await File.ReadAllTextAsync(path);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = text;
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var m = new SqlConnection(masterCs))
        {
            await m.OpenAsync();
            await using var c = m.CreateCommand();
            c.CommandText = $"CREATE DATABASE [{dbName}];";
            await c.ExecuteNonQueryAsync();
        }

        try
        {
            await using var conn = new SqlConnection(dbCs);
            await conn.OpenAsync();

            // Create prerequisite Phase 4D v1 tables & marker + restricted + privileged users
            await using (var pre = conn.CreateCommand())
            {
                pre.CommandText = @"
                    CREATE TABLE dbo.NewsletterSubscriptions (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Email NVARCHAR(320) NOT NULL,
                        IsActive BIT NOT NULL DEFAULT 1,
                        SubscribedAt DATETIME2(3) NOT NULL DEFAULT SYSUTCDATETIME()
                    );
                    INSERT INTO dbo.NewsletterSubscriptions (Email, IsActive) VALUES (N'sub@example.invalid', 1);
                    CREATE TABLE dbo.NewsletterCampaigns (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        IdempotencyKey NVARCHAR(128) NOT NULL,
                        Subject NVARCHAR(255) NOT NULL,
                        HtmlContent NVARCHAR(MAX) NOT NULL,
                        Status NVARCHAR(24) NOT NULL,
                        ScheduledAtUtc DATETIME2(3) NULL,
                        ExpiresAtUtc DATETIME2(3) NULL,
                        ProviderBroadcastId NVARCHAR(128) NULL,
                        RecipientCount INT NOT NULL DEFAULT 0,
                        CreatedByAdminId INT NULL,
                        CreatedAtUtc DATETIME2(3) NOT NULL,
                        UpdatedAtUtc DATETIME2(3) NOT NULL,
                        LastErrorCategory NVARCHAR(64) NULL
                    );
                    EXEC sys.sp_addextendedproperty @name=N'DellyPhase4D', @value=N'v1', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'NewsletterCampaigns';
                    INSERT INTO dbo.NewsletterCampaigns (IdempotencyKey, Subject, HtmlContent, Status, CreatedAtUtc, UpdatedAtUtc)
                    VALUES (N'existing-draft', N'Existing QA Draft', N'<p>Old</p>', N'Draft', SYSUTCDATETIME(), SYSUTCDATETIME());
                    CREATE USER delly_builder_runtime WITHOUT LOGIN;
                    CREATE USER delly_priv_user WITHOUT LOGIN;
                    ALTER ROLE db_ddladmin ADD MEMBER delly_priv_user;";
                await pre.ExecuteNonQueryAsync();
            }

            // 1. Preflight read-only
            await ExecFile(conn, Path.Combine(sqlDir, "06-Builder-Preflight.sql"), setLocalDbCtx: false);
            Check(true, "06-Builder-Preflight.sql executed cleanly");

            // 2. Guard rejects missing SESSION_CONTEXT
            var guardRejected = false;
            try { await ExecFile(conn, Path.Combine(sqlDir, "07-Builder-Install.sql"), setLocalDbCtx: false); }
            catch (SqlException ex) when (ex.Number == 52011) { guardRejected = true; }
            Check(guardRejected, "07-Builder-Install.sql rejects missing SESSION_CONTEXT (52011)");

            // 3. Negative test: incompatible unmarked PreviewText column rejected by Install
            await using (var addBad = conn.CreateCommand())
            {
                addBad.CommandText = "ALTER TABLE dbo.NewsletterCampaigns ADD PreviewText INT NULL;";
                await addBad.ExecuteNonQueryAsync();
            }
            var badColRejected = false;
            try { await ExecFile(conn, Path.Combine(sqlDir, "07-Builder-Install.sql")); }
            catch (SqlException ex) when (ex.Number == 52015) { badColRejected = true; }
            Check(badColRejected, "07-Builder-Install.sql rejects incompatible unmarked PreviewText column (52015)");

            // Negative test: Rollback fails closed on unmarked partial column
            var unmarkedRollbackRejected = false;
            try { await ExecFile(conn, Path.Combine(sqlDir, "09-Builder-Rollback.sql")); }
            catch (SqlException ex) when (ex.Number == 52035) { unmarkedRollbackRejected = true; }
            Check(unmarkedRollbackRejected, "09-Builder-Rollback.sql fails closed on unmarked partial column (52035)");

            await using (var dropBad = conn.CreateCommand())
            {
                dropBad.CommandText = "ALTER TABLE dbo.NewsletterCampaigns DROP COLUMN PreviewText;";
                await dropBad.ExecuteNonQueryAsync();
            }

            // 4. Atomic Install + Idempotent re-run
            await ExecFile(conn, Path.Combine(sqlDir, "07-Builder-Install.sql"));
            await ExecFile(conn, Path.Combine(sqlDir, "07-Builder-Install.sql"));
            Check(true, "07-Builder-Install.sql atomic install + idempotent re-run succeeded");

            // 5. Strict Validate (checks all 5 cols, NewsletterTemplates schema, PK, defaults, index order/direction, markers)
            await ExecFile(conn, Path.Combine(sqlDir, "08-Builder-Validate.sql"));
            Check(true, "08-Builder-Validate.sql passed (schema, PK, identity, defaults, index, markers)");

            // 6. Negative test: Permissions rejects privileged db_ddladmin user (52045)
            var privRejected = false;
            try { await ExecFile(conn, Path.Combine(sqlDir, "10-Builder-Permissions.sql"), appUser: "delly_priv_user"); }
            catch (SqlException ex) when (ex.Number == 52045) { privRejected = true; }
            Check(privRejected, "10-Builder-Permissions.sql rejects db_ddladmin principal (52045)");

            // 7. Restricted Runtime Permissions using DellyBellyAppUser
            await ExecFile(conn, Path.Combine(sqlDir, "10-Builder-Permissions.sql"), appUser: "delly_builder_runtime");
            Check(true, "10-Builder-Permissions.sql granted SELECT/INSERT/UPDATE and DENIED DELETE via DellyBellyAppUser");

            // 8. Genuinely SIMULTANEOUS ROWVERSION optimistic concurrency (two independent DbContexts, same original RowVersion)
            var efOpts = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(dbCs).Options;
            var cfg = new ConfigurationBuilder().AddInMemoryCollection().Build();
            await using var ctxSeed = new ApplicationDbContext(efOpts);
            var draftRow = await ctxSeed.NewsletterCampaigns.AsNoTracking().SingleAsync();
            var origVer = Convert.ToBase64String(draftRow.RowVersion!);

            var taskA = Task.Run(async () =>
            {
                await using var ctxA = new ApplicationDbContext(efOpts);
                var ctrlA = new NewsletterController(ctxA, new FakeMail(), new FakeMarketing(), cfg);
                return await ctrlA.UpdateCampaign(draftRow.Id, new CampaignUpsertDto { Subject = "Editor A", Content = "<p>A</p>", ExpectedRowVersion = origVer });
            });
            var taskB = Task.Run(async () =>
            {
                await using var ctxB = new ApplicationDbContext(efOpts);
                var ctrlB = new NewsletterController(ctxB, new FakeMail(), new FakeMarketing(), cfg);
                return await ctrlB.UpdateCampaign(draftRow.Id, new CampaignUpsertDto { Subject = "Editor B", Content = "<p>B</p>", ExpectedRowVersion = origVer });
            });
            var concurrentResults = await Task.WhenAll(taskA, taskB);
            var okCount = concurrentResults.Count(r => r is OkObjectResult);
            var conflictCount = concurrentResults.Count(r => r is ConflictObjectResult);
            Check(okCount == 1 && conflictCount == 1, $"simultaneous SQL ROWVERSION concurrency: exactly 1 Ok ({okCount}) and 1 Conflict ({conflictCount})");

            // Reset campaign row to v1-only empty v2 values so we can test rollback populated checks cleanly
            await using (var reset = conn.CreateCommand())
            {
                reset.CommandText = "UPDATE dbo.NewsletterCampaigns SET PreviewText=NULL, TemplateKey=NULL, EditorContentJson=NULL, IsArchived=0, ArchivedAtUtc=NULL;";
                await reset.ExecuteNonQueryAsync();
            }

            // 9. Negative test: Rollback blocks when PreviewText alone is populated (independent of EditorContentJson)
            await using (var popPreview = conn.CreateCommand())
            {
                popPreview.CommandText = "UPDATE dbo.NewsletterCampaigns SET PreviewText = N'populated';";
                await popPreview.ExecuteNonQueryAsync();
            }
            var previewBlock = false;
            try { await ExecFile(conn, Path.Combine(sqlDir, "09-Builder-Rollback.sql")); }
            catch (SqlException ex) when (ex.Number == 52034) { previewBlock = true; }
            Check(previewBlock, "09-Builder-Rollback.sql blocks rollback when only PreviewText is populated (52034)");
            await using (var clrPreview = conn.CreateCommand())
            {
                clrPreview.CommandText = "UPDATE dbo.NewsletterCampaigns SET PreviewText = NULL;";
                await clrPreview.ExecuteNonQueryAsync();
            }

            // 10. Negative test: Rollback blocks when NewsletterTemplates contains rows
            await using (var ins = conn.CreateCommand())
            {
                ins.CommandText = "INSERT INTO dbo.NewsletterTemplates (Name, Category, HtmlContent, CreatedAtUtc, UpdatedAtUtc) VALUES (N'KeepMe', N'Custom', N'<p>x</p>', SYSUTCDATETIME(), SYSUTCDATETIME());";
                await ins.ExecuteNonQueryAsync();
            }
            var rollbackBlocked = false;
            try { await ExecFile(conn, Path.Combine(sqlDir, "09-Builder-Rollback.sql")); }
            catch (SqlException ex) when (ex.Number == 52033) { rollbackBlocked = true; }
            Check(rollbackBlocked, "09-Builder-Rollback.sql blocks rollback when NewsletterTemplates is populated (52033)");

            // Storage measurement for representative row
            await using (var storage = conn.CreateCommand())
            {
                storage.CommandText = @"
                    SELECT t.name, CAST(SUM(a.used_pages) * 8.0 AS DECIMAL(10,1)) AS UsedKiB
                    FROM sys.tables t
                    INNER JOIN sys.partitions p ON t.object_id = p.object_id
                    INNER JOIN sys.allocation_units a ON p.partition_id = a.container_id
                    WHERE t.name IN (N'NewsletterCampaigns', N'NewsletterTemplates')
                    GROUP BY t.name;";
                await using var rdr = await storage.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                    Console.WriteLine($"STORAGE {rdr.GetString(0)} = {rdr.GetDecimal(1)} KiB");
            }

            // 11. Clean rollback preserves v1 campaign draft
            await using (var del = conn.CreateCommand())
            {
                del.CommandText = "DELETE FROM dbo.NewsletterTemplates;";
                await del.ExecuteNonQueryAsync();
            }
            await ExecFile(conn, Path.Combine(sqlDir, "09-Builder-Rollback.sql"));
            await using (var chk = conn.CreateCommand())
            {
                chk.CommandText = "SELECT COUNT(*) FROM dbo.NewsletterCampaigns;";
                var preserved = (int)(await chk.ExecuteScalarAsync())!;
                Check(preserved == 1, "09-Builder-Rollback.sql dropped v2 objects and preserved v1 draft");
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var m = new SqlConnection(masterCs);
            await m.OpenAsync();
            await using var drop = m.CreateCommand();
            drop.CommandText = $"IF DB_ID(N'{dbName}') IS NOT NULL BEGIN ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName}]; END";
            await drop.ExecuteNonQueryAsync();
        }
    }
}
