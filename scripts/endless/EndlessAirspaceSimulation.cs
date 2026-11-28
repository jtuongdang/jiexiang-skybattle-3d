using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.World;

namespace SkyBattle3D.Endless;

/// <summary>
/// Authoritative simulation rules for Milestone 10 Endless Airspace on Archipelago Frontier:
/// - 3 persistent sectors reusing Archipelago islands: Launch Safe Zone (Runway Base), Combat Zone (Central Citadel),
///   and Supply Zone (Twin-Arch Lighthouse).
/// - Continuous Supply Drop event cycle with authoritative single-claim validation and immediate in-flight rewards.
/// - Decoupled from UI/visuals so DedicatedServerNode and client HUD/visuals share exact coordinates and rules.
/// </summary>
public partial class EndlessAirspaceSimulation : Node
{
    public const int TeamRaiderBot = 3;

    public static readonly EndlessZoneDefinition LaunchSafeZone = new(
        EndlessZoneKind.LaunchSafe,
        "XP",
        "Vùng Xuất Phát",
        "Căn Cứ Đường Băng (An toàn vũ khí)",
        DominationSimulation.ZoneBCenter, // (0, 0, -140)
        460.0f,
        new Color(0.22f, 0.90f, 0.65f));

    public static readonly EndlessZoneDefinition CombatSectorZone = new(
        EndlessZoneKind.CombatZone,
        "GT",
        "Vùng Giao Tranh",
        "Quần Đảo Chỉ Huy (Không chiến tự do)",
        DominationSimulation.ZoneACenter, // (0, 0, -1180)
        660.0f,
        new Color(1.0f, 0.36f, 0.24f));

    public static readonly EndlessZoneDefinition SupplySectorZone = new(
        EndlessZoneKind.SupplyZone,
        "TT",
        "Khu Tiếp Tế",
        "Đảo Cổng Vòm (Sự kiện thả tiếp tế)",
        DominationSimulation.ZoneCCenter, // (0, 0, -2220)
        620.0f,
        new Color(1.0f, 0.80f, 0.24f));

    public static readonly EndlessZoneDefinition[] AllZones =
    {
        LaunchSafeZone,
        CombatSectorZone,
        SupplySectorZone
    };

    // Obstacle-free airspace drop sites inside Supply Zone around Twin-Arch Lighthouse Island (0, -2220)
    private static readonly Vector3[] SupplyDropAnchors =
    {
        new(-240.0f, 175.0f, -2140.0f),
        new(240.0f, 175.0f, -2140.0f),
        new(0.0f, 218.0f, -2420.0f)
    };

    public bool UsesOrbitalMap => GetNodeOrNull<DominationSimulation>("../DominationSimulation")?.OrbitalBattlefield == true;
    public BattleMapId Map => UsesOrbitalMap ? BattleMapId.Orbital : BattleMapId.Archipelago;
    private static readonly EndlessZoneDefinition[] OrbitalZones =
    [
        LaunchSafeZone with { Subtitle = "Điểm tập kết quỹ đạo", WorldCenter = OrbitalBattlefieldLayout.BlueArrival, Radius = 460 },
        CombatSectorZone with { Subtitle = "Cổng Hắc Thạch", WorldCenter = new Vector3(0, 480, 0), Radius = 650 },
        SupplySectorZone with { Subtitle = "Khe Hổ Phách", WorldCenter = new Vector3(0, 520, 1200), Radius = 620 }
    ];
    public IReadOnlyList<EndlessZoneDefinition> Zones => ZonesFor(Map);
    private static EndlessZoneDefinition[] ZonesFor(BattleMapId map) => map == BattleMapId.Orbital ? OrbitalZones : AllZones;
    public bool IsInSafeZone(Vector3 point) => IsInSafeLaunchZone(point, Map);

