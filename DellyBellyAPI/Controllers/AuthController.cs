using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Shared.Helpers;
using DellyBellyAPI.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace DellyBellyAPI.Controllers
{
    /// <summary>
    /// Handles admin authentication: login, register, forgot/reset password.
    /// All timestamps stored in IST via DateTimeHelper.
    /// </summary>
    [ApiController]
    [Route("api/auth")]
    public class AuthController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IEmailService _emailService;
        private readonly IConfiguration _config;

        private readonly AttemptLimits _limits;

        public AuthController(ApplicationDbContext db, IEmailService emailService, IConfiguration config, AttemptLimits limits)
        {
            _db = db;
            _limits = limits;
            _emailService = emailService;
            _config = config;
        }

        // ── POST /api/auth/login ──────────────────────────────────────────────
        [HttpPost("login")]
        [AllowAnonymous]
        public async Task<IActionResult> Login([FromBody] LoginDto dto)
        {
            var account = "Admin:" + dto.Email.Trim();
            if (!_limits.Take("LoginIp", AttemptLimits.Client(HttpContext), 60, out var wait) ||
                !_limits.Take("LoginFailures", account, 5, out wait))
                return AttemptLimits.Reject(HttpContext, wait);
            var user = await _db.AdminUsers
                .FirstOrDefaultAsync(u => u.Email.ToLower() == dto.Email.ToLower() && u.IsActive);

            if (!_limits.PasswordMatches(dto.Password, user?.PasswordHash) || user == null)
                return Unauthorized(new { message = "Invalid email or password." });
            _limits.Clear("LoginFailures", account);

            if (!Access.IsWorkforce(user.Role)) return Unauthorized();
            if (!user.IsEmailVerified)
                return Unauthorized(new { message = "Please verify your email before logging in." });

            // Record login time in IST
            user.LastLoginAt = DateTimeHelper.GetIndianTime();
            await _db.SaveChangesAsync();

            var store = HttpContext.RequestServices.GetRequiredService<IGrantStore>();
            var extra = (await store.Read(user.Id)).Extras.Intersect(Permissions.AllowedExtras(user.Role));
            return Ok(BuildResponse(user) with {
                Permissions = Permissions.Defaults(user.Role).Union(extra).Order().ToArray(),
                PermissionsEnabled = store.Enabled
            });
        }

        [HttpPost("verify-otp")]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("verification")]
        [AllowAnonymous]
        public async Task<IActionResult> VerifyOtp([FromBody] VerifyOtpDto dto)
        {
            var user = await _db.AdminUsers.FirstOrDefaultAsync(u => u.Email.ToLower() == dto.Email.ToLower() && u.IsActive);
            var invalid = BadRequest(new { message = "Invalid or expired OTP." });
            if (user == null || user.IsEmailVerified || user.OTPExpiry == null || string.IsNullOrEmpty(user.OTP))
                return invalid;
            var challenge = $"Admin:{user.Id}:{user.OTPExpiry.Value.Ticks}:{user.OTP}";
            if (!_limits.Take("Verify", challenge, 5, out _)) return invalid;
            var now = DateTimeHelper.GetIndianTime();
            if (user.OTP != dto.OTP || user.OTPExpiry <= now) return invalid;
            if (_db.Database.IsRelational())
            {
                var affected = await _db.AdminUsers.Where(u => u.Id == user.Id && u.Email == user.Email && u.IsActive &&
                    !u.IsEmailVerified && u.OTP == dto.OTP && u.OTPExpiry == user.OTPExpiry && u.OTPExpiry > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.IsEmailVerified, true)
                        .SetProperty(u => u.OTP, (string?)null).SetProperty(u => u.OTPExpiry, (DateTime?)null));
                if (affected != 1) return invalid;
            }
            else
            {
                user.IsEmailVerified = true;
                user.OTP = null;
                user.OTPExpiry = null;
                await _db.SaveChangesAsync();
            }
            return Ok(new { message = "Email verified successfully. You can now sign in." });
        }

        // ── POST /api/auth/resend-otp ─────────────────────────────────────────
        [HttpPost("resend-otp")]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("verification")]
        [AllowAnonymous]
        public async Task<IActionResult> ResendOtp([FromBody] ResendOtpDto dto)
        {
            if (!_limits.Take("OtpRequests", "Admin:" + dto.Email.Trim(), 3, out var wait))
                return AttemptLimits.Reject(HttpContext, wait);
            var accepted = Ok(new { message = "If verification is pending, check your inbox or retry later." });
            var user = await _db.AdminUsers.FirstOrDefaultAsync(u => u.Email.ToLower() == dto.Email.ToLower() && u.IsActive);
            if (user == null || user.IsEmailVerified) return accepted;
            if (user.OTPExpiry > DateTimeHelper.GetIndianTime().AddMinutes(9.5)) return accepted;
            var otpCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            var until = DateTimeHelper.GetIndianTime().AddMinutes(10);
            if (_db.Database.IsRelational())
            {
                var updated = await _db.AdminUsers.Where(u => u.Id == user.Id && u.Email == user.Email && u.IsActive &&
                    !u.IsEmailVerified && u.OTP == user.OTP && u.OTPExpiry == user.OTPExpiry)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.OTP, otpCode).SetProperty(u => u.OTPExpiry, until));
                if (updated != 1) return accepted;
            }
            else
            {
                user.OTP = otpCode;
                user.OTPExpiry = until;
                await _db.SaveChangesAsync();
            }

            if (!await _emailService.SendEmailAsync(
                user.Email,
                "Verify Your Delly Belly Account",
                EmailTemplateHelper.GetOtpVerificationTemplate(user.FullName, otpCode),
                "otp_verification"
            ))
            {
                // Release only the undelivered challenge. Never clear a newer concurrent resend.
                if (_db.Database.IsRelational())
                    await _db.AdminUsers.Where(u => u.Id == user.Id && u.OTP == otpCode && u.OTPExpiry == until)
                        .ExecuteUpdateAsync(set => set.SetProperty(u => u.OTP, (string?)null)
                            .SetProperty(u => u.OTPExpiry, (DateTime?)null));
                else
                {
                    user.OTP = null;
                    user.OTPExpiry = null;
                    await _db.SaveChangesAsync();
                }
            }

            return accepted;
        }

        // ── POST /api/auth/forgot-password ───────────────────────────────────
        [HttpPost("forgot-password")]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("verification")]
        [AllowAnonymous]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
        {
            if (!_limits.Take("ResetRequests", "Admin:" + dto.Email.Trim(), 3, out var wait))
                return AttemptLimits.Reject(HttpContext, wait);
            var user = await _db.AdminUsers
                .FirstOrDefaultAsync(u => u.Email.ToLower() == dto.Email.ToLower() && u.IsActive);

            // Always 200 — never reveal whether the email exists
            if (user == null)
                return Ok(new { message = "If an account exists, a reset link has been sent." });

            var accepted = Ok(new { message = "If an account exists, a reset link has been sent." });
            if (user.PasswordResetTokenExpiry > DateTimeHelper.GetIndianTime().AddMinutes(14.5)) return accepted;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var until = DateTimeHelper.GetIndianTime().AddMinutes(15);
            if (_db.Database.IsRelational())
            {
                var updated = await _db.AdminUsers.Where(u => u.Id == user.Id && u.Email == user.Email && u.IsActive &&
                    u.PasswordResetToken == user.PasswordResetToken && u.PasswordHash == user.PasswordHash)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordResetToken, token)
                        .SetProperty(u => u.PasswordResetTokenExpiry, until));
                if (updated != 1) return accepted;
            }
            else
            {
                user.PasswordResetToken = token;
                user.PasswordResetTokenExpiry = until;
                await _db.SaveChangesAsync();
            }

            var resetUrl = $"{_config["App:FrontendUrl"]}/admin/reset-password?token={token}";

            if (!await _emailService.SendEmailAsync(
                user.Email,
                "Reset Your Delly Belly Admin Password",
                EmailTemplateHelper.GetPasswordResetTemplate(user.FullName, resetUrl, 15),
                "password_reset"
            ))
            {
                // Release only the undelivered challenge. Never clear a newer concurrent resend.
                if (_db.Database.IsRelational())
                    await _db.AdminUsers.Where(u => u.Id == user.Id && u.PasswordResetToken == token && u.PasswordResetTokenExpiry == until)
                        .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordResetToken, (string?)null)
                            .SetProperty(u => u.PasswordResetTokenExpiry, (DateTime?)null));
                else
                {
                    user.PasswordResetToken = null;
                    user.PasswordResetTokenExpiry = null;
                    await _db.SaveChangesAsync();
                }
            }

            return Ok(new { message = "If an account exists, a reset link has been sent." });
        }

        // ── POST /api/auth/reset-password ─────────────────────────────────────
        [HttpPost("reset-password")]
        [AllowAnonymous]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
        {
            var nowIst = DateTimeHelper.GetIndianTime();

            var user = await _db.AdminUsers.FirstOrDefaultAsync(u =>
                u.PasswordResetToken != null && u.PasswordResetToken == dto.Token &&
                u.PasswordResetTokenExpiry > nowIst);

            if (user == null)
                return BadRequest(new { message = "Reset link is invalid or has expired." });

            var newHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
            if (_db.Database.IsRelational())
            {
                var now = DateTimeHelper.GetIndianTime();
                var affected = await _db.AdminUsers.Where(u => u.Id == user.Id && u.Email == user.Email && u.IsActive &&
                    u.PasswordResetToken == dto.Token && u.PasswordResetTokenExpiry > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, newHash)
                        .SetProperty(u => u.PasswordResetToken, (string?)null)
                        .SetProperty(u => u.PasswordResetTokenExpiry, (DateTime?)null));
                if (affected != 1) return BadRequest(new { message = "Reset link is invalid or has expired." });
            }
            else
            {
                user.PasswordHash = newHash;
                user.PasswordResetToken = null;
                user.PasswordResetTokenExpiry = null;
                await _db.SaveChangesAsync();
            }
            _limits.Clear("LoginFailures", "Admin:" + user.Email);

            return Ok(new { message = "Password updated successfully. You can now sign in." });
        }

        // ── GET /api/auth/me ──────────────────────────────────────────────────
        [HttpGet("permission-changes")]
        [Authorize(Access.Workforce)]
        public async Task<IActionResult> WaitForChanges([FromServices] PermissionChanges changes, CancellationToken cancellation)
        {
            if (!HttpContext.RequestServices.GetRequiredService<IGrantStore>().Enabled) return NotFound();
            await changes.Wait(User.Subject(), cancellation);
            return NoContent();
        }

        [HttpGet("me")]
        [Authorize(Access.Workforce)]
        public async Task<IActionResult> Me()
        {
            var subjectId = User.Subject();
            var emailClaim = User.FindFirstValue(ClaimTypes.Email);
            if (emailClaim == null) return Unauthorized();

            var user = await _db.AdminUsers
                .FirstOrDefaultAsync(u => u.Id == subjectId && u.Email == emailClaim && u.IsActive);
            if (user == null) return Unauthorized();

            return Ok(BuildResponse(user, includeToken: false) with {
                Permissions = User.Effective(),
                PermissionsEnabled = HttpContext.RequestServices.GetRequiredService<IGrantStore>().Enabled
            });
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private AuthResponseDto BuildResponse(AdminUser user, bool includeToken = true) => new(
            Token: includeToken ? GenerateJwt(user) : string.Empty,
            Email: user.Email,
            FullName: user.FullName,
            MobileNumber: user.MobileNumber,
            Role: user.Role,
            Avatar: string.Concat(user.FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => n[0]))
        );

        private string GenerateJwt(AdminUser user)
        {
            var secret = _config["Jwt:Secret"]
                ?? throw new InvalidOperationException("JWT Secret not configured.");

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var claims = new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub,   user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(ClaimTypes.Role,               user.Role),
                new Claim("name",                        user.FullName),
                new Claim(JwtRegisteredClaimNames.Jti,   Guid.NewGuid().ToString()),
            };

            var expireHours = int.TryParse(_config["Jwt:ExpiresHours"], out var h) ? h : 8;

            var token = new JwtSecurityToken(
                issuer: _config["Jwt:Issuer"],
                audience: _config["Jwt:Audience"],
                claims: claims,
                expires: DateTime.UtcNow.AddHours(expireHours),
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}
