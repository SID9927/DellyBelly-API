// Run with dotnet run --project DellyBelly.IntegrationTests. No application settings or outbound mail.
using DellyBelly.API.Authorization;
using DellyBelly.API.Middlewares;
using DellyBelly.Application.Interfaces;
using DellyBelly.Application.Services;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

if (args is ["--otp-restart", var folder, var operation])
{
    var settings = new ConfigurationBuilder().AddInMemoryCollection().Build();
    settings["Mailbox:Directory"] = folder;
    var challenges = new MailboxChallenges(settings);
    var identity = new GoogleIdentity("fixture","fixture@example.invalid","","",false);
    var result = challenges.Process(identity, "123456", operation == "issue");
    if (result != (operation != "replay")) throw new Exception("Unexpected OTP restart result");
    return;
}
if (args is ["--phase4d-builder-sql"])
{
    await Phase4DBuilder.RunSql();
    return;
}
if (args is ["--phase4d-builder"])
{
    await Phase4DBuilder.Run();
    return;
}
if (args is ["--phase4d-sql"])
{
    await Phase4D.RunSql();
    return;
}
if (args is ["--phase4d"])
{
    await Phase4D.Run();
    return;
}
if (args is ["--reliability-qa"])
{
    await SqlQa.Run(reliability: true);
    return;
}
if (args is ["--wishlist-qa"])
{
    await SqlQa.Run(wishlistOnly: true);
    return;
}
if (args is ["--phase3"])
{
    await SqlQa.Run(phase3: true);
    return;
}
if (args is ["--runtime-qa"])
{
    await SqlQa.Run(runtimeOnly: true);
    return;
}
if (args.Contains("--sql-qa"))
{
    await SqlQa.Run();
    return;
}
await ImageRegression.Run();
var shared = Directory.CreateTempSubdirectory("DellyOtpRestart").FullName;
foreach (var step in new[] { "issue", "consume", "replay" })
{
    var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
        start.ArgumentList.Add(typeof(FakeMail).Assembly.Location);
    start.ArgumentList.Add("--otp-restart");
    start.ArgumentList.Add(shared);
    start.ArgumentList.Add(step);
    using var child = System.Diagnostics.Process.Start(start)!;
    await child.WaitForExitAsync();
    if (child.ExitCode != 0) throw new Exception("OTP restart failure " + step);
}
Console.WriteLine("PASS Google mailbox issue, consume and replay rejection across three processes");
var qaDist = Environment.GetEnvironmentVariable("DELLY_QA_DIST");
var b = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = qaDist });
b.Configuration.Sources.Clear();
b.Configuration.AddInMemoryCollection();
b.Logging.ClearProviders();
b.Configuration["Mailbox:Directory"] = Directory.CreateTempSubdirectory("DellyMailbox").FullName;
b.Configuration["Jwt:Secret"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(48));
b.Configuration["Jwt:Issuer"] = b.Configuration["Jwt:Audience"] = "isolated";
b.WebHost.UseUrls("http://127.0.0.1:0");
var dataRoot = new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot();
b.Services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase("local", dataRoot));
b.Services.AddCors(options => options.AddPolicy(BrowserCors.Policy, BrowserCors.ForEnvironment("Staging")));
b.Services.AddSingleton<AttemptLimits>();
b.Services.AddSingleton<PhotoCache>();
b.Services.AddSingleton<OperationalLogs>();
b.Services.AddHostedService(sp => sp.GetRequiredService<OperationalLogs>());
b.Services.AddMemoryCache();
b.Services.AddSingleton<IEmailService, FakeMail>();
b.Services.AddSingleton<IResendMarketingClient, FakeMarketing>();
b.Services.AddScoped<IEmployeeService, EmployeeService>();
b.Services.AddScoped<IProductService, ProductService>();
b.Services.AddScoped<ICategoryService, CategoryService>();
b.Services.AddScoped<IIngredientService, IngredientService>();
b.Services.AddScoped<ICustomerService, CustomerService>();
b.Services.AddScoped<IFeedbackService, FeedbackService>();
b.Services.AddScoped<IWishlistService, WishlistService>();
b.Services.AddScoped<IGalleryService, GalleryService>();
b.Services.AddControllers(options => options.Filters.Add<UploadGuard>()).AddJsonOptions(x => x.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles).AddApplicationPart(typeof(Access).Assembly);
AuthSetup.Register(b);
b.Services.AddSingleton<IGoogleIdentity, TestGoogle>();
b.Services.AddSingleton<IGrantStore, TestGrantStore>();
await using var app = b.Build();
string Expired()
{
    var key = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
        System.Text.Encoding.UTF8.GetBytes(b.Configuration["Jwt:Secret"]!));
    var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken("isolated", "isolated",
        [new("sub", "4"), new("email", "super_admin@example.invalid"), new("role", "super_admin")],
        expires: DateTime.UtcNow.AddMinutes(-1),
        signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(key, "HS256"));
    return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(jwt);
}
var finished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
if (qaDist != null)
{
    app.Use(async (ctx, next) =>
    {
        ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; connect-src 'self'; form-action 'self'; base-uri 'self'";
        await next();
    });
    app.UseStaticFiles();
    app.MapGet("/qa", () => Results.Content(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Browser.html"))
        .Replace("QA_PASSWORD", password).Replace("QA_EXPIRED", Expired()), "text/html")).AllowAnonymous();
    app.MapPost("/qa/result", async (HttpRequest req) =>
    {
        using var reader = new StreamReader(req.Body);
        finished.TrySetResult(await reader.ReadToEndAsync());
        return Results.Ok();
    }).AllowAnonymous();
    app.MapFallbackToFile("index.html").AllowAnonymous();
}
app.UseMiddleware<ApiHeaders>();
app.UseRouting();
app.UseBrowserCors();
app.UseMiddleware<RequestResponseLoggingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/api/test-error", () => Task.FromException(new InvalidOperationException("private fixture"))).AllowAnonymous();
await app.StartAsync();
using var scope = app.Services.CreateScope();
var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    { BaseAddress = new Uri(app.Urls.Single() + "/api/") };
var checks = 0;
var home = Directory.CreateTempSubdirectory("DellySite");
var site = home.CreateSubdirectory("wwwroot").FullName;
var mailbox = home.CreateSubdirectory("Mailbox").FullName;
var publicFiles = home.CreateSubdirectory("public").FullName;
string Resolve(string? value) => MailboxDirectory.Validate(value, site, publicFiles);
Check(Resolve("../Mailbox") == mailbox, "sibling relative to content root");
Check(Resolve(mailbox) == mailbox, "absolute mailbox");
Check(Directory.Exists(Path.Combine(mailbox, "keys")) && !Directory.EnumerateFiles(mailbox, "*", SearchOption.AllDirectories).Any(),
    "private keys directory and probe cleanup");
