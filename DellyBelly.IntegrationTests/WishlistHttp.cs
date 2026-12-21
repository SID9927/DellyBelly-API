using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using DellyBelly.API.Authorization;
using DellyBelly.Application.Interfaces;
using DellyBelly.Application.Services;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

// Called exclusively from the disposable Phase3 fixture.
internal static class WishlistHttp
{
    public static async Task Run(string connection)
    {
        var b = WebApplication.CreateBuilder();
        b.Configuration.Sources.Clear();
        b.Configuration.AddInMemoryCollection();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(48));
        b.Configuration["Jwt:Secret"] = secret;
        b.Configuration["Jwt:Issuer"] = b.Configuration["Jwt:Audience"] = "fixture";
        // One isolated open connection shared by sequential benchmark requests only.
        await using var sql = new Microsoft.Data.SqlClient.SqlConnection(connection);
        await sql.OpenAsync();
        b.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(sql));
        b.Services.AddControllers().AddApplicationPart(typeof(Access).Assembly);
        AuthSetup.Register(b);
        var previous = true;
        b.Services.AddScoped<IWishlistService>(sp => previous
            ? new Previous(sp.GetRequiredService<ApplicationDbContext>())
            : new WishlistService(sp.GetRequiredService<ApplicationDbContext>()));
        await using var app = b.Build();
        var server = new List<double>();
        app.Use(async (_,next) =>
        {
            var sw = Stopwatch.StartNew();
            await next();
            lock (server) server.Add(sw.Elapsed.TotalMilliseconds);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var jwt = new JwtSecurityToken("fixture","fixture",
            [new("sub","1"),new("role","customer"),new("email","qa@example.invalid")],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(secret)), "HS256"));
        client.DefaultRequestHeaders.Authorization = new("Bearer",new JwtSecurityTokenHandler().WriteToken(jwt));
        // Interleave warm samples so one version does not get an entire quiet/busy interval.
        var samples = new List<(bool Legacy,double Http,double Api)>();
        foreach (var legacy in new[]{true,false})
        {
            previous=legacy;
            var start=Stopwatch.StartNew();
            using var result=await client.PostAsync("/api/wishlist/toggle/1"+(legacy?"":"?desired=false"),null);
            result.EnsureSuccessStatusCode();
            Console.WriteLine($"WISH first previous={legacy} HTTP={start.Elapsed.TotalMilliseconds:F2}");
        }
        for(int i=0;i<60;i++)
        {
            foreach (var legacy in i%2==0 ? new[]{true,false} : new[]{false,true})
            {
                previous=legacy;
                // Use distinct fixture products so both implementations alternate add/remove.
                var route=legacy ? "/api/wishlist/toggle/1" : "/api/wishlist/toggle/2?desired="+(i%2==0);
                var sw=Stopwatch.StartNew();
                using var result=await client.PostAsync(route,null);
                result.EnsureSuccessStatusCode();
                sw.Stop();
                var expected=samples.Count+3;
                for(var wait=0;wait<100;wait++)
                {
                    lock(server) if(server.Count>=expected) break;
                    await Task.Delay(1);
                }
                lock(server) samples.Add((legacy,sw.Elapsed.TotalMilliseconds,server[expected-1]));
            }
        }
        foreach(var group in samples.GroupBy(x=>x.Legacy))
            Console.WriteLine($"WISH previous={group.Key} warmHTTP={group.Select(x=>x.Http).Order().ElementAt(30):F2} warmAPI={group.Select(x=>x.Api).Order().ElementAt(30):F2}");
        await app.StopAsync();

    }

    private sealed class Previous(ApplicationDbContext db) : IWishlistService
    {
        public Task<bool> ToggleWishlistAsync(int userId,int productId,bool? desired=null) =>
            db.ForCustomer(userId,async () =>
            {
                var existing = await db.Wishlists.FirstOrDefaultAsync(w=>w.UserId==userId && w.ProductId==productId);
                if(existing!=null) db.Wishlists.Remove(existing);
                else db.Wishlists.Add(new Wishlist {UserId=userId,ProductId=productId,AddedAt=DateTime.UtcNow});
                await db.SaveChangesAsync();
                return existing==null;
            });
        public Task<IEnumerable<Wishlist>> GetUserWishlistAsync(int userId) => throw new NotSupportedException();
        public Task<bool> IsInWishlistAsync(int userId,int productId) => throw new NotSupportedException();
        public Task<bool> ClearWishlistAsync(int userId) => throw new NotSupportedException();
    }
}
