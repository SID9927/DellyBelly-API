using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Authorization;

// Mode is a startup setting. Stop all writers before switching modes. A disabled start
// invalidates stored extras before serving traffic, including when no one logs in.
public sealed class PermissionLifecycle(IServiceScopeFactory scopes, PermissionMode mode) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (mode.Enabled) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (db.Database.IsSqlServer()) await Invalidate(db, cancellationToken);
    }

    public static Task Invalidate(ApplicationDbContext db, CancellationToken cancel) =>
        db.Database.ExecuteSqlRawAsync("""
            SET NOCOUNT ON;
            SET XACT_ABORT ON;
            IF OBJECT_ID('dbo.AdminPermission','U') IS NULL RETURN;
            BEGIN TRY
                BEGIN TRAN;
                DECLARE @removed TABLE (TargetId int, PermissionId smallint);
                DELETE dbo.AdminPermission WITH (TABLOCKX)
                    OUTPUT deleted.AdminUserId,deleted.PermissionId INTO @removed;
                INSERT dbo.PermissionHistory (ActorId,TargetId,PermissionId,[Action])
                    SELECT 0,TargetId,PermissionId,'Revoke' FROM @removed;
                COMMIT;
            END TRY
            BEGIN CATCH
                IF XACT_STATE() <> 0 ROLLBACK;
                THROW;
            END CATCH;
            """, cancel);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record PermissionMode(bool Enabled);
