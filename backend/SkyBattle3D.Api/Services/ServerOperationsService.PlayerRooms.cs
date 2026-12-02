using System.Collections.Concurrent;
using System.Text.Json;

namespace SkyBattle3D.Api.Services;

public sealed record PrivateRoomPolicyDto(
    bool AllowPlayerCreate,
    int MaxPlayersCap,
    int CooldownSeconds,
    int MaxCreationsPerHourPerPlayer,
    bool AllowHostStart,
    bool AllowHostLock,
    IReadOnlyList<string> BlockedPlayerIds,
    string UpdatedBy,
    string UpdatedAtUtc);

public sealed record UpdatePrivateRoomPolicyRequest(
    bool AllowPlayerCreate,
    int MaxPlayersCap,
    int CooldownSeconds,
    int MaxCreationsPerHourPerPlayer,
    bool AllowHostStart,
    bool AllowHostLock,
    IReadOnlyList<string>? BlockedPlayerIds = null,
    string? Reason = null);

public sealed record PrivateRoomHostInfo(
    string Code,
    string HostPlayerId,
    string HostCallsign,
    string CreatedByRole, // "Admin" | "Player"
    string CreatedAtUtc);

public sealed record PrivateRoomActivityEntry(
    string TimeUtc,
    string Action,
    string Code,
    string ActorId,
    string ActorCallsign,
    string ActorRole,
    int Capacity,
    bool Ok,
    string Summary);

public sealed record PrivateRoomGovernanceSnapshot(
    PrivateRoomPolicyDto Policy,
    PrivateRoomHostInfo? ActiveHost,
    IReadOnlyList<PrivateRoomActivityEntry> RecentActivity);

public sealed partial class ServerOperationsService
{
    private const int MaxActivityLogEntries = 30;
    private readonly object _govSync = new();
    private readonly SemaphoreSlim _playerCreateGate = new(1, 1);
    private readonly Dictionary<string, List<DateTimeOffset>> _playerCreateHistory = new(StringComparer.Ordinal);
    private readonly LinkedList<PrivateRoomActivityEntry> _recentActivity = new();
    private PrivateRoomHostInfo? _activeHost;

    private volatile PrivateRoomPolicyDto _policy = new(
        AllowPlayerCreate: true,
        MaxPlayersCap: 8,
        CooldownSeconds: 120,
        MaxCreationsPerHourPerPlayer: 5,
        AllowHostStart: true,
        AllowHostLock: true,
        BlockedPlayerIds: Array.Empty<string>(),
        UpdatedBy: "system-default",
        UpdatedAtUtc: DateTime.UtcNow.ToString("O"));

    private string PolicyFilePath => Path.Combine(_roomControlDir, "room-policy.json");

    public PrivateRoomPolicyDto GetPrivateRoomPolicy() => _policy;

    public PrivateRoomGovernanceSnapshot GetPrivateRoomGovernance()
    {
        lock (_govSync)
        {
            return new PrivateRoomGovernanceSnapshot(
                _policy,
                _activeHost,
                _recentActivity.ToArray());
        }
    }

    private void LoadPersistedPolicy()
    {
        try
        {
            if (!File.Exists(PolicyFilePath)) return;
            string raw = File.ReadAllText(PolicyFilePath);
            var loaded = JsonSerializer.Deserialize<PrivateRoomPolicyDto>(raw, JsonOpts);
            if (loaded != null) _policy = loaded;
        }
        catch
        {
            // Keep safe defaults if policy file is absent or unreadable.
        }
    }

