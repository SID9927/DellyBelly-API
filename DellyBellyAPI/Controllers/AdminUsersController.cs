using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Controllers
{
    [ApiController]
    [Route("api/admin-users")]
    public class AdminUsersController : ControllerBase
    {
        private readonly PermissionManager _permissions;
        private readonly IEmailService _mail;
        private readonly ApplicationDbContext _db;

        public AdminUsersController(ApplicationDbContext db, IEmailService mail, PermissionManager permissions)
        {
            _db = db;
            _mail = mail;
            _permissions = permissions;
        }

        [HttpGet]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetAll()
        {
            var users = await _db.AdminUsers
                .OrderByDescending(u => u.CreatedAt)
                .ToListAsync();

            // Return safe data (omit password hash)
            return Ok(users.Select(u => new {
                u.Id,
                u.FullName,
                u.Email,
                u.MobileNumber,
                u.Role,
                u.IsActive,
                u.CreatedAt,
                u.LastLoginAt
            }));
        }

        [HttpGet("{id}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetById(int id)
        {
            var user = await _db.AdminUsers.FindAsync(id);
            if (user == null) return NotFound();

            return Ok(new {
                user.Id,
                user.FullName,
                user.Email,
                user.MobileNumber,
                user.Role,
                user.IsActive,
                user.CreatedAt,
                user.LastLoginAt
            });
        }

        private bool CanManage(string role) =>
            Access.IsWorkforce(role) && (User.IsInRole(Access.Super) || role is Access.Manager or Access.Staff);

        [HttpPost]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> Create([FromBody] AdminUser input)
        {
            if (!CanManage(input.Role)) return Forbid();
            if (string.IsNullOrWhiteSpace(input.PasswordHash) || input.PasswordHash.Length < 8 ||
                string.IsNullOrWhiteSpace(input.FullName) ||
                !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(input.Email))
                return BadRequest(new { message = "Provide a name, valid email and password of at least 8 characters." });

            var email = input.Email.Trim().ToLowerInvariant();
            if (await _db.AdminUsers.AnyAsync(u => u.Email.ToLower() == email))
                return Conflict(new { message = "Email already in use." });
            var now = DateTimeHelper.GetIndianTime();
            var user = new AdminUser
            {
                Email = email, FullName = input.FullName.Trim(), MobileNumber = input.MobileNumber,
                Role = input.Role, CreatedAt = now, IsActive = true, IsEmailVerified = false,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(input.PasswordHash),
                OTP = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString(),
                OTPExpiry = now.AddMinutes(10)
            };
            _db.AdminUsers.Add(user);
            await _db.SaveChangesAsync();
            var sent = await SendVerification(user);
            return CreatedAtAction(nameof(GetById), new { id = user.Id },
                new { user.Id, user.FullName, user.Email, user.Role, user.IsActive, verificationSent = sent });
        }

        private Task<bool> SendVerification(AdminUser user) =>
            _mail.SendEmailAsync(user.Email, "Verify Your Delly Belly Account",
                EmailTemplateHelper.GetOtpVerificationTemplate(user.FullName, user.OTP!), "otp_verification");

        [HttpPut("{id}")]
        [Authorize(Access.Administration)]
        public Task<IActionResult> Update(int id, [FromBody] AdminUser updatedUser) =>
            Change(id, updatedUser, false);

        [HttpDelete("{id}")]
        [Authorize(Access.Administration)]
        public Task<IActionResult> Delete(int id) => Change(id, null, true);

        [HttpPatch("{id}/status")]
        [Authorize(Access.Administration)]
        public Task<IActionResult> ToggleStatus(int id) => Change(id, null, false);

        private async Task<IActionResult> Change(int id, AdminUser? update, bool delete)
        {
            if (id == User.Subject()) return Forbid();
            // Serialize changes to the set of active super administrators.
            var result = await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                _db.ChangeTracker.Clear();
                await using var transaction = _db.Database.IsRelational()
                    ? await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
                var actorId = User.Subject();
                var actorRole = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
                if (!await _db.AdminUsers.AnyAsync(u => u.Id == actorId && u.IsActive && u.IsEmailVerified && u.Role == actorRole))
                    return (IActionResult)Forbid();
                await PermissionManager.LockTarget(_db, id);
                var user = await _db.AdminUsers.FindAsync(id);
                if (user == null) return (IActionResult)NotFound();
                if (!CanManage(user.Role) || (update != null && !CanManage(update.Role))) return Forbid();
                if (delete && user.Role == Access.Super)
                    return BadRequest(new { message = "Cannot delete a super administrator." });
                var emailChanged = update != null && !string.Equals(update.Email.Trim(), user.Email, StringComparison.OrdinalIgnoreCase);
                var active = update?.IsActive ?? !user.IsActive;
                if (user.IsActive && user.Role == Access.Super &&
                    (!active || emailChanged || update != null && update.Role != Access.Super) &&
                    !await _db.AdminUsers.AnyAsync(u => u.Id != id && u.Role == Access.Super && u.IsActive && u.IsEmailVerified))
                    return BadRequest(new { message = "Keep at least one verified active super administrator." });
                if (delete || !active || emailChanged || (update != null && update.Role != user.Role))
                    await _permissions.Clear(User.Subject(), id);
                if (delete) _db.AdminUsers.Remove(user);
                else
                {
                    user.IsActive = active;
                    if (update != null)
                    {
                        if (string.IsNullOrWhiteSpace(update.FullName)) return BadRequest();
                        user.FullName = update.FullName.Trim();
                        user.MobileNumber = update.MobileNumber;
                        user.Role = update.Role;
                        if (emailChanged)
                        {
                            var email = update.Email.Trim().ToLowerInvariant();
                            if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email)) return BadRequest();
                            if (await _db.AdminUsers.AnyAsync(u => u.Email == email)) return Conflict();
                            user.Email = email;
                            user.IsEmailVerified = false;
                            user.PasswordResetToken = user.OTP = null;
                            user.PasswordResetTokenExpiry = user.OTPExpiry = null;
                        }
                    }
                }
                await _db.SaveChangesAsync();
                if (transaction != null) await transaction.CommitAsync();
                if (delete) return NoContent();
                return Ok(new { user.Id, user.FullName, user.Email, user.Role, user.IsActive });
            });
            if (result is OkObjectResult or NoContentResult)
                HttpContext.RequestServices.GetRequiredService<PermissionChanges>().Notify(id);
            return result;
        }
    }
}
