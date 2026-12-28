global using Microsoft.AspNetCore.Authorization;
global using DellyBelly.API.Authorization;
using System.Security.Claims;
using DellyBelly.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Authorization;

public static class Access
{
    public const string Customer = "customer", Staff = "staff", Manager = "manager",
        Admin = "admin", Super = "super_admin";
    public const string Workforce = "Workforce", Administration = "Administration", SuperOnly = "SuperOnly";
    public static bool IsWorkforce(string? role) => role is Staff or Manager or Admin or Super;
    public static int Subject(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

    public static void Configure(AuthorizationOptions options)
    {
        options.AddPolicy(Customer, p => p.RequireAuthenticatedUser().RequireRole(Customer));
        options.AddPolicy(Workforce, p => p.RequireAuthenticatedUser().RequireRole(Staff, Manager, Admin, Super));
        options.AddPolicy(Administration, p => p.RequireAuthenticatedUser().RequireRole(Admin, Super));
        options.AddPolicy(SuperOnly, p => p.RequireAuthenticatedUser().RequireRole(Super));
        foreach (var permission in Permissions.All)
            options.AddPolicy(permission, p => p.RequireAuthenticatedUser().RequireClaim(Permissions.Claim, permission));
        options.FallbackPolicy = options.DefaultPolicy = new AuthorizationPolicyBuilder()
            .RequireAssertion(_ => false).Build();
    }

    public static async Task ValidateIdentity(TokenValidatedContext context)
    {
        var user = context.Principal!;
        var role = user.FindFirstValue(ClaimTypes.Role);
        var id = user.Subject();
        if (id <= 0 || user.FindAll(ClaimTypes.Role).Count() != 1)
        {
            context.Fail("Invalid identity");
            return;
        }
        var http = context.HttpContext;
        if (http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() != null) return;
        var db = http.RequestServices.GetRequiredService<ApplicationDbContext>();
        http.Response.Headers.CacheControl = "private, no-store";
        var email = user.FindFirstValue(ClaimTypes.Email);
        if (role == Customer)
        {
            if (!await db.Customers.AnyAsync(x => x.Id == id && x.IsEmailVerified && x.Email == email, http.RequestAborted))
                context.Fail("Invalid account");
            return;
        }
        var store = http.RequestServices.GetRequiredService<IGrantStore>();
        var grants = IsWorkforce(role) && email != null
            ? await store.Authenticate(db, id, role!, email, http.RequestAborted) : null;
        if (grants == null)
        {
            context.Fail("Invalid account");
            return;
        }
        var extras = grants.Intersect(Permissions.AllowedExtras(role!));
        var identity = (ClaimsIdentity)user.Identity!;
        foreach (var old in identity.FindAll(Permissions.Claim).ToList()) identity.RemoveClaim(old);
        foreach (var code in Permissions.Defaults(role!).Union(extras))
            identity.AddClaim(new Claim(Permissions.Claim, code));
    }
}
