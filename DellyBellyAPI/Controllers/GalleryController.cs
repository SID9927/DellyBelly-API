using DellyBelly.Application.Interfaces;
using DellyBelly.Application.DTOs;
using DellyBelly.Domain.Entities;
using DellyBelly.Shared.Helpers;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class GalleryController : ControllerBase
    {
        private readonly IGalleryService _galleryService;
        private readonly ApplicationDbContext _context;

        public GalleryController(IGalleryService galleryService, ApplicationDbContext context)
        {
            _galleryService = galleryService;
            _context = context;
        }

        [HttpGet]
        [AllowAnonymous]
        public Task<IActionResult> GetAll() => ListGallery(false);

        [HttpGet("internal")]
        [Authorize("Gallery.View")]
        public Task<IActionResult> Internal([FromQuery] bool compact = false) => ListGallery(true, compact);

        [HttpGet("internal/{id:int}/preview")]
        [Authorize("Gallery.View")]
        public async Task<IActionResult> Preview(int id)
        {
            Response.Headers.CacheControl = "private, no-store";
            var photo = await _context.Galleries.AsNoTracking().Where(g => g.Id == id && !g.IsActive)
                .Select(g => new { g.Data, g.ContentType }).FirstOrDefaultAsync(HttpContext.RequestAborted);
            if (photo?.Data == null) return NotFound();
            return File(photo.Data, photo.ContentType);
        }

        private async Task<IActionResult> ListGallery(bool internalView, bool compact = false)
        {
            var galleries = await _galleryService.GetAllAsync();
            var previews = internalView && !compact ? await _context.Galleries.Where(g => !g.IsActive).ToDictionaryAsync(g => g.Id, g => g.Data) : null;
            // Projecting out the heavy 'Data' byte array to prevent multi-megabyte JSON bloat on load
            var result = galleries.Where(g => internalView || g.IsActive).Select(g => new
            {
                id = g.Id,
                fileName = g.FileName,
                contentType = g.ContentType,
                uploadedAt = g.UploadedAt,
                isActive = g.IsActive,
                preview = internalView && !g.IsActive && previews != null && previews.TryGetValue(g.Id, out var data) && data != null ? $"data:{g.ContentType};base64,{Convert.ToBase64String(data)}" : null
            });
            return Ok(result);
        }

        [HttpGet("debug-count")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetCount()
        {
            var galleries = await _galleryService.GetAllAsync();
            return Ok(new { count = galleries.Count() });
        }

        [HttpGet("{id}")]
        [AllowAnonymous]
        public async Task<IActionResult> GetById(int id)
        {
            var gallery = await _galleryService.GetByIdAsync(id);
            if (gallery == null || !gallery.IsActive) return NotFound();
            
            return Ok(new
            {
                id = gallery.Id,
                fileName = gallery.FileName,
                contentType = gallery.ContentType,
                isActive = gallery.IsActive
            });
        }

        [HttpGet("{id}/photo")]
        [AllowAnonymous]
        public async Task<IActionResult> GetPhoto(int id)
        {
            var metadata = await _context.Galleries
                .AsNoTracking()
                .Where(g => g.Id == id && g.IsActive)
                .Select(g => new { g.UploadedAt, g.ContentType, g.FileName })
                .FirstOrDefaultAsync(HttpContext.RequestAborted);

            if (metadata == null) return NotFound();

            var etag = $"\"gal-{id}-{metadata.UploadedAt.Ticks}\"";
            Response.Headers["Cache-Control"] = "public, no-cache";
            Response.Headers["ETag"] = etag;

            var requestETag = Request.Headers["If-None-Match"].ToString();
            if (requestETag == etag)
            {
                return StatusCode(304);
            }

            var cache = HttpContext.RequestServices.GetRequiredService<PhotoCache>();
            var data = await cache.Read(etag, () => _context.Galleries.AsNoTracking()
                .Where(i => i.Id == id && i.IsActive && i.UploadedAt == metadata.UploadedAt)
                .Select(i => i.Data).FirstOrDefaultAsync(HttpContext.RequestAborted));
            if (data == null) return NotFound();
            return File(data, metadata.ContentType, metadata.FileName);
        }

        // Renamed to Upload for clarity as each upload IS a gallery item now
        [HttpPost] 
        [Authorize("Gallery.Create")]
        public async Task<IActionResult> Upload(IFormFile file, [FromQuery] bool compact = false)
        {
            using var stream = file.OpenReadStream();
            var (webpBytes, fileName, contentType) = await ImageHelper.CreateWebPImageAsync(stream, file.FileName, HttpContext.RequestAborted);

            var gallery = new Gallery
            {
                IsActive = User.HasClaim(Permissions.Claim, "Gallery.Publish"),
                FileName = fileName,
                ContentType = contentType,
                Data = webpBytes
            };

            var created = await _galleryService.CreateAsync(gallery);
            if (compact) return CreatedAtAction(nameof(GetById), new { id = created.Id }, new { created.Id });
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }

        [HttpPut("{id}")]
        [Authorize("Gallery.Publish")]
        public async Task<IActionResult> Update(int id, UpdateGalleryDto dto, [FromQuery] bool compact = false)
        {
            if (compact && _context.Database.IsRelational())
            {
                var rows = await _context.Galleries.Where(g => g.Id == id)
                    .ExecuteUpdateAsync(set => set.SetProperty(g => g.IsActive, dto.IsActive));
                return rows == 0 ? NotFound() : Ok(new { id, dto.IsActive });
            }
            var existing = await _galleryService.GetByIdAsync(id);
            if (existing == null) return NotFound();

            // Only update mutable fields (IsActive)
            existing.IsActive = dto.IsActive;

            var updated = await _galleryService.UpdateAsync(existing);
            return Ok(updated);
        }

        [HttpDelete("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Delete(int id)
        {
            var result = await _galleryService.DeleteAsync(id);
            if (!result) return NotFound();
            return NoContent();
        }
    }
}
 