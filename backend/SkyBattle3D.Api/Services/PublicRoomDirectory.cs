using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Services;

public sealed record RoomHeartbeat(string RoomId, string Mode, string Host, int Port, int Capacity,
    string MatchId, bool Accepting, string[] Pilots, string[] Captains);

public sealed record RoomEndpoint(string RoomId, string Host, int Port);
public sealed record PublicRoomStatus(string RoomId, string Mode, string Host, int Port, int Capacity,
    int Players, int Reservations, bool Accepting);

public sealed class PublicRoomDirectory(TimeProvider clock, IConfiguration configuration)
{
    private const int MaxRooms = 512;
    private static readonly TimeSpan RoomLifetime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan HoldLifetime = TimeSpan.FromSeconds(25);
    private readonly object _gate = new();
    private readonly Dictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Player, string Mode), Hold> _holds = new();
    private readonly PriorityQueue<Hold, DateTimeOffset> _expirations = new();
    private readonly HashSet<string> _managed = new(
        (configuration["Matchmaking:RequiredModes"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase);

    private sealed class Room(RoomHeartbeat report, DateTimeOffset expires)
    {
        internal RoomHeartbeat Report = report;
        internal DateTimeOffset Expires = expires;
        internal readonly Dictionary<string, Hold> Holds = new(StringComparer.Ordinal);

        internal bool HasPlayer(string player) => Report.Pilots.Contains(player, StringComparer.Ordinal) ||
            Report.Captains.Contains(player, StringComparer.Ordinal);

        internal int Used(bool captain) => (captain ? Report.Captains.Length : Report.Pilots.Length) +
            Holds.Values.Count(hold => hold.Captain == captain);

        internal RoomEndpoint Endpoint => new(Report.RoomId, Report.Host, Report.Port);
    }

    private sealed record Hold(string Player, Room Room, bool Captain, DateTimeOffset Expires);

    public static bool Supports(string? mode) => mode is "Domination" or "EndlessAirspace" or "OpenSurvival" or "CarrierBattle";

    public bool Report(RoomHeartbeat report)
    {
        if (!Supports(report.Mode) || !Guid.TryParseExact(report.RoomId, "N", out _) ||
            string.IsNullOrWhiteSpace(report.Host) || report.Host.Length > 253 ||
            Uri.CheckHostName(report.Host) == UriHostNameType.Unknown || report.Port is < 1024 or > 65535 ||
            report.MatchId == null || report.MatchId.Length > 64 ||
            !ValidOccupancy(report)) return false;

        lock (_gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (_rooms.TryGetValue(report.RoomId, out var room))
            {
                if (room.Report.Mode != report.Mode || room.Report.Host != report.Host ||
                    room.Report.Port != report.Port || room.Report.Capacity != report.Capacity) return false;
                room.Report = report;
                room.Expires = now + RoomLifetime;
                foreach (string id in report.Pilots.Concat(report.Captains))
                    if (room.Holds.TryGetValue(id, out var hold)) Release(hold);
            }
            else
            {
                var previous = _rooms.Values.FirstOrDefault(entry =>
                    entry.Report.Host == report.Host && entry.Report.Port == report.Port);
                if (previous != null) Remove(previous);
                if (_rooms.Count >= MaxRooms) return false;
                _rooms.Add(report.RoomId, new Room(report, now + RoomLifetime));
            }
            _managed.Add(report.Mode);
            return true;
        }
    }

    public (bool Managed, RoomEndpoint? Endpoint) Assign(string player, string mode, bool captain, string? matchId)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            Prune(now);
            if (!_managed.Contains(mode)) return (false, null);
            var key = (player, mode);

            if (!string.IsNullOrEmpty(matchId))
            {
                var resume = _rooms.Values.FirstOrDefault(room => room.Report.Mode == mode &&
                    room.Report.MatchId == matchId && (room.HasPlayer(player) || room.Holds.ContainsKey(player)));
                return (true, resume?.Endpoint);
            }

            // An occupied slot or a live reservation keeps retries on the same room.
            foreach (Room room in _rooms.Values)
                if (room.Report.Mode == mode && room.HasPlayer(player)) return (true, room.Endpoint);
            if (_holds.TryGetValue(key, out var current))
            {
                if (current.Captain == captain && current.Room.Report.Accepting) return (true, current.Room.Endpoint);
                Release(current);
            }

            Room? best = null;
            double bestFill = -1;
            foreach (Room room in _rooms.Values)
            {
                var report = room.Report;
                if (!report.Accepting || report.Mode != mode) continue;
                int capacity = mode == "CarrierBattle" ? (captain ? 2 : 6) : report.Capacity;
                if (room.Used(captain) >= capacity) continue;
                double fill = (report.Pilots.Length + report.Captains.Length + room.Holds.Count) / (double)report.Capacity;
                if (fill > bestFill || (fill == bestFill && string.CompareOrdinal(report.RoomId, best?.Report.RoomId) < 0))
                {
                    best = room;
                    bestFill = fill;
                }
            }

            if (best == null) return (true, null);
            var reservation = new Hold(player, best, captain, now + HoldLifetime);
            best.Holds.Add(player, reservation);
            _holds.Add(key, reservation);
            _expirations.Enqueue(reservation, reservation.Expires);
            return (true, best.Endpoint);
        }
    }

    public bool CanRedeem(PlayerJoinTickets.Destination destination)
    {
        lock (_gate)
        {
            Prune(clock.GetUtcNow());
            return _rooms.TryGetValue(destination.RoomId, out var room) &&
                (room.HasPlayer(destination.PlayerId) || room.Holds.TryGetValue(destination.PlayerId, out var hold) &&
                    (destination.Resume || room.Report.Accepting && hold.Captain == destination.Captain));
        }
    }

    public PublicRoomStatus[] GetRooms()
    {
        lock (_gate)
        {
            Prune(clock.GetUtcNow());
            return _rooms.Values.Select(room => new PublicRoomStatus(room.Report.RoomId, room.Report.Mode,
                room.Report.Host, room.Report.Port, room.Report.Capacity, room.Report.Pilots.Length + room.Report.Captains.Length,
                room.Holds.Count, room.Report.Accepting)).ToArray();
        }
    }

    private static bool ValidOccupancy(RoomHeartbeat report)
    {
        int max = report.Mode switch { "EndlessAirspace" => 64, "OpenSurvival" => SurvivalRoomCapacity.Maximum, _ => 8 };
        return report.Capacity >= 2 && report.Capacity <= max && report.Pilots != null && report.Captains != null &&
            report.Pilots.Length + report.Captains.Length <= report.Capacity &&
            (report.Mode == "CarrierBattle" ? report.Capacity == 8 && report.Pilots.Length <= 6 && report.Captains.Length <= 2
                : report.Captains.Length == 0) &&
            report.Pilots.Concat(report.Captains).All(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 96) &&
            report.Pilots.Concat(report.Captains).Distinct(StringComparer.Ordinal).Count() == report.Pilots.Length + report.Captains.Length;
    }

    private void Prune(DateTimeOffset now)
    {
        while (_expirations.TryPeek(out var hold, out var expires) && expires <= now)
        {
            _expirations.Dequeue();
            Release(hold);
        }
        foreach (Room room in _rooms.Values)
            if (room.Expires <= now) Remove(room);
    }

    private void Remove(Room room)
    {
        _rooms.Remove(room.Report.RoomId);
        foreach (var hold in room.Holds.Values) Release(hold);
    }

    private void Release(Hold hold)
    {
        var key = (hold.Player, hold.Room.Report.Mode);
        if (!_holds.TryGetValue(key, out var current) || !ReferenceEquals(hold, current)) return;
        _holds.Remove(key);
        hold.Room.Holds.Remove(hold.Player);
    }
}