foreach (var invalid in new[] { null, "", "../private", "Mailbox", "../Mailbox/../Mailbox",
    site, Directory.CreateDirectory(Path.Combine(site, "Mailbox")).FullName, publicFiles,
    Path.Combine(home.FullName, "missing") })
{
    bool rejected = false;
    try { Resolve(invalid); }
    catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "reject unsafe or missing mailbox");
}
Console.WriteLine("PASS mailbox paths and storage probes");
var synthetic = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder {
    DataSource="db42454.public.databaseasp.net", InitialCatalog="db42454", UserID="db42454_siddharth",
    Password=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Encrypt=true };
bool Accepts(string env)
{
    try { RuntimeDatabase.Validate(env, synthetic.ConnectionString); return true; }
    catch (InvalidOperationException) { return false; }
}
Check(Accepts("Staging") && !Accepts("Production"), "QA identity isolated");
synthetic.DataSource="db52430.databaseasp.net";
synthetic.InitialCatalog="db52430";
synthetic.UserID="db52430_siddharth";
Check(Accepts("Production") && !Accepts("Staging"), "production identity isolated");
synthetic.TrustServerCertificate=true;
Check(!Accepts("Production"), "reject unverified TLS");
synthetic.TrustServerCertificate=false;
synthetic.Encrypt=false;
Check(!Accepts("Production"), "reject plaintext");
synthetic.Encrypt=true;
synthetic.UserID="db52430";
Check(!Accepts("Production"), "reject legacy login");
void Check(bool ok, string label)
{
    if (!ok) throw new Exception("FAIL " + label);
    checks++;
}
async Task<string> Call(string verb, string path, int expected, string? session = null, object? data = null)
{
    using var req = new HttpRequestMessage(new HttpMethod(verb), path);
    if (session != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
    if (data != null) req.Content = JsonContent.Create(data);
    using var response = await http.SendAsync(req);
    Check((int)response.StatusCode == expected, $"{verb} {path} expected {expected}, got {(int)response.StatusCode}");
    return await response.Content.ReadAsStringAsync();
}
var hash = BCrypt.Net.BCrypt.HashPassword(password);
string Email(string role) => role + "@example.invalid";
async Task<string> Login(string role)
{
    var prefix = role == "customer" ? "customer-auth" : "auth";
    var json = await Call("POST", prefix + "/login", 200, null, new { email = Email(role), password });
    return JsonDocument.Parse(json).RootElement.GetProperty("token").GetString()!;
}
string[] roles = ["staff","manager","admin","super_admin"];
foreach (var role in roles)
    db.AdminUsers.Add(new AdminUser { Role = role, FullName = role, Email = Email(role), PasswordHash = hash, IsEmailVerified = true });
db.Customers.Add(new Customer { FullName = "Customer", PhoneNumber = "", Address = "", Email = Email("customer"), PasswordHash = hash, IsEmailVerified = true });
db.CustomerAddresses.Add(new CustomerAddress { CustomerId = 2, AddressText = "private" });
db.Categories.Add(new Category { Name = "Cakes", Description = "Test" });
db.Galleries.Add(new Gallery { FileName = "private.webp", Data = [1], IsActive = false });
db.FeedbackCategories.Add(new FeedbackCategory { Name = "Service", Description = "Test" });
db.Feedbacks.Add(new Feedback { UserId = 1, CategoryId = 1, Comment = "pending", Subject = "review" });
await db.SaveChangesAsync();
if (qaDist != null)
{
    db.Products.Add(new Product { Name = "Fixture Cake", CategoryId = 1, Description = "Test", IsAvailable = true,
        IsBestSeller = true, IsRecommended = true, Price = 200 });
    await db.SaveChangesAsync();
    var profile = Directory.CreateTempSubdirectory("DellyTest");
    var chrome = new System.Diagnostics.ProcessStartInfo(@"C:\Program Files\Google\Chrome\Application\chrome.exe")
        { UseShellExecute = false, CreateNoWindow = true };
    foreach (var arg in new[] { "--headless=new", "--disable-background-networking", "--disable-extensions",
        "--disable-background-timer-throttling", "--disable-renderer-backgrounding",
        "--disable-backgrounding-occluded-windows", "--disable-popup-blocking", "--no-first-run", "--no-proxy-server", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
        "--user-data-dir=" + profile.FullName, app.Urls.Single() + "/qa" }) chrome.ArgumentList.Add(arg);
    using var browser = System.Diagnostics.Process.Start(chrome)!;
    try
    {
        var result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(85));
        Console.WriteLine("QA " + result);
        Check(result.StartsWith("PASS"), "browser");
    }
    finally
    {
        if (!browser.HasExited) browser.Kill(true);
        await app.StopAsync();
    }
    return;
}
// A second application service provider shares only the test database and signing configuration.
// No shared memory cache, HTTP clients, accounts or email provider from a real environment.
IHost NewInstance()
{
    var host = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
    var services = host.Services;
    services.AddSingleton<IConfiguration>(b.Configuration);
    services.AddMemoryCache();
    services.AddSingleton<AttemptLimits>();
    services.AddSingleton<MailboxChallenges>();
    services.AddSingleton<IEmailService, FakeMail>();
    services.AddSingleton<IGoogleIdentity, TestGoogle>();
    services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase("local", dataRoot));
    services.AddTransient<DellyBellyAPI.Controllers.CustomerAuthController>();
    services.AddTransient<DellyBellyAPI.Controllers.AuthController>();
    return host.Build();
}

