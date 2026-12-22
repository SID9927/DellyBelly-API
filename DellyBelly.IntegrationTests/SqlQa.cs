using System.Diagnostics;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using System.Security.Claims;
using System.Xml.Linq;
using DellyBelly.API.Authorization;
using DellyBelly.API.Controllers;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class SqlQa
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception("FAIL " + message);
        Console.WriteLine("PASS " + message);
    }

    public static async Task Run(bool runtimeOnly = false, bool phase3 = false, bool wishlistOnly = false, bool reliability = false)
    {
        // There is deliberately no argument, environment or configuration for a server or database.
        var name = "DellyQA" + Guid.NewGuid().ToString("N")[..15];
        void Local(string action, string flags = "")
        {
            using var proc = Process.Start(new ProcessStartInfo("sqllocaldb", $"{action} {name} {flags}")
                { UseShellExecute = false, CreateNoWindow = true })!;
            proc.WaitForExit();
            if (proc.ExitCode != 0) throw new Exception("LocalDB " + action + " failed");
        }
        Local("create", "17.0 -s");
        try
        {
            var server = new SqlConnectionStringBuilder { DataSource = @"(localdb)\" + name,
                IntegratedSecurity = true, InitialCatalog = "master", TrustServerCertificate = true, Pooling = false };
            await using (var master = new SqlConnection(server.ConnectionString))
            {
                await master.OpenAsync();
                await Exec(master, $"CREATE DATABASE [{name}]");
                server.InitialCatalog = name;
                try
                {
                    if (reliability) await ReliabilitySql.Run(server.ConnectionString);
                    else if (wishlistOnly) await WishlistLocks(server.ConnectionString);
                    else if (phase3) await Phase3.Run(server.ConnectionString);
                    else await Test(server.ConnectionString, runtimeOnly);
                }
                finally { await Exec(master, $"DROP DATABASE [{name}]"); }
            }
        }
        finally { Local("stop"); Local("delete"); }
    }

    private static async Task WishlistLocks(string connection)
    {
        await using var owner = new SqlConnection(connection);
        await owner.OpenAsync();
        await Exec(owner, """
            CREATE TABLE dbo.Wishlists(Id int IDENTITY PRIMARY KEY, UserId int NOT NULL,
                ProductId int NOT NULL, AddedAt datetime NOT NULL, UNIQUE(UserId,ProductId));
            CREATE USER WishlistFixture WITHOUT LOGIN;
            GRANT SELECT,INSERT,DELETE ON dbo.Wishlists TO WishlistFixture;
            """);
        async Task<bool> Write(int customer, int? product, bool desired = true)
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer(connection).Options);
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("EXECUTE AS USER='WishlistFixture'");
            var service = new DellyBelly.Application.Services.WishlistService(db);
            return product.HasValue ? await service.ToggleWishlistAsync(customer, product.Value, desired)
                : await service.ClearWishlistAsync(customer);
        }

        Check(await Write(1,1) && !await Write(1,1,false), "restricted wishlist add/remove");
        await Exec(owner, """
            BEGIN TRAN;
            DECLARE @rc int;
            EXEC @rc=sys.sp_getapplock @Resource='Wishlist:1:1', @LockMode='Exclusive', @LockOwner='Transaction';
            IF @rc<0 THROW 52500,'Test lock failed',1;
            """);
        var blocked = Write(1,1);
        try
        {
            var others = await Task.WhenAll(Write(1,2), Write(2,1));
            Check(others.All(x => x) && !blocked.IsCompleted, "wishlist lock isolates one pair");
        }
        finally { await Exec(owner, "ROLLBACK"); }
        Check(await blocked, "wishlist resumes after release");
        await Task.WhenAll(Enumerable.Range(0,8).Select(_ => Write(1,1)));
        Check(Convert.ToInt32(await Exec(owner,"SELECT COUNT(*) FROM dbo.Wishlists")) == 3,
            "wishlist duplicate prevention");
        await Write(1,null);
        Check(Convert.ToInt32(await Exec(owner,"SELECT SUM(UserId) FROM dbo.Wishlists")) == 2,
            "restricted wishlist clear preserves other customer");
    }

    private static async Task<object?> Exec(SqlConnection conn, string sql)
    {
        await using var command = new SqlCommand(sql, conn);
        return await command.ExecuteScalarAsync();
    }

    private static async Task Reject(Func<Task> run, string label, params int[] codes)
    {
        try { await run(); }
        catch (SqlException ex) when (codes.Contains(ex.Number)) { Check(true, label); return; }
        throw new Exception("FAIL accepted " + label);
    }

    private static async Task Test(string connection, bool runtimeOnly)
    {
        var scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../PermissionReview"));
        var deploy = runtimeOnly ? "" : File.ReadAllText(Path.Combine(scripts, "Deploy.sql"));
        var rollback = runtimeOnly ? "" : File.ReadAllText(Path.Combine(scripts, "Rollback.sql"));
        await using var owner = new SqlConnection(connection);
        await owner.OpenAsync();
        await Exec(owner, """
            CREATE USER RuntimeQa WITHOUT LOGIN;
            ALTER ROLE db_datareader ADD MEMBER RuntimeQa;
            ALTER ROLE db_datawriter ADD MEMBER RuntimeQa;
            DECLARE @database sysname=DB_NAME(); EXEC sys.sp_set_session_context N'DellyDatabase',@database;
            EXEC sys.sp_set_session_context N'DellyRuntimeUser',N'RuntimeQa';
            EXEC sys.sp_set_session_context N'DellyWritersStopped',1;
            """);
        if (!runtimeOnly) await Reject(() => Exec(owner, deploy), "missing AdminUsers rejected", 51005);
        await Exec(owner, """
            CREATE TABLE dbo.Customers(Id int PRIMARY KEY, Email nvarchar(200), IsEmailVerified bit);
            INSERT dbo.Customers VALUES(1,'customer@example.invalid',1);
            CREATE TABLE dbo.AdminUsers(
                Id int IDENTITY PRIMARY KEY, FullName nvarchar(150) NOT NULL, Email nvarchar(200) NOT NULL UNIQUE,
                MobileNumber nvarchar(20) NOT NULL DEFAULT '', Role nvarchar(50) NOT NULL,
                PasswordHash nvarchar(500) NOT NULL DEFAULT '', IsActive bit NOT NULL DEFAULT 1,
                IsEmailVerified bit NOT NULL DEFAULT 1, OTP nvarchar(max), OTPExpiry datetime2,
                PasswordResetToken nvarchar(500), PasswordResetTokenExpiry datetime2,
                CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), LastLoginAt datetime2);
            INSERT dbo.AdminUsers(FullName,Email,Role) VALUES
                ('One','staff@example.invalid','staff'),('Two','manager@example.invalid','manager'),
                ('Three','admin@example.invalid','admin'),('Four','super_admin@example.invalid','super_admin');
            """);
        if (runtimeOnly)
        {
            // Minimal, independent synthetic fixture. No deployment scripts or broad runtime roles.
            await Exec(owner, """
                ALTER ROLE db_datareader DROP MEMBER RuntimeQa;
                ALTER ROLE db_datawriter DROP MEMBER RuntimeQa;
                CREATE TABLE dbo.PermissionDefinition(Id smallint IDENTITY PRIMARY KEY, Code varchar(80) UNIQUE);
                CREATE TABLE dbo.AdminPermission(AdminUserId int, PermissionId smallint, GrantedBy int,
                    GrantedUtc datetime2 DEFAULT SYSUTCDATETIME(), PRIMARY KEY(AdminUserId,PermissionId));
                CREATE TABLE dbo.PermissionHistory(Id bigint IDENTITY PRIMARY KEY, ActorId int, TargetId int,
                    PermissionId smallint, Action varchar(8), ChangedUtc datetime2 DEFAULT SYSUTCDATETIME());
                GRANT SELECT ON dbo.Customers TO RuntimeQa;
                GRANT SELECT,UPDATE ON dbo.AdminUsers TO RuntimeQa;
                GRANT SELECT ON dbo.PermissionDefinition TO RuntimeQa;
                GRANT SELECT,INSERT,DELETE ON dbo.AdminPermission TO RuntimeQa;
                GRANT SELECT,INSERT ON dbo.PermissionHistory TO RuntimeQa;
                """);
            foreach (var code in Permissions.All)
            {
                using var insert = new SqlCommand("INSERT dbo.PermissionDefinition(Code) VALUES(@code)",owner);
                insert.Parameters.AddWithValue("@code",code);
                await insert.ExecuteNonQueryAsync();
            }
        }
        else await Exec(owner, deploy);
        Check((int)(await Exec(owner,"SELECT COUNT(*) FROM dbo.PermissionDefinition"))! == 17,"deploy and catalogue");
        if (!runtimeOnly) await Reject(() => Exec(owner,deploy),"duplicate deployment",51004);
        async Task<ApplicationDbContext> Open()
        {
            var ctx = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer(connection, opts => opts.EnableRetryOnFailure()).Options);
            await ctx.Database.OpenConnectionAsync();
            await ctx.Database.ExecuteSqlRawAsync("EXECUTE AS USER='RuntimeQa'");
            return ctx;
        }
        await using var db = await Open();
        var runtime = (SqlConnection)db.Database.GetDbConnection();
        Check((string)(await Exec(runtime, "SELECT STRING_AGG(permission_name,',') FROM sys.fn_my_permissions('dbo.PermissionDefinition','OBJECT') WHERE subentity_name=''"))! == "SELECT","effective catalogue SELECT only");
        foreach (var statement in new[] {"DELETE dbo.PermissionDefinition", "UPDATE dbo.PermissionDefinition SET Code='x'",
            "INSERT dbo.PermissionDefinition(Code) VALUES('x')","UPDATE dbo.PermissionHistory SET ActorId=5","DELETE dbo.PermissionHistory"})
            await Reject(()=>Exec(runtime,statement), "runtime blocked " + statement.Split(' ')[0],229);
        ClaimsPrincipal Actor(int id, string role) => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier,id.ToString()),new Claim(ClaimTypes.Role,role)],"test"));
        var admin = Actor(3,"admin");
        var super = Actor(4,"super_admin");
        var store = new SqlGrantStore(db,new(true));
        var disabled = new SqlGrantStore(db,new(false));
        async Task<int> Save(long version, string[] keys, bool reset=false)
        {
            await using var other = await Open();
            var manager = new PermissionManager(other,new SqlGrantStore(other,new(true)));
            return await manager.Save(admin,1,new(version,"staff",keys,reset));
        }
        Check(await Save(0,["Gallery.View"])==204,"grant");
        await Reject(()=>Exec(runtime,"INSERT dbo.AdminPermission SELECT AdminUserId,PermissionId,GrantedBy,GrantedUtc FROM dbo.AdminPermission"),"duplicate grant",2627,2601);
        using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IGrantStore>(store).BuildServiceProvider();
        foreach (var (id,role,email) in new[] { (1,"customer","customer"), (1,"staff","staff"),
            (2,"manager","manager"), (3,"admin","admin"), (4,"super_admin","super_admin") })
        {
            var principal = Actor(id,role);
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(ClaimTypes.Email,email+"@example.invalid"));
            var validated = new TokenValidatedContext(new DefaultHttpContext { RequestServices = services },
                new AuthenticationScheme("Bearer",null,typeof(JwtBearerHandler)), new JwtBearerOptions()) { Principal=principal };
            await Access.ValidateIdentity(validated);
            Check(validated.Result?.Failure == null &&
                (role != "customer" || !principal.HasClaim(c=>c.Type==Permissions.Claim)) &&
                (role != "staff" || principal.HasClaim(Permissions.Claim,"Gallery.View")),role+" SQL identity and grants");
        }
        Check(await Save((await store.Read(1)).Revision,["Gallery.View","Gallery.Delete"])==403,
            "permanent deletion cannot be granted");
        var current = await store.Read(1);
        Check(current.Extras.SequenceEqual(["Gallery.View"]) && await Save(0,[])==409,"read and stale conflict");
        Check(await Save(current.Revision,[])==204 && (await store.Read(1)).Extras.Length==0,"individual revoke");
        var revision = (await store.Read(1)).Revision;
        var raced = await Task.WhenAll(Save(revision,["Gallery.View"]),Save(revision,["Products.View"]));
        Check(raced.Order().SequenceEqual([204,409]),"concurrent writers: 204 + 409");
        Check(await Save((await store.Read(1)).Revision,[],true)==204 && (await store.Read(1)).Extras.Length==0,"reset");
        var history = await store.History(1);
        Check(history.Count==5 && history.First().Action=="Reset","append-only history");
        await Exec(owner,"ALTER TABLE dbo.PermissionHistory ADD CONSTRAINT QA_Fail CHECK (Action <> 'Grant' OR Id < 6)");
        await Reject(()=>Save((long)history[0].Id,["Products.View"]),"injected history failure",547);
        Check((await store.Read(1)).Extras.Length==0 && (await store.History(1)).Count==5,"grant and audit rollback together");
        await Exec(owner,"ALTER TABLE dbo.PermissionHistory DROP CONSTRAINT QA_Fail");
        Check(await Save(history[0].Id,["Gallery.View"])==204,"regrant");
        Check((await disabled.Authenticate(db,1,"staff","staff@example.invalid",default))?.Length==0,"disabled role-only");
        Check((await store.Authenticate(db,1,"staff","staff@example.invalid",default))?.Single()=="Gallery.View","unchanged grants resume");
        var users = new AdminUsersController(db,new FakeMail(),new PermissionManager(db,disabled))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = super, RequestServices = new ServiceCollection().AddSingleton<PermissionChanges>().BuildServiceProvider() } }
        };
        Check(await Save((await store.Read(1)).Revision,["Gallery.View"])==204,"grant before deactivation");
        await users.ToggleStatus(1);
        Check(await store.Authenticate(db,1,"staff","staff@example.invalid",default)==null &&
            await Save((await store.Read(1)).Revision,["Gallery.View"])==403,"inactive denied");
        await users.ToggleStatus(1);
        Check((await store.Read(1)).Extras.Length==0,"reactivated with defaults");
        revision = (await store.Read(1)).Revision;
        var raceSave = Save(revision,["Gallery.View"]);
        var change = users.Update(1,new AdminUser { FullName="One",Email="staff@example.invalid",Role="manager",IsActive=true });
        await Task.WhenAll(raceSave,change);
        Check(change.Result is OkObjectResult && raceSave.Result is 204 or 409 &&
            (await store.Read(1)).Extras.Length==0 && await Save(revision,[])==409,"role-change race and stale grants");
        if (runtimeOnly) return;
        await Plans(owner);
        var before = (int)(await Exec(owner,"SELECT COUNT(*) FROM dbo.PermissionHistory"))!;
        var archive = (string)(await Exec(owner,rollback))!;
        Check(archive.StartsWith("DellyPermissionArchive_") && archive.All(ch=>char.IsAsciiLetterOrDigit(ch)||ch=='_'),"archive identifier");
        Check((int)(await Exec(owner,$"SELECT COUNT(*) FROM [{archive}].PermissionHistory"))! == before,"DBA history preserved");
        foreach (var table in new[]{"PermissionDefinition","AdminPermission","PermissionHistory"})
        {
            await Reject(()=>Exec(runtime,$"SELECT * FROM [{archive}].{table}"),"archive read denied",229);
            await Reject(()=>Exec(runtime,$"DELETE [{archive}].{table}"),"archive delete denied",229);
        }
        await Exec(owner,deploy);
        Check((await store.Read(1)).Extras.Length==0 && (await store.History(1)).Count==0,"fresh deployment empty");
        await Reject(()=>Exec(runtime,$"SELECT * FROM [{archive}].PermissionHistory"),"archive still private",229);
        await Exec(owner, rollback);
        Check(true,"second rollback");
    }

    private static async Task Plans(SqlConnection db)
    {
        await Exec(db,"""
            INSERT dbo.AdminUsers(FullName, Email, Role)
            SELECT TOP (2000) 'Fixture', CONCAT(ROW_NUMBER() OVER(ORDER BY (SELECT NULL)),'@example.invalid'), 'staff'
                FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            INSERT dbo.AdminPermission(AdminUserId,PermissionId,GrantedBy)
                SELECT Id,2,3 FROM dbo.AdminUsers WHERE Id>4;
            INSERT dbo.PermissionHistory(ActorId,TargetId,PermissionId,Action)
                SELECT GrantedBy,AdminUserId,PermissionId,'Grant' FROM dbo.AdminPermission;
            """);
        var reads = new List<string>();
        db.InfoMessage += (_,e) => { foreach (SqlError msg in e.Errors)
            if (msg.Message.Contains("logical reads")) reads.Add(msg.Message.Split(", physical")[0]); };
        foreach(var query in new[]{
            "SELECT COALESCE(p.Code,'') FROM dbo.AdminUsers u LEFT JOIN dbo.AdminPermission g ON u.Id=g.AdminUserId LEFT JOIN dbo.PermissionDefinition p ON p.Id=g.PermissionId WHERE u.Id=101 AND u.IsActive=1 AND u.IsEmailVerified=1 AND u.Role='staff' AND u.Email='97@example.invalid'",
            "SELECT TOP(100) h.Id,h.ActorId,h.TargetId,p.Code,h.Action,h.ChangedUtc FROM dbo.PermissionHistory h LEFT JOIN dbo.PermissionDefinition p ON p.Id=h.PermissionId WHERE h.TargetId=101 ORDER BY h.Id DESC"})
        {
            reads.Clear();
            await using var cmd = new SqlCommand("SET STATISTICS IO ON; SET STATISTICS XML ON; "+query+"; SET STATISTICS XML OFF; SET STATISTICS IO OFF;",db);
            var ops = new List<string>();
            await using (var r=await cmd.ExecuteReaderAsync())
            {
                do { while(await r.ReadAsync())
                {
                    var value=r.GetValue(0).ToString()!;
                    if (value.Contains("<ShowPlanXML")) ops.AddRange(XDocument.Parse(value).Descendants()
                        .Where(x=>x.Name.LocalName=="RelOp").Select(x=>(string)x.Attribute("PhysicalOp")!));
                }} while(await r.NextResultAsync());
            }
            Console.WriteLine("Plan " + string.Join(", ",ops)+" | "+string.Join(" | ",reads));
        }
    }
}