    [Export] public bool AuthoritativeSimulation { get; set; } = true;
    [Export] public float SupplyActiveDurationSeconds { get; set; } = 90.0f;
    [Export] public float SupplyCooldownSeconds { get; set; } = 12.0f;
    [Export] public float SupplyClaimRadiusMeters { get; set; } = 72.0f;

    public event Action<SupplyDropState>? SupplyDropSpawned;
    public event Action<SupplyDropState, ICombatActor>? SupplyDropClaimed;
    public event Action<SupplyDropState>? SupplyDropExpired;

    public bool IsSessionActive { get; private set; }
    public float SessionElapsedSeconds { get; private set; }
    public int ConnectedHumansCount { get; private set; }
    public int ActiveBotsCount { get; private set; }
    public SupplyDropState SupplyDrop { get; } = new();

    private CombatSimulation? _combatSim;
    private Func<int, bool>? _isEligibleHumanClaimer;
    private Action<ICombatActor>? _onGrantSupplyReward;
    private readonly HashSet<uint> _claimedEventIds = new();
    private int _nextDropAnchorIndex;

    public override void _Ready()
    {
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
    }

    public void StartAuthoritativeSession(
        CombatSimulation combatSim,
        Func<int, bool> isEligibleHumanClaimer,
        Action<ICombatActor> onGrantSupplyReward,
        float? activeDurationOverride = null,
        float? cooldownOverride = null)
    {
        _combatSim = combatSim;
        _isEligibleHumanClaimer = isEligibleHumanClaimer;
        _onGrantSupplyReward = onGrantSupplyReward;
        AuthoritativeSimulation = true;
        if (activeDurationOverride.HasValue) SupplyActiveDurationSeconds = Mathf.Max(5.0f, activeDurationOverride.Value);
        if (cooldownOverride.HasValue) SupplyCooldownSeconds = Mathf.Max(1.0f, cooldownOverride.Value);

        SessionElapsedSeconds = 0.0f;
        _claimedEventIds.Clear();
        _nextDropAnchorIndex = 0;
        SupplyDrop.EventId = 0;
        SupplyDrop.TotalClaims = 0;
        IsSessionActive = true;

        SpawnNextSupplyDrop();
    }

    public void StopSession()
    {
        IsSessionActive = false;
    }

    public void SetPopulationCounts(int humans, int bots)
    {
        ConnectedHumansCount = humans;
        ActiveBotsCount = bots;
    }

    public void ApplyNetworkSnapshot(in EndlessNetSnapshot snap)
    {
        IsSessionActive = true;
        SessionElapsedSeconds = snap.SessionElapsedSeconds;
        ConnectedHumansCount = snap.HumanCount;
        ActiveBotsCount = snap.BotCount;

        SupplyDrop.EventId = snap.SupplyEventId;
        SupplyDrop.Status = snap.SupplyStatus;
        SupplyDrop.Position = snap.SupplyPosition;
        SupplyDrop.ClaimRadius = snap.SupplyClaimRadius;
        SupplyDrop.RemainingSeconds = snap.SupplyRemainingSeconds;
        SupplyDrop.WinnerActorId = snap.WinnerActorId;
        SupplyDrop.WinnerCallsign = snap.WinnerCallsign;
        SupplyDrop.TotalClaims = snap.TotalClaims;
    }

    public EndlessNetSnapshot BuildNetworkSnapshot(int humanCount, int botCount)
    {
        ConnectedHumansCount = humanCount;
        ActiveBotsCount = botCount;
        return new EndlessNetSnapshot(
            SessionElapsedSeconds,
            SupplyDrop.EventId,
            SupplyDrop.Status,
            SupplyDrop.Position,
            SupplyDrop.ClaimRadius,
            SupplyDrop.RemainingSeconds,
            SupplyDrop.WinnerActorId,
            SupplyDrop.WinnerCallsign,
            SupplyDrop.TotalClaims,
            (byte)Mathf.Clamp(humanCount, 0, 255),
            (byte)Mathf.Clamp(botCount, 0, 255));
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!AuthoritativeSimulation || !IsSessionActive)
        {
            return;
        }

