using DellyBelly.Application.Interfaces;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using System.Threading.Tasks;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class WishlistController : ControllerBase
    {
        private readonly IWishlistService _wishlistService;

        public WishlistController(IWishlistService wishlistService)
        {
            _wishlistService = wishlistService;
        }

        [HttpGet]
        [Authorize(Access.Customer)]
        public async Task<IActionResult> GetWishlist([FromServices] ApplicationDbContext db, [FromQuery] bool cards = false)
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out int userId)) return Unauthorized();

            if (cards)
            {
                var items = await db.Wishlists.AsNoTracking().Where(w => w.UserId == userId)
                    .OrderByDescending(w => w.AddedAt).ThenBy(w => w.Id)
                    .Select(w => new
                    {
                        w.AddedAt,
                        Product = w.Product == null ? null : new
                        {
                            w.Product.Id, w.Product.Name, w.Product.Price,
                            Category = w.Product.Category == null ? null : new { w.Product.Category.Name },
                            Images = w.Product.Images!.OrderBy(i => i.UploadedAt).ThenBy(i => i.Id)
                                .Take(1).Select(i => new { i.Id }).ToList()
                        }
                    }).ToListAsync(HttpContext.RequestAborted);
                return Ok(items);
            }

            var wishlist = await _wishlistService.GetUserWishlistAsync(userId);
            return Ok(wishlist);
        }

        [HttpPost("toggle/{productId}")]
        [Authorize(Access.Customer)]
        public async Task<IActionResult> ToggleWishlist(int productId, [FromQuery] bool? desired = null)
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out int userId)) return Unauthorized();

            var isAdded = await _wishlistService.ToggleWishlistAsync(userId, productId, desired);
            return Ok(new { isAdded });
        }

        [HttpDelete("clear")]
        [Authorize(Access.Customer)]
        public async Task<IActionResult> ClearWishlist()
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out int userId)) return Unauthorized();

            await _wishlistService.ClearWishlistAsync(userId);
            return Ok(new { message = "Wishlist cleared" });
        }
    }
}
