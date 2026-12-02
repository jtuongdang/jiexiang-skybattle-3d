using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Network;

public sealed record HangarAircraftMeta(
    string AircraftCode,
    int ClassId,
    string AcquisitionMode,
    int CoinPrice,
    bool IsOwned,
    int SpeedRating,
    int FirepowerRating,
    int DefenseRating,
    int AgilityRating,
    AircraftClassSpec SimulationSpec,
    int DiamondPrice = 0);

public sealed record HangarEconomySnapshot(
    string PlayerId,
    string Callsign,
    int CoinBalance,
    string SelectedAircraftCode,
    bool RevocationFallbackApplied,
    string? RevokedPreviousAircraftCode,
    int ActiveConfigVersion,
    IReadOnlyDictionary<AircraftClassId, HangarAircraftMeta> ByClass,
    int DiamondBalance = 0);

public sealed record DiamondPackInfo(
    string Id,
    int Diamonds,
    int BonusDiamonds,
    string PriceLabel,
    string Tag);

public sealed record MonetizationPopupInfo(
    string PromoKey,
    int Revision,
    bool Enabled,
    string BadgeText,
    string Title,
    string Subtitle,
    string FeaturedAircraftCode,
    int BonusDiamonds,
    int DiscountPercent,
    string PriceLabel,
    string OriginalPriceLabel,
    string CtaLabel,
    string ContactInstruction);

public sealed record PublicMonetizationSnapshot(
    bool HasActivePopup,
    MonetizationPopupInfo? Popup,
    DiamondPackInfo[]? Packs,
    string? ContactInstruction);

public sealed record LeaderboardPilotEntry(
    int Rank,
    string PlayerId,
    string Callsign,
    int RatingPoints,
    int TotalKills,
    int Wins);

public sealed record LevelTierSpec(
    int Level,
    int XpRequired,
    double HpBonusPct,
    double ShieldBonusPct,
    double DamageBonusPct,
    double SpeedBonusPct,
    int CoinReward,
    int DiamondReward,
    string Title);

public sealed record LevelProgressionSnapshot(
    int Revision,
    int MaxLevel,
    LevelTierSpec[]? Levels,
    string? UpdatedBy,
    string? UpdatedAtUtc);

public sealed record PrivateRoomCreateResult(
    bool Ok,
    string Code,
    int Port,
    int Capacity,
    string Phase,
    string Message);

public readonly record struct ResolvedLevelProgress(
    int Level,
    int MaxLevel,
    bool IsMaxLevel,
    int XpIntoLevel,
    int XpNeededForNext,
    float Progress01,
    LevelTierSpec? ActiveTier);

public sealed record UnlockAttemptResult(
    bool NetworkError,
    bool Ok,
    bool AlreadyProcessed,
    string Message,
    int CoinBalance);

public sealed record ServerJoinVerification(
    string? PlayerId,
    AircraftClassId ApprovedClassId,
    string ApprovedAircraftCode,
    bool FallbackApplied,
    string Reason,
    int ActiveConfigVersion,
    bool JoinAllowed = true,
    string? VerifiedCallsign = null);

public sealed record MatchPlayerResultPayload(
    string? PlayerToken,
    string? PlayerId,
    string Callsign,
    int TeamId,
    string AircraftCode,
    int Kills,
    int Deaths);

