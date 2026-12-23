using DellyBelly.Application.Interfaces;
using DellyBelly.API.Middlewares;
using DellyBelly.Application.Services;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using System.Text.Json.Serialization;
using DellyBelly.Shared.Helpers;

var builder = WebApplication.CreateBuilder(args);
// Framework request-start diagnostics include raw query strings.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.HttpLogging", LogLevel.None);

// ── Database ─────────────────────────────────────────────────────────────────
var connection = RuntimeDatabase.Validate(builder.Environment.EnvironmentName,
    builder.Configuration.GetConnectionString("DefaultConnection"));
if (!builder.Environment.IsDevelopment() || builder.Configuration["Mailbox:Directory"] != null)
{
    var directory = MailboxDirectory.Validate(builder.Configuration["Mailbox:Directory"],
        builder.Environment.ContentRootPath, builder.Environment.WebRootPath);
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Mailbox:Directory"] = directory });
}
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connection,
        sqlServerOptionsAction: sqlOptions =>
        {
            sqlOptions.EnableRetryOnFailure(
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(30),
                errorNumbersToAdd: null);
        }));

// ── JWT Authentication ────────────────────────────────────────────────────────
AuthSetup.Register(builder);
builder.Services.AddHealthChecks();

// ── Controllers & JSON ───────────────────────────────────────────────────────
builder.Services.AddControllers(options => options.Filters.Add<UploadGuard>())
    .AddJsonOptions(x => x.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// ── CORS ──────────────────────────────────────────────────────────────────────
builder.Services.AddCors(options =>
    options.AddPolicy(BrowserCors.Policy, BrowserCors.ForEnvironment(builder.Environment.EnvironmentName)));

// ── Application Services ─────────────────────────────────────────────────────
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<IIngredientService, IngredientService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IEmployeeService, EmployeeService>();
builder.Services.AddScoped<IGalleryService, GalleryService>();
builder.Services.AddScoped<IEmailService, GmailEmailService>();
builder.Services.AddSingleton<IResendMarketingClient, ResendMarketingService>();
builder.Services.AddSingleton<ContactSyncWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ContactSyncWorker>());
builder.Services.AddScoped<IFeedbackService, FeedbackService>();
builder.Services.AddScoped<IWishlistService, WishlistService>();

// ── Performance ───────────────────────────────────────────────────────────────
builder.Services.AddSingleton<AttemptLimits>();
builder.Services.AddSingleton<PhotoCache>();
builder.Services.AddSingleton<OperationalLogs>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OperationalLogs>());
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options => { options.EnableForHttps = true; });
builder.Services.AddRateLimiter(options =>
{
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 1000,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

// ─────────────────────────────────────────────────────────────────────────────
var app = builder.Build();

// Only accept one forwarded hop from an explicitly configured immediate peer.
TrustedForwarding.Apply(app, builder.Configuration["Limits:TrustedProxy"]);

// ── Configure Static Helpers ──────────────────────────────────────────────────
EmailTemplateHelper.SupportEmail = builder.Configuration["App:SupportEmail"] ?? "5065sid@gmail.com";
EmailTemplateHelper.SupportPhone = builder.Configuration["App:SupportPhone"] ?? "+91 9927-666062";

app.UseMiddleware<ApiHeaders>();
app.UseRouting();
app.UseBrowserCors();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseResponseCompression();
app.UseMiddleware<RequestResponseLoggingMiddleware>();
app.UseRateLimiter();

// Authentication MUST come before Authorization
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/api/health").AllowAnonymous();

app.Run();