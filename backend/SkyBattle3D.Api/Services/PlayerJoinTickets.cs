using System.Security.Cryptography;

namespace SkyBattle3D.Api.Services;

/// <summary>Short-lived proof for the dedicated server. Game account credentials stay on HTTPS.</summary>
public sealed class PlayerJoinTickets
{
    public sealed record Destination(string RoomId, string PlayerId, bool Captain, bool Resume);

    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);
    private readonly Dictionary<string, (string TokenHash, DateTime Expires, Destination? Room, string? ClientVersion)> _tickets = new();

    public string? Issue(string sessionToken, Destination? room = null,string? clientVersion = null)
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
            _tickets.Add(AdminAuthService.Sha256Hex(ticket), (AdminAuthService.Sha256Hex(sessionToken), now + Lifetime, room,clientVersion));
            return ticket;
        }
    }

    public (string Hash, Destination? Room,string? ClientVersion)? Redeem(string ticket, string? roomId, string? aircraftCode)
    {
        if (ticket.Length != 69 || !ticket.StartsWith("join_", StringComparison.Ordinal)) return null;
        lock (_tickets)
        {
            string key = AdminAuthService.Sha256Hex(ticket);
            if (!_tickets.TryGetValue(key, out var value)) return null;
            if (value.Room is { } room && (room.RoomId != roomId ||
                (!room.Resume && room.Captain != string.Equals(aircraftCode, "cvn01_colossus", StringComparison.OrdinalIgnoreCase))))
                return null;
            _tickets.Remove(key);
            return value.Expires > DateTime.UtcNow ? (value.TokenHash, value.Room,value.ClientVersion) : null;
        }
    }
}