var store = (TestGrantStore)scope.ServiceProvider.GetRequiredService<IGrantStore>();
var admin = await Login("admin");
var customer = await Login("customer");
var super = await Login("super_admin");
var staff = await Login("staff");
var manager = await Login("manager");
const string qaOrigin = "https://delly-belly.netlify.app";
const string productionOrigin = "https://www.dellybelly.in";
const string localOrigin = "http://localhost:5173";
foreach (var (environment, expected) in new[] {
    ("Development", localOrigin), ("Staging", qaOrigin), ("Production", productionOrigin), ("Unknown", "") })
{
    var policy = BrowserCors.ForEnvironment(environment);
    Check(!policy.SupportsCredentials && !policy.AllowAnyOrigin, "no wildcard or credential sharing");
    foreach (var origin in new[] { localOrigin, qaOrigin, productionOrigin, "null", "https://untrusted.invalid",
             qaOrigin + ".invalid", productionOrigin + ".invalid", "http://www.dellybelly.in" })
        Check(policy.IsOriginAllowed(origin) == (origin == expected), environment + " origin isolation");
}
async Task CorsRequest(string origin, string? token, int status, bool allowed, string? method = null)
{
    using var request = new HttpRequestMessage(method == null ? HttpMethod.Get : HttpMethod.Options, "wishlist");
    request.Headers.Add("Origin", origin);
    if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    if (method != null)
    {
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,x-tunnel-skip-anti-phishing-page");
    }
    using var response = await http.SendAsync(request);
    Check((int)response.StatusCode == status, "CORS response status");
    Check(!response.Headers.Contains("Access-Control-Allow-Credentials"), "no credential sharing");
    Check(response.Headers.Vary.Contains("Origin"), "origin cache isolation");
    var hasOrigin = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values);
    Check(allowed ? hasOrigin && values?.Single() == origin : !hasOrigin, "exact CORS origin");
    if (allowed && method != null)
    {
        var methods = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods")).Split(',');
        var headers = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")).ToLowerInvariant().Split(',');
        Check(methods.Contains(method) && !methods.Contains("TRACE"), "allowed verbs");
        Check(new[] { "authorization", "content-type", "x-tunnel-skip-anti-phishing-page" }.All(headers.Contains)
            && !headers.Contains("cookie") && !headers.Contains("*"), "explicit request headers");
    }
}
foreach (var verb in new[] { "GET", "POST", "PUT", "PATCH", "DELETE" })
    await CorsRequest(qaOrigin, null, 204, true, verb);
