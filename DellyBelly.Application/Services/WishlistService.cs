using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DellyBelly.Application.Services
{
    public class WishlistService : IWishlistService
    {
        private readonly ApplicationDbContext _context;

        public WishlistService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<IEnumerable<Wishlist>> GetUserWishlistAsync(int userId)
        {
            var wishlist = await _context.Wishlists
                .Include($"{nameof(Wishlist.Product)}.{nameof(Product.Images)}")
                .Include($"{nameof(Wishlist.Product)}.{nameof(Product.Category)}")
                .Where(w => w.UserId == userId)
                .OrderByDescending(w => w.AddedAt)
                .ToListAsync();

            foreach (var item in wishlist)
            {
                if (item.Product?.Images != null)
                {
                    item.Product.Images = item.Product.Images.OrderBy(i => i.UploadedAt).ToList();
                }
            }

            return wishlist;
        }

        public async Task<bool> ToggleWishlistAsync(int userId, int productId, bool? desired = null)
        {
            if (_context.Database.IsSqlServer())
                return await WriteAsync(userId, productId, desired);

            var existing = await _context.Wishlists
                .FirstOrDefaultAsync(w => w.UserId == userId && w.ProductId == productId);
            var add = desired ?? (existing == null);
            if (add && existing == null)
                _context.Wishlists.Add(new Wishlist { UserId = userId, ProductId = productId,
                    AddedAt = DateTimeHelper.GetIndianTime() });
            else if (!add && existing != null)
                _context.Wishlists.Remove(existing);
            else return add;
            await _context.SaveChangesAsync();
            return add;
        }

        // One parameterized batch. Shared collection locks permit concurrent product writes.
        // Clear takes the exclusive collection lock. Only identical pairs serialize.
        private async Task<bool> WriteAsync(int userId, int? productId, bool? desired)
        {
            var connection = _context.Database.GetDbConnection();
            var open = connection.State != System.Data.ConnectionState.Open;
            if (open) await _context.Database.OpenConnectionAsync();
            try
            {
                await using var cmd = connection.CreateCommand();
                void Bind(string name, System.Data.DbType type, object? value)
                {
                    var parameter = cmd.CreateParameter();
                    parameter.ParameterName = name;
                    parameter.DbType = type;
                    parameter.Value = value ?? DBNull.Value;
                    cmd.Parameters.Add(parameter);
                }
                Bind("@customer", System.Data.DbType.Int32, userId);
                Bind("@product", System.Data.DbType.Int32, productId);
                Bind("@desired", System.Data.DbType.Boolean, desired);
                Bind("@added", System.Data.DbType.DateTime2, DateTimeHelper.GetIndianTime());
                cmd.CommandText = """
                    SET XACT_ABORT ON;
                    DECLARE @result bit=0, @rc int, @key nvarchar(255)=CONCAT(N'Wishlist:',@customer),
                        @mode varchar(12)=CASE WHEN @product IS NULL THEN 'Exclusive' ELSE 'Shared' END;
                    BEGIN TRY
                        BEGIN TRAN;
                        EXEC @rc=sys.sp_getapplock @Resource=@key,@LockMode=@mode,@LockOwner='Transaction',@LockTimeout=5000;
                        IF @rc<0 THROW 52200,'Wishlist busy',1;
                        IF @product IS NULL
                        BEGIN
                            DELETE dbo.Wishlists WHERE UserId=@customer;
                            IF @@ROWCOUNT>0 SET @result=1;
                        END
                        ELSE
                        BEGIN
                            SET @key=CONCAT(@key,N':',@product);
                            EXEC @rc=sys.sp_getapplock @Resource=@key,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
                            IF @rc<0 THROW 52200,'Wishlist item busy',1;
                            IF @desired=0
                                DELETE dbo.Wishlists WHERE UserId=@customer AND ProductId=@product;
                            ELSE IF EXISTS (SELECT 1 FROM dbo.Wishlists WHERE UserId=@customer AND ProductId=@product)
                            BEGIN
                                IF @desired=1 SET @result=1;
                                ELSE DELETE dbo.Wishlists WHERE UserId=@customer AND ProductId=@product;
                            END
                            ELSE IF @desired IS NULL OR @desired=1
                            BEGIN
                                INSERT dbo.Wishlists(UserId,ProductId,AddedAt) VALUES(@customer,@product,@added);
                                SET @result=1;
                            END
                        END
                        COMMIT;
                        SELECT @result;
                    END TRY
                    BEGIN CATCH
                        IF XACT_STATE()<>0 ROLLBACK;
                        THROW;
                    END CATCH;
                    """;
                return (bool)(await cmd.ExecuteScalarAsync())!;
            }
            finally
            {
                if (open) await _context.Database.CloseConnectionAsync();
            }
        }

        public async Task<bool> IsInWishlistAsync(int userId, int productId)
        {
            return await _context.Wishlists.AnyAsync(w => w.UserId == userId && w.ProductId == productId);
        }

        public Task<bool> ClearWishlistAsync(int userId)
            => _context.Database.IsSqlServer() ? WriteAsync(userId, null, null) : _context.ForCustomer(userId, async () =>
            {
                var items = await _context.Wishlists.Where(w => w.UserId == userId).ToListAsync();
                if (!items.Any()) return false;

                _context.Wishlists.RemoveRange(items);
                await _context.SaveChangesAsync();
                return true;
            });
    }
}
