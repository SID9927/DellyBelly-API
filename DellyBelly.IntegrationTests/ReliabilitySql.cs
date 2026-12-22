using DellyBelly.API.Authorization;
using DellyBelly.API.Middlewares;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using DellyBellyAPI.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Diagnostics;
using System.Text.Json;

internal static class ReliabilitySql
{
    public static async Task Run(string connection)
    {
        static void Assert(bool success, string label)
        {
            if (!success) throw new Exception("FAIL " + label);
            Console.WriteLine("PASS " + label);
        }
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();
        const string email = "test@example.invalid";
        var expiry = DateTimeHelper.GetIndianTime().AddMinutes(10);
        db.Customers.Add(new Customer { Email=email, FullName="Test", PhoneNumber="", Address="", OTP="123456",
            OTPExpiry=expiry, PasswordResetToken="fixture", PasswordResetTokenExpiry=expiry });
        db.AdminUsers.Add(new AdminUser { Email=email, FullName="Test", CreatedAt=DateTime.UtcNow, OTP="123456",
            OTPExpiry=expiry, PasswordResetToken="fixture", PasswordResetTokenExpiry=expiry });
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().Build();
        var limits = new AttemptLimits(config);
        var mail = new FakeMail();
        using var memory = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        foreach (bool staff in new[] { false, true })
        foreach (bool reset in new[] { false, true })
        {
            var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> Consume()
            {
                await using var ctx = new ApplicationDbContext(options);
                await barrier.Task;
                var admin = new AuthController(ctx, mail, config, limits);
                var customer = new CustomerAuthController(ctx, mail, config, memory, new TestGoogle(), new MailboxChallenges(config), limits);
                IActionResult response;
                if (reset)
                    response = staff ? await admin.ResetPassword(new("fixture","Example-password-123"))
                        : await customer.ResetPassword(new("fixture","Example-password-123"));
                else
                    response = staff ? await admin.VerifyOtp(new(email,"123456"))
                        : await customer.VerifyOtp(new(email,"123456"));
                return response is OkObjectResult;
            }
            var calls = Enumerable.Range(0,3).Select(_ => Consume()).ToArray();
            barrier.SetResult();
            Assert((await Task.WhenAll(calls)).Count(ok => ok)==1, $"single consume staff={staff} reset={reset}");
        }

        // Same open connection, same metadata, same row count. Measure SQL operations, not HTTP latency.
        await db.Database.OpenConnectionAsync();
        var sql = (SqlConnection)db.Database.GetDbConnection();
        sql.StatisticsEnabled = true;
        ApiLog Row() => new() { Method="GET", Path="api/products/paged", RequestTime=DateTime.UtcNow,
            ResponseTime=DateTime.UtcNow, StatusCode=200, Duration="2 ms" };
        async Task<double> Save(int batch, int count)
        {
            sql.ResetStatistics();
            var sw = Stopwatch.StartNew();
            for (int i=0; i<count; i+=batch)
            {
                db.ApiLogs.AddRange(Enumerable.Range(0,batch).Select(_=>Row()));
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
            }
            sw.Stop();
            if (count==96) Console.WriteLine($"LOG rows={count} batch={batch} ms={sw.Elapsed.TotalMilliseconds:F2} trips={sql.RetrieveStatistics()["ServerRoundtrips"]}");
            return sw.Elapsed.TotalMilliseconds;
        }
        await Save(1,1);
        await Save(32,32);
        for (var i=0;i<3;i++) { await Save(1,96); await Save(32,96); }

        for(int i=0;i<8;i++) db.Galleries.Add(new Gallery { FileName="test.webp", IsActive=false, Data=new byte[128*1024] });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var gallery = new GalleryController(new DellyBelly.Application.Services.GalleryService(db),db);
        foreach (var compact in new[]{false,true,false,true,false,true,false,true})
        {
            sql.ResetStatistics();
            long before=GC.GetTotalAllocatedBytes(true);
            var sw=Stopwatch.StartNew();
            var response=(OkObjectResult)await gallery.Internal(compact);
            var bytes=JsonSerializer.SerializeToUtf8Bytes(response.Value,JsonSerializerOptions.Web).Length;
            sw.Stop();
            var allocated=GC.GetTotalAllocatedBytes(true)-before;
            Console.WriteLine($"MEDIA compact={compact} bytes={bytes} alloc={allocated} ms={sw.Elapsed.TotalMilliseconds:F2} trips={sql.RetrieveStatistics()["ServerRoundtrips"]}");
        }

        var hostBuilder=Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        hostBuilder.Services.AddLogging();
        var fail = false;
        hostBuilder.Services.AddDbContext<ApplicationDbContext>(o =>
        {
            if (fail) throw new InvalidOperationException("synthetic persistence failure");
            o.UseSqlServer(connection);
        });
        hostBuilder.Services.AddSingleton<OperationalLogs>();
        hostBuilder.Services.AddHostedService(sp=>sp.GetRequiredService<OperationalLogs>());
        using var host=hostBuilder.Build();
        var worker=host.Services.GetRequiredService<OperationalLogs>();
        var original=await db.ApiLogs.CountAsync();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        long lost = 0;
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "api.logs.lost") l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, n, _, _) => Interlocked.Add(ref lost, n));
        listener.Start();
        for(int i=0;i<513;i++) worker.Enqueue(Row());
        Assert(lost == 1, "bounded queue reports overflow");
        fail = true;
        await worker.Persist([Row()], false, default);
        Assert(lost == 2, "database failure observable");
        fail = false;
        await worker.Persist([Row()], true, default);
        Assert(await db.ApiLogs.CountAsync()==original+1, "mandatory bypasses full queue after recovery");
        await host.StartAsync();
        await host.StopAsync();
        Assert(await db.ApiLogs.CountAsync()==original+513,"shutdown flushes multiple log batches");
    }
}