        float dt = (float)delta;
        SessionElapsedSeconds += dt;

        if (SupplyDrop.Status == SupplyDropStatus.Active)
        {
            // Authoritative single-claim check: closest alive eligible human player inside ClaimRadius wins once!
            if (_combatSim != null && !_claimedEventIds.Contains(SupplyDrop.EventId))
            {
                ICombatActor? winner = null;
                float bestDistSq = SupplyDrop.ClaimRadius * SupplyDrop.ClaimRadius;

                foreach (ICombatActor actor in _combatSim.Actors.Values)
                {
                    if (!actor.CombatState.IsAlive)
                    {
                        continue;
                    }
                    if (_isEligibleHumanClaimer != null && !_isEligibleHumanClaimer(actor.ActorId))
                    {
                        continue;
                    }

                    float dSq = actor.CombatPosition.DistanceSquaredTo(SupplyDrop.Position);
                    if (dSq <= bestDistSq)
                    {
                        bestDistSq = dSq;
                        winner = actor;
                    }
                }

                if (winner != null)
                {
                    _claimedEventIds.Add(SupplyDrop.EventId);
                    SupplyDrop.Status = SupplyDropStatus.Claimed;
                    SupplyDrop.WinnerActorId = winner.ActorId;
                    SupplyDrop.WinnerCallsign = winner.DisplayName;
                    SupplyDrop.TotalClaims++;
                    SupplyDrop.RemainingSeconds = SupplyCooldownSeconds;

                    _onGrantSupplyReward?.Invoke(winner);
                    SupplyDropClaimed?.Invoke(SupplyDrop, winner);
                    return;
                }
            }

            SupplyDrop.RemainingSeconds = Mathf.Max(0.0f, SupplyDrop.RemainingSeconds - dt);
            if (SupplyDrop.RemainingSeconds <= 0.0f)
            {
                SupplyDrop.Status = SupplyDropStatus.Expired;
                SupplyDrop.WinnerActorId = -1;
                SupplyDrop.WinnerCallsign = string.Empty;
                SupplyDrop.RemainingSeconds = SupplyCooldownSeconds;
                SupplyDropExpired?.Invoke(SupplyDrop);
            }
        }
        else
        {
            SupplyDrop.RemainingSeconds = Mathf.Max(0.0f, SupplyDrop.RemainingSeconds - dt);
            if (SupplyDrop.RemainingSeconds <= 0.0f)
            {
                SpawnNextSupplyDrop();
            }
        }
    }

    private void SpawnNextSupplyDrop()
    {
        Vector3[] anchors = UsesOrbitalMap
            ? [new(-350, 520, 1250), new(350, 520, 1250), new(0, 560, 1450)] : SupplyDropAnchors;
        Vector3 anchor = anchors[_nextDropAnchorIndex % anchors.Length];
        _nextDropAnchorIndex++;

        SupplyDrop.EventId++;
        SupplyDrop.Status = SupplyDropStatus.Active;
        SupplyDrop.Position = anchor;
        SupplyDrop.ClaimRadius = SupplyClaimRadiusMeters;
        SupplyDrop.RemainingSeconds = SupplyActiveDurationSeconds;
        SupplyDrop.WinnerActorId = -1;
        SupplyDrop.WinnerCallsign = string.Empty;

        SupplyDropSpawned?.Invoke(SupplyDrop);
    }

    public static EndlessZoneKind ClassifyZone(Vector3 worldPos, BattleMapId map = BattleMapId.Archipelago)
    {
        var zones = ZonesFor(map);
        if (IsInsideHorizontalRadius(worldPos, zones[0].WorldCenter, zones[0].Radius))
        {
            return EndlessZoneKind.LaunchSafe;
        }
        if (IsInsideHorizontalRadius(worldPos, zones[2].WorldCenter, zones[2].Radius))
        {
            return EndlessZoneKind.SupplyZone;
        }
        if (IsInsideHorizontalRadius(worldPos, zones[1].WorldCenter, zones[1].Radius))
        {
            return EndlessZoneKind.CombatZone;
        }
        return EndlessZoneKind.OpenAirspace;
    }

    public static bool IsInSafeLaunchZone(Vector3 worldPos, BattleMapId map = BattleMapId.Archipelago)
    {
        var zone = ZonesFor(map)[0];
        return IsInsideHorizontalRadius(worldPos, zone.WorldCenter, zone.Radius);
    }

    public static string GetZoneDisplayName(EndlessZoneKind kind)
    {
        return kind switch
        {
            EndlessZoneKind.LaunchSafe => "VÙNG XUẤT PHÁT (AN TOÀN)",
            EndlessZoneKind.CombatZone => "VÙNG GIAO TRANH",
            EndlessZoneKind.SupplyZone => "KHU TIẾP TẾ",
            _ => "KHÔNG PHẬN MỞ"
        };
    }

    public static Color GetZoneColor(EndlessZoneKind kind)
    {
        return kind switch
        {
            EndlessZoneKind.LaunchSafe => LaunchSafeZone.ThemeColor,
            EndlessZoneKind.CombatZone => CombatSectorZone.ThemeColor,
            EndlessZoneKind.SupplyZone => SupplySectorZone.ThemeColor,
            _ => new Color(0.55f, 0.85f, 1.0f)
        };
    }

    /// <summary>
    /// Staggered collision-free spawn formation inside the Launch Safe Zone supporting 24+ simultaneous players.
    /// </summary>
    public static Transform3D GetLaunchSpawnTransform(int slotIndex, BattleMapId map = BattleMapId.Archipelago)
    {
        if (map == BattleMapId.Orbital)
        {
            Vector3 position = OrbitalBattlefieldLayout.BlueArrival + new Vector3(-slotIndex / 6 * 72, (slotIndex % 3) * 26, (slotIndex % 6 - 2.5f) * 68);
            return new Transform3D(Basis.LookingAt(Vector3.Right), position);
        }
        int col = slotIndex % 6;
        int row = slotIndex / 6;
        float x = (col - 2.5f) * 68.0f;
        float y = 128.0f + (slotIndex % 3) * 26.0f;
        float z = 140.0f + row * 72.0f;
        return new Transform3D(Basis.Identity, new Vector3(x, y, z));
    }

    public static Transform3D GetBotPatrolSpawnTransform(int botIndex, BattleMapId map = BattleMapId.Archipelago)
    {
        float angle = (Mathf.Tau / 4.0f) * (botIndex % 4) + 0.35f;
        if (map == BattleMapId.Orbital)
        {
            Vector3 point = new(Mathf.Cos(angle) * 900, 500 + (botIndex % 3) * 28, Mathf.Sin(angle) * 900);
            return new Transform3D(Basis.LookingAt((new Vector3(0, 480, 0) - point).Normalized()), point);
        }
        Vector3 center = botIndex % 2 == 0 ? CombatSectorZone.WorldCenter : new Vector3(0.0f, 0.0f, -1700.0f);
        Vector3 pos = new(
            center.X + Mathf.Cos(angle) * 340.0f,
            175.0f + (botIndex % 3) * 24.0f,
            center.Z + Mathf.Sin(angle) * 340.0f);
        Vector3 inward = (new Vector3(center.X, pos.Y, center.Z) - pos).Normalized();
        return new Transform3D(Basis.LookingAt(inward, Vector3.Up), pos);
    }

    private static bool IsInsideHorizontalRadius(Vector3 pos, Vector3 center, float radius)
    {
        float dx = pos.X - center.X;
        float dz = pos.Z - center.Z;
        return (dx * dx + dz * dz) <= (radius * radius);
    }
}
