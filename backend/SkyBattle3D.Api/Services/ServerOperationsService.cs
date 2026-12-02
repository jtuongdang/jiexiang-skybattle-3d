using System.Text.Json;

namespace SkyBattle3D.Api.Services;

public sealed record ServerTelemetryView(
    string HealthState, // "live" | "stale" | "unreachable"
    string StatusMessage,
    string StatusFilePath,
    string? ObservedUtc,
    double? AgeSeconds,
    int PlayersOnline,
    int PendingHandshakes,
    int UptimeSeconds,
    int IdleSeconds,
    bool IdleAutoStopEnabled,
    bool ShuttingDown);

public sealed record PrivateRoomStandingDto(
    int ActorId,
    string Callsign,
    bool Alive,
    int Kills,
    int Place);

public sealed record PrivateRoomStatusView(
    bool Ok,
    bool ServerReachable,
    string Message,
    string Code,
    int Port,
    string Phase, // "closed" | "waiting" | "playing" | "finished" | "offline"
    int Players,
    int Capacity,
    int SecondsLeft,
    int WinnerActorId,
    IReadOnlyList<PrivateRoomStandingDto> Standings,
    bool? IsLocked = null);

public sealed record SetPrivateRoomLockRequest(bool? Locked);

/// <summary>
/// Bridges ASP.NET Core Admin API to:
/// 1) Domination Dedicated Server telemetry JSON (SKYBATTLE_STATUS_FILE) with Live / Stale / Unreachable classification
/// 2) Elimination Private Room filesystem IPC (SKYBATTLE_ROOM_CONTROL_DIR) matching EliminationRoom.RoomControl.
/// </summary>
public sealed partial class ServerOperationsService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _statusFilePath;
    private readonly string _roomControlDir;
    private string _knownRoomCode = string.Empty;
    private readonly object _codeSync = new();

    public ServerOperationsService(IConfiguration config)
    {
        _statusFilePath = Environment.GetEnvironmentVariable("SKYBATTLE_STATUS_FILE")
            ?? config["Operations:StatusFile"]
            ?? "/var/lib/skybattle-server/status.json";

        _roomControlDir = Environment.GetEnvironmentVariable("SKYBATTLE_ROOM_CONTROL_DIR")
            ?? config["Operations:RoomControlDir"]
            ?? "/run/skybattle-elimination";

        TryLoadPersistedRoomCode();
        LoadPersistedPolicy();
    }

    public string RoomControlDirectory => _roomControlDir;

    public async Task<ServerTelemetryView> ReadDominationTelemetryAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_statusFilePath))
        {
            return new ServerTelemetryView(
                HealthState: "unreachable",
                StatusMessage: "Không tìm thấy tệp trạng thái máy chủ hoặc máy chủ Domination đang tắt.",
                StatusFilePath: _statusFilePath,
                ObservedUtc: null,
                AgeSeconds: null,
                PlayersOnline: 0,
                PendingHandshakes: 0,
                UptimeSeconds: 0,
                IdleSeconds: 0,
                IdleAutoStopEnabled: false,
                ShuttingDown: false);
        }

        try
        {
            string raw = await File.ReadAllTextAsync(_statusFilePath, ct);
            var doc = JsonSerializer.Deserialize<RawStatusPayload>(raw, JsonOpts);
            if (doc == null || string.IsNullOrWhiteSpace(doc.ObservedUtc) ||
                !DateTimeOffset.TryParse(doc.ObservedUtc, out DateTimeOffset observed))
            {
                return new ServerTelemetryView(
                    "unreachable",
                    "Tệp trạng thái máy chủ không đọc được định dạng hợp lệ.",
                    _statusFilePath, null, null, 0, 0, 0, 0, false, false);
            }

            double ageSec = Math.Max(0.0, (DateTimeOffset.UtcNow - observed).TotalSeconds);

            // Live <= 8s (server writes every 2s); Stale 8..30s; Unreachable > 30s
            string state;
            string msg;
            if (ageSec <= 8.0)
            {
                state = doc.ShuttingDown ? "stale" : "live";
                msg = doc.ShuttingDown
                    ? "Máy chủ đang trong tiến trình tự tắt do phòng trống."
                    : $"Đang cập nhật trực tiếp ({ageSec:F1} giây trước).";
            }
            else if (ageSec <= 30.0)
            {
                state = "stale";
                msg = $"Dữ liệu cũ ({ageSec:F0} giây chưa có nhịp mới — kiểm tra tải hoặc tiến trình máy chủ).";
            }
            else
            {
                state = "unreachable";
                msg = $"Máy chủ không phản hồi (lần cập nhật cuối cách đây {ageSec:F0} giây).";
            }

            return new ServerTelemetryView(
                HealthState: state,
                StatusMessage: msg,
                StatusFilePath: _statusFilePath,
                ObservedUtc: doc.ObservedUtc,
                AgeSeconds: Math.Round(ageSec, 1),
                PlayersOnline: doc.Players,
                PendingHandshakes: doc.Handshakes,
                UptimeSeconds: doc.UptimeSeconds,
                IdleSeconds: doc.IdleSeconds,
                IdleAutoStopEnabled: doc.IdleAutoStopEnabled,
                ShuttingDown: doc.ShuttingDown);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new ServerTelemetryView(
                "unreachable",
                $"Không thể truy cập tệp trạng thái máy chủ: {ex.Message}",
                _statusFilePath, null, null, 0, 0, 0, 0, false, false);
        }
    }

    public bool IsEliminationServerLockHeld()
    {
        if (!Directory.Exists(_roomControlDir)) return false;
        string lockPath = Path.Combine(_roomControlDir, "server.lock");
        if (!File.Exists(lockPath)) return false;
        try
        {
            using var fs = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            // If we could acquire exclusive lock, no Elimination server process holds it!
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<PrivateRoomStatusView> GetCurrentRoomStatusAsync(string? explicitCode = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(_roomControlDir) || !IsEliminationServerLockHeld())
        {
            return new PrivateRoomStatusView(
                Ok: false,
                ServerReachable: false,
                Message: $"Tiến trình máy chủ Phòng riêng (UDP 7781) chưa chạy hoặc chưa mở khóa thư mục '{_roomControlDir}'.",
                Code: string.Empty,
                Port: 7781,
                Phase: "offline",
                Players: 0,
                Capacity: 8,
                SecondsLeft: 0,
                WinnerActorId: -1,
                Standings: []);
        }

        bool queryingSpecificRoom = !string.IsNullOrWhiteSpace(explicitCode);
        string codeToQuery = queryingSpecificRoom ? explicitCode!.Trim().ToUpperInvariant() : GetKnownRoomCode();

        if (string.IsNullOrEmpty(codeToQuery))
        {
            return new PrivateRoomStatusView(
                Ok: true,
                ServerReachable: true,
                Message: "Máy chủ phòng riêng đang sẵn sàng. Hiện chưa có phòng nào mở.",
                Code: string.Empty,
                Port: 7781,
                Phase: "closed",
                Players: 0,
                Capacity: 8,
                SecondsLeft: 0,
                WinnerActorId: -1,
                Standings: []);
        }

        var resp = await SendRoomCommandAsync("status", codeToQuery, 0, ct);
        if (!queryingSpecificRoom && !resp.Ok && resp.Phase == "closed")
        {
            ClearKnownRoomCode(codeToQuery);
            return resp with
            {
                Ok = true,
                Code = string.Empty,
                Message = "Hiện chưa có phòng riêng nào đang mở. Bạn có thể tạo phòng mới."
            };
        }
        return resp;
    }

    public async Task<PrivateRoomStatusView> CreateRoomAsync(int maxPlayers, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(maxPlayers, 2, 8);
        var resp = await SendRoomCommandAsync("create", string.Empty, clamped, ct);
        if (resp.Ok && !string.IsNullOrWhiteSpace(resp.Code))
        {
            SetKnownRoomCode(resp.Code);
        }
        else if (!string.IsNullOrWhiteSpace(resp.Code))
        {
            SetKnownRoomCode(resp.Code);
        }
        return resp;
    }

    public async Task<PrivateRoomStatusView> StartRoomAsync(string code, CancellationToken ct = default)
    {
        string normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        return await SendRoomCommandAsync("start", normalized, 0, ct);
    }

    public Task<PrivateRoomStatusView> SetRoomLockAsync(string code, bool locked, CancellationToken ct = default)
        => SendRoomCommandAsync(locked ? "lock" : "unlock", code.Trim().ToUpperInvariant(), 0, ct);

    public async Task<PrivateRoomStatusView> CloseRoomAsync(string code, CancellationToken ct = default)
    {
        string normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        var resp = await SendRoomCommandAsync("close", normalized, 0, ct);
        if (resp.Ok)
        {
            ClearKnownRoomCode(normalized);
        }
        return resp;
    }

    private async Task<PrivateRoomStatusView> SendRoomCommandAsync(
        string action,
        string code,
        int maxPlayers,
        CancellationToken ct)
    {
        if (!IsEliminationServerLockHeld())
        {
            return new PrivateRoomStatusView(
                false, false, "Tiến trình máy chủ phòng riêng chưa sẵn sàng.",
                code, 7781, "offline", 0, 8, 0, -1, []);
        }

        string reqId = Guid.NewGuid().ToString("N");
        string tmpPath = Path.Combine(_roomControlDir, $"{reqId}.input");
        string reqPath = Path.Combine(_roomControlDir, $"{reqId}.request.json");
        string resPath = Path.Combine(_roomControlDir, $"{reqId}.response.json");

        var payload = new
        {
            action,
            code = code.Trim().ToUpperInvariant(),
            maxPlayers,
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 5
        };

        try
        {
            await File.WriteAllTextAsync(tmpPath, JsonSerializer.Serialize(payload, JsonOpts), ct);
            File.Move(tmpPath, reqPath, overwrite: true);

            DateTime deadline = DateTime.UtcNow.AddSeconds(4.5);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (File.Exists(resPath))
                {
                    string json = await File.ReadAllTextAsync(resPath, ct);
                    var parsed = JsonSerializer.Deserialize<RawRoomResponse>(json, JsonOpts);
                    if (parsed == null)
                    {
                        return new PrivateRoomStatusView(false, false, "Phản hồi từ tiến trình phòng không hợp lệ.", code, 7781, "offline", 0, 8, 0, -1, []);
                    }

                    string phase = string.IsNullOrWhiteSpace(parsed.Phase)
                        ? (parsed.Ok ? "waiting" : "closed")
                        : parsed.Phase;

                    string msg = !string.IsNullOrWhiteSpace(parsed.Message)
                        ? parsed.Message
                        : phase switch
                        {
                            "waiting" => $"Phòng {parsed.Code} đang mở sảnh chờ ({parsed.Players}/{parsed.Capacity} kết nối).",
                            "playing" => $"Trận đấu phòng {parsed.Code} đang diễn ra ({parsed.SecondsLeft}s còn lại).",
                            "finished" => $"Trận đấu phòng {parsed.Code} đã kết thúc.",
                            "closed" => "Đã đóng phòng riêng.",
                            _ => "Đã cập nhật trạng thái phòng."
                        };

                    return new PrivateRoomStatusView(
                        Ok: parsed.Ok,
                        ServerReachable: true,
                        Message: msg,
                        Code: parsed.Code ?? code,
                        Port: parsed.Port > 0 ? parsed.Port : 7781,
                        Phase: phase,
                        Players: parsed.Players,
                        Capacity: parsed.Capacity > 0 ? parsed.Capacity : (maxPlayers > 0 ? maxPlayers : 8),
                        SecondsLeft: parsed.SecondsLeft,
                        WinnerActorId: parsed.WinnerActorId,
                        Standings: parsed.Standings ?? [],
                        IsLocked: parsed.IsLocked);
                }

                await Task.Delay(65, ct);
            }

            return new PrivateRoomStatusView(
                false,
                false,
                "Máy chủ phòng riêng (UDP 7781) không phản hồi lệnh quản trị trong 4,5 giây.",
                code, 7781, "offline", 0, 8, 0, -1, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PrivateRoomStatusView(false, false,
                "Không đọc hoặc ghi được lệnh phòng riêng. Kiểm tra tiến trình và quyền thư mục điều khiển.",
                code, 7781, "offline", 0, 8, 0, -1, []);
        }
        finally
        {
            TryDeleteQuietly(tmpPath);
            TryDeleteQuietly(reqPath);
            TryDeleteQuietly(resPath);
        }
    }

    private string GetKnownRoomCode()
    {
        lock (_codeSync) return _knownRoomCode;
    }

    private void ClearKnownRoomCode(string expectedCode)
    {
        lock (_codeSync)
        {
            if (_knownRoomCode == expectedCode) SetKnownRoomCode(string.Empty);
        }
    }

    private void SetKnownRoomCode(string code)
    {
        lock (_codeSync)
        {
            _knownRoomCode = code ?? string.Empty;
            try
            {
                if (Directory.Exists(_roomControlDir))
                {
                    string meta = Path.Combine(_roomControlDir, "active_room_code.txt");
                    if (string.IsNullOrEmpty(_knownRoomCode))
                    {
                        TryDeleteQuietly(meta);
                    }
                    else
                    {
                        File.WriteAllText(meta, _knownRoomCode);
                    }
                }
            }
            catch
            {
                // Non-fatal metadata persistence
            }
        }
    }

    private void TryLoadPersistedRoomCode()
    {
        try
        {
            string meta = Path.Combine(_roomControlDir, "active_room_code.txt");
            if (File.Exists(meta))
            {
                _knownRoomCode = File.ReadAllText(meta).Trim().ToUpperInvariant();
            }
        }
        catch
        {
            _knownRoomCode = string.Empty;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private sealed record RawStatusPayload(
        string? ObservedUtc,
        int Players,
        int Handshakes,
        int UptimeSeconds,
        int IdleSeconds,
        bool IdleAutoStopEnabled,
        bool ShuttingDown);

    private sealed record RawRoomResponse(
        bool Ok,
        string? Message,
        string? Code,
        int Port,
        string? Phase,
        int Players,
        int Capacity,
        int SecondsLeft,
        int WinnerActorId,
        PrivateRoomStandingDto[]? Standings,
        bool? IsLocked);
}