/// <summary>
/// Shared HTTP client connecting Godot Hangar & Headless Dedicated Server to SkyBattle3D.Api.
/// Handles persistent player token storage (user://account.cfg or --account-file),
/// Hangar coin/unlock state, versioned simulation config snapshots, join ownership checks,
/// and idempotent Domination match result submissions.
/// </summary>
public static partial class BackendEconomyClient
{
    private static readonly SemaphoreSlim HangarSyncGate = new(1, 1);
    private static readonly System.Net.Http.HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(2.5)
    };

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static bool _accountLoaded;
    private static string _accountFilePath = string.Empty;
    public static string PlayerId { get; private set; } = string.Empty;
    private static string _storedPlayerToken = string.Empty;
    public static string PlayerToken
    {
        get
        {
            if (!_storedPlayerToken.StartsWith("pdt_", StringComparison.Ordinal)) return _storedPlayerToken;
            try { return _storedPlayerToken + "." + PilotDeviceIdentity.GetCurrent().DeviceProof; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return string.Empty; }
        }
    }

    public static bool IsBackendDisabledByCli()
    {
        if (OS.HasFeature("offline_preview")) return true;
        if (SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && !SkyBattle3D.Mobile.MobilePlatform.OnlineEnabled) return true;
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        return args.Any(a => a == "--no-backend");
    }

    public static string ResolveApiBaseUrl()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--api-url" && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1].Trim().TrimEnd('/');
            }
        }

        string? envUrl = System.Environment.GetEnvironmentVariable("SKYBATTLE_API_URL");
        if (!string.IsNullOrWhiteSpace(envUrl))
        {
            return envUrl.Trim().TrimEnd('/');
        }

        return ProjectSettings.GetSetting("skybattle/network/api_url", "http://127.0.0.1:5180")
            .AsString().TrimEnd('/');
    }

    public static string ResolveServerApiKey()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--server-api-key" && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1].Trim();
            }
        }

        string? envKey = System.Environment.GetEnvironmentVariable("SKYBATTLE_SERVER_API_KEY");
        return !string.IsNullOrWhiteSpace(envKey) ? envKey.Trim() : "dev-server-key-local-only";
    }

    public static void EnsureAccountLoaded()
    {
        string path = ResolveAccountFilePath();
        if (_accountLoaded && _accountFilePath == path)
        {
            return;
        }

        _accountFilePath = path;
        PlayerId = string.Empty;
        _storedPlayerToken = string.Empty;

        try
        {
            if (File.Exists(_accountFilePath))
            {
                foreach (string rawLine in File.ReadAllLines(_accountFilePath))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("player_id=", StringComparison.Ordinal))
                    {
                        PlayerId = line["player_id=".Length..].Trim();
                    }
                    else if (line.StartsWith("player_token=", StringComparison.Ordinal))
                    {
                        _storedPlayerToken = line["player_token=".Length..].Trim();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[ECONOMY] Could not read account file '{_accountFilePath}': {ex.Message}");
        }

        _accountLoaded = true;
    }

    private static void SaveAccountCredentials(string playerId, string playerToken)
    {
        PlayerId = playerId;
        _storedPlayerToken = playerToken;
        try
        {
            string path = ResolveAccountFilePath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = System.IO.FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var writer = new StreamWriter(new FileStream(temporary, options)))
                    writer.Write($"player_id={playerId}\nplayer_token={playerToken}\n");
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[ECONOMY] Could not save account file: {ex.Message}");
        }
    }

    private static string ResolveAccountFilePath()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--account-file" && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1].Trim();
            }
        }

        string? envFile = System.Environment.GetEnvironmentVariable("SKYBATTLE_ACCOUNT_FILE");
        if (!string.IsNullOrWhiteSpace(envFile))
        {
            return envFile.Trim();
        }

        if(SkyBattle3D.Mobile.MobilePlatform.OnlineEnabled) return ProjectSettings.GlobalizePath("user://mobile-account.cfg");
        return ProjectSettings.GlobalizePath(RequiresGoogleSignIn ? "user://google-account.cfg" : "user://account.cfg");
    }

    public static async Task<HangarEconomySnapshot?> SyncHangarStateAsync(string callsign, CancellationToken ct = default)
    {
        if (IsBackendDisabledByCli()) return null;
        await HangarSyncGate.WaitAsync(ct);
        try
        {
            // Finish creating and persisting the account before another refresh can use it.
            EnsureAccountLoaded();
            if (RequiresGoogleSignIn && string.IsNullOrWhiteSpace(PlayerToken)) return null;
            string baseUrl = ResolveApiBaseUrl();
            // 1. Bootstrap or sync session
            using (var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/player/session"))
            {
                if (!string.IsNullOrWhiteSpace(PlayerToken))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PlayerToken);
                }
                req.Content = new StringContent(JsonSerializer.Serialize(new SessionPayload(callsign), AccountJson.Default.SessionPayload), Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) return null;

                var sess = JsonSerializer.Deserialize(await resp.Content.ReadAsStringAsync(ct), AccountJson.Default.SessionWireDto);
                if (sess == null) return null;
                if (!string.IsNullOrWhiteSpace(sess.IssuedPlayerToken))
                {
                    SaveAccountCredentials(sess.PlayerId, sess.IssuedPlayerToken);
                }
                else if (!string.IsNullOrWhiteSpace(sess.PlayerId) && PlayerId != sess.PlayerId)
                {
                    SaveAccountCredentials(sess.PlayerId, _storedPlayerToken);
                }
            }

            if (string.IsNullOrWhiteSpace(PlayerToken)) return null;

            // 2. Fetch full Hangar state
            using (var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/hangar/state"))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PlayerToken);
                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) return null;

                var state = JsonSerializer.Deserialize(await resp.Content.ReadAsStringAsync(ct), AccountJson.Default.HangarStateWireDto);
                if (state?.Player == null || state.Aircraft == null) return null;

                var byClass = new Dictionary<AircraftClassId, HangarAircraftMeta>();
                foreach (var a in state.Aircraft)
                {
                    AircraftClassId cid = (AircraftClassId)a.ClassId;
                    AircraftClassSpec baseSpec = AircraftCatalog.Get(cid);
                    AircraftClassSpec simSpec = MergeWireStats(baseSpec, a.Stats) with
                    {
                        SpeedRating = a.SpeedRating,
                        FirepowerRating = a.FirepowerRating,
                        DefenseRating = a.DefenseRating,
                        AgilityRating = a.AgilityRating
                    };

                    byClass[cid] = new HangarAircraftMeta(
                        a.AircraftCode,
                        a.ClassId,
                        a.AcquisitionMode,
                        a.CoinPrice,
                        a.IsOwned,
                        a.SpeedRating,
                        a.FirepowerRating,
                        a.DefenseRating,
                        a.AgilityRating,
                        simSpec,
                        a.DiamondPrice);
                }

                return new HangarEconomySnapshot(
                    state.Player.PlayerId,
                    state.Player.Callsign,
                    state.Player.CoinBalance,
                    state.Player.SelectedAircraftCode,
                    state.RevocationFallbackApplied,
                    state.RevokedPreviousAircraftCode,
                    state.ActiveConfigVersion,
                    byClass,
                    state.Player.DiamondBalance);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            HangarSyncGate.Release();
        }
    }

    public static async Task<UnlockAttemptResult> UnlockAircraftAsync(
        string aircraftCode,
        string idempotencyKey,
        CancellationToken ct = default,
        int? expectedCoinPrice = null)
    {
        EnsureAccountLoaded();
        if (string.IsNullOrWhiteSpace(PlayerToken))
        {
            return new UnlockAttemptResult(true, false, false, "Chưa đồng bộ được tài khoản với máy chủ kinh tế.", 0);
        }

        string baseUrl = ResolveApiBaseUrl();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/hangar/unlock");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PlayerToken);
            req.Content = new StringContent(
                JsonSerializer.Serialize(new { aircraftCode, idempotencyKey, expectedCoinPrice }, JsonOpts),
                Encoding.UTF8,
                "application/json");

            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize<UnlockWireDto>(body, JsonOpts);
            if (parsed != null && (resp.IsSuccessStatusCode || resp.StatusCode == System.Net.HttpStatusCode.BadRequest))
            {
                return new UnlockAttemptResult(false, parsed.Ok, parsed.AlreadyProcessed, parsed.Message ?? string.Empty, parsed.CoinBalance);
            }
            bool retryable = (int)resp.StatusCode >= 500 || resp.IsSuccessStatusCode;
            return new UnlockAttemptResult(retryable, false, false,
                retryable ? "Chưa xác nhận được giao dịch. Vui lòng thử lại." : parsed?.Message ?? "Không thể thực hiện giao dịch.", 0);
        }
        catch (Exception)
        {
            return new UnlockAttemptResult(
                NetworkError: true,
                Ok: false,
                AlreadyProcessed: false,
                Message: "Mất kết nối khi mua máy bay. Bấm Thử lại để kiểm tra giao dịch.",
                CoinBalance: 0);
        }
    }

    public static async Task<UnlockAttemptResult> UnlockAircraftWithDiamondsAsync(
        string aircraftCode,
        string idempotencyKey,
        CancellationToken ct = default,
        int? expectedDiamondPrice = null)
    {
        EnsureAccountLoaded();
        if (string.IsNullOrWhiteSpace(PlayerToken))
        {
            return new UnlockAttemptResult(true, false, false, "Chưa đồng bộ được tài khoản với máy chủ kinh tế.", 0);
        }

        string baseUrl = ResolveApiBaseUrl();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/hangar/unlock-diamonds");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PlayerToken);
            req.Content = new StringContent(
                JsonSerializer.Serialize(new UnlockDiamondsPayload(aircraftCode, idempotencyKey, expectedDiamondPrice), AccountJson.Default.UnlockDiamondsPayload),
                Encoding.UTF8,
                "application/json");

            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize(body, AccountJson.Default.UnlockDiamondsWireDto);
            if (parsed != null && (resp.IsSuccessStatusCode || resp.StatusCode == System.Net.HttpStatusCode.BadRequest))
            {
                return new UnlockAttemptResult(false, parsed.Ok, parsed.AlreadyProcessed, parsed.Message ?? string.Empty, parsed.DiamondBalance);
            }
            bool retryable = (int)resp.StatusCode >= 500 || resp.IsSuccessStatusCode;
            return new UnlockAttemptResult(retryable, false, false,
                retryable ? "Chưa xác nhận được giao dịch Kim Cương. Vui lòng thử lại." : parsed?.Message ?? "Không thể thực hiện giao dịch Kim Cương.", 0);
        }
        catch (Exception)
        {
            return new UnlockAttemptResult(
                NetworkError: true,
                Ok: false,
                AlreadyProcessed: false,
                Message: "Mất kết nối khi mở khóa bằng Kim Cương. Bấm Thử lại để kiểm tra giao dịch.",
                CoinBalance: 0);
        }
    }

    public static async Task<PublicMonetizationSnapshot?> FetchActiveMonetizationAsync(CancellationToken ct = default)
    {
        if (IsBackendDisabledByCli()) return null;
        try
        {
            using var resp = await Http.GetAsync($"{ResolveApiBaseUrl()}/api/monetization/active", ct);
            if (!resp.IsSuccessStatusCode) return null;
            string body = await resp.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize(body, AccountJson.Default.PublicMonetizationSnapshot);
        }
        catch
        {
            return null;
        }
    }

    private static volatile LevelProgressionSnapshot? _cachedLevelProgression;

    public static LevelProgressionSnapshot? CachedLevelProgression => _cachedLevelProgression;

    public static async Task<LevelProgressionSnapshot?> FetchLevelProgressionAsync(CancellationToken ct = default)
    {
        if (IsBackendDisabledByCli()) return _cachedLevelProgression;
        try
        {
            using var res = await Http.GetAsync($"{ResolveApiBaseUrl()}/api/progression/levels", ct);
            if (!res.IsSuccessStatusCode) return _cachedLevelProgression;
            string body = await res.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize(body, AccountJson.Default.LevelProgressionSnapshot);
            if (parsed?.Levels is { Length: > 0 })
            {
                _cachedLevelProgression = parsed;
            }
            return _cachedLevelProgression;
        }
        catch
        {
            return _cachedLevelProgression;
        }
    }

    public static ResolvedLevelProgress ResolveLevelProgress(int xp)
    {
        int clampedXp = Math.Max(0, xp);
        var cfg = _cachedLevelProgression;
        if (cfg?.Levels is { Length: > 0 } tiers)
        {
            // O(log N) binary search over strictly increasing XpRequired array
            int lo = 0;
            int hi = tiers.Length - 1;
            int bestIdx = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (tiers[mid].XpRequired <= clampedXp)
                {
                    bestIdx = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            var tier = tiers[bestIdx];
            bool isMax = bestIdx >= tiers.Length - 1;
            if (isMax)
            {
                return new ResolvedLevelProgress(tier.Level, cfg.MaxLevel, true, 0, 1, 1.0f, tier);
            }

            int floorXp = tier.XpRequired;
            int nextXp = tiers[bestIdx + 1].XpRequired;
            int into = Math.Max(0, clampedXp - floorXp);
            int needed = Math.Max(1, nextXp - floorXp);
            return new ResolvedLevelProgress(
                tier.Level,
                cfg.MaxLevel,
                false,
                into,
                needed,
                Math.Clamp((float)into / needed, 0f, 1f),
                tier);
        }

        // Offline / pre-fetch fallback matching default backend curve (Max Lv.50)
        const int fallbackMax = 50;
        int lv = Math.Clamp(1 + (int)MathF.Floor(MathF.Sqrt(clampedXp / 40f)), 1, fallbackMax);
        if (lv >= fallbackMax)
            return new ResolvedLevelProgress(fallbackMax, fallbackMax, true, 0, 1, 1.0f, null);

        int fFloor = 40 * (lv - 1) * (lv - 1);
        int fNext = 40 * lv * lv;
        int fInto = Math.Max(0, clampedXp - fFloor);
        int fNeeded = Math.Max(1, fNext - fFloor);
        return new ResolvedLevelProgress(lv, fallbackMax, false, fInto, fNeeded, Math.Clamp((float)fInto / fNeeded, 0f, 1f), null);
    }

    public static async Task<PrivateRoomCreateResult> CreatePrivateRoomAsync(int maxPlayers = 8, CancellationToken ct = default)
    {
        if (IsBackendDisabledByCli())
            return new(false, "", 7781, maxPlayers, "offline", "Chế độ offline không thể tạo phòng online.");
        if (string.IsNullOrWhiteSpace(PlayerToken))
            return new(false, "", 7781, maxPlayers, "closed", "Cần đăng nhập tài khoản trước khi tạo phòng riêng.");
        try
        {
            using var req = new System.Net.Http.HttpRequestMessage(
                System.Net.Http.HttpMethod.Post,
                $"{ResolveApiBaseUrl()}/api/rooms/private/create");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", PlayerToken);
            string payload = JsonSerializer.Serialize(
                new CreatePrivateRoomWireReq(Math.Clamp(maxPlayers, 2, 8)),
                AccountJson.Default.CreatePrivateRoomWireReq);
            req.Content = new System.Net.Http.StringContent(payload, System.Text.Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize(body, AccountJson.Default.PrivateRoomCreateResult);
            if (parsed != null) return parsed;
            return new(false, "", 7781, maxPlayers, "closed", $"Máy chủ trả về lỗi ({(int)resp.StatusCode}).");
        }
        catch
        {
            return new(false, "", 7781, maxPlayers, "offline", "Không kết nối được tới máy chủ API để tạo phòng.");
        }
    }

    public static async Task<LeaderboardPilotEntry[]?> FetchLeaderboardAsync(int limit = 50, CancellationToken ct = default)
    {
        if (IsBackendDisabledByCli()) return null;
        try
        {
            using var resp = await Http.GetAsync($"{ResolveApiBaseUrl()}/api/leaderboard?limit={Math.Clamp(limit, 1, 100)}", ct);
            if (!resp.IsSuccessStatusCode) return null;
            string body = await resp.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize(body, AccountJson.Default.LeaderboardReplyWireDto);
            return parsed?.Items;
        }
        catch
        {
            return null;
        }
    }

    public static async Task NotifySelectedAircraftAsync(string aircraftCode, CancellationToken ct = default)
    {
        if (IsBackendDisabledByCli()) return;
        EnsureAccountLoaded();
        if (string.IsNullOrWhiteSpace(PlayerToken)) return;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Put, $"{ResolveApiBaseUrl()}/api/hangar/select");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PlayerToken);
            req.Content = new StringContent(JsonSerializer.Serialize(new { aircraftCode }, JsonOpts), Encoding.UTF8, "application/json");
            using var _ = await Http.SendAsync(req, ct);
        }
        catch
        {
            // Best-effort profile selection sync
        }
    }

    public static AircraftConfigSnapshot? FetchPublishedConfigSync(int timeoutMs = 1200) =>
        FetchPublishedConfigAsync(timeoutMs).GetAwaiter().GetResult();

    internal static async Task<PublishedWarshipConvoys?> FetchPublishedWarshipsAsync()
    {
        if (IsBackendDisabledByCli()) return null;
        try
        {
            using var timeout = new CancellationTokenSource(1800);
            using var response = await Http.GetAsync($"{ResolveApiBaseUrl()}/api/config/warships", timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var balance = JsonSerializer.Deserialize<PublishedWarshipConvoys>(json, JsonOpts);
            return balance?.IsValid() == true ? balance : null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    public static async Task<AircraftConfigSnapshot?> FetchPublishedConfigAsync(int timeoutMs = 1200)
    {
        if (IsBackendDisabledByCli()) return null;
        try
        {
            var dto = await ReadPublishedAircraftAsync(ResolveApiBaseUrl(), timeoutMs).ConfigureAwait(false);
            if (dto?.Header == null || dto.Items == null || dto.Items.Length == 0) return null;

            AircraftClassSpec[] specs = new AircraftClassSpec[AircraftCatalog.All.Count];
            for (int i = 0; i < specs.Length; i++) specs[i] = AircraftCatalog.All[i];

            foreach (var item in dto.Items)
            {
                if (item.ClassId >= 0 && item.ClassId < specs.Length)
                {
                    specs[item.ClassId] = MergeWireStats(specs[item.ClassId], item);
                }
            }

            return new AircraftConfigSnapshot(dto.Header.VersionNumber, specs);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<PublishedConfigWireDto?> ReadPublishedAircraftAsync(string apiBase, int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        using var response = await Http.GetAsync($"{apiBase}/api/config/published", cts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<PublishedConfigWireDto>(json, JsonOpts);
    }

    internal static async Task<AircraftClassSpec?> LoadOfflineWarshipAsync()
    {
        string apiBase = ResolveApiBaseUrl();
        string path = ProjectSettings.GlobalizePath("user://published-colossus.json");
        if (!IsBackendDisabledByCli())
        {
            try
            {
                var config = await ReadPublishedAircraftAsync(apiBase, 1200).ConfigureAwait(false);
                if (config?.Items?.FirstOrDefault(IsColossusStats) is { } stats)
                {
                    string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        string json = JsonSerializer.Serialize(new OfflineWarshipCache(apiBase, stats), JsonOpts);
                        await File.WriteAllTextAsync(temporary, json).ConfigureAwait(false);
                        File.Move(temporary, path, overwrite: true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        try { File.Delete(temporary); }
                        catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                    }
                    return MergeWireStats(AircraftCatalog.Get(AircraftClassId.Colossus), stats);
                }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { }
        }

        try
        {
            string json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            return JsonSerializer.Deserialize<OfflineWarshipCache>(json, JsonOpts) is { Stats: { } stats } cached &&
                cached.ApiBase == apiBase && IsColossusStats(stats)
                ? MergeWireStats(AircraftCatalog.Get(AircraftClassId.Colossus), stats) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool IsColossusStats(SimStatsWireDto stats) =>
        stats.ClassId == (int)AircraftClassId.Colossus && stats.AircraftCode == CarrierDefinition.Code;

    public static async Task<ServerJoinVerification> VerifyServerJoinAsync(
        string? playerToken,
        string callsign,
        string requestedAircraftCode,
        int timeoutMs = 1200, string? roomId = null)
    {
        if (IsBackendDisabledByCli() || string.IsNullOrWhiteSpace(playerToken))
        {
            // Legacy V1 client or cosmetic offline fallback -> Falcon X
            return new ServerJoinVerification(
                null,
                AircraftClassId.FalconX,
                "falcon_x",
                FallbackApplied: !string.Equals(requestedAircraftCode, "falcon_x", StringComparison.OrdinalIgnoreCase),
                Reason: "Legacy/unauthenticated client -> Falcon X",
                ActiveConfigVersion: 1);
        }

        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{ResolveApiBaseUrl()}/api/server/verify-join");
            req.Headers.Add("X-Server-Key", ResolveServerApiKey());
            req.Content = new StringContent(
                JsonSerializer.Serialize(new { playerToken, callsign, requestedAircraftCode, roomId }, JsonOpts),
                Encoding.UTF8,
                "application/json");

            using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var parsed = JsonSerializer.Deserialize<VerifyJoinWireDto>(json, JsonOpts);
                if (parsed != null)
                {
                    AircraftClassId cid = Enum.IsDefined(typeof(AircraftClassId), parsed.ApprovedClassId)
                        ? (AircraftClassId)parsed.ApprovedClassId
                        : AircraftClassId.FalconX;
                    return new ServerJoinVerification(
                        parsed.PlayerId,
                        cid,
                        parsed.ApprovedAircraftCode ?? "falcon_x",
                        parsed.FallbackApplied,
                        parsed.Reason ?? string.Empty,
                        parsed.ActiveConfigVersion,
                        parsed.JoinAllowed ?? true,
                        parsed.VerifiedCallsign);
                }
            }
        }
        catch
        {
            // Fall through to safe Falcon X fallback if backend unreachable
        }

        return new ServerJoinVerification(
            null,
            AircraftClassId.FalconX,
            "falcon_x",
            FallbackApplied: true,
            Reason: "API không phản hồi — dùng Falcon X an toàn",
            ActiveConfigVersion: 1);
    }

    internal static string SerializeDominationMatchResult(
        string matchId,
        int configVersion,
        string outcome,
        int blueScore,
        int redScore,
        int durationSeconds,
        string startedAtUtc,
        string endedAtUtc,
        IReadOnlyList<MatchPlayerResultPayload> players)
    {
        var bodyObj = new
        {
            matchId,
            configVersion,
            outcome,
            blueScore,
            redScore,
            durationSeconds,
            startedAtUtc,
            endedAtUtc,
            players
        };
        return JsonSerializer.Serialize(bodyObj, JsonOpts);
    }

    internal static async Task<bool> SubmitDominationMatchResultAsync(string matchId, string jsonBody)
    {
        if (IsBackendDisabledByCli()) return false;
        string url = $"{ResolveApiBaseUrl()}/api/server/matches/domination-result";
        string serverKey = ResolveServerApiKey();
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.Add("X-Server-Key", serverKey);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    GD.Print($"[SERVER ECONOMY] Submitted result matchId={matchId}.");
                    return true;
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[SERVER ECONOMY] Attempt {attempt} failed submitting match {matchId}: {ex.Message}");
            }
            await Task.Delay(400);
        }
        return false;
    }

    private static AircraftClassSpec MergeWireStats(AircraftClassSpec baseSpec, SimStatsWireDto? s)
    {
        if (s == null) return baseSpec;
        TrainingLaserSpec? laser = baseSpec.TrainingLaser;
        if (laser is { } mount && s.Laser is { } tuning)
        {
            laser = mount with
            {
                ChargeSeconds = tuning.ChargeSeconds,
                MaxDurationSeconds = tuning.MaxDurationSeconds,
                DamagePerSecond = tuning.DamagePerSecond,
                MaxRangeMeters = tuning.MaxRangeMeters,
                Heavy = s.Heavy ?? mount.Heavy
            };
        }
        return baseSpec with
        {
            AbilityKind = Enum.IsDefined(typeof(AircraftAbilityKind), s.AbilityKind) ? (AircraftAbilityKind)s.AbilityKind : baseSpec.AbilityKind,
            AbilityName = string.IsNullOrWhiteSpace(s.AbilityName) ? baseSpec.AbilityName : s.AbilityName,
            AbilityHudShortName = string.IsNullOrWhiteSpace(s.AbilityHudShortName) ? baseSpec.AbilityHudShortName : s.AbilityHudShortName,
            AbilityDescription = string.IsNullOrWhiteSpace(s.AbilityDescription) ? baseSpec.AbilityDescription : s.AbilityDescription,
            AbilityDurationSeconds = s.AbilityDurationSeconds,
            AbilityCooldownSeconds = s.AbilityCooldownSeconds,
            MaxHealth = s.MaxHealth,
            MaxShield = s.MaxShield,
            GunDamage = s.GunDamage,
            GunFireInterval = s.GunFireInterval,
            MaxMissileCharges = s.MaxMissileCharges,
            MissileLockAcquireSeconds = s.MissileLockAcquireSeconds,
            MinSpeed = s.MinSpeed,
            MaxThrottleSpeed = s.MaxThrottleSpeed,
            BoostMaxSpeed = s.BoostMaxSpeed,
            Acceleration = s.Acceleration,
            Deceleration = s.Deceleration,
            BoostAcceleration = s.BoostAcceleration,
            PitchSpeedDeg = s.PitchSpeedDeg,
            YawSpeedDeg = s.YawSpeedDeg,
            RollSpeedDeg = s.RollSpeedDeg,
            AngularResponsiveness = s.AngularResponsiveness,
            RollResponsiveness = s.RollResponsiveness,
            MouseTurnBankAngleDeg = s.MouseTurnBankAngleDeg,
            TrainingLaser = laser
        };
    }

    private sealed record SessionWireDto(string PlayerId, string? IssuedPlayerToken);
    private sealed record PlayerWireDto(string PlayerId, string Callsign, int CoinBalance, string SelectedAircraftCode, int DiamondBalance = 0);
    private sealed record HangarItemWireDto(
        string AircraftCode,
        int ClassId,
        string AcquisitionMode,
        int CoinPrice,
        bool IsOwned,
        int SpeedRating,
        int FirepowerRating,
        int DefenseRating,
        int AgilityRating,
        SimStatsWireDto? Stats,
        int DiamondPrice = 0);
    private sealed record HangarStateWireDto(
        PlayerWireDto? Player,
        bool RevocationFallbackApplied,
        string? RevokedPreviousAircraftCode,
        int ActiveConfigVersion,
        HangarItemWireDto[]? Aircraft);
    private sealed record UnlockWireDto(bool Ok, bool AlreadyProcessed, string? Message, int CoinBalance);
    private sealed record UnlockDiamondsPayload(string AircraftCode, string IdempotencyKey, int? ExpectedDiamondPrice);
    private sealed record UnlockDiamondsWireDto(bool Ok, bool AlreadyProcessed, string? Message, int DiamondBalance);
    private sealed record LeaderboardReplyWireDto(LeaderboardPilotEntry[]? Items);
    private sealed record CreatePrivateRoomWireReq(int MaxPlayers);
    private sealed record PublishedHeaderWireDto(int VersionNumber);
    private sealed record PublishedConfigWireDto(PublishedHeaderWireDto? Header, SimStatsWireDto[]? Items);
    private sealed record OfflineWarshipCache(string ApiBase, SimStatsWireDto Stats);
    private sealed record LaserStatsWireDto(float ChargeSeconds, float MaxDurationSeconds, float DamagePerSecond, float MaxRangeMeters);
    private sealed record VerifyJoinWireDto(
        string? PlayerId,
        string? ApprovedAircraftCode,
        int ApprovedClassId,
        bool FallbackApplied,
        string? Reason,
        int ActiveConfigVersion,
        bool? JoinAllowed,
        string? VerifiedCallsign);
    private sealed record SimStatsWireDto(
        int ClassId,
        int AbilityKind,
        string? AbilityName,
        string? AbilityHudShortName,
        string? AbilityDescription,
        float AbilityDurationSeconds,
        float AbilityCooldownSeconds,
        float MaxHealth,
        float MaxShield,
        float GunDamage,
        float GunFireInterval,
        int MaxMissileCharges,
        float MissileLockAcquireSeconds,
        float MinSpeed,
        float MaxThrottleSpeed,
        float BoostMaxSpeed,
        float Acceleration,
        float Deceleration,
        float BoostAcceleration,
        float PitchSpeedDeg,
        float YawSpeedDeg,
        float RollSpeedDeg,
        float AngularResponsiveness,
        float RollResponsiveness,
        float MouseTurnBankAngleDeg,
        LaserStatsWireDto? Laser,
        HeavyAircraftTuning? Heavy = null,
        string? AircraftCode = null);
}
