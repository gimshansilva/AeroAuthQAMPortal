using System.Security.Cryptography;
using System.Text;
using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/auth")]
public class AuthController(IDbConnectionFactory db, TokenService tokens, IWebHostEnvironment env, ICurrentUser me, INotifier notifier) : ControllerBase
{
    private void SetSessionCookie(string token)
    {
        Response.Cookies.Append("AeroAuth.Session", token, new CookieOptions
        {
            HttpOnly = true,
            Secure = !env.IsDevelopment(),
            SameSite = SameSiteMode.Strict,
            IsEssential = true,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddMinutes(30)
        });
    }

    private async Task<string> IssueOtpAsync(System.Data.IDbConnection c, UserRow account)
    {
        // Invalidate any previous unconsumed OTPs for this user so stale codes cannot be replayed.
        await c.ExecuteAsync(
            "UPDATE dbo.LoginOtps SET ConsumedAt = SYSUTCDATETIME() WHERE UserId = @UserId AND ConsumedAt IS NULL",
            new { account.UserId });

        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code))).ToLowerInvariant();
        await c.ExecuteAsync(@"
            INSERT dbo.LoginOtps (UserId, CodeHash, Destination, Channel, ExpiresAt, Attempts)
            VALUES (@UserId, @CodeHash, @Destination, 'Email', DATEADD(minute, 10, SYSUTCDATETIME()), 0)",
            new { account.UserId, CodeHash = hash, Destination = account.IdentityName });
        await notifier.SendAsync(account.IdentityName, "AeroAuth verification code",
            $"Your AeroAuth One-Time Password (OTP) is {code}. It expires in 10 minutes.");
        return code;
    }

    [HttpPost("otp-challenge"), AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> OtpChallenge(OtpChallengeRequest req)
    {
        using var c = db.Create();
        var account = await c.QuerySingleOrDefaultAsync<UserRow>(@"
            SELECT UserId, IdentityName, DisplayName, Role, OrganizationId
            FROM dbo.Users WHERE IdentityName = @Username AND IsActive = 1",
            new { req.Username });
        if (account is null)
            return Ok(new { delivered = false, message = "If the account exists, an OTP will be sent." });

        var code = await IssueOtpAsync(c, account);
        return Ok(new
        {
            delivered = true,
            expiresInMinutes = 10,
            message = $"A 6-digit verification code has been sent to {account.IdentityName}.",
            devOtpCode = env.IsDevelopment() ? code : null
        });
    }

    [HttpPost("otp-verify"), AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> OtpVerify(OtpVerifyRequest req)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var account = await c.QuerySingleOrDefaultAsync<UserRow>(@"
            SELECT UserId, IdentityName, DisplayName, Role, OrganizationId
            FROM dbo.Users WHERE IdentityName = @Username AND IsActive = 1",
            new { req.Username }, tx);
        if (account is null) return Unauthorized(new { error = "Invalid OTP." });

        var latest = await c.QuerySingleOrDefaultAsync<dynamic>(@"
            SELECT TOP 1 OtpId, CodeHash, Attempts, ExpiresAt
            FROM dbo.LoginOtps
            WHERE UserId = @UserId AND ConsumedAt IS NULL AND ExpiresAt >= SYSUTCDATETIME()
            ORDER BY OtpId DESC",
            new { account.UserId }, tx);
        if (latest is null) return Unauthorized(new { error = "Invalid or expired OTP. Please request a new code." });

        int otpId = (int)(long)latest.OtpId;
        int attempts = (int)latest.Attempts;
        if (attempts >= 5)
        {
            await c.ExecuteAsync("UPDATE dbo.LoginOtps SET ConsumedAt = SYSUTCDATETIME() WHERE OtpId = @otpId", new { otpId }, tx);
            tx.Commit();
            return Unauthorized(new { error = "Too many invalid OTP attempts. Please request a new code." });
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(req.Code))).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes((string)latest.CodeHash)))
        {
            await c.ExecuteAsync("UPDATE dbo.LoginOtps SET Attempts = Attempts + 1 WHERE OtpId = @otpId", new { otpId }, tx);
            tx.Commit();
            return Unauthorized(new { error = "Invalid verification code." });
        }

        await c.ExecuteAsync("UPDATE dbo.LoginOtps SET ConsumedAt = SYSUTCDATETIME() WHERE OtpId = @otpId",
            new { otpId }, tx);
        await c.ExecuteAsync(@"
            UPDATE dbo.Users
            SET LastLoginAt = SYSUTCDATETIME(), FailedLoginCount = 0, LockoutUntil = NULL, UpdatedAt = SYSUTCDATETIME()
            WHERE UserId = @UserId",
            new { account.UserId }, tx);
        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, Username, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @IdentityName, @OrganizationId, 'LoginSucceeded', 'User', @UserIdText, 'External AMO login verified via OTP.')",
            new { account.UserId, account.IdentityName, account.OrganizationId, UserIdText = account.UserId.ToString() }, tx);
        tx.Commit();

        var token = tokens.Create(account);
        SetSessionCookie(token);
        return Ok(new { token, user = account });
    }

    /// <summary>Development-only identity login. Disabled outside the Development environment.</summary>
    [HttpPost("dev-login"), AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> DevLogin(DevLoginRequest req)
    {
        if (!env.IsDevelopment()) return NotFound();

        using var c = db.Create();
        var account = await c.QuerySingleOrDefaultAsync<UserRow>(@"
            SELECT UserId, IdentityName, DisplayName, Role, OrganizationId
            FROM dbo.Users
            WHERE IdentityName = @Identity AND IsActive = 1",
            new { req.Identity });
        if (account is null) return Unauthorized(new { error = "Unknown or inactive development identity." });

        var token = tokens.Create(account);
        SetSessionCookie(token);
        return Ok(new { token, user = account });
    }

    /// <summary>
    /// Authenticates an active user with username and password.
    /// External AMO users must complete 6-digit OTP verification before receiving a session token (GA-001).
    /// </summary>
    [HttpPost("login"), AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginRequest req)
    {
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
            SET FailedLoginCount = 0, LockoutUntil = NULL, UpdatedAt = SYSUTCDATETIME()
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

        // GA-001: External AMO users MUST complete OTP verification before portal access.
        if (user.Role == "ExternalAMO")
        {
            var code = await IssueOtpAsync(c, user);
            return Ok(new
            {
                requiresOtp = true,
                username = user.IdentityName,
                expiresInMinutes = 10,
                message = $"A 6-digit verification code has been sent to {user.IdentityName}.",
                devOtpCode = env.IsDevelopment() ? code : null
            });
        }

        await c.ExecuteAsync("UPDATE dbo.Users SET LastLoginAt = SYSUTCDATETIME() WHERE UserId = @UserId", new { user.UserId });
        var token = tokens.Create(user);
        SetSessionCookie(token);
        return Ok(new { requiresOtp = false, token, user });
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