await CorsRequest("https://untrusted.invalid", null, 204, false, "POST");
await CorsRequest("null", null, 204, false, "GET");
await CorsRequest(qaOrigin, null, 401, true);
await CorsRequest(qaOrigin, "invalid", 401, true);
await CorsRequest(qaOrigin, staff, 403, true);
await CorsRequest(qaOrigin, customer, 200, true);
await CorsRequest("https://untrusted.invalid", customer, 200, false);
var disabledStore = new SqlGrantStore(db, new PermissionMode(false));
Check(!disabledStore.Enabled, "SQL feature off by default");
Check((await disabledStore.Authenticate(db, 1, "staff", Email("staff"), default))?.Length == 0,
    "existing roles work without a permissions schema");
var startReads = store.AuthReads;
await Call("GET", "gallery", 200, staff);
Check(store.AuthReads == startReads, "no public permission read");
await Call("GET", "customers/dashboard-counts", 200, staff);
Check(store.AuthReads == startReads + 1, "one workforce permission read");
Console.WriteLine("PASS permission reads: public 0, workforce 1 (instrumented test store)");
var hire = new { fullName = "New Hire", email = Email("hire"), role = "staff", passwordHash = password, isEmailVerified = true };
await Call("POST", "admin-users", 201, admin, hire);
using var separate = app.Services.CreateScope();
var employee = await separate.ServiceProvider.GetRequiredService<ApplicationDbContext>()
    .AdminUsers.AsNoTracking().SingleAsync(u => u.Email == hire.email);
