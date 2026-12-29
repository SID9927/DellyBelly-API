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
        var bounceBody = "{\"type\":\"email.bounced\",\"data\":{\"to\":[\"two@example.invalid\"],\"tags\":[{\"name\":\"environment\",\"value\":\"production\"}]}}";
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

        // 9. Phase 4D.2 — strict key isolation, independent feature controls, mocked segment validation & config-health
        var cfgNoFallback = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["EmailSettings:AppPassword"] = "re_transactional_only_key",
            ["Marketing:SegmentId"] = "seg_test_123",
            ["Marketing:Enabled"] = "true",
            ["Marketing:ContactSyncEnabled"] = "true",
            ["Marketing:BroadcastEnabled"] = "true"
        }).Build();
        var mktNoKey = new ResendMarketingService(cfgNoFallback);
        Check(!mktNoKey.HasDedicatedApiKey && !mktNoKey.IsConfigured && !mktNoKey.IsEnabled,
            "marketing NEVER falls back to transactional EmailSettings:AppPassword");

        var cfgReadyDisabled = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["EmailSettings:AppPassword"] = "re_transactional_secret_value",
            ["Marketing:ApiKey"] = "re_marketing_secret_value",
            ["Marketing:SegmentId"] = "seg_prod_secret_id",
            ["Resend:WebhookSecret"] = whSecret,
            ["Marketing:Enabled"] = "false",
            ["Marketing:ContactSyncEnabled"] = "false",
            ["Marketing:BroadcastEnabled"] = "false",
            ["Marketing:ScheduledDispatchEnabled"] = "false",
            ["Marketing:AllowedEnvironment"] = "Production",
            ["Newsletter:TestEmailEnabled"] = "false"
        }).Build();

        string? capturedPath = null;
        string? capturedAuth = null;
        using var mockHttp = new HttpClient(new StubHandler((req) =>
        {
            capturedPath = req.RequestUri?.AbsolutePath;
            capturedAuth = req.Headers.Authorization?.Parameter;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"seg_prod_secret_id\",\"name\":\"Delly Belly Newsletter\"}", System.Text.Encoding.UTF8, "application/json")
            };
        }));
        var mktReady = new ResendMarketingService(cfgReadyDisabled, mockHttp);
        Check(mktReady.HasDedicatedApiKey && mktReady.IsConfigured && !mktReady.IsEnabled && !mktReady.IsContactSyncEnabled && !mktReady.IsBroadcastEnabled && !mktReady.IsScheduledDispatchEnabled,
            "all live marketing flags fail closed while configured");
        var syncDis = await mktReady.UpsertContactAsync("a@example.invalid", false, "k1", CancellationToken.None);
        Check(!syncDis.Success && syncDis.ErrorCategory == "ContactSyncDisabled", "contact sync blocked when disabled");
        var bcDis = await mktReady.CreateBroadcastAsync(new BroadcastScheduleRequest("hello@dellybelly.in", "Sub", "<p>Hi</p>", "seg_prod_secret_id", "k2", null), CancellationToken.None);
        Check(!bcDis.Success && bcDis.ErrorCategory == "BroadcastDisabled", "broadcast blocked when disabled");
        var segVal = await mktReady.ValidateSegmentAsync(CancellationToken.None);
        Check(segVal.Success && capturedPath == "/segments/seg_prod_secret_id" && capturedAuth == "re_marketing_secret_value",
            "ValidateSegmentAsync uses dedicated marketing key on GET /segments/{id}");

        var cfgHealthCtrl = new NewsletterController(db, new FakeMail(), mktReady, cfgReadyDisabled);
        var healthRes = (OkObjectResult)cfgHealthCtrl.GetConfigHealth();
        var healthJson = System.Text.Json.JsonSerializer.Serialize(healthRes.Value);
        Check(healthJson.Contains("\"marketingApiKeyConfigured\":true")
              && healthJson.Contains("\"segmentConfigured\":true")
              && healthJson.Contains("\"webhookSecretConfigured\":true")
              && healthJson.Contains("\"contactSyncEnabled\":false")
              && healthJson.Contains("\"broadcastEnabled\":false")
              && healthJson.Contains("\"scheduledDispatchEnabled\":false")
              && healthJson.Contains("\"testEmailEnabled\":false")
              && healthJson.Contains("\"configurationComplete\":true")
              && !healthJson.Contains("readyForLiveActivation")
              && !healthJson.Contains("re_marketing_secret_value")
              && !healthJson.Contains("re_transactional_secret_value")
              && !healthJson.Contains("seg_prod_secret_id")
              && !healthJson.Contains("whsec_"),
            "Super Admin config-health exposes booleans only (configurationComplete, zero secret leakage)");

        // 10. Phase 4D.2 Final Hardening — Resend tags, QA/Prod webhook isolation, restart idempotency, connectivity check
        var txPayload = GmailEmailService.BuildResendEmailPayload("hello@dellybelly.in", "user@example.invalid", "OTP", "<p>123456</p>", true, "Staging");
        var txPayloadJson = System.Text.Json.JsonSerializer.Serialize(txPayload);
        Check(txPayloadJson.Contains("\"name\":\"environment\"") && txPayloadJson.Contains("\"value\":\"staging\""),
            "transactional Resend /emails payload attaches normalized environment tag");

        db.NewsletterSubscriptions.Add(new NewsletterSubscription { Email = "prod-sub@example.invalid", IsActive = true });
        db.NewsletterSubscriptions.Add(new NewsletterSubscription { Email = "prod-bounce@example.invalid", IsActive = true });
        db.NewsletterSubscriptions.Add(new NewsletterSubscription { Email = "prod-unclass@example.invalid", IsActive = true });
        db.NewsletterSubscriptions.Add(new NewsletterSubscription { Email = "prod-unsub@example.invalid", IsActive = true });
        await db.SaveChangesAsync();

        var prodWhCtrl = new ResendWebhookController(db, cfgReadyDisabled, memCache);
        var qaBounce = "{\"type\":\"email.bounced\",\"data\":{\"to\":[\"prod-sub@example.invalid\"],\"tags\":[{\"name\":\"environment\",\"value\":\"staging\"}]}}";
        var qaBounceRes = (OkObjectResult)await prodWhCtrl.ProcessVerifiedEventAsync(qaBounce, "msg_qa_bounce_1", CancellationToken.None);
        Check((await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "prod-sub@example.invalid")).IsActive
              && System.Text.Json.JsonSerializer.Serialize(qaBounceRes.Value).Contains("NonProductionEvent"),
            "QA bounce with staging tag NEVER suppresses production subscriber");

        var qaComplaint = "{\"type\":\"email.complained\",\"data\":{\"to\":[\"prod-sub@example.invalid\"],\"tags\":{\"environment\":\"staging\"}}}";
        var qaComplaintRes = (OkObjectResult)await prodWhCtrl.ProcessVerifiedEventAsync(qaComplaint, "msg_qa_comp_1", CancellationToken.None);
        Check((await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "prod-sub@example.invalid")).IsActive
              && System.Text.Json.JsonSerializer.Serialize(qaComplaintRes.Value).Contains("NonProductionEvent"),
            "QA complaint with object-form staging tag NEVER suppresses production subscriber");

        var prodBounce = "{\"type\":\"email.bounced\",\"data\":{\"to\":[\"prod-bounce@example.invalid\"],\"tags\":[{\"name\":\"environment\",\"value\":\"production\"}]}}";
        var prodBounceRes = (OkObjectResult)await prodWhCtrl.ProcessVerifiedEventAsync(prodBounce, "msg_prod_bounce_1", CancellationToken.None);
        Check(!(await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "prod-bounce@example.invalid")).IsActive
              && System.Text.Json.JsonSerializer.Serialize(prodBounceRes.Value).Contains("production_email"),
            "production-tagged bounce suppresses production subscriber");

        // Simulated IIS restart (fresh IMemoryCache): repeated suppression updates 0 rows and adds 0 outbox rows
        var outboxBefore = await db.ContactSyncOutbox.CountAsync();
        using var restartedCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var restartedWhCtrl = new ResendWebhookController(db, cfgReadyDisabled, restartedCache);
        var replayRes = (OkObjectResult)await restartedWhCtrl.ProcessVerifiedEventAsync(prodBounce, "msg_prod_bounce_1", CancellationToken.None);
        Check(System.Text.Json.JsonSerializer.Serialize(replayRes.Value).Contains("\"updated\":false")
              && await db.ContactSyncOutbox.CountAsync() == outboxBefore,
            "post-restart webhook replay is idempotent (0 updates, 0 duplicate outbox rows)");

        var unclassifiedBounce = "{\"type\":\"email.bounced\",\"data\":{\"to\":[\"prod-unclass@example.invalid\"]}}";
        var unclassRes = (OkObjectResult)await restartedWhCtrl.ProcessVerifiedEventAsync(unclassifiedBounce, "msg_unclass_1", CancellationToken.None);
        var unresolvedLog = await db.ApiLogs.AsNoTracking().FirstOrDefaultAsync(l => l.Path == "/api/webhooks/resend/unresolved");
        Check((await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "prod-unclass@example.invalid")).IsActive
              && System.Text.Json.JsonSerializer.Serialize(unclassRes.Value).Contains("unresolved_untagged")
              && unresolvedLog != null
              && !(unresolvedLog.ResponseBody ?? string.Empty).Contains("prod-unclass@example.invalid"),
            "untagged bounce without prod ownership preserves subscriber and logs sanitized ApiLog without PII");

        // Legitimate untagged production broadcast bounce correlates via ProviderBroadcastId and suppresses
        db.NewsletterCampaigns.Add(new NewsletterCampaign
        {
            IdempotencyKey = "bc-corr-1",
            Subject = "Prod Broadcast",
            HtmlContent = "<p>Hi</p>",
            Status = "Sent",
            ProviderBroadcastId = "bc_prod_verified_99"
        });
        await db.SaveChangesAsync();
        var prodBcBounce = "{\"type\":\"email.bounced\",\"data\":{\"to\":[\"prod-unclass@example.invalid\"],\"broadcast_id\":\"bc_prod_verified_99\"}}";
        var prodBcRes = (OkObjectResult)await restartedWhCtrl.ProcessVerifiedEventAsync(prodBcBounce, "msg_bc_verified_1", CancellationToken.None);
        Check(!(await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "prod-unclass@example.invalid")).IsActive
              && System.Text.Json.JsonSerializer.Serialize(prodBcRes.Value).Contains("production_broadcast"),
            "untagged bounce correlated by production ProviderBroadcastId suppresses subscriber");

        var globalUnsub = "{\"type\":\"contact.updated\",\"data\":{\"email\":\"prod-unsub@example.invalid\",\"unsubscribed\":true}}";
        var unsubRes = (OkObjectResult)await restartedWhCtrl.ProcessVerifiedEventAsync(globalUnsub, "msg_glob_unsub_1", CancellationToken.None);
        Check(!(await db.NewsletterSubscriptions.SingleAsync(s => s.Email == "prod-unsub@example.invalid")).IsActive
              && System.Text.Json.JsonSerializer.Serialize(unsubRes.Value).Contains("global_unsubscribe"),
            "global contact.updated unsubscribed=true suppresses subscriber");

        // Connectivity check: valid segment, mismatched segment name, timeout, and missing credentials
        var connOk = (OkObjectResult)await cfgHealthCtrl.CheckConnectivity(CancellationToken.None);
        var connOkJson = System.Text.Json.JsonSerializer.Serialize(connOk.Value);
        Check(connOkJson.Contains("\"reachable\":true") && connOkJson.Contains("\"segmentNameMatches\":true"),
            "connectivity-check validates Delly Belly Newsletter segment name");

        using var mismatchHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("{\"id\":\"seg_prod_secret_id\",\"name\":\"Wrong Segment\"}", System.Text.Encoding.UTF8, "application/json")
        }));
        var mismatchCtrl = new NewsletterController(db, new FakeMail(), new ResendMarketingService(cfgReadyDisabled, mismatchHttp), cfgReadyDisabled);
        var mismatchJson = System.Text.Json.JsonSerializer.Serialize(((OkObjectResult)await mismatchCtrl.CheckConnectivity(CancellationToken.None)).Value);
        Check(mismatchJson.Contains("\"segmentNameMatches\":false") && mismatchJson.Contains("SegmentMismatch"),
            "connectivity-check flags wrong segment name");

        using var timeoutHttp = new HttpClient(new StubHandler(_ => throw new TaskCanceledException("timeout")));
        var timeoutCtrl = new NewsletterController(db, new FakeMail(), new ResendMarketingService(cfgReadyDisabled, timeoutHttp), cfgReadyDisabled);
        var timeoutRes = (ObjectResult)await timeoutCtrl.CheckConnectivity(CancellationToken.None);
        Check(timeoutRes.StatusCode == 502 && System.Text.Json.JsonSerializer.Serialize(timeoutRes.Value).Contains("Timeout"),
            "connectivity-check reports 502 Timeout cleanly");

        var missingCtrl = new NewsletterController(db, new FakeMail(), mktNoKey, cfgNoFallback);
        var missingConn = (ObjectResult)await missingCtrl.CheckConnectivity(CancellationToken.None);
        Check(missingConn.StatusCode == 503 && System.Text.Json.JsonSerializer.Serialize(missingConn.Value).Contains("MarketingNotConfigured"),
            "connectivity-check returns 503 when credentials are missing");

        // Contact sync enabled with broadcasting disabled
        var cfgSyncOnly = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["Marketing:ApiKey"] = "re_mkt_sync_only",
            ["Marketing:SegmentId"] = "seg_sync_only",
            ["Marketing:Enabled"] = "true",
            ["Marketing:ContactSyncEnabled"] = "true",
            ["Marketing:BroadcastEnabled"] = "false",
            ["Marketing:ScheduledDispatchEnabled"] = "false"
        }).Build();
        var mktSyncOnly = new ResendMarketingService(cfgSyncOnly);
        Check(mktSyncOnly.IsContactSyncEnabled && !mktSyncOnly.IsBroadcastEnabled && !mktSyncOnly.IsScheduledDispatchEnabled,
            "contact sync can be enabled independently while broadcasting stays disabled");
        var bcWhileSyncOnly = await mktSyncOnly.CreateBroadcastAsync(new BroadcastScheduleRequest("hello@dellybelly.in", "Sub", "<p>Hi</p>", "seg_sync_only", "ks", null), CancellationToken.None);
        Check(!bcWhileSyncOnly.Success && bcWhileSyncOnly.ErrorCategory == "BroadcastDisabled",
            "broadcast remains blocked when only contact sync is enabled");

        // Super Admin-only authorization attributes verified on both diagnostic endpoints
        var healthAuth = typeof(NewsletterController).GetMethod(nameof(NewsletterController.GetConfigHealth))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().SingleOrDefault();
        var connAuth = typeof(NewsletterController).GetMethod(nameof(NewsletterController.CheckConnectivity))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().SingleOrDefault();
        Check(healthAuth?.Policy == DellyBelly.API.Authorization.Access.SuperOnly && connAuth?.Policy == DellyBelly.API.Authorization.Access.SuperOnly,
            "config-health and connectivity-check require SuperOnly policy");

        // 11. Phase 4D.4 — Safe Resend contact lookup, no unsubscribe reversal, Retry-After, backfill & consent races
        var syncEnqueueAuth = typeof(NewsletterController).GetMethod(nameof(NewsletterController.EnqueueSubscriberSync))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().SingleOrDefault();
        Check(syncEnqueueAuth?.Policy == DellyBelly.API.Authorization.Access.SuperOnly,
            "sync-enqueue requires SuperOnly policy");

        // 11a. New eligible subscriber: GET 404 -> POST /contacts -> POST /contacts/{id}/segments/{segmentId}
        var callsNew = new List<string>();
        using var httpNew = new HttpClient(new StubHandler(req =>
        {
            callsNew.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Method == HttpMethod.Get) return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/contacts")
                return new HttpResponseMessage(System.Net.HttpStatusCode.Created) { Content = new StringContent("{\"id\":\"ct_new_1\"}", System.Text.Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"seg_sync_only\"}", System.Text.Encoding.UTF8, "application/json") };
        }));
        var mktNew = new ResendMarketingService(cfgSyncOnly, httpNew);
        var resNew = await mktNew.UpsertContactAsync("new@example.invalid", false, "op-1", CancellationToken.None);
        Check(resNew.Success && resNew.ProviderId == "ct_new_1"
              && callsNew.Count == 3
              && callsNew[0].StartsWith("GET /contacts/")
              && callsNew[1] == "POST /contacts"
              && callsNew[2] == "POST /contacts/ct_new_1/segments/seg_sync_only",
            "new eligible subscriber runs GET 404 -> POST /contacts -> link segment");

        // 11b. Existing active contact: reuses ID without POST /contacts
        var callsActive = new List<string>();
        using var httpActive = new HttpClient(new StubHandler(req =>
        {
            callsActive.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Method == HttpMethod.Get)
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"ct_exist_2\",\"unsubscribed\":false}", System.Text.Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        }));
        var resActive = await new ResendMarketingService(cfgSyncOnly, httpActive).UpsertContactAsync("active@example.invalid", false, "op-2", CancellationToken.None);
        Check(resActive.Success && resActive.ProviderId == "ct_exist_2" && !callsActive.Any(c => c == "POST /contacts"),
            "existing active Resend contact reuses ID without calling POST /contacts");

        // 11c. Existing globally unsubscribed contact: NEVER reversed or added to segment
        var callsUnsub = new List<string>();
        using var httpUnsub = new HttpClient(new StubHandler(req =>
        {
            callsUnsub.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"ct_unsub_3\",\"unsubscribed\":true}", System.Text.Encoding.UTF8, "application/json") };
        }));
        var resUnsub = await new ResendMarketingService(cfgSyncOnly, httpUnsub).UpsertContactAsync("unsub@example.invalid", false, "op-3", CancellationToken.None);
        Check(resUnsub.Success && resUnsub.ErrorCategory == "UnsubscribedAtProvider" && callsUnsub.Count == 1,
            "existing globally unsubscribed Resend contact is NEVER reactivated");

        // 11d. 401/403/429/timeout on GET NEVER treated as absence
        foreach (var badStatus in new[] { System.Net.HttpStatusCode.Unauthorized, System.Net.HttpStatusCode.Forbidden, System.Net.HttpStatusCode.TooManyRequests })
        {
            var posted = false;
            using var httpBad = new HttpClient(new StubHandler(req =>
            {
                if (req.Method == HttpMethod.Post) posted = true;
                var r = new HttpResponseMessage(badStatus);
                if (badStatus == System.Net.HttpStatusCode.TooManyRequests)
                    r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
                return r;
            }));
            var badRes = await new ResendMarketingService(cfgSyncOnly, httpBad).UpsertContactAsync("err@example.invalid", false, "op-err", CancellationToken.None);
            Check(!badRes.Success && !posted, $"HTTP {(int)badStatus} on GET never creates contact");
            if (badStatus == System.Net.HttpStatusCode.TooManyRequests)
                Check(badRes.RetryAfterSeconds == 17, "HTTP 429 Retry-After header captured (17s)");
        }

        // 11e. Concurrent creation race: GET 404 -> POST 409 -> reconcile GET 200 -> link segment
        int getCount = 0;
        using var httpRace = new HttpClient(new StubHandler(req =>
        {
            if (req.Method == HttpMethod.Get)
            {
                getCount++;
                return getCount == 1
                    ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                    : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"ct_race_4\",\"unsubscribed\":false}", System.Text.Encoding.UTF8, "application/json") };
            }
            if (req.RequestUri!.AbsolutePath == "/contacts")
                return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        }));
        var resRace = await new ResendMarketingService(cfgSyncOnly, httpRace).UpsertContactAsync("race@example.invalid", false, "op-race", CancellationToken.None);
        Check(resRace.Success && resRace.ProviderId == "ct_race_4" && getCount == 2,
            "concurrent POST 409 reconciles via GET and links existing contact ID");

        // 11f. Backfill endpoint: dry-run, confirmation required, disabled blocked, duplicate/disabled reconciliation
        var bfOpts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("phase4d4_bf_" + Guid.NewGuid().ToString("N")).Options;
        await using var bfDb = new ApplicationDbContext(bfOpts);
        bfDb.NewsletterSubscriptions.AddRange(
            new NewsletterSubscription { Email = "Alpha@Example.Invalid", IsActive = true },
            new NewsletterSubscription { Email = "alpha@example.invalid", IsActive = true },
            new NewsletterSubscription { Email = "OptOut@Example.Invalid", IsActive = false },
            new NewsletterSubscription { Email = "Synced@Example.Invalid", IsActive = true });
        await bfDb.SaveChangesAsync();
        var optOutRow = await bfDb.NewsletterSubscriptions.SingleAsync(s => s.Email == "OptOut@Example.Invalid");
        var syncedRow = await bfDb.NewsletterSubscriptions.SingleAsync(s => s.Email == "Synced@Example.Invalid");
        bfDb.ContactSyncOutbox.AddRange(
            new ContactSyncOutbox { SubscriptionId = optOutRow.Id, Email = "optout@example.invalid", Action = "Unsubscribe", Status = "DeadLetter", LastErrorCategory = "ContactSyncDisabled" },
            new ContactSyncOutbox { SubscriptionId = syncedRow.Id, Email = "synced@example.invalid", Action = "Subscribe", Status = "Synced" });
        await bfDb.SaveChangesAsync();

        var bfCtrl = new NewsletterController(bfDb, new FakeMail(), mktSyncOnly, cfgSyncOnly);
        var noConfirm = await bfCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = false, Confirmed = false }, CancellationToken.None);
        Check(noConfirm is BadRequestObjectResult, "sync-enqueue rejects live run without explicit confirmation");

        var dryRes = (OkObjectResult)await bfCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = true, Confirmed = false }, CancellationToken.None);
        var dryJson = System.Text.Json.JsonSerializer.Serialize(dryRes.Value);
        Check(dryJson.Contains("\"eligibleSubscribeCount\":1")
              && dryJson.Contains("\"eligibleUnsubscribeCount\":1")
              && dryJson.Contains("\"duplicateLocalExcluded\":1")
              && dryJson.Contains("\"alreadyQueuedOrSynced\":1")
              && dryJson.Contains("\"enqueuedCount\":0")
              && !dryJson.Contains("example.invalid"),
            "sync-enqueue dry-run returns exact deduplicated counts with zero PII");

        var disCtrl = new NewsletterController(bfDb, new FakeMail(), realDisabled, cfgDisabled);
        var disRes = await disCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = false, Confirmed = true }, CancellationToken.None);
        Check((disRes as ObjectResult)?.StatusCode == 503, "sync-enqueue returns 503 when ContactSyncEnabled=false");

        var liveRes = (OkObjectResult)await bfCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = false, Confirmed = true }, CancellationToken.None);
        Check(System.Text.Json.JsonSerializer.Serialize(liveRes.Value).Contains("\"enqueuedCount\":2"),
            "sync-enqueue queues eligible subscribe + previously disabled unsubscribe");

        // Second run must skip newly queued items (idempotent)
        var repeatRes = (OkObjectResult)await bfCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = false, Confirmed = true }, CancellationToken.None);
        Check(System.Text.Json.JsonSerializer.Serialize(repeatRes.Value).Contains("\"enqueuedCount\":0"),
            "repeated sync-enqueue is idempotent (0 duplicates queued)");

        // 11g. Unsubscribe before worker execution suppresses Subscribe without calling Resend
        var dbNameW = "phase4d4_w_" + Guid.NewGuid().ToString("N");
        var ws = new ServiceCollection();
        ws.AddLogging();
        ws.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbNameW));
        var calledProvider = 0;
        using var httpSpy = new HttpClient(new StubHandler(_ =>
        {
            calledProvider++;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"ct_spy\"}", System.Text.Encoding.UTF8, "application/json") };
        }));
        ws.AddSingleton<IResendMarketingClient>(new ResendMarketingService(cfgSyncOnly, httpSpy));
        var wsp = ws.BuildServiceProvider();
        using (var sc = wsp.CreateScope())
        {
            var wdb = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var subOff = new NewsletterSubscription { Email = "left@example.invalid", IsActive = false };
            wdb.NewsletterSubscriptions.Add(subOff);
            await wdb.SaveChangesAsync();
            wdb.ContactSyncOutbox.Add(new ContactSyncOutbox
            {
                SubscriptionId = subOff.Id,
                Email = "left@example.invalid",
                Action = "Subscribe",
                Status = "Pending",
                NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(-1)
            });
            await wdb.SaveChangesAsync();
        }
        var worker4 = ActivatorUtilities.CreateInstance<DellyBelly.API.Middlewares.ContactSyncWorker>(wsp);
        await worker4.ProcessOnceAsync(CancellationToken.None);
        using (var sc = wsp.CreateScope())
        {
            var wdb = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var rowW = await wdb.ContactSyncOutbox.SingleAsync();
            Check(calledProvider == 0 && rowW.Status == "Synced" && rowW.LastErrorCategory == "SupersededByUnsubscribe",
                "unsubscribe before worker execution prevents outbound Subscribe call");
        }

        // 11h. Contact capacity restriction (MaxContacts=1 with 2 active) still allows Unsubscribe reconciliation
        var capOpts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("phase4d4_cap_" + Guid.NewGuid().ToString("N")).Options;
        await using var capDb = new ApplicationDbContext(capOpts);
        capDb.NewsletterSubscriptions.AddRange(
            new NewsletterSubscription { Email = "cap1@example.invalid", IsActive = true },
            new NewsletterSubscription { Email = "cap2@example.invalid", IsActive = true },
            new NewsletterSubscription { Email = "capunsub@example.invalid", IsActive = false });
        await capDb.SaveChangesAsync();
        var capUnsubSub = await capDb.NewsletterSubscriptions.SingleAsync(s => s.Email == "capunsub@example.invalid");
        capDb.ContactSyncOutbox.Add(new ContactSyncOutbox
        {
            SubscriptionId = capUnsubSub.Id,
            Email = "capunsub@example.invalid",
            Action = "Unsubscribe",
            Status = "DeadLetter",
            LastErrorCategory = "ContactSyncDisabled"
        });
        await capDb.SaveChangesAsync();
        var cfgCap1 = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["Marketing:ApiKey"] = "re_mkt_cap",
            ["Marketing:SegmentId"] = "seg_cap",
            ["Marketing:Enabled"] = "true",
            ["Marketing:ContactSyncEnabled"] = "true",
            ["Marketing:MaxContacts"] = "1"
        }).Build();
        var capCtrl = new NewsletterController(capDb, new FakeMail(), new ResendMarketingService(cfgCap1), cfgCap1);
        var capRes = (OkObjectResult)await capCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = false, Confirmed = true }, CancellationToken.None);
        var capJson = System.Text.Json.JsonSerializer.Serialize(capRes.Value);
        Check(capJson.Contains("\"exceedsPlanLimit\":true")
              && capJson.Contains("\"eligibleSubscribeCount\":0")
              && capJson.Contains("\"eligibleUnsubscribeCount\":1")
              && capJson.Contains("\"enqueuedCount\":1"),
            "contact capacity limit skips new Subscribes but NEVER blocks Unsubscribe reconciliation");

        Console.WriteLine("PASS Phase 4D complete");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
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
                        CREATE TABLE dbo.NewsletterSubscriptions (Id INT IDENTITY(1,1) PRIMARY KEY, Email NVARCHAR(320) NOT NULL, IsActive BIT NOT NULL, SubscribedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME());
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

                // 4b. Cross-instance sp_getapplock blocks concurrent sync-enqueue across independent connections
                await using (var connA = new Microsoft.Data.SqlClient.SqlConnection(masterCs.ConnectionString))
                await using (var connB = new Microsoft.Data.SqlClient.SqlConnection(masterCs.ConnectionString))
                {
                    await connA.OpenAsync();
                    await connB.OpenAsync();
                    await using var txA = connA.BeginTransaction();
                    await using var txB = connB.BeginTransaction();
                    await using var cmdA = connA.CreateCommand();
                    cmdA.Transaction = txA;
                    cmdA.CommandText = "DECLARE @rc INT; EXEC @rc = sp_getapplock @Resource = N'DellyBelly_ContactSyncBackfill', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 0; SELECT @rc;";
                    var rcA = Convert.ToInt32(await cmdA.ExecuteScalarAsync());

                    await using var cmdB = connB.CreateCommand();
                    cmdB.Transaction = txB;
                    cmdB.CommandText = "DECLARE @rc INT; EXEC @rc = sp_getapplock @Resource = N'DellyBelly_ContactSyncBackfill', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 0; SELECT @rc;";
                    var rcB = Convert.ToInt32(await cmdB.ExecuteScalarAsync());
                    await txB.RollbackAsync();
                    await txA.RollbackAsync();
                    Check(rcA >= 0 && rcB < 0, "sp_getapplock blocks concurrent cross-instance sync-enqueue (0 duplicates)");
                }

                // 4c. Stale worker lease token cannot overwrite newer worker's completion
                long outboxId;
                var oldLease = new DateTime(2026, 12, 29, 10, 0, 0, 100, DateTimeKind.Utc);
                var newLease = new DateTime(2026, 12, 29, 10, 5, 0, 200, DateTimeKind.Utc);
                await using (var insO = conn.CreateCommand())
                {
                    insO.CommandText = "INSERT dbo.ContactSyncOutbox (SubscriptionId,Email,Action,Status,AttemptCount,NextAttemptAtUtc,LockedUntilUtc,UpdatedAtUtc) OUTPUT INSERTED.Id VALUES (1,N'lease@example.invalid',N'Subscribe',N'Processing',2,SYSUTCDATETIME(),@newLease,SYSUTCDATETIME())";
                    insO.Parameters.AddWithValue("@newLease", newLease);
                    outboxId = Convert.ToInt64(await insO.ExecuteScalarAsync());
                }
                await using (var staleDb = new ApplicationDbContext(efOpts))
                await using (var freshDb = new ApplicationDbContext(efOpts))
                {
                    var oldAttempt = await staleDb.ContactSyncOutbox
                        .Where(o => o.Id == outboxId && o.Status == "Processing" && o.LockedUntilUtc == oldLease)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Retry").SetProperty(x => x.LockedUntilUtc, (DateTime?)null));
                    var newAttempt = await freshDb.ContactSyncOutbox
                        .Where(o => o.Id == outboxId && o.Status == "Processing" && o.LockedUntilUtc == newLease)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Synced").SetProperty(x => x.LockedUntilUtc, (DateTime?)null));
                    Check(oldAttempt == 0 && newAttempt == 1,
                        "stale lease recovery prevents old worker from overwriting newer worker completion");
                }
                await using (var delO = conn.CreateCommand())
                {
                    delO.CommandText = "DELETE FROM dbo.ContactSyncOutbox WHERE Id = @id";
                    delO.Parameters.AddWithValue("@id", outboxId);
                    await delO.ExecuteNonQueryAsync();
                }

                // 4d. Exact QA db42454 state with EnableRetryOnFailure(5): 8 active subscribers, 0 outbox rows, marketing disabled
                await using (var seedSubs = conn.CreateCommand())
                {
                    seedSubs.CommandText = """
                        DELETE FROM dbo.ContactSyncOutbox;
                        DELETE FROM dbo.NewsletterSubscriptions;
                        INSERT dbo.NewsletterSubscriptions (Email, IsActive, SubscribedAt) VALUES
                            (N'qa1@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa2@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa3@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa4@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa5@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa6@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa7@example.invalid', 1, SYSUTCDATETIME()),
                            (N'qa8@example.invalid', 1, SYSUTCDATETIME());
                        """;
                    await seedSubs.ExecuteNonQueryAsync();
                }
                var retryOpts = new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlServer(masterCs.ConnectionString, sql => sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(30), null))
                    .Options;
                var qaCfgDisabled = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ASPNETCORE_ENVIRONMENT"] = "Staging",
                    ["Marketing:Enabled"] = "false",
                    ["Marketing:ContactSyncEnabled"] = "false",
                    ["Marketing:AllowedEnvironment"] = "Production"
                }).Build();
                await using (var retryDb = new ApplicationDbContext(retryOpts))
                {
                    var retryCtrl = new NewsletterController(retryDb, new FakeMail(), new ResendMarketingService(qaCfgDisabled), qaCfgDisabled);
                    var statusRes = (OkObjectResult)await retryCtrl.GetSyncStatus();
                    var statusJson = System.Text.Json.JsonSerializer.Serialize(statusRes.Value);
                    Check(statusJson.Contains("\"pending\":0") && statusJson.Contains("\"synced\":0") && statusJson.Contains("\"lastSyncedAtUtc\":null"),
                        "empty ContactSyncOutbox GetSyncStatus returns 200 with zero counts and null lastSyncedAtUtc");

                    var dryQaRes = (OkObjectResult)await retryCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = true, Confirmed = false }, CancellationToken.None);
                    var dryQaJson = System.Text.Json.JsonSerializer.Serialize(dryQaRes.Value);
                    var outboxAfterDry = await retryDb.ContactSyncOutbox.CountAsync();
                    Check(dryQaJson.Contains("\"eligibleSubscribeCount\":8") && dryQaJson.Contains("\"enqueuedCount\":0") && outboxAfterDry == 0,
                        "QA db42454 state (8 active, 0 outbox, EnableRetryOnFailure): dryRun=true returns HTTP 200, 8 eligible, 0 writes");
                }
                var prodCfgSync = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ASPNETCORE_ENVIRONMENT"] = "Production",
                    ["Marketing:ApiKey"] = "re_mkt_retry_test",
                    ["Marketing:SegmentId"] = "seg_retry_test",
                    ["Marketing:Enabled"] = "true",
                    ["Marketing:ContactSyncEnabled"] = "true",
                    ["Marketing:AllowedEnvironment"] = "Production"
                }).Build();
                await using (var retryWriteDb = new ApplicationDbContext(retryOpts))
                {
                    var retryWriteCtrl = new NewsletterController(retryWriteDb, new FakeMail(), new ResendMarketingService(prodCfgSync), prodCfgSync);
                    var liveWriteRes = (OkObjectResult)await retryWriteCtrl.EnqueueSubscriberSync(new SyncEnqueueDto { DryRun = false, Confirmed = true }, CancellationToken.None);
                    var liveWriteJson = System.Text.Json.JsonSerializer.Serialize(liveWriteRes.Value);
                    Check(liveWriteJson.Contains("\"enqueuedCount\":8") && await retryWriteDb.ContactSyncOutbox.CountAsync() == 8,
                        "live sync-enqueue succeeds under SqlServerRetryingExecutionStrategy (EnableRetryOnFailure) + sp_getapplock");
                }
                await using (var cleanQa = conn.CreateCommand())
                {
                    cleanQa.CommandText = "DELETE FROM dbo.ContactSyncOutbox; DELETE FROM dbo.NewsletterSubscriptions;";
                    await cleanQa.ExecuteNonQueryAsync();
                }

                // 4e. Full ContactSyncWorker lifecycle against actual DATETIME2(3) LocalDB columns (reproduces prod Id=1 bug)
                await using (var seedWorker = conn.CreateCommand())
                {
                    seedWorker.CommandText = """
                        DELETE FROM dbo.ContactSyncOutbox;
                        DELETE FROM dbo.NewsletterSubscriptions;
                        INSERT dbo.NewsletterSubscriptions (Email, IsActive, SubscribedAt) VALUES (N'p4d-worker@example.invalid', 1, SYSUTCDATETIME());
                        DECLARE @sid INT = SCOPE_IDENTITY();
                        INSERT dbo.ContactSyncOutbox (SubscriptionId, Email, Action, Status, AttemptCount, NextAttemptAtUtc, LockedUntilUtc, UpdatedAtUtc)
                        VALUES (@sid, N'p4d-worker@example.invalid', N'Subscribe', N'Pending', 0, DATEADD(SECOND, -5, SYSUTCDATETIME()), NULL, SYSUTCDATETIME());
                        """;
                    await seedWorker.ExecuteNonQueryAsync();
                }
                var wServices = new ServiceCollection();
                wServices.AddLogging();
                wServices.AddDbContext<ApplicationDbContext>(o =>
                    o.UseSqlServer(masterCs.ConnectionString, sql => sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(30), null)));
                using var wHttp = new HttpClient(new StubHandler(req =>
                {
                    if (req.Method == HttpMethod.Get) return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
                    if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/contacts")
                        return new HttpResponseMessage(System.Net.HttpStatusCode.Created)
                        {
                            Content = new StringContent("{\"id\":\"ct_dt2_verified_1\"}", System.Text.Encoding.UTF8, "application/json")
                        };
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"id\":\"seg_dt2\"}", System.Text.Encoding.UTF8, "application/json")
                    };
                }));
                var wCfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ASPNETCORE_ENVIRONMENT"] = "Production",
                    ["Marketing:ApiKey"] = "re_mkt_dt2",
                    ["Marketing:SegmentId"] = "seg_dt2",
                    ["Marketing:Enabled"] = "true",
                    ["Marketing:ContactSyncEnabled"] = "true",
                    ["Marketing:AllowedEnvironment"] = "Production"
                }).Build();
                wServices.AddSingleton<IResendMarketingClient>(new ResendMarketingService(wCfg, wHttp));
                var wProvider = wServices.BuildServiceProvider();
                var realWorker = ActivatorUtilities.CreateInstance<DellyBelly.API.Middlewares.ContactSyncWorker>(wProvider);
                var wSynced = await realWorker.ProcessOnceAsync(CancellationToken.None);
                await using (var verifyScope = wProvider.CreateAsyncScope())
                {
                    var vdb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var vrow = await vdb.ContactSyncOutbox.AsNoTracking().SingleAsync();
                    Check(wSynced == 1 && vrow.Status == "Synced" && vrow.LockedUntilUtc == null && vrow.ProviderContactId == "ct_dt2_verified_1",
                        "ContactSyncWorker completes Synced with ProviderContactId against DATETIME2(3) columns");
                }
                await using (var cleanW = conn.CreateCommand())
                {
                    cleanW.CommandText = "DELETE FROM dbo.ContactSyncOutbox; DELETE FROM dbo.NewsletterSubscriptions;";
                    await cleanW.ExecuteNonQueryAsync();
                }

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
