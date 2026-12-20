using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Authorization;

public sealed record GrantEvent(long Id, int ActorId, int TargetId, string? Code, string Action, DateTime ChangedUtc);
public sealed record GrantSnapshot(long Revision, string[] Extras);

public interface IGrantStore
{
    bool Enabled { get; }
    Task<string[]?> Authenticate(ApplicationDbContext db, int id, string role, string email, CancellationToken cancel);
    Task<GrantSnapshot> Read(int target);
    Task<List<GrantEvent>> History(int target);
    Task Change(int actor, int target, string? code, string action);
}

// Uses the caller's DbContext transaction. No migrations or table creation at startup.
public sealed class SqlGrantStore(ApplicationDbContext db, PermissionMode mode) : IGrantStore
{
    public bool Enabled { get; } = mode.Enabled;

    // Validate the account and load current grants in one round trip. Never trust JWT extras.
    public async Task<string[]?> Authenticate(ApplicationDbContext context, int id, string role, string email, CancellationToken cancel)
    {
        if (!Enabled)
            return await context.AdminUsers.AnyAsync(x => x.Id == id && x.IsActive &&
                x.IsEmailVerified && x.Role == role && x.Email == email, cancel) ? [] : null;
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT COALESCE(p.Code,'') AS [Value] FROM dbo.AdminUsers u
            LEFT JOIN dbo.AdminPermission g ON u.Id=g.AdminUserId
            LEFT JOIN dbo.PermissionDefinition p ON p.Id=g.PermissionId
            WHERE u.Id={id} AND u.IsActive=1 AND u.IsEmailVerified=1 AND u.Role={role} AND u.Email={email}
            """).ToArrayAsync(cancel);
        return rows.Length == 0 ? null : rows.Where(code => code.Length != 0).ToArray();
    }

    public async Task<GrantSnapshot> Read(int target)
    {
        // Account maintenance needs stored grants even while authorization ignores them.
        var rows = await db.Database.SqlQuery<GrantRow>($"""
            SELECT h.Revision, p.Code
            FROM (SELECT COALESCE(MAX(Id),0) Revision FROM dbo.PermissionHistory WHERE TargetId={target}) h
            LEFT JOIN dbo.AdminPermission g ON g.AdminUserId={target}
            LEFT JOIN dbo.PermissionDefinition p ON p.Id=g.PermissionId
            """).ToListAsync();
        return new(rows[0].Revision, rows.Where(x => x.Code != null).Select(x => x.Code!).ToArray());
    }

    private sealed record GrantRow(long Revision, string? Code);

    public Task<List<GrantEvent>> History(int target) => db.Database.SqlQuery<GrantEvent>($"""
        SELECT TOP (100) h.Id,h.ActorId,h.TargetId,p.Code,h.Action,h.ChangedUtc
        FROM dbo.PermissionHistory h LEFT JOIN dbo.PermissionDefinition p ON p.Id=h.PermissionId
        WHERE h.TargetId={target} ORDER BY h.Id DESC
        """).ToListAsync();

    public async Task Change(int actor, int target, string? code, string action)
    {
        if ((!Enabled && action != "Revoke" && action != "Reset") || db.Database.CurrentTransaction == null) throw new InvalidOperationException();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @permission smallint = (SELECT Id FROM dbo.PermissionDefinition WHERE Code={code ?? string.Empty});
            IF @permission IS NULL AND {action} <> 'Reset' THROW 51000, 'Unknown permission', 1;
            IF {action} = 'Grant'
                INSERT dbo.AdminPermission(AdminUserId,PermissionId,GrantedBy) VALUES ({target},@permission,{actor});
            IF {action} = 'Revoke'
                DELETE dbo.AdminPermission WHERE AdminUserId={target} AND PermissionId=@permission;
            INSERT dbo.PermissionHistory(ActorId,TargetId,PermissionId,Action)
                VALUES ({actor},{target},@permission,{action});
            """);
    }
}