Check(!employee.IsEmailVerified && employee.OTP != null, "pending verification");
await Call("POST", "auth/login", 401, null, new { hire.email, password });
using (var instance = NewInstance())
{
    var verification = await instance.Services.GetRequiredService<DellyBellyAPI.Controllers.AuthController>()
        .VerifyOtp(new(hire.email, employee.OTP!));
    Check(verification is Microsoft.AspNetCore.Mvc.OkObjectResult, "admin OTP on second instance");
}
await Call("POST", "auth/verify-otp", 400, null, new { hire.email, employee.OTP });
var hired = await Login("hire");
await Call("GET", "auth/me", 200, hired);
Console.WriteLine("PASS CMS provisioning, verification and login");
foreach (var endpoint in ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints))
{
    var anon = endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null;
    var policy = endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy;
    Check(anon != (policy != null), "classification " + endpoint.DisplayName);
}
foreach (var actor in new[] { null, customer, staff, manager, admin, super })
{
    var denied = actor == null ? 401 : 403;
    var workforce = actor != null && actor != customer;
    var privileged = actor == admin || actor == super;
    await Call("GET","customers/dashboard-counts", workforce ? 200 : denied,actor);
    await Call("GET","customers",privileged ? 200 : denied,actor);
    await Call("GET","customer-auth/me",actor == customer ? 200 : denied,actor);
    await Call("GET","feedback/internal",workforce ? 200 : denied,actor);
    await Call("GET","gallery/internal",privileged ? 200 : denied,actor);
    await Call("PATCH","feedback/999/approve",privileged || actor == manager ? 404 : denied,actor);
    if (!privileged) await Call("DELETE","products/999",denied,actor);
}
await Call("GET","feedback",200);
await Call("GET","gallery",200);
await Call("DELETE","customer/addresses/1",404,customer);
await Call("GET","wishlist",200,customer);
await Call("POST","admin-users",403,admin,hire with { role = "super_admin" });
await Call("PATCH","admin-users/4/status",403,super);
await Call("DELETE","admin-users/4",403,admin);
await Call("PATCH","admin-users/1/status",200,admin);
await Call("GET","auth/me",401,staff);
await Call("PATCH","admin-users/1/status",200,admin);
await Call("GET","auth/me",200,staff);
await Call("POST","auth/register",401,null,hire);
const string grants = "admin-users/1/permissions";
var grant = new { role = "staff", revision = 1, extras = new[] { "Gallery.View", "Gallery.Create" } };
await Call("GET",grants,403,staff);
await Call("GET",grants,403,manager);
await Call("GET",grants,403,customer);
await Call("GET",grants,401);
await Call("GET",grants,200,admin);
await Call("PUT","admin-users/3/permissions",403,admin,grant);
await Call("PUT",grants,403,admin,grant with { extras = ["Products.Delete"] });
await Call("PUT",grants,403,admin,grant with { extras = ["Customers.View"] });
await Call("PUT",grants,403,admin,grant with { extras = ["Gallery.Publish"] });
await Call("PUT",grants,403,super,grant with { extras = ["PermissionHistory.View"] });
await Call("PUT",grants,204,admin,grant);
await Call("GET","gallery/internal",200,staff);
await Call("DELETE","gallery/1",403,staff);
await Call("PUT",grants,409,super,grant);
await Call("PUT",grants,204,admin,grant with { revision = 3, extras = ["Gallery.View"] });
await Call("GET","gallery/internal",200,staff);
await Call("PUT",grants,204,super,new { role = "staff", revision = 4, extras = Array.Empty<string>(), reset = true });
await Call("GET","gallery/internal",403,staff);
await Call("GET","feedback/internal",200,staff);
await Call("GET",grants+"/history",403,admin);
await Call("PUT","admin-users/3/permissions",204,super,new { role="admin",revision=0,extras=new[]{"PermissionHistory.View"} });
Check((await Call("GET",grants+"/history",200,admin)).Contains("Reset"),"audit access");
await Call("PUT","admin-users/3/permissions",403,admin,grant);
await Call("PUT","admin-users/2/permissions",204,admin,new { role="manager",revision=0,extras=new[]{"Gallery.View"} });
await Call("GET","gallery/internal",200,manager);
var directory = await Call("GET","customers",200,admin);
Check(!directory.Contains("password",StringComparison.OrdinalIgnoreCase) && !directory.Contains("otp",StringComparison.OrdinalIgnoreCase), "directory privacy");
var counts = await Call("GET","customers/dashboard-counts",200,staff);
Check(counts.Contains("totalCustomers") && !counts.Contains("@"), "aggregate only");
await Call("GET","gallery/1/photo",404);
Check(!(await Call("GET","gallery",200)).Contains("private.webp"), "private gallery hidden");
Check((await Call("GET","gallery/internal",200,admin)).Contains("private.webp"), "CMS inactive preview");
Check(!(await Call("GET","feedback?approvedOnly=false",200)).Contains("pending"), "moderation boundary");
await Call("PATCH","feedback/1/approve",200,manager);
var published = await Call("GET","feedback",200);
Check(published.Contains("pending") && !published.Contains("@"), "public projection");
var product = new { name = "Cake", description = "Local", categoryId = 1, stock = 0, price = 20, isAvailable = false };
await Call("POST","products",403,staff,product);
await Call("POST","products",201,manager,product);
await Call("PUT","products/1",200,manager,product);
await Call("GET","products",200);
await Call("DELETE","products/1",403,manager);
await Call("DELETE","categories/1",403,manager);
await Call("DELETE","ingredients/1",403,manager);
await Call("DELETE","products/1/delete-photo/1",403,manager);
await Call("POST","wishlist/toggle/1",200,customer);
var cards = await Call("GET","wishlist?cards=true",200,customer);
Check(cards.Contains("\"product\"") && !cards.Contains("\"data\""), "wishlist card metadata");
await Call("GET","wishlist?cards=true",403,staff);
await Call("POST","wishlist/toggle/1",403,staff);
await Call("POST","wishlist/toggle/1?desired=true",403,staff);
await Call("POST","wishlist/toggle/1?desired=true",401);
foreach (var desired in new[] { true, true, false, false })
{
    var membership = await Call("POST","wishlist/toggle/1?desired="+desired,200,customer);
    Check(JsonDocument.Parse(membership).RootElement.GetProperty("isAdded").GetBoolean()==desired,"desired wishlist state");
}
var signup = new { firstName = "Test", lastName = "Account", mobile = "1234567890", password = "",
    address = "test", gender = "other", dateOfBirth = "1990-01-01", email = Email("ordinary") };
