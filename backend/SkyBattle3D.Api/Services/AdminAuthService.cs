using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using SkyBattle3D.Api.Models;

namespace SkyBattle3D.Api.Services;

public enum CallerAuthStatus
{
    Unauthenticated = 0,
    NonAdminPlayer = 1,
    AdminAuthenticated = 2
}

/// <summary>
/// Manages Admin authentication sessions (HttpOnly Cookie + Bearer token) and Dedicated Server API key checks.
/// Explicitly distinguishes Unauthenticated (401) from authenticated Non-Admin Player tokens (403 Forbidden).
/// </summary>
public sealed class AdminAuthService
{
    public const string CookieName = "sb3d_admin_session";
    private readonly string _adminUser;
    private readonly byte[] _adminPasswordBytes;
    private readonly byte[] _serverKeyBytes;
    private readonly ConcurrentDictionary<string, (string Username, DateTime ExpiresAtUtc)> _sessions = new();

    public AdminAuthService(IConfiguration config, IHostEnvironment env)
    {
        _adminUser = Environment.GetEnvironmentVariable("SKYBATTLE_ADMIN_USER")
            ?? config["Auth:AdminUser"]
            ?? "admin";

        string? adminPass = Environment.GetEnvironmentVariable("SKYBATTLE_ADMIN_PASSWORD")
            ?? config["Auth:AdminPassword"];
        if (string.IsNullOrWhiteSpace(adminPass))
        {
            if (env.IsDevelopment())
            {
                // Ephemeral development fallback only when env var not supplied
                adminPass = "dev-admin-local-only";
            }
            else
            {
                throw new InvalidOperationException("Set SKYBATTLE_ADMIN_PASSWORD in non-development environments.");
            }
        }
        _adminPasswordBytes = Encoding.UTF8.GetBytes(adminPass);

        string? serverKey = Environment.GetEnvironmentVariable("SKYBATTLE_SERVER_API_KEY")
            ?? config["Auth:ServerApiKey"];
        if (string.IsNullOrWhiteSpace(serverKey))
        {
            serverKey = env.IsDevelopment()
                ? "dev-server-key-local-only"
                : throw new InvalidOperationException("Set SKYBATTLE_SERVER_API_KEY in non-development environments.");
        }
        _serverKeyBytes = Encoding.UTF8.GetBytes(serverKey);
    }

    public bool VerifyCredentials(string username, string password) =>
        string.Equals(username?.Trim(), _adminUser, StringComparison.Ordinal) &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(password ?? ""), _adminPasswordBytes);

    public (string SessionToken, AdminUserDto User)? TryLogin(string username, string password)
    {
        if (!string.Equals(username?.Trim(), _adminUser, StringComparison.Ordinal))
        {
            return null;
        }

        byte[] candidate = Encoding.UTF8.GetBytes(password ?? string.Empty);
        if (!CryptographicOperations.FixedTimeEquals(candidate, _adminPasswordBytes))
        {
            return null;
        }

        PurgeExpiredSessions();
        string rawToken = "adm_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        DateTime expiresAt = DateTime.UtcNow.AddHours(12);
        _sessions[Sha256Hex(rawToken)] = (_adminUser, expiresAt);
        return (rawToken, new AdminUserDto(_adminUser, "Admin", expiresAt.ToString("O")));
    }

    public void Logout(HttpContext ctx)
    {
        string? raw = ExtractRawAdminToken(ctx);
        if (!string.IsNullOrEmpty(raw))
        {
            _sessions.TryRemove(Sha256Hex(raw), out _);
        }
        ctx.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
    }

    public bool ValidateServerKey(HttpContext ctx)
    {
        if (!ctx.Request.Headers.TryGetValue("X-Server-Key", out var headerVals))
        {
            return false;
        }
        byte[] provided = Encoding.UTF8.GetBytes(headerVals.ToString());
        return CryptographicOperations.FixedTimeEquals(provided, _serverKeyBytes);
    }

    public static string? ExtractBearerToken(HttpContext ctx)
    {
        string auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            string tok = auth["Bearer ".Length..].Trim();
            return tok.Length > 0 ? tok : null;
        }
        return null;
    }

    private static string? ExtractRawAdminToken(HttpContext ctx)
    {
        string? bearer = ExtractBearerToken(ctx);
        if (!string.IsNullOrEmpty(bearer) && bearer.StartsWith("adm_", StringComparison.Ordinal))
        {
            return bearer;
        }
        if (ctx.Request.Cookies.TryGetValue(CookieName, out string? cookieTok) && !string.IsNullOrWhiteSpace(cookieTok))
        {
            return cookieTok.Trim();
        }
        return null;
    }

    public async Task<(CallerAuthStatus Status, AdminUserDto? Admin)> InspectAdminCallerAsync(
        HttpContext ctx,
        Func<string, Task<bool>> isValidPlayerTokenAsync)
    {
        string? adminRaw = ExtractRawAdminToken(ctx);
        if (!string.IsNullOrEmpty(adminRaw))
        {
            if (_sessions.TryGetValue(Sha256Hex(adminRaw), out var session))
            {
                if (session.ExpiresAtUtc > DateTime.UtcNow)
                {
                    return (CallerAuthStatus.AdminAuthenticated,
                        new AdminUserDto(session.Username, "Admin", session.ExpiresAtUtc.ToString("O")));
                }
                _sessions.TryRemove(Sha256Hex(adminRaw), out _);
            }
        }

        // If caller presented a valid or player-prefixed Bearer token, reject with 403 Forbidden (authenticated non-admin!)
        string? bearer = ExtractBearerToken(ctx);
        if (!string.IsNullOrEmpty(bearer) && !bearer.StartsWith("adm_", StringComparison.Ordinal))
        {
            if (bearer.StartsWith("pltk_", StringComparison.Ordinal) || await isValidPlayerTokenAsync(bearer))
            {
                return (CallerAuthStatus.NonAdminPlayer, null);
            }
        }

        return (CallerAuthStatus.Unauthenticated, null);
    }

    public static string Sha256Hex(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    private void PurgeExpiredSessions()
    {
        DateTime now = DateTime.UtcNow;
        foreach (var kv in _sessions)
        {
            if (kv.Value.ExpiresAtUtc <= now)
            {
                _sessions.TryRemove(kv.Key, out _);
            }
        }
    }
}
