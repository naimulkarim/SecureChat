using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SecureChat.API.Data;
using SecureChat.API.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace SecureChat.API.Services;

public interface IAuthService
{
    Task<AuthResult> RegisterAsync(RegisterRequest request);
    Task<AuthResult> LoginAsync(LoginRequest request);
    Task<AuthResult> RefreshAsync(string refreshToken);
    Task RevokeRefreshTokenAsync(string refreshToken);
}

public class AuthService : IAuthService
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    private readonly IAuditService _audit;

    public AuthService(AppDbContext db, IConfiguration config, IAuditService audit)
    {
        _db = db;
        _config = config;
        _audit = audit;
    }

    // ── Register ──────────────────────────────────────────────────────────────

    public async Task<AuthResult> RegisterAsync(RegisterRequest req)
    {
        if (await _db.Users.AnyAsync(u => u.Email == req.Email.ToLower()))
            return AuthResult.Fail("Email already registered.");

        var user = new User
        {
            Id           = Guid.NewGuid().ToString(),
            Email        = req.Email.ToLower().Trim(),
            DisplayName  = req.DisplayName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password, workFactor: 12),
            CreatedAt    = DateTime.UtcNow,
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("auth.register", user.Id, null);

        return await IssueTokensAsync(user);
    }

    // ── Login ─────────────────────────────────────────────────────────────────

    public async Task<AuthResult> LoginAsync(LoginRequest req)
    {
        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Email == req.Email.ToLower());

        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return AuthResult.Fail("Invalid credentials.");

        await _audit.LogAsync("auth.login", user.Id, null);
        return await IssueTokensAsync(user);
    }

    // ── Refresh ───────────────────────────────────────────────────────────────

    public async Task<AuthResult> RefreshAsync(string refreshToken)
    {
        var stored = await _db.RefreshTokens
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.Token == refreshToken && !r.IsRevoked);

        if (stored is null || stored.ExpiresAt < DateTime.UtcNow)
            return AuthResult.Fail("Invalid or expired refresh token.");

        stored.IsRevoked = true; // Rotate: revoke old, issue new
        await _db.SaveChangesAsync();

        return await IssueTokensAsync(stored.User);
    }

    // ── Revoke ────────────────────────────────────────────────────────────────

    public async Task RevokeRefreshTokenAsync(string refreshToken)
    {
        var stored = await _db.RefreshTokens.FirstOrDefaultAsync(r => r.Token == refreshToken);
        if (stored is not null)
        {
            stored.IsRevoked = true;
            await _db.SaveChangesAsync();
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private async Task<AuthResult> IssueTokensAsync(User user)
    {
        var jwt = GenerateJwt(user);

        var refresh = new RefreshToken
        {
            Token     = GenerateSecureToken(),
            UserId    = user.Id,
            ExpiresAt = DateTime.UtcNow.AddDays(30),
            IsRevoked = false,
        };
        _db.RefreshTokens.Add(refresh);
        await _db.SaveChangesAsync();

        return AuthResult.Ok(jwt, refresh.Token);
    }

    private string GenerateJwt(User user)
    {
        var key   = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
        };

        var token = new JwtSecurityToken(
            issuer:   _config["Jwt:Issuer"],
            audience: _config["Jwt:Audience"],
            claims:   claims,
            expires:  DateTime.UtcNow.AddMinutes(15), // Short-lived access token
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string GenerateSecureToken()
    {
        var bytes = new byte[64];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes);
    }
}

// ── DTOs ──────────────────────────────────────────────────────────────────────

public record RegisterRequest(string Email, string DisplayName, string Password);
public record LoginRequest(string Email, string Password);

public record AuthResult(bool Success, string? AccessToken, string? RefreshToken, string? Error)
{
    public static AuthResult Ok(string access, string refresh)
        => new(true, access, refresh, null);
    public static AuthResult Fail(string error)
        => new(false, null, null, error);
}
