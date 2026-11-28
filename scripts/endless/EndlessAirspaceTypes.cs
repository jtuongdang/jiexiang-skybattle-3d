using Godot;

namespace SkyBattle3D.Endless;

public enum EndlessZoneKind : byte
{
    OpenAirspace = 0,
    LaunchSafe = 1,
    CombatZone = 2,
    SupplyZone = 3
}

public enum SupplyDropStatus : byte
{
    Active = 0,
    Claimed = 1,
    Expired = 2
}

public enum EndlessNetEventKind : byte
{
    SupplySpawned = 1,
    SupplyClaimed = 2,
    SupplyExpired = 3
}

public readonly record struct EndlessZoneDefinition(
    EndlessZoneKind Kind,
    string ShortCode,
    string DisplayName,
    string Subtitle,
    Vector3 WorldCenter,
    float Radius,
    Color ThemeColor);

public sealed class SupplyDropState
{
    public uint EventId { get; set; }
    public SupplyDropStatus Status { get; set; } = SupplyDropStatus.Active;
    public Vector3 Position { get; set; }
    public float ClaimRadius { get; set; } = 72.0f;
    public float RemainingSeconds { get; set; } = 90.0f;
    public int WinnerActorId { get; set; } = -1;
    public string WinnerCallsign { get; set; } = string.Empty;
    public int TotalClaims { get; set; }
}

public readonly record struct EndlessNetSnapshot(
    float SessionElapsedSeconds,
    uint SupplyEventId,
    SupplyDropStatus SupplyStatus,
    Vector3 SupplyPosition,
    float SupplyClaimRadius,
    float SupplyRemainingSeconds,
    int WinnerActorId,
    string WinnerCallsign,
    int TotalClaims,
    byte HumanCount,
    byte BotCount);