    private void PersistPolicyLocked(PrivateRoomPolicyDto next)
    {
        try
        {
            Directory.CreateDirectory(_roomControlDir);
            string tmp = PolicyFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, JsonOpts));
            File.Move(tmp, PolicyFilePath, overwrite: true);
        }
        catch
        {
            // Directory may not exist in local dev without worker; RAM policy still applies immediately.
        }
    }

    public (bool Ok, string Message, PrivateRoomPolicyDto Policy) UpdatePrivateRoomPolicy(
        UpdatePrivateRoomPolicyRequest req,
        string adminUsername)
    {
        if (req.MaxPlayersCap is < 2 or > 8)
            return (false, "Giới hạn người chơi tối đa phải từ 2 đến 8.", _policy);
        if (req.CooldownSeconds is < 10 or > 3600)
            return (false, "Cooldown tạo phòng phải từ 10 đến 3600 giây.", _policy);
        if (req.MaxCreationsPerHourPerPlayer is < 1 or > 30)
            return (false, "Giới hạn số phòng mỗi giờ phải từ 1 đến 30.", _policy);

        var cleanedBlocklist = (req.BlockedPlayerIds ?? _policy.BlockedPlayerIds)
            .Select(id => (id ?? string.Empty).Trim())
            .Where(id => id.Length is >= 4 and <= 80)
            .Distinct(StringComparer.Ordinal)
            .Take(500)
            .ToArray();

        var next = new PrivateRoomPolicyDto(
            AllowPlayerCreate: req.AllowPlayerCreate,
            MaxPlayersCap: req.MaxPlayersCap,
            CooldownSeconds: req.CooldownSeconds,
            MaxCreationsPerHourPerPlayer: req.MaxCreationsPerHourPerPlayer,
            AllowHostStart: req.AllowHostStart,
            AllowHostLock: req.AllowHostLock,
            BlockedPlayerIds: cleanedBlocklist,
            UpdatedBy: adminUsername,
            UpdatedAtUtc: DateTime.UtcNow.ToString("O"));

        lock (_govSync)
        {
            _policy = next;
            PersistPolicyLocked(next);
        }

        return (true, $"Đã lưu chính sách phòng riêng (PlayerCreate={(next.AllowPlayerCreate ? "BẬT" : "TẮT")}, Max {next.MaxPlayersCap}, Cooldown {next.CooldownSeconds}s).", next);
    }

    public (bool Ok, string Message, PrivateRoomPolicyDto Policy) SetPlayerRoomBlacklist(
        string playerId,
        bool blocked,
        string adminUsername)
    {
        string cleanId = (playerId ?? string.Empty).Trim();
        if (cleanId.Length is < 4 or > 80)
            return (false, "PlayerId không hợp lệ.", _policy);

        lock (_govSync)
        {
            var list = new HashSet<string>(_policy.BlockedPlayerIds, StringComparer.Ordinal);
            if (blocked) list.Add(cleanId);
            else list.Remove(cleanId);

            var next = _policy with
            {
                BlockedPlayerIds = list.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                UpdatedBy = adminUsername,
                UpdatedAtUtc = DateTime.UtcNow.ToString("O")
            };
            _policy = next;
            PersistPolicyLocked(next);
            return (true, blocked
                ? $"Đã cấm tài khoản {cleanId} tự tạo phòng riêng."
                : $"Đã gỡ cấm tạo phòng cho tài khoản {cleanId}.", next);
        }
    }

    public void RecordAdminRoomLifecycle(string action, string code, string adminUsername, int capacity, bool ok, string summary)
    {
        lock (_govSync)
        {
            if (action == "create" && ok && !string.IsNullOrWhiteSpace(code))
            {
                _activeHost = new PrivateRoomHostInfo(code, adminUsername, adminUsername, "Admin", DateTime.UtcNow.ToString("O"));
            }
            else if (action == "close" && ok)
            {
                _activeHost = null;
            }
            AppendActivityLocked(action, code, adminUsername, adminUsername, "Admin", capacity, ok, summary);
        }
    }

    private void AppendActivityLocked(
        string action, string code, string actorId, string actorCallsign, string role, int capacity, bool ok, string summary)
    {
        _recentActivity.AddFirst(new PrivateRoomActivityEntry(
            DateTime.UtcNow.ToString("O"),
            action,
            code,
            actorId,
            actorCallsign,
            role,
            capacity,
            ok,
            summary));
        while (_recentActivity.Count > MaxActivityLogEntries)
            _recentActivity.RemoveLast();
    }

    public async Task<(bool Ok, int StatusCode, PrivateRoomStatusView Status)> PlayerCreateRoomAsync(
        string playerId,
        string callsign,
        int requestedMaxPlayers,
        CancellationToken ct = default)
    {
        var policy = _policy;
        if (!policy.AllowPlayerCreate)
        {
            return (false, StatusCodes.Status403Forbidden,
                new PrivateRoomStatusView(false, true, "Quản trị viên hiện đang tạm khóa chức năng người chơi tự tạo phòng riêng.", "", 7781, "closed", 0, policy.MaxPlayersCap, 0, -1, []));
        }

        if (policy.BlockedPlayerIds.Contains(playerId, StringComparer.Ordinal))
        {
            return (false, StatusCodes.Status403Forbidden,
                new PrivateRoomStatusView(false, true, "Tài khoản của bạn đã bị hạn chế quyền tạo phòng riêng.", "", 7781, "closed", 0, policy.MaxPlayersCap, 0, -1, []));
        }

        await _playerCreateGate.WaitAsync(ct);
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            lock (_govSync)
            {
                if (_playerCreateHistory.TryGetValue(playerId, out var stamps))
                {
                    stamps.RemoveAll(t => now - t > TimeSpan.FromHours(1));
                    if (stamps.Count > 0)
                    {
                        double elapsed = (now - stamps[^1]).TotalSeconds;
                        if (elapsed < policy.CooldownSeconds)
                        {
                            int waitSec = (int)Math.Ceiling(policy.CooldownSeconds - elapsed);
                            return (false, StatusCodes.Status429TooManyRequests,
                                new PrivateRoomStatusView(false, true, $"Vui lòng chờ {waitSec} giây trước khi tạo phòng mới.", "", 7781, "closed", 0, policy.MaxPlayersCap, 0, -1, []));
                        }
                    }
                    if (stamps.Count >= policy.MaxCreationsPerHourPerPlayer)
                    {
                        return (false, StatusCodes.Status429TooManyRequests,
                            new PrivateRoomStatusView(false, true, $"Bạn đã đạt giới hạn {policy.MaxCreationsPerHourPerPlayer} phòng/giờ. Vui lòng thử lại sau.", "", 7781, "closed", 0, policy.MaxPlayersCap, 0, -1, []));
                    }
                }
            }

            // Ensure no active room is currently open before creating
            var current = await GetCurrentRoomStatusAsync(null, ct);
            if (!current.ServerReachable)
            {
                return (false, StatusCodes.Status503ServiceUnavailable,
                    new PrivateRoomStatusView(false, false, "Máy chủ phòng riêng (UDP 7781) hiện đang bảo trì hoặc chưa bật.", "", 7781, "offline", 0, policy.MaxPlayersCap, 0, -1, []));
            }
            if (!string.IsNullOrWhiteSpace(current.Code) && current.Phase is "waiting" or "playing")
            {
                return (false, StatusCodes.Status409Conflict,
                    new PrivateRoomStatusView(false, true, "Máy chủ phòng riêng hiện đang có một trận hoạt động. Vui lòng thử lại sau khi phòng trống.", "", 7781, current.Phase, current.Players, current.Capacity, current.SecondsLeft, current.WinnerActorId, []));
            }

            int clamped = Math.Clamp(requestedMaxPlayers <= 0 ? policy.MaxPlayersCap : requestedMaxPlayers, 2, policy.MaxPlayersCap);
            var created = await CreateRoomAsync(clamped, ct);

            lock (_govSync)
            {
                if (created.Ok && !string.IsNullOrWhiteSpace(created.Code))
                {
                    if (!_playerCreateHistory.TryGetValue(playerId, out var stamps))
                    {
                        stamps = new List<DateTimeOffset>(4);
                        _playerCreateHistory[playerId] = stamps;
                    }
                    stamps.Add(now);
                    _activeHost = new PrivateRoomHostInfo(created.Code, playerId, callsign, "Player", DateTime.UtcNow.ToString("O"));
                }
                AppendActivityLocked("create", created.Code, playerId, callsign, "Player", clamped, created.Ok, created.Message);
            }

            return (created.Ok, created.Ok ? StatusCodes.Status200OK : StatusCodes.Status409Conflict, created);
        }
        finally
        {
            _playerCreateGate.Release();
        }
    }

    public async Task<(bool Ok, int StatusCode, PrivateRoomStatusView Status)> PlayerManageOwnRoomAsync(
        string playerId,
        string callsign,
        string action,
        string code,
        bool? locked = null,
        CancellationToken ct = default)
    {
        string normCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        var policy = _policy;

        PrivateRoomHostInfo? host;
        lock (_govSync) host = _activeHost;

        if (host == null || !host.Code.Equals(normCode, StringComparison.OrdinalIgnoreCase) ||
            !host.HostPlayerId.Equals(playerId, StringComparison.Ordinal))
        {
            return (false, StatusCodes.Status403Forbidden,
                new PrivateRoomStatusView(false, true, "Chỉ chủ phòng tạo ra phòng này mới có quyền thao tác.", normCode, 7781, "closed", 0, 8, 0, -1, []));
        }

        if (action == "start" && !policy.AllowHostStart)
        {
            return (false, StatusCodes.Status403Forbidden,
                new PrivateRoomStatusView(false, true, "Quản trị viên đã tắt quyền chủ phòng tự bắt đầu trận.", normCode, 7781, "waiting", 0, 8, 0, -1, []));
        }

        if (action == "lock" && !policy.AllowHostLock)
        {
            return (false, StatusCodes.Status403Forbidden,
                new PrivateRoomStatusView(false, true, "Quản trị viên đã tắt quyền chủ phòng khóa/mở phòng.", normCode, 7781, "waiting", 0, 8, 0, -1, []));
        }

        PrivateRoomStatusView res = action switch
        {
            "start" => await StartRoomAsync(normCode, ct),
            "lock" => await SetRoomLockAsync(normCode, locked ?? true, ct),
            "close" => await CloseRoomAsync(normCode, ct),
            _ => new PrivateRoomStatusView(false, true, "Lệnh phòng không hợp lệ.", normCode, 7781, "closed", 0, 8, 0, -1, [])
        };

        lock (_govSync)
        {
            if (action == "close" && res.Ok) _activeHost = null;
            AppendActivityLocked(action, normCode, playerId, callsign, "Player", res.Capacity, res.Ok, res.Message);
        }

        return (res.Ok, res.Ok ? StatusCodes.Status200OK : StatusCodes.Status409Conflict, res);
    }
}
