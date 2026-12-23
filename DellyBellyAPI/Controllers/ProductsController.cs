using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Linq;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ProductsController : ControllerBase
    {
        private readonly IProductService _productService;
        private readonly ApplicationDbContext _context;

        public ProductsController(IProductService productService, ApplicationDbContext context)
        {
            _productService = productService;
            _context = context;
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetAll()
        {
            var products = await _productService.GetAllAsync();
            return Ok(products);
        }

        /// <summary>
        /// Server-side paginated product list.
        /// GET /api/products/paged?page=1&pageSize=12&category=Pastries&search=croissant&sortBy=low-high
        /// </summary>
        [HttpGet("paged")]
        [AllowAnonymous]
        public async Task<IActionResult> GetPaged(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 12,
            [FromQuery] string? category = null,
            [FromQuery] string? search = null,
            [FromQuery] string? sortBy = null,
            [FromQuery] decimal? minPrice = null,
            [FromQuery] decimal? maxPrice = null,
            [FromQuery] bool menu = false,
            [FromQuery] bool exactCategory = false)
        {
            var result = await _productService.GetPagedAsync(page, pageSize, category, search, sortBy, minPrice, maxPrice,
                menu, exactCategory, HttpContext?.RequestAborted ?? default);
            return Ok(result);
        }

        [HttpGet("{id:int}")]
        [AllowAnonymous]
        public async Task<IActionResult> GetById(int id)
        {
            var detail = await _context.Products.AsNoTracking().Where(p => p.Id == id)
                .Select(p => new
                {
                    p.Id, p.Name, p.Description, p.Price, p.Stock, p.IsAvailable, p.IsBestSeller,
                    p.IsRecommended, p.CategoryId,
                    Category = p.Category == null ? null : new { p.Category.Id, p.Category.Name },
                    Images = p.Images!.OrderBy(i => i.UploadedAt).ThenBy(i => i.Id)
                        .Select(i => new { i.Id, i.FileName, i.ContentType, i.UploadedAt }).ToList(),
                    ProductIngredients = p.ProductIngredients!.OrderBy(link => link.IngredientId)
                        .Select(link => new
                        {
                            link.IngredientId,
                            Ingredient = link.Ingredient == null ? null : new { link.Ingredient.Id, link.Ingredient.Name,
                                link.Ingredient.IsAllergen, link.Ingredient.CategoryId }
                        }).ToList()
                }).FirstOrDefaultAsync(HttpContext?.RequestAborted ?? default);
            return detail == null ? NotFound() : Ok(detail);
        }

        [HttpPost]
        [Authorize("Products.Create")]
        public async Task<IActionResult> Create(DellyBellyAPI.DTOs.CreateProductDto productDto)
        {
            var product = new Product
            {
                Name = productDto.Name,
                Description = productDto.Description ?? string.Empty,
                Price = productDto.Price,
                Stock = productDto.Stock,
                IsAvailable = productDto.IsAvailable,
                IsBestSeller = productDto.IsBestSeller,
                IsRecommended = productDto.IsRecommended,
                CategoryId = productDto.CategoryId
            };

            if (productDto.IngredientIds?.Count > 0)
                product.ProductIngredients = productDto.IngredientIds.Distinct()
                    .Select(key => new ProductIngredient { IngredientId = key }).ToList();
            var created = await _productService.CreateAsync(product);
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }

        [HttpPut("{id:int}")]
        [Authorize("Products.Edit")]
        public async Task<IActionResult> Update(int id, [FromBody] DellyBellyAPI.DTOs.CreateProductDto productDto, [FromQuery] bool compact = false)
        {
            return await _context.ForProduct<IActionResult>(id, async () =>
            {
                IQueryable<Product> query = _context.Products;
                if (!compact) query = query.Include(p => p.Images).Include(p => p.ProductIngredients!).ThenInclude(link => link.Ingredient);
                var existingProduct = await query.Include(p => p.ProductIngredients)
                    .AsSplitQuery().SingleOrDefaultAsync(p => p.Id == id);
                if (existingProduct == null) return NotFound();
                existingProduct.Name = productDto.Name;
                existingProduct.Description = productDto.Description ?? string.Empty;
                existingProduct.Price = productDto.Price;
                existingProduct.Stock = productDto.Stock;
                existingProduct.IsAvailable = productDto.IsAvailable;
                existingProduct.IsBestSeller = productDto.IsBestSeller;
                existingProduct.IsRecommended = productDto.IsRecommended;
                existingProduct.CategoryId = productDto.CategoryId;

                var desired = (productDto.IngredientIds ?? []).ToHashSet();
                var links = existingProduct.ProductIngredients!;
                _context.ProductIngredients.RemoveRange(links.Where(link => !desired.Contains(link.IngredientId)).ToList());
                foreach (var key in desired.Except(links.Select(link => link.IngredientId)).ToArray())
                    links.Add(new ProductIngredient { ProductId = id, IngredientId = key });
                await _context.SaveChangesAsync();
                return compact ? Ok(new { existingProduct.Id }) : Ok(existingProduct);
            });
        }

        [HttpDelete("{id:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Delete(int id)
        {
            var result = await _productService.DeleteAsync(id);
            if (!result) return NotFound();
            return NoContent();
        }

        [HttpPost("{id:int}/upload-photo")]
        [Authorize("Products.Create")]
        public async Task<IActionResult> UploadProductPhoto(int id, IFormFile file)
        {
            var product = await _context.Products.Where(p => p.Id == id).Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync();
            if (product == null) return NotFound();

            using var stream = file.OpenReadStream();
            var (webpBytes, fileName, contentType) = await ImageHelper.CreateWebPImageAsync(stream, file.FileName, HttpContext.RequestAborted);

            var image = new ImageEntity
            {
                FileName = fileName,
                ContentType = contentType,
                Data = webpBytes,
                Source = "Product",
                ProductId = id
            };

            _context.Images.Add(image);

            await _context.SaveChangesAsync();

            return Ok(new { product.Id, product.Name, image.FileName });
        }

        // Fast path: query Images table directly — no need to load the full Product entity
        [HttpGet("{id:int}/photo/{imageId:int}")]
        [AllowAnonymous]
        public async Task<IActionResult> GetProductPhoto(int id, int imageId)
        {
            var metadata = await _context.Images
                .AsNoTracking()
                .Where(i => i.Id == imageId && i.ProductId == id)
                .Select(i => new { Size = i.Data == null ? 0 : i.Data.Length, i.UploadedAt, i.ContentType, i.FileName })
                .FirstOrDefaultAsync(HttpContext.RequestAborted);

            if (metadata == null) return NotFound();

            var etag = $"\"img-{imageId}-{metadata.Size}-{metadata.UploadedAt.Ticks}\"";
            Response.Headers["Cache-Control"] = "public, no-cache";
            Response.Headers["ETag"] = etag;

            var requestETag = Request.Headers["If-None-Match"].ToString();
            if (requestETag == etag)
            {
                return StatusCode(304);
            }

            var cache = HttpContext.RequestServices.GetRequiredService<PhotoCache>();
            var data = await cache.Read(etag, () => _context.Images.AsNoTracking()
                .Where(i => i.Id == imageId && i.ProductId == id && i.UploadedAt == metadata.UploadedAt)
                .Select(i => i.Data).FirstOrDefaultAsync(HttpContext.RequestAborted));
            if (data == null) return NotFound();
            return File(data, metadata.ContentType, metadata.FileName);
        }

        [HttpPut("{id:int}/update-photo/{imageId:int}")]
        [Authorize("Products.Edit")]
        public async Task<IActionResult> UpdateProductPhoto(int id, int imageId, IFormFile file)
        {
            var product = await _context.Products.Where(p => p.Id == id).Select(p => new { p.Id, p.Name }).FirstOrDefaultAsync();
            if (product == null) return NotFound();

            var image = await _context.Images.SingleOrDefaultAsync(i => i.ProductId == id && i.Id == imageId);
            if (image == null) return NotFound();

            using var stream = file.OpenReadStream();
            var (webpBytes, fileName, contentType) = await ImageHelper.CreateWebPImageAsync(stream, file.FileName, HttpContext.RequestAborted);

            image.FileName = fileName;
            image.ContentType = contentType;
            image.Data = webpBytes;
            image.UploadedAt = DateTimeHelper.GetIndianTime();
            image.Source = "Product";

            await _context.SaveChangesAsync();
            return Ok(new { product.Id, product.Name, image.FileName });
        }

        [HttpDelete("{id:int}/delete-photo/{imageId:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> DeleteProductPhoto(int id, int imageId)
        {
            var image = await _context.Images.FirstOrDefaultAsync(i => i.Id == imageId && i.ProductId == id);
            if (image == null) return NotFound();

            _context.Images.Remove(image);
            await _context.SaveChangesAsync();

            return NoContent();
        }

        [HttpPut("{id:int}/set-primary/{imageId:int}")]
        [Authorize("Products.Edit")]
        public async Task<IActionResult> SetPrimaryImage(int id, int imageId)
        {
            return await _context.ForProduct<IActionResult>(id, async () =>
            {
                var images = await _context.Images
                    .Where(i => i.ProductId == id)
                    .Select(i => new ImageEntity { Id = i.Id, UploadedAt = i.UploadedAt })
                    .ToListAsync();

                var targetImage = images.FirstOrDefault(i => i.Id == imageId);
                if (targetImage == null) return NotFound("Image not found");

                _context.Images.AttachRange(images);
                var now = DateTimeHelper.GetIndianTime();

                // Keep the primary sort sentinel, but never reuse the same cache version on re-selection.
                targetImage.UploadedAt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    .AddTicks(now.Ticks % TimeSpan.TicksPerDay + (now.DayOfYear - 1L) % 365 * TimeSpan.TicksPerDay);

                // Reset any other images that were previously marked as primary to the current time
                var otherImages = images.Where(i => i.Id != imageId).OrderBy(i => i.UploadedAt).ToList();
                for (int i = 0; i < otherImages.Count; i++)
                {
                    if (otherImages[i].UploadedAt < new DateTime(2000, 1, 1))
                    {
                        otherImages[i].UploadedAt = now.AddSeconds(i);
                    }
                }

                await _context.SaveChangesAsync();
                return Ok();
            });
        }
    }
}
