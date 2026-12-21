using Microsoft.EntityFrameworkCore;

namespace DellyBelly.Infrastructure.Data;

// Serialize changes to a collection on its parent, including when there are no children yet.
public static class RelatedWrites
{
    public static Task<T> ForCustomer<T>(this ApplicationDbContext db, int id, Func<Task<T>> work) =>
        Run(db, $"DECLARE @id int; SELECT @id=Id FROM dbo.Customers WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}", work);

    public static Task<T> ForProduct<T>(this ApplicationDbContext db, int id, Func<Task<T>> work) =>
        Run(db, $"DECLARE @id int; SELECT @id=Id FROM dbo.Products WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}", work);

    private static Task<T> Run<T>(ApplicationDbContext db, FormattableString statement, Func<Task<T>> work)
    {
        if (!db.Database.IsSqlServer()) return work();
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync(statement);
                var result = await work();
                await tx.CommitAsync();
                return result;
            }
            catch
            {
                db.ChangeTracker.Clear();
                throw;
            }
        });
    }
}
