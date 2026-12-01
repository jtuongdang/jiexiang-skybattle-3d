using SkyBattle3D.Combat;
using SkyBattle3D.Network;

namespace SkyBattle3D.Api.Models;

public static class AcquisitionModes
{
    public const string Free = "Free";
    public const string Coins = "Coins";
    public const string AdminGrantOnly = "AdminGrantOnly";

    public static bool IsValid(string? mode) =>
        mode is Free or Coins or AdminGrantOnly;
}

public sealed record AircraftCatalogRow(
    string AircraftCode,
    int ClassId,
    string DisplayName,
    string RoleSubtitle,
    string AccentHex,
    bool UsesProceduralModel,
    string AssetNote,
    string? ModelPath,
    string? HangarModelPath,
    float ModelScale,
    string AcquisitionMode,
    int CoinPrice,
    int SpeedRating,
    int FirepowerRating,
    int DefenseRating,
    int AgilityRating,
    string UpdatedAtUtc);

public sealed record AircraftLaserStatsDto(
    float ChargeSeconds = 0.6f,
    float MaxDurationSeconds = 3f,
    float DamagePerSecond = 250f,
    float MaxRangeMeters = 1000f);

public sealed record AircraftSimulationStatsDto(
    string AircraftCode,
    int ClassId,
    int AbilityKind,
    string AbilityName,
    string AbilityHudShortName,
    string AbilityDescription,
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
    AircraftLaserStatsDto? Laser = null,
    HeavyAircraftTuning? Heavy = null);

public sealed record StatsVersionHeaderDto(
    int VersionNumber,
    string Status,
    bool IsActivePublished,
    string Title,
    string Notes,
    string CreatedBy,
    string CreatedAtUtc,
    string? PublishedBy,
    string? PublishedAtUtc);

public sealed record StatsVersionFullDto(
    StatsVersionHeaderDto Header,
    IReadOnlyList<AircraftSimulationStatsDto> Items,
    WarshipBalance? Warships = null);

public sealed record EconomySettingsDto(
    int WinCoins,
    int DrawCoins,
    int LossCoins,
    int PerKillCoins,
    int MaxRewardPerMatch,
    string UpdatedBy,
    string UpdatedAtUtc);

public sealed record PlayerProfileDto(
    string PlayerId,
    string Callsign,
    int CoinBalance,
    string SelectedAircraftCode,
    string CreatedAtUtc,
    string LastSeenAtUtc);

public sealed record AdminPlayerSummary(string PlayerId, string Callsign, int CoinBalance, string SelectedAircraftCode,
    string CreatedAtUtc, string LastSeenAtUtc, string? Email, string? AuthProvider,
    int DesktopApproved, int DesktopPending, int DesktopBlocked);

public sealed record OwnershipRecordDto(
    string AircraftCode,
    string Source,
    string GrantedBy,
    string Reason,
    string AcquiredAtUtc,
    bool IsRevoked,
    string? RevokedAtUtc,
    string? RevokedBy,
    string? RevokeReason);

public sealed record CoinTransactionDto(
    string TransactionId,
    string PlayerId,
    string IdempotencyKey,
    string TransactionType,
    int AmountDelta,
    int BalanceAfter,
    string ReferenceType,
    string ReferenceId,
    string Reason,
    string Actor,
    string CreatedAtUtc);

public sealed record HangarAircraftDto(
    string AircraftCode,
    int ClassId,
    string DisplayName,
    string RoleSubtitle,
    string AccentHex,
    string AcquisitionMode,
    int CoinPrice,
    bool IsOwned,
    int SpeedRating,
    int FirepowerRating,
    int DefenseRating,
    int AgilityRating,
    AircraftSimulationStatsDto Stats);

public sealed record HangarStateResponse(
    PlayerProfileDto Player,
    bool RevocationFallbackApplied,
    string? RevokedPreviousAircraftCode,
    int ActiveConfigVersion,
    IReadOnlyList<HangarAircraftDto> Aircraft);

public sealed record PlayerSessionRequest(string? Callsign);
public sealed record PlayerSessionResponse(
    string PlayerId,
    string? IssuedPlayerToken,
    string Callsign,
    int CoinBalance,
    string SelectedAircraftCode,
    int ActiveConfigVersion,
    IReadOnlyList<string> OwnedAircraftCodes);

