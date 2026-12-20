using System.Security.Claims;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Authorization;

public record PermissionEdit(long Revision, string Role, string[] Extras, bool Reset = false);
public record PermissionPanel(string Role, long Revision, string[] Inherited, string[] Extras,
    string[] Available, List<GrantEvent> History);

public sealed class PermissionManager(ApplicationDbContext db, IGrantStore store)
{
    public async Task<PermissionPanel?> Read(ClaimsPrincipal actor, int id)
    {
        if (!store.Enabled) return null;
        var role = await db.AdminUsers.Where(u => u.Id == id).Select(u => u.Role).SingleOrDefaultAsync();
        if (role == null || id == actor.Subject() ||
            !Permissions.MayManage(actor.FindFirstValue(ClaimTypes.Role), role)) return null;
        var snapshot = await store.Read(id);
        return new(role, snapshot.Revision, Permissions.Defaults(role), snapshot.Extras,
            Permissions.AllowedExtras(role), actor.HasClaim(Permissions.Claim, Permissions.Audit) ? await store.History(id) : []);
    }

    public async Task<int> Save(ClaimsPrincipal actor, int id, PermissionEdit edit)
    {
        if (!store.Enabled || id == actor.Subject() || edit.Extras == null || edit.Extras.Length > Permissions.All.Length)
            return 403;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
            var actorId = actor.Subject();
            var role = actor.FindFirstValue(ClaimTypes.Role);
            if (!await db.AdminUsers.AnyAsync(u => u.Id == actorId && u.IsActive && u.IsEmailVerified && u.Role == role))
                return 403;
            await LockTarget(db, id);
            var target = await db.AdminUsers.Where(u => u.Id == id && u.IsActive && u.IsEmailVerified)
                .Select(u => u.Role).SingleOrDefaultAsync();
            if (target == null || !Permissions.MayManage(role, target)) return 403;
            var current = await store.Read(id);
            if (edit.Role != target || edit.Revision != current.Revision) return 409;
            string[] next = edit.Reset ? [] : edit.Extras.Distinct().ToArray();
            if (!Permissions.Valid(target, next) || next.Except(Permissions.Defaults(role!)).Any()) return 403;
            foreach (var key in current.Extras.Except(next)) await store.Change(actorId, id, key, "Revoke");
            foreach (var key in next.Except(current.Extras)) await store.Change(actorId, id, key, "Grant");
            if (edit.Reset) await store.Change(actorId, id, null, "Reset");
            if (tx != null) await tx.CommitAsync();
            return 204;
        });
    }

    // Take the same target update lock before any read/modify/write on the account or grants.
    public static async Task LockTarget(ApplicationDbContext context, int id)
    {
        if (!context.Database.IsSqlServer()) return;
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"DECLARE @locked int; SELECT @locked=Id FROM dbo.AdminUsers WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}");
    }

    // Role or mailbox changes must never transfer permissions to a different identity.
    public async Task Clear(int actor, int id)
    {
        // Identity changes must invalidate suspended grants too.
        foreach (var key in (await store.Read(id)).Extras)
            await store.Change(actor, id, key, "Revoke");
        await store.Change(actor, id, null, "Reset");
    }
}
