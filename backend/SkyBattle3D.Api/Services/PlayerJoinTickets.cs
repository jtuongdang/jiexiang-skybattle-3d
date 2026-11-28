using System.Security.Cryptography;

namespace SkyBattle3D.Api.Services;

/// <summary>Short-lived proof for the dedicated server. Game account credentials stay on HTTPS.</summary>
public sealed class PlayerJoinTickets
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);
    private readonly Dictionary<string, (string TokenHash, DateTime Expires)> _tickets = new();

    public string? Issue(string sessionToken)
    {
        string ticket = "join_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        DateTime now = DateTime.UtcNow;
        lock (_tickets)
        {
            if (_tickets.Count >= 8192)
            {
                foreach (var key in _tickets.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray())
                    _tickets.Remove(key);
                if (_tickets.Count >= 8192) return null;
            }
            _tickets.Add(AdminAuthService.Sha256Hex(ticket), (AdminAuthService.Sha256Hex(sessionToken), now + Lifetime));
            return ticket;
        }
    }

    public string? Redeem(string ticket)
    {
        if (ticket.Length != 69 || !ticket.StartsWith("join_", StringComparison.Ordinal)) return null;
        lock (_tickets)
        {
            return _tickets.Remove(AdminAuthService.Sha256Hex(ticket), out var value) && value.Expires > DateTime.UtcNow
                ? value.TokenHash : null;
        }
    }
}
