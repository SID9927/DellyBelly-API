using System.Diagnostics;
using System.Data.Common;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DellyBelly.Application.Services;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBellyAPI.Controllers;
using DellyBellyAPI.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class Phase3
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }

    private sealed class Capture : DbCommandInterceptor
    {
        public bool Active;
        public string Query = "";
        public SqlParameter[] Params = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Active)
            {
                Query = command.CommandText;
                Params = command.Parameters.Cast<SqlParameter>().Select(p => (SqlParameter)((ICloneable)p).Clone()).ToArray();
            }
            return base.ReaderExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    public static async Task Run(string connection)
    {
        var capture = new Capture();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection)
            .AddInterceptors(capture).Options;
        await using var db = new ApplicationDbContext(options);
        await db.Database.OpenConnectionAsync();
        // Only in the newly created disposable database, never application startup.
        await db.Database.EnsureCreatedAsync();

        db.Categories.Add(new Category { Name="Cakes", Description="Fixture" });
        db.Customers.Add(new Customer { FullName="Fixture", Email="qa@example.invalid", IsEmailVerified=true, Address="", PhoneNumber="" });
        await db.SaveChangesAsync();
        for (int i=1; i<=8; i++) db.Ingredients.Add(new Ingredient { Name="Ingredient "+i, CategoryId=1 });
        await db.SaveChangesAsync();
        db.Products.AddRange(Enumerable.Range(1,1000).Select(i=>new Product {
            CategoryId=1, Name="Cake "+(i%40), Description="Synthetic", Price=100.25m+i%10, Stock=i%5 }));
        await db.SaveChangesAsync();
        foreach (var i in Enumerable.Range(1,6))
        {
            db.Images.Add(new ImageEntity { FileName=i+".webp", Source="Product", ProductId=1, Data=new byte[65536] });
            db.ProductIngredients.Add(new ProductIngredient { ProductId=1, IngredientId=i });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var sql=(SqlConnection)db.Database.GetDbConnection();
        sql.StatisticsEnabled=true;
        var api=new ProductsController(new ProductService(db),db);

        // Replay each captured, parameterized SELECT with actual SQL Server plan instrumentation.
        async Task Profile(string label)
        {
            var logical=new List<long>();
            var cpu=new List<long>();
            var duration=new List<long>();
            var operations=new HashSet<string>();
            for (int run=0;run<5;run++)
            {
                using var cmd=new SqlCommand("SET STATISTICS XML ON; "+capture.Query+"; SET STATISTICS XML OFF;",sql);
                foreach(var p in capture.Params) cmd.Parameters.Add((SqlParameter)((ICloneable)p).Clone());
                await using var results=await cmd.ExecuteReaderAsync();
                do
                {
                    while(await results.ReadAsync())
                    {
                        if(results.FieldCount!=1 || results.GetValue(0) is not string xml || !xml.Contains("<ShowPlanXML")) continue;
                        var plan=XDocument.Parse(xml);
                        var timer=plan.Descendants().First(x=>x.Name.LocalName=="QueryTimeStats");
                        cpu.Add((long)timer.Attribute("CpuTime")!);
                        duration.Add((long)timer.Attribute("ElapsedTime")!);
                        logical.Add(plan.Descendants().Where(x=>x.Name.LocalName=="RunTimeCountersPerThread")
                            .Sum(x=>((long?)x.Attribute("ActualLogicalReads")??0)+((long?)x.Attribute("ActualLobLogicalReads")??0)));
                        foreach(var op in plan.Descendants().Where(x=>x.Name.LocalName=="RelOp"))
                            operations.Add((string)op.Attribute("PhysicalOp")!);
                    }
                } while(await results.NextResultAsync());
            }
            Check(logical.Count==5,"actual plans "+label);
            Console.WriteLine($"BENCH {label} median reads incl LOB={logical.Order().ElementAt(2)} CPUms={cpu.Order().ElementAt(2)} elapsedMs={duration.Order().ElementAt(2)} {string.Join(",",operations)}");
        }
        capture.Active=true;
        await new ProductService(db).GetByIdAsync(1);
        await Profile("old");
        var times=new List<double>();
        for(int i=0;i<=9;i++)
        {
            sql.ResetStatistics();
            var sw=Stopwatch.StartNew();
            var value=((OkObjectResult)await api.GetById(1)).Value;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
            sw.Stop();
            if(i>0) times.Add(sw.Elapsed.TotalMilliseconds);
            if(i==9)
            {
                var stats=sql.RetrieveStatistics();
                Console.WriteLine($"BENCH medianMs={times.Order().ElementAt(4):F2} bytes={stats["BytesReceived"]} trips={stats["ServerRoundtrips"]} payload={bytes.Length} hash={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12]}");
            }
        }
        capture.Active=false;
        await Profile("new");
        Check(await api.SetPrimaryImage(1,4) is OkResult && await db.Images.AsNoTracking()
            .Where(x=>x.Id==4 && x.UploadedAt.Year==1970 && x.Data != null && x.Data.Length==65536).AnyAsync(),"primary image keeps binary");
        db.ChangeTracker.Clear();
        var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../Database/Phase3"));
        string Script(string name) => File.ReadAllText(Path.Combine(folder,name)).Replace("db42454",sql.Database);
        async Task<object?> Execute(string command)
        {
            using var cmd=new SqlCommand(command,sql);
            await using var reader=await cmd.ExecuteReaderAsync();
            object? first=null;
            do
            {
                while(await reader.ReadAsync()) first ??= reader.GetValue(0);
            } while(await reader.NextResultAsync());
            return first;
        }
        var deploy=Script("02_Conditional_Uniqueness.sql");
        var rollback=Script("03_Rollback.sql");
        await Execute($"""
            EXEC sys.sp_set_session_context N'DellyDatabase',N'{sql.Database}';
            EXEC sys.sp_set_session_context N'DellyWritersStopped',1;
            EXEC sys.sp_set_session_context N'DellyRuntimeUser',N'SyntheticUser';
            CREATE USER SyntheticUser WITHOUT LOGIN;
            """);
        await Execute(File.ReadAllText(Path.Combine(folder,"../../PermissionReview/Deploy.sql")));
        await Execute(Script("01_QA_Assessment.sql"));
        Check(true,"assessment executed in disposable fixture");
        await Execute("INSERT dbo.Wishlists(UserId,ProductId,AddedAt) VALUES(1,1,GETDATE()),(1,1,GETDATE())");
        try { await Execute(deploy); throw new Exception("FAIL conflict"); }
        catch(SqlException e) when(e.Number==52104) { Check(true,"duplicate preflight"); }
        await Execute("DELETE dbo.Wishlists");
        async Task Replacement(string mode)
        {
            await With(ctx=>Addresses(ctx).AddAddress(new("Home","Original",true)));
            await With(ctx=>Addresses(ctx).AddAddress(new("Home","Replacement",false)));
            var replacement = await db.CustomerAddresses.MaxAsync(x=>x.Id);
            await With(ctx=>Addresses(ctx).SetDefaultAddress(replacement));
            Check(await db.CustomerAddresses.Where(x=>x.IsDefault).Select(x=>x.Id).SingleAsync()==replacement,
                mode+" replace default");
            await Execute("ALTER TABLE dbo.CustomerAddresses ADD CONSTRAINT TestFault CHECK(AddressText<>N'InjectedFailure')");
            try
            {
                await With(ctx=>Addresses(ctx).AddAddress(new("Home","InjectedFailure",true)));
                throw new Exception("FAIL address failure not raised");
            }
            catch(DbUpdateException e) when(e.InnerException is SqlException { Number:547 }) {}
            Check(await db.CustomerAddresses.Where(x=>x.IsDefault).Select(x=>x.Id).SingleAsync()==replacement,
                mode+" previous default restored on failed insert");
            await Execute("ALTER TABLE dbo.CustomerAddresses DROP CONSTRAINT TestFault");
        }
        await Replacement("before index");
        await Execute(deploy);
        await Execute(deploy);
        await Replacement("after index");
        Check((int)(await Execute("SELECT COUNT(*) FROM sys.indexes WHERE name LIKE 'UX_Phase3_%'"))! == 2,"idempotent deployment");
        try { await Execute("INSERT dbo.Wishlists(UserId,ProductId,AddedAt) VALUES(1,1,GETDATE()),(1,1,GETDATE())"); throw new Exception("FAIL unique"); }
        catch(SqlException e) when(e.Number==2601) { Check(true,"unique pair enforced"); }
        async Task<T> With<T>(Func<ApplicationDbContext,Task<T>> run)
        {
            await using var ctx=new ApplicationDbContext(options);
            return await run(ctx);
        }
        // Compare the previous two write paths on this same open, synthetic connection.
        await Execute("INSERT dbo.Wishlists(UserId,ProductId,AddedAt) SELECT 1,Id,GETDATE() FROM dbo.Products WHERE Id>10");
        var reads=0; var cpu=0; var elapsed=0; var samples=0;
        sql.InfoMessage+=(_,args)=>{
            foreach(SqlError error in args.Errors)
            {
                foreach(Match m in Regex.Matches(error.Message,@"logical reads (\d+)")) { reads+=int.Parse(m.Groups[1].Value); samples++; }
                foreach(Match m in Regex.Matches(error.Message,@"CPU time = (\d+) ms,  elapsed time = (\d+) ms"))
                { cpu+=int.Parse(m.Groups[1].Value); elapsed+=int.Parse(m.Groups[2].Value); }
            }
        };
        await Execute("SET STATISTICS IO ON; SET STATISTICS TIME ON;");
        foreach(var mode in new[]{"phase2","phase3","desired"})
        {
            var durations=new List<double>();
            var trips=new List<long>();
            int sqlReads=0, sqlCpu=0, sqlTime=0;
            for(var i=0;i<22;i++)
            {
                db.ChangeTracker.Clear();
                async Task<bool> Previous()
                {
                    var row=await db.Wishlists.FirstOrDefaultAsync(x=>x.UserId==1 && x.ProductId==1);
                    if(row==null) db.Wishlists.Add(new Wishlist { UserId=1,ProductId=1,AddedAt=DateTime.UtcNow });
                    else db.Wishlists.Remove(row);
                    await db.SaveChangesAsync();
                    return row==null;
                }
                var svc=new WishlistService(db);
                reads=cpu=elapsed=samples=0;
                sql.ResetStatistics();
                var clock=Stopwatch.StartNew();
                var added=mode switch {
                    "phase2"=>await Previous(),
                    "phase3"=>await db.ForCustomer(1,Previous),
                    _=>await svc.ToggleWishlistAsync(1,1,i%2==0)
                };
                var body=JsonSerializer.SerializeToUtf8Bytes(new {isAdded=added});
                clock.Stop();
                if(added!=(i%2==0)) throw new Exception("FAIL membership");
                if(i==0) Console.WriteLine($"WISH {mode} firstMs={clock.Elapsed.TotalMilliseconds:F2} bytes={body.Length}");
                if(i>=2)
                {
                    durations.Add(clock.Elapsed.TotalMilliseconds);
                    trips.Add((long)sql.RetrieveStatistics()["ServerRoundtrips"]!);
                    sqlReads+=reads;sqlCpu+=cpu;sqlTime+=elapsed;
                }
            }
            Console.WriteLine($"WISH {mode} medianMs={durations.Order().ElementAt(10):F2} avgTrips={trips.Average()} reads20={sqlReads} cpu20={sqlCpu} elapsed20={sqlTime} samples={samples}");
        }
        await Execute("SET STATISTICS IO OFF; SET STATISTICS TIME OFF;");
        await WishlistHttp.Run(connection);
        await Execute("DELETE dbo.Wishlists WHERE ProductId>10");
        var repeated=await Task.WhenAll(Enumerable.Range(0,8).Select(i=>With(ctx=>new WishlistService(ctx).ToggleWishlistAsync(1,1+i%2,true))));
        Check(repeated.All(x=>x) && await db.Wishlists.CountAsync()==2,"wishlist duplicate and parallel desired writes");
        await With(ctx=>new WishlistService(ctx).ClearWishlistAsync(1));
        Check(!await db.Wishlists.AnyAsync(),"wishlist clear");
        var toggles=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>With(ctx=>new WishlistService(ctx).ToggleWishlistAsync(1,1))));
        Check(toggles.Count(x=>x)==2 && !await db.Wishlists.AnyAsync(),"concurrent wishlist toggles");
        CustomerAddressController Addresses(ApplicationDbContext ctx) => new(ctx) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                    [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier,"1")],"qa")) } } };
        await Task.WhenAll(Enumerable.Range(0,5).Select(i=>With(ctx=>Addresses(ctx).AddAddress(new("Home","Test "+i,true)))));
        Check(await db.CustomerAddresses.CountAsync(x=>x.IsDefault)==1,"concurrent defaults");
        var current=await db.CustomerAddresses.Where(x=>x.IsDefault).Select(x=>x.Id).SingleAsync();
        await With(ctx=>Addresses(ctx).DeleteAddress(current));
        Check(await db.CustomerAddresses.CountAsync(x=>x.IsDefault)==1,"atomic default reassignment");
        ProductsController Controller(ApplicationDbContext ctx)=>new(new ProductService(ctx),ctx);
        CreateProductDto Input(string name,params int[] keys)=>new() { Name=name, Description="Test", Price=45.25m, CategoryId=1, IngredientIds=keys.ToList() };
        foreach(var create in new[]{true,false})
        {
            try
            {
                await With(ctx=>create ? Controller(ctx).Create(Input("Invalid",9999)) : Controller(ctx).Update(1,Input("Invalid",9999)));
                throw new Exception("FAIL missing FK");
            }
            catch(DbUpdateException) {}
            Check(!await db.Products.AnyAsync(x=>x.Name=="Invalid") && await db.ProductIngredients.CountAsync(x=>x.ProductId==1)==6,"failed write atomic "+create);
        }
        var result=(CreatedAtActionResult)await With(ctx=>Controller(ctx).Create(Input("Test",1,1,2)));
        var id=((Product)result.Value!).Id;
        Check(await db.ProductIngredients.CountAsync(x=>x.ProductId==id)==2,"duplicate link normalization");
        await Task.WhenAll(With(ctx=>Controller(ctx).Update(id,Input("A",2,3))),With(ctx=>Controller(ctx).Update(id,Input("B",4,5))));
        var saved=await db.Products.Include(x=>x.ProductIngredients).SingleAsync(x=>x.Id==id);
        Check(saved.ProductIngredients!.Select(x=>x.IngredientId).Order().SequenceEqual(saved.Name=="A"?new[]{2,3}:new[]{4,5}),"no overlapping edit fragments");
        await db.Products.Where(p=>p.Id==2).ExecuteUpdateAsync(set=>set.SetProperty(p=>p.IsAvailable,false));
        var service=new ProductService(db);
        Check(!(await service.GetPagedAsync(1,100,sortBy:"low-high",search:"Cake 2")).Items.Any(x=>x.Id==2)
            && (await service.GetPagedAsync(1,12,category:"cakes",search:"CAKE 2",menu:true)).Items.Any(x=>x.Id==2),
            "availability and search");
        Check((await service.GetPagedAsync(1,5,category:"Cakes",menu:true,exactCategory:true)).Items.Count()==5,"related cards");
        Check((await service.GetPagedAsync(int.MaxValue,12)).Items.Count()==0,"page overflow");
        var page=await service.GetPagedAsync(1,12,menu:true);
        var next=await service.GetPagedAsync(2,12,menu:true);
        Check(page.Items.Concat(next.Items).Select(x=>x.Id).SequenceEqual(Enumerable.Range(1,24)), "stable pages");
        var all=await service.GetAllAsync();
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReferenceHandler=System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles };
        Console.WriteLine($"BENCH catalogue JSON {JsonSerializer.SerializeToUtf8Bytes(all,json).Length} page {JsonSerializer.SerializeToUtf8Bytes(page,json).Length}");
        await Execute("UPDATE dbo.Products SET Name=N'Caf\u00e9 \u0915\u0947\u0915',Description=N'\u5de7\u514b\u529b' WHERE Id=3");
        foreach (var term in new[]{"CAF\u00c9","\u0915\u0947\u0915","\u5de7\u514b\u529b"})
            Check((await service.GetPagedAsync(1,12,search:term,menu:true)).Items.Single().Id==3,"multilingual name or description");
        foreach (var sort in new[]{"low-high","high-low"})
        {
            var first=(await service.GetPagedAsync(1,12,sortBy:sort,menu:true)).Items;
            var second=(await service.GetPagedAsync(2,12,sortBy:sort,menu:true)).Items;
            var expected=sort=="low-high"?all.OrderBy(p=>p.Price):all.OrderByDescending(p=>p.Price);
            Check(first.Concat(second).Select(p=>p.Id).SequenceEqual(expected.ThenBy(p=>p.Id).Take(24).Select(p=>p.Id)),sort+" stable ties");
        }
        await Execute(rollback);
        await Execute("CREATE UNIQUE INDEX ExistingPair ON dbo.Wishlists(ProductId,UserId)");
        await Execute(deploy);
        await Execute(rollback);
        Check((int)(await Execute("SELECT COUNT(*) FROM sys.indexes WHERE name LIKE 'UX_Phase3_%' OR name='ExistingPair'"))! == 1 &&
            (int)(await Execute("SELECT COUNT(*) FROM sys.indexes WHERE name='ExistingPair'"))! ==1,"rollback preserves equivalent index");
    }
}
