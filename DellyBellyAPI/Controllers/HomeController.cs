using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class HomeController : ControllerBase
    {
        private static readonly (int SlotOrder, string DefaultLabel)[] DefaultHeroSlots =
        {
            (1, "Signature Cakes"),
            (2, "Artisan Cupcakes"),
            (3, "Fresh Smoothies"),
        };

        private readonly IProductService _productService;
        private readonly ApplicationDbContext _context;

        public HomeController(IProductService productService, ApplicationDbContext context)
        {
            _productService = productService;
            _context = context;
        }

        [HttpGet("bestsellers")]
        [AllowAnonymous]
        public async Task<IActionResult> GetBestSellers()
        {
            var products = await _productService.GetBestSellersAsync(10); // Default to 10
            return Ok(products);
        }

        [HttpGet("recommended")]
        [AllowAnonymous]
        public async Task<IActionResult> GetRecommended()
        {
            var products = await _productService.GetRecommendedAsync(10); // Default to 10
            return Ok(products);
        }

        /// <summary>
        /// Returns metadata for the 3 home page hero image slots (omits binary data).
        /// </summary>
        [HttpGet("hero-images")]
        [AllowAnonymous]
        public async Task<IActionResult> GetHeroImages()
        {
            var stored = await _context.HomeHeroImages
                .AsNoTracking()
                .Select(h => new { h.SlotOrder, h.Label, h.FileName, h.UpdatedAt })
                .ToListAsync();

            var result = DefaultHeroSlots.Select(slot =>
            {
                var dbItem = stored.FirstOrDefault(s => s.SlotOrder == slot.SlotOrder);
                return new
                {
                    slotOrder = slot.SlotOrder,
                    label = !string.IsNullOrWhiteSpace(dbItem?.Label) ? dbItem.Label : slot.DefaultLabel,
                    hasDbImage = dbItem != null,
                    fileName = dbItem?.FileName,
                    updatedAt = dbItem?.UpdatedAt,
                    version = dbItem?.UpdatedAt.Ticks.ToString(),
                };
            });

            return Ok(result);
        }

        /// <summary>
        /// Streams the WebP bytes for a configured home hero image slot (1..3).
        /// </summary>
        [HttpGet("hero-images/{slotOrder:int}/photo")]
        [AllowAnonymous]
        public async Task<IActionResult> GetHeroImagePhoto(int slotOrder)
        {
            if (slotOrder < 1 || slotOrder > DefaultHeroSlots.Length)
                return BadRequest("SlotOrder must be between 1 and 3.");

            var metadata = await _context.HomeHeroImages
                .AsNoTracking()
                .Where(h => h.SlotOrder == slotOrder)
                .Select(h => new { h.UpdatedAt, h.ContentType, h.FileName })
                .FirstOrDefaultAsync();

            if (metadata == null) return NotFound();

            var etag = $"\"hero-{slotOrder}-{metadata.UpdatedAt.Ticks}\"";
            Response.Headers["Cache-Control"] = "public, max-age=3600";
            Response.Headers["ETag"] = etag;

            if (Request.Headers["If-None-Match"].ToString() == etag)
                return StatusCode(304);

            var data = await _context.HomeHeroImages
                .AsNoTracking()
                .Where(h => h.SlotOrder == slotOrder)
                .Select(h => h.Data)
                .FirstOrDefaultAsync();

            if (data == null || data.Length == 0) return NotFound();

            return File(data, metadata.ContentType, metadata.FileName);
        }

        /// <summary>
        /// Uploads or replaces a home hero image slot (1..3), converting it to WebP.
        /// </summary>
        [HttpPut("hero-images/{slotOrder:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> UpsertHeroImage(int slotOrder, IFormFile file, [FromForm] string? label = null)
        {
            if (slotOrder < 1 || slotOrder > DefaultHeroSlots.Length)
                return BadRequest("SlotOrder must be between 1 and 3.");

            if (file == null || file.Length == 0)
                return BadRequest("No file uploaded.");

            using var stream = file.OpenReadStream();
            var (webpBytes, fileName, contentType) = await ImageHelper.CreateWebPImageAsync(stream, file.FileName, HttpContext.RequestAborted);

            var defaultLabel = DefaultHeroSlots.First(s => s.SlotOrder == slotOrder).DefaultLabel;
            var adminName = User.FindFirstValue("name") ?? User.Identity?.Name ?? "Admin";

            var existing = await _context.HomeHeroImages.FirstOrDefaultAsync(h => h.SlotOrder == slotOrder);
            if (existing == null)
            {
                existing = new HomeHeroImage
                {
                    SlotOrder = slotOrder,
                    Label = string.IsNullOrWhiteSpace(label) ? defaultLabel : label.Trim(),
                    FileName = fileName,
                    ContentType = contentType,
                    Data = webpBytes,
                    UpdatedAt = DateTimeHelper.GetIndianTime(),
                    UpdatedBy = adminName,
                };
                _context.HomeHeroImages.Add(existing);
            }
            else
            {
                existing.Label = string.IsNullOrWhiteSpace(label)
                    ? (!string.IsNullOrWhiteSpace(existing.Label) ? existing.Label : defaultLabel)
                    : label.Trim();
                existing.FileName = fileName;
                existing.ContentType = contentType;
                existing.Data = webpBytes;
                existing.UpdatedAt = DateTimeHelper.GetIndianTime();
                existing.UpdatedBy = adminName;
            }

            await _context.SaveChangesAsync();

            return Ok(new
            {
                slotOrder = existing.SlotOrder,
                label = existing.Label,
                hasDbImage = true,
                fileName = existing.FileName,
                updatedAt = existing.UpdatedAt,
                version = existing.UpdatedAt.Ticks.ToString(),
            });
        }

        /// <summary>
        /// Deletes a custom DB hero image for a slot so it reverts to the default static asset.
        /// </summary>
        [HttpDelete("hero-images/{slotOrder:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> DeleteHeroImage(int slotOrder)
        {
            if (slotOrder < 1 || slotOrder > DefaultHeroSlots.Length)
                return BadRequest("SlotOrder must be between 1 and 3.");

            var existing = await _context.HomeHeroImages.FirstOrDefaultAsync(h => h.SlotOrder == slotOrder);
            if (existing == null) return NotFound();

            _context.HomeHeroImages.Remove(existing);
            await _context.SaveChangesAsync();
            return NoContent();
        }
    }
}
