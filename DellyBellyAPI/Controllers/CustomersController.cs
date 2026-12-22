using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class CustomersController : ControllerBase
    {
        private readonly ICustomerService _customerService;

        public CustomersController(ICustomerService customerService)
        {
            _customerService = customerService;
        }

        [HttpGet("dashboard-counts")]
        [Authorize(Access.Workforce)]
        public async Task<IActionResult> Counts([FromServices] DellyBelly.Infrastructure.Data.ApplicationDbContext db,
            [FromQuery] bool summary = false)
        {
            var cancel = HttpContext.RequestAborted;
            var totalCustomers = await db.Customers.CountAsync(cancel);
            var totalImages = await db.Galleries.CountAsync(cancel);
            if (!summary) return Ok(new { totalCustomers, totalImages });

            Response.Headers.CacheControl = "private, no-store";
            var groups = await db.Products.GroupBy(p => p.CategoryId)
                .Select(g => new { categoryId = g.Key, count = g.Count() }).ToListAsync(cancel);
            var reviewsAllowed = User.HasClaim(Permissions.Claim, "Feedback.View");
            var pendingReviews = reviewsAllowed ? await db.Feedbacks.CountAsync(f => !f.IsApproved, cancel) : 0;
            var feedbacks = reviewsAllowed ? await db.Feedbacks.OrderByDescending(f => f.SubmittedAt).ThenBy(f => f.Id)
                .Take(5).Select(f => new { f.Id, f.Comment, f.Rating, f.IsApproved, f.SubmittedAt,
                    fullName = f.User == null ? "Anonymous" : f.User.FullName }).ToListAsync(cancel) : [];
            var customers = User.IsInRole(Access.Admin) || User.IsInRole(Access.Super)
                ? await db.Customers.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                    .Take(5).Select(x => new { x.Id, name = x.FullName, orders = 0, tier = "Bronze" }).ToListAsync(cancel) : [];
            return Ok(new { totalCustomers, totalImages, groups, pendingReviews, feedbacks, customers });
        }

        [HttpGet]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetAll()
        {
            var customers = await _customerService.GetAllAsync();
            return Ok(customers);
        }

        [HttpGet("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetById(int id)
        {
            var customer = await _customerService.GetByIdAsync(id);
            if (customer == null) return NotFound();
            return Ok(customer);
        }

        [HttpPost]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Create(Customer customer)
        {
            customer.Id = 0;
            customer.CustomerAddresses = null;
            var created = await _customerService.CreateAsync(customer);
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }

        [HttpPut("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Update(int id, Customer customer)
        {
            if (id != customer.Id) return BadRequest();
            
            var adminName = User.FindFirstValue("name") ?? User.Identity?.Name ?? "Admin";
            var existing = await _customerService.GetByIdAsync(id);
            if (existing == null) return NotFound();
            if (!string.Equals(existing.Email, customer.Email, StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { message = "Changing an account email requires verification." });
            existing.FullName = customer.FullName;
            existing.PhoneNumber = customer.PhoneNumber;
            existing.Address = customer.Address;
            existing.Gender = customer.Gender;
            existing.DateOfBirth = customer.DateOfBirth;
            existing.TotalSpent = customer.TotalSpent;
            existing.UpdatedAt = DateTimeHelper.GetIndianTime();
            existing.UpdatedBy = adminName;

            var updated = await _customerService.UpdateAsync(existing);
            return Ok(updated);
        }

        [HttpDelete("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Delete(int id)
        {
            var result = await _customerService.DeleteAsync(id);
            if (!result) return NotFound();
            return NoContent();
        }
    }
}
