using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/auth")]
public class AuthController(IDbConnectionFactory db, TokenService tokens, IWebHostEnvironment env, ICurrentUser me) : ControllerBase
{
    /// <summary>Authenticates an active user with a username and password.</summary>
    [HttpPost("login"), AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginRequest req)
    {
        if (!env.IsDevelopment()) return NotFound();
        using var c = db.Create();
        var account = await c.QuerySingleOrDefaultAsync<LoginUserRow>(@"
            SELECT UserId, IdentityName, DisplayName, Role, OrganizationId, PasswordHash,
                   FailedLoginCount, LockoutUntil
            FROM dbo.Users
            WHERE IdentityName = @Username AND IsActive = 1",
            new { req.Username });
        if (account is null || string.IsNullOrWhiteSpace(account.PasswordHash))
            return Unauthorized(new { error = "Invalid username or password." });
        if (account.LockoutUntil is DateTime lockoutUntil && lockoutUntil > DateTime.UtcNow)
            return Unauthorized(new { error = "This account is temporarily locked. Try again later." });
        if (!VerifyPassword(req.Password, account.PasswordHash))
        {
            var failures = account.FailedLoginCount + 1;
            var lockoutUntilNew = failures >= 5 ? DateTime.UtcNow.AddMinutes(15) : (DateTime?)null;
            await c.ExecuteAsync(@"
                UPDATE dbo.Users
                SET FailedLoginCount = @Failures, LockoutUntil = @LockoutUntil, UpdatedAt = SYSUTCDATETIME()
                WHERE UserId = @UserId",
                new { Failures = failures, LockoutUntil = lockoutUntilNew, account.UserId });
            return Unauthorized(new { error = "Invalid username or password." });
        }

        await c.ExecuteAsync(@"
            UPDATE dbo.Users
            SET FailedLoginCount = 0, LockoutUntil = NULL, LastLoginAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
            WHERE UserId = @UserId",
            new { account.UserId });
        var user = new UserRow
        {
            UserId = account.UserId,
            IdentityName = account.IdentityName,
            DisplayName = account.DisplayName,
            Role = account.Role,
            OrganizationId = account.OrganizationId
        };
        var token = tokens.Create(user);
        Response.Cookies.Append("AeroAuth.Session", token, new CookieOptions
        {
            HttpOnly = true,
            Secure = !env.IsDevelopment(),
            SameSite = SameSiteMode.Strict,
            IsEssential = true,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddMinutes(30)
        });
        return Ok(new { token, user });
    }

    private static bool VerifyPassword(string password, string storedHash)
    {
        try
        {
            var parts = storedHash.Split('$');
            if (parts.Length != 4 || parts[0] != "PBKDF2-SHA256") return false;
            if (!int.TryParse(parts[1], out var iterations) || iterations < 100_000) return false;
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public IActionResult Logout()
    {
        Response.Cookies.Delete("AeroAuth.Session", new CookieOptions
        {
            HttpOnly = true,
            Secure = !env.IsDevelopment(),
            SameSite = SameSiteMode.Strict,
            Path = "/"
        });
        return Ok(new { ok = true });
    }

    [HttpGet("me"), Authorize]
    public async Task<IActionResult> Me()
    {
        using var c = db.Create();
        var user = await c.QuerySingleOrDefaultAsync<UserRow>(
            "SELECT UserId, IdentityName, DisplayName, Role, OrganizationId FROM dbo.Users WHERE UserId = @UserId AND IsActive = 1",
            new { me.UserId });
        if (user is null) return Unauthorized(new { error = "The active user mapping could not be found." });
        return Ok(user);
    }
}