public sealed record UnlockAircraftRequest(string AircraftCode, string IdempotencyKey, int? ExpectedCoinPrice = null);
public sealed record UnlockAircraftResponse(
    bool Ok,
    bool AlreadyProcessed,
    string Message,
    string AircraftCode,
    int CoinBalance,
    string? TransactionId);

public sealed record SelectAircraftRequest(string AircraftCode);

public sealed record ServerVerifyJoinRequest(
    string? PlayerToken,
    string? Callsign,
    string? RequestedAircraftCode);

public sealed record ServerVerifyJoinResponse(
    string? PlayerId,
    string ApprovedAircraftCode,
    int ApprovedClassId,
    bool FallbackApplied,
    string Reason,
    int ActiveConfigVersion,
    bool JoinAllowed = true,
    string? VerifiedCallsign = null);

public sealed record DominationPlayerResultInput(
    string? PlayerToken,
    string? PlayerId,
    string Callsign,
    int TeamId,
    string AircraftCode,
    int Kills,
    int Deaths);

public sealed record DominationMatchResultRequest(
    string MatchId,
    int ConfigVersion,
    string Outcome,
    int BlueScore,
    int RedScore,
    int DurationSeconds,
    string StartedAtUtc,
    string EndedAtUtc,
    IReadOnlyList<DominationPlayerResultInput> Players);

public sealed record PlayerMatchRewardSummary(
    string PlayerId,
    string Callsign,
    int CoinsAwarded,
    bool AlreadyRewarded,
    int NewBalance);

public sealed record DominationMatchResultResponse(
    string MatchId,
    bool DuplicateMatchSubmission,
    IReadOnlyList<PlayerMatchRewardSummary> Rewards);

public sealed record MatchPlayerRowDto(
    string PlayerId,
    string Callsign,
    int TeamId,
    string AircraftCode,
    int Kills,
    int Deaths,
    bool Won,
    bool Drew,
    int CoinsAwarded);

public sealed record MatchHistoryDto(
    string MatchId,
    string Mode,
    int ConfigVersion,
    string Outcome,
    int BlueScore,
    int RedScore,
    int DurationSeconds,
    string StartedAtUtc,
    string EndedAtUtc,
    IReadOnlyList<MatchPlayerRowDto> Players);

public sealed record LeaderboardEntryDto(
    int Rank,
    string PlayerId,
    string Callsign,
    int MatchesPlayed,
    int Wins,
    int Draws,
    int Losses,
    int TotalKills,
    int TotalDeaths,
    double KdRatio,
    double WinRatePct,
    int RatingPoints,
    int TotalCoinsEarned,
    string LastPlayedAtUtc);

public sealed record AdminLoginRequest(string Username, string Password);
public sealed record AdminUserDto(string Username, string Role, string ExpiresAtUtc);

public sealed record UpdateAircraftPricingRequest(
    string AcquisitionMode,
    int CoinPrice,
    int SpeedRating,
    int FirepowerRating,
    int DefenseRating,
    int AgilityRating,
    string? Reason);

public sealed record UpdateEconomyRewardsRequest(
    int WinCoins,
    int DrawCoins,
    int LossCoins,
    int PerKillCoins,
    int MaxRewardPerMatch,
    string? Reason);

public sealed record GrantAircraftRequest(string AircraftCode, string Reason);
public sealed record AdjustCoinsRequest(int Amount, string Reason);
public sealed record RevokeAircraftRequest(
    string AircraftCode,
    string Reason,
    bool RefundCoins,
    int? RefundAmount);

public sealed record SaveDraftVersionRequest(
    string Title,
    string Notes,
    IReadOnlyList<AircraftSimulationStatsDto> Items,
    WarshipBalance? Warships = null,
    bool UseLegacyWarships = false);

public sealed record PublishVersionRequest(string? Reason);

public sealed record CreatePrivateRoomRequest(int MaxPlayers);

public sealed record AdminAuditLogDto(
    string AuditId,
    string AdminUsername,
    string Action,
    string TargetType,
    string TargetId,
    string Reason,
    bool Success,
    string ResultSummary,
    string PayloadJson,
    string IpAddress,
    string CreatedAtUtc);