await Call("POST","customer-auth/register",400,null,signup);
await Call("POST","customer-auth/register",200,null,signup with { password = password });
await Call("POST","customer-auth/login",401,null,new { signup.email, password });
var ordinary = await db.Customers.AsNoTracking().SingleAsync(x => x.Email == signup.email);
using (var restarted = NewInstance())
{
    var verification = await restarted.Services.GetRequiredService<DellyBellyAPI.Controllers.CustomerAuthController>()
        .VerifyOtp(new(signup.email, ordinary.OTP!));
    Check(verification is Microsoft.AspNetCore.Mvc.OkObjectResult, "customer OTP after service restart");
}
await Call("POST","customer-auth/verify-otp",400,null,new { signup.email, ordinary.OTP });
await Call("POST","customer-auth/login",200,null,new { signup.email, password });
await Call("POST","customer-auth/google-login",401,null,new { credential = "invalid" });
var google = new { signup.firstName, signup.lastName, signup.mobile, signup.password, signup.address,
    signup.gender, signup.dateOfBirth, email = Email("google"), googleCredential = "trusted" };
await Call("POST","customer-auth/register",401,null,google with { email = Email("other") });
await Call("POST","customer-auth/register",200,null,google);
var social = await Call("POST","customer-auth/google-login",200,null,new { credential = "trusted" });
var socialSession = JsonDocument.Parse(social).RootElement.GetProperty("token").GetString();
await Call("POST","customer-auth/change-password",200,socialSession,new { newPassword = password });
await Call("POST","customer-auth/login",200,null,new { google.email, password });
await Call("POST","customer-auth/google-login",202,null,new { credential = "external" });
var mail = (FakeMail)scope.ServiceProvider.GetRequiredService<IEmailService>();
Check(mail.Welcomed && mail.Code.Length == 6, "welcome and mailbox check");
var confirmation = new { credential = "external", otp = mail.Code };
using (var other = NewInstance())
{
    var check = await other.Services.GetRequiredService<DellyBellyAPI.Controllers.CustomerAuthController>()
        .GoogleLogin(new("external", mail.Code));
    Check(check is Microsoft.AspNetCore.Mvc.OkObjectResult, "Google mailbox proof accepted by fresh provider");
}
Console.WriteLine("PASS email OTP with fresh providers; Google mailbox challenge consumed on second node");

await Call("POST","customer-auth/google-login",400,null,confirmation);
// Keep HTTP success coverage independent of the already consumed cross-node code.
await Call("POST","customer-auth/google-login",202,null,new { credential = "external" });
var secondConfirmation = new { credential = "external", otp = mail.Code };
await Call("POST","customer-auth/google-login",200,null,secondConfirmation);
await Call("POST","customer-auth/google-login",400,null,secondConfirmation);
var worker = new { fullName = "Worker", email = Email("worker"), passwordHash = password, role = "staff" };
await Call("GET","employees",403,manager);
await Call("POST","employees",403,admin,worker with { role = "super_admin" });
var added = await Call("POST","employees",201,admin,worker);
Check(!added.Contains("password", StringComparison.OrdinalIgnoreCase), "employee creation response");
var modified = await Call("PUT","employees/1",200,admin,new { id = 1, worker.email, worker.fullName, worker.role });
Check(!modified.Contains("password", StringComparison.OrdinalIgnoreCase), "employee update response");
await Call("DELETE","employees/1",204,admin);
await Call("GET","employees/1",404,admin);
await Call("POST","newsletter/broadcast",403,manager);
await Call("GET","contact/messages",403,staff);
await Call("PUT","settings",403,manager);
await Call("PUT","home/hero-images/1",403,staff);
await Call("GET","admin-users",401,"invalid");
await Call("GET","auth/me",401,Expired());
var changes = new { fullName = "Manager", email = Email("manager"), role = "admin", isActive = true };
await Call("PUT","admin-users/2",403,admin,changes);
await Call("PUT","admin-users/2",200,super,changes);
await Call("GET","auth/me",401,manager);
Check((await scope.ServiceProvider.GetRequiredService<IGrantStore>().Read(2)).Extras.Length == 0, "role change cleared extras");
await Call("PUT","admin-users/4",403,super,changes);
await Call("DELETE","admin-users/4",403,super);
foreach (var peer in new[] { "192.0.2.1", "192.0.2.2" })
{
    var pipeline = new ApplicationBuilder(app.Services);
    TrustedForwarding.Apply(pipeline, "192.0.2.1");
    pipeline.Run(_ => Task.CompletedTask);
    var ctx = new DefaultHttpContext { RequestServices = app.Services };
    ctx.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(peer);
    ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.99, 203.0.113.10";
    await pipeline.Build()(ctx);
    Check(ctx.Connection.RemoteIpAddress?.ToString() == (peer == "192.0.2.1" ? "203.0.113.10" : peer), "proxy hop");
}
using (var failure = await http.GetAsync("test-error"))
{
    Check(failure.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff"
        && failure.Headers.GetValues("X-Frame-Options").Single() == "DENY"
        && failure.Headers.Contains("Content-Security-Policy")
        && !failure.Headers.Contains("Strict-Transport-Security"), "API headers on HTTP error");
    var errorBody = await failure.Content.ReadAsStringAsync();
    Check((int)failure.StatusCode==500 && !errorBody.Contains("private fixture") &&
          errorBody.Contains(failure.Headers.GetValues("X-Correlation-ID").Single()), "safe error correlation");
}
for (int i=0;i<6;i++)
{
    http.DefaultRequestHeaders.Remove("X-Forwarded-For");
    http.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2." + i);
    await Call("POST","contact/send",i<5?200:429,null,new {fullName="Tester",email="test@example.com",message="Fixture"});
}
http.DefaultRequestHeaders.Remove("X-Forwarded-For");
var photo = new ImageEntity { ProductId=1, Source="Product", ContentType="image/webp", FileName="qa.webp", Data=[1,2,3] };
db.Images.Add(photo);
await db.SaveChangesAsync();
var uri = $"products/1/photo/{photo.Id}";
using (var firstPhoto = await http.GetAsync(uri))
{
    http.DefaultRequestHeaders.IfNoneMatch.ParseAdd(firstPhoto.Headers.ETag?.ToString() ?? "missing");
    using var cached = await http.GetAsync(uri);
    Check((int)cached.StatusCode==304, "unchanged image validated");
    photo.UploadedAt=photo.UploadedAt.AddSeconds(5);
    photo.Data=[4,5,6];
    await db.SaveChangesAsync();
    Check((await http.GetByteArrayAsync(uri)).SequenceEqual(new byte[]{4,5,6}), "same-size photo invalidated");
    http.DefaultRequestHeaders.IfNoneMatch.Clear();
}
var retryAccount = signup with { email = Email("delivery"), mobile = "1234567811", password = password };
mail.FailDelivery = true;
await Call("POST","customer-auth/register",200,null,retryAccount);
Check(await db.Customers.AnyAsync(u => u.Email == retryAccount.email && u.OTP == null), "undelivered OTP released");
mail.FailDelivery = false;
await Call("POST","customer-auth/resend-otp",200,null,new { retryAccount.email });
var delivered = await db.Customers.AsNoTracking().SingleAsync(u => u.Email == retryAccount.email);
Check(delivered.OTP?.Length == 6, "immediate resend after delivery failure");
for(int attempt=0;attempt<5;attempt++)
    await Call("POST","customer-auth/verify-otp",400,null,new { retryAccount.email, otp="000000" });
await Call("POST","customer-auth/verify-otp",400,null,new {retryAccount.email, delivered.OTP});
Check(!await db.Customers.AnyAsync(u=>u.Email==retryAccount.email && u.IsEmailVerified),"exhausted OTP rejected");
await ImageRegression.Run(http, super, Check);
var unknown = new { email = "unknown@example.com", password = "Invalid12345!" };
for (int i=0;i<6;i++) await Call("POST","customer-auth/login",i<5?401:429,null,unknown);
for (int i=0;i<4;i++) await Call("POST","customer-auth/resend-otp",i<3?200:429,null,unknown);
Check(!db.ApiLogs.Any(x => x.RequestBody != null || x.ResponseBody != null || x.QueryString != null) && db.ApiLogs.Any(), "metadata logging");
await app.StopAsync();
Console.WriteLine($"PASS {checks} assertions");

sealed class FakeMail : IEmailService
{
    public bool FailDelivery;
    public bool Welcomed;
    public string Code = "";
    public Task<bool> SendEmailAsync(string to, string subject, string body, string purpose, bool html = true)
    {
        if (FailDelivery) return Task.FromResult(false);
        if (purpose == "welcome") Welcomed = true;
        if (purpose == "otp_verification")
            Code = System.Text.RegularExpressions.Regex.Match(body, "otp-box.>([0-9]{6})<").Groups[1].Value;
        return Task.FromResult(true);
    }
    public Task<int> SendBroadcastAsync(IEnumerable<string> to, string subject, string body, string purpose) => throw new NotSupportedException();
    public Task LogEmailAsync(string recipient, string subject, string purpose, bool success) => Task.CompletedTask;
    public Task<int> GetRemainingQuotaAsync() => Task.FromResult(1);
    public Task<EmailQuotaStatus> GetQuotaStatusAsync() => Task.FromResult(
        new EmailQuotaStatus("Resend", true, 100, 3000, 0, 0, 100, 3000, "test fixture"));
}

sealed class FakeMarketing : IResendMarketingClient
{
    public bool IsEnabled { get; set; }
    public string SegmentId { get; set; } = "seg_test";
    public int MaxContacts { get; set; } = 1000;
    public int Calls { get; set; }
    public bool FailAmbiguous { get; set; }
    public string NextStatus { get; set; } = "sent";
    public Task<MarketingResult> UpsertContactAsync(string email, bool unsubscribed, string key, CancellationToken c)
    { Calls++; return Task.FromResult(new MarketingResult(!FailAmbiguous, FailAmbiguous, "cnt_1", null, FailAmbiguous ? "Timeout" : null, FailAmbiguous ? 0 : 200)); }
    public Task<MarketingResult> CreateBroadcastAsync(BroadcastScheduleRequest r, CancellationToken c)
    { Calls++; return Task.FromResult(new MarketingResult(!FailAmbiguous, FailAmbiguous, "bc_1", r.ScheduledAtUtc.HasValue ? "scheduled" : "draft", FailAmbiguous ? "Timeout" : null, FailAmbiguous ? 0 : 201)); }
    public Task<MarketingResult> SendBroadcastAsync(string id, string key, CancellationToken c)
    { Calls++; return Task.FromResult(new MarketingResult(!FailAmbiguous, FailAmbiguous, id, "sent", FailAmbiguous ? "Timeout" : null, FailAmbiguous ? 0 : 200)); }
    public Task<MarketingResult> CancelBroadcastAsync(string id, CancellationToken c)
    { Calls++; return Task.FromResult(new MarketingResult(true, false, id, "draft", null, 200)); }
    public Task<MarketingResult> GetBroadcastAsync(string id, CancellationToken c)
    { Calls++; return Task.FromResult(new MarketingResult(true, false, id, NextStatus, null, 200)); }
}

sealed class TestGoogle : IGoogleIdentity
{
    public Task<GoogleIdentity?> Verify(string credential) => Task.FromResult<GoogleIdentity?>(credential switch
    {
        "trusted" => new("1", "google@example.invalid", "Test", "Account", true),
        "external" => new("2", "ordinary@example.invalid", "Test", "Account", false),
        _ => null
    });
}

sealed class TestGrantStore : IGrantStore
{
    public bool Enabled => true;
    public int AuthReads;
    public async Task<string[]?> Authenticate(ApplicationDbContext db, int id, string role, string email, CancellationToken cancel)
    {
        Interlocked.Increment(ref AuthReads);
        if (!await db.AdminUsers.AnyAsync(x => x.Id == id && x.IsActive && x.IsEmailVerified &&
            x.Role == role && x.Email == email, cancel)) return null;
        return (await Read(id)).Extras;
    }
    private readonly List<GrantEvent> events = [];
    private readonly Dictionary<int, HashSet<string>> extras = [];
    public Task<GrantSnapshot> Read(int target)
    {
        lock (events) return Task.FromResult(new GrantSnapshot(
            events.LastOrDefault(e => e.TargetId == target)?.Id ?? 0,
            extras.GetValueOrDefault(target)?.ToArray() ?? []));
    }
    public Task<List<GrantEvent>> History(int target)
    {
        lock (events) return Task.FromResult(events.Where(e => e.TargetId == target).Reverse().ToList());
    }
    public Task Change(int actor, int target, string? code, string action)
    {
        lock (events)
        {
            events.Add(new(events.Count + 1, actor, target, code, action, DateTime.UtcNow));
            if (!extras.TryGetValue(target, out var set)) extras[target] = set = [];
            if (action == "Grant") set.Add(code!);
            if (action == "Revoke") set.Remove(code!);
        }
        return Task.CompletedTask;
    }
}
