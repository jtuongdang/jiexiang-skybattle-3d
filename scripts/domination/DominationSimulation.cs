using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.World;

namespace SkyBattle3D.Domination;

/// <summary>
/// Pure fixed-step Domination rules engine (3 capture zones A/B/C, altitude bounds, contest freeze,
/// ownership flips, time-based scoring, and match win/draw resolution).
/// Completely decoupled from HUD and scene rendering so Milestone 05 dedicated server can host it directly.
/// </summary>
public partial class DominationSimulation : Node
{
    public const int TeamNeutral = 0;
    public const int TeamBlue = 1;
    public const int TeamRed = 2;

    [Export] public DominationConfig Config { get; set; } = new();
    [Export] public bool AuthoritativeSimulation { get; set; } = true;
    [Export] public bool OrbitalBattlefield { get; set; }

    public event Action<string, int>? ZoneOwnerChanged;
    public event Action<MatchOutcome>? MatchEnded;
    public event Action? MatchReset;

    // Symmetrical Archipelago Frontier triangle:
    // - A: Central Command Citadel (0, -1180)
    // - B: Naval Runway Base (0, -140)
    // - C: Twin-Arch Lighthouse Island (0, -2220)
    // Blue spawns West (-1120, -1180), Red spawns East (+1120, -1180) -> exact equal distances to A, B, and C!
    public static readonly Vector3 ZoneACenter = new(0.0f, 0.0f, -1180.0f);
    public static readonly Vector3 ZoneBCenter = new(0.0f, 0.0f, -140.0f);
    public static readonly Vector3 ZoneCCenter = new(0.0f, 0.0f, -2220.0f);

    public static readonly Vector3 BlueSpawnCenter = new(-1120.0f, 150.0f, -1180.0f);
    public static readonly Vector3 RedSpawnCenter = new(1120.0f, 150.0f, -1180.0f);

    private readonly List<CaptureZoneState> _zones = new(3);
    private CombatSimulation? _combatSim;
    private double _blueScoreExact;
    private double _redScoreExact;

    public bool CarrierBattleEnabled { get; set; }
    public void FinishCarrierBattle(MatchOutcome outcome)
    {
        if (!IsMatchActive || !CarrierBattleEnabled) return;
        Outcome = outcome; IsMatchActive = false; MatchEnded?.Invoke(outcome);
    }

    public bool IsMatchActive { get; private set; }
    public float RemainingSeconds { get; private set; } = 300.0f;
    public int BlueScore => (int)Math.Floor(_blueScoreExact);
    public int RedScore => (int)Math.Floor(_redScoreExact);
    public MatchOutcome Outcome { get; private set; } = MatchOutcome.InProgress;
    public IReadOnlyList<CaptureZoneState> Zones => _zones;

    public override void _Ready()
    {
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        EnsureZonesInitialized();
    }

    public void EnsureZonesInitialized()
    {
        if (_zones.Count > 0)
        {
            return;
        }

        if (OrbitalBattlefield)
        {
            OrbitalBattlefieldLayout.AddCaptureZones(_zones);
            return;
        }

        _zones.Add(new CaptureZoneState
        {
            Id = "A",
            Title = "Đảo Chỉ Huy",
            WorldPosition = ZoneACenter,
            Radius = Config.DefaultCaptureRadius,
            MinAltitudeY = Config.MinCaptureAltitudeY,
            MaxAltitudeY = Config.MaxCaptureAltitudeY
        });

        _zones.Add(new CaptureZoneState
        {
            Id = "B",
            Title = "Căn Cứ Đường Băng",
            WorldPosition = ZoneBCenter,
            Radius = Config.DefaultCaptureRadius,
            MinAltitudeY = Config.MinCaptureAltitudeY,
            MaxAltitudeY = Config.MaxCaptureAltitudeY
        });

        _zones.Add(new CaptureZoneState
        {
            Id = "C",
            Title = "Đảo Cổng Vòm",
            WorldPosition = ZoneCCenter,
            Radius = Config.DefaultCaptureRadius,
            MinAltitudeY = Config.MinCaptureAltitudeY,
            MaxAltitudeY = Config.MaxCaptureAltitudeY
        });
    }

    public void StartNewMatch(float? customDurationSeconds = null)
    {
        EnsureZonesInitialized();
        foreach (CaptureZoneState z in _zones)
        {
            z.Reset();
        }

        _blueScoreExact = 0.0;
        _redScoreExact = 0.0;
        RemainingSeconds = customDurationSeconds ?? Config.MatchDurationSeconds;
        Outcome = MatchOutcome.InProgress;
        IsMatchActive = true;
        MatchReset?.Invoke();
    }

    public void StopMatch()
    {
        IsMatchActive = false;
    }

    public void ForceScoresAndTimeForTest(double blueScore, double redScore, float remainingSeconds)
    {
        _blueScoreExact = blueScore;
        _redScoreExact = redScore;
        RemainingSeconds = remainingSeconds;
    }

    public void ApplyNetworkState(
        float remainingSeconds,
        int blueScore,
        int redScore,
        MatchOutcome outcome,
        SkyBattle3D.Network.ZoneNetState[] netZones)
    {
        EnsureZonesInitialized();
        RemainingSeconds = remainingSeconds;
        _blueScoreExact = blueScore;
        _redScoreExact = redScore;
        Outcome = outcome;
        IsMatchActive = outcome == MatchOutcome.InProgress;

        for (int i = 0; i < netZones.Length && i < _zones.Count; i++)
        {
            var nz = netZones[i];
            CaptureZoneState z = _zones[i];
            int oldOwner = z.OwnerTeam;
            z.OwnerTeam = nz.OwnerTeam;
            z.CapturingTeam = nz.CapturingTeam;
            z.CaptureProgress01 = nz.Progress01;
            z.IsContested = nz.IsContested;
            z.BluePlanesInZone = nz.BlueCount;
            z.RedPlanesInZone = nz.RedCount;

            if (oldOwner != z.OwnerTeam)
            {
                ZoneOwnerChanged?.Invoke(z.Id, z.OwnerTeam);
            }
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!AuthoritativeSimulation || !IsMatchActive || Outcome != MatchOutcome.InProgress)
        {
            return;
        }

        float dt = (float)delta;
        if (dt <= 0.0f)
        {
            return;
        }

        if (!CarrierBattleEnabled) StepZonesAndScoring(dt);

        RemainingSeconds = Mathf.Max(0.0f, RemainingSeconds - dt);
        if (RemainingSeconds <= 0.0f)
        {
            ResolveMatchEnd();
        }
    }

    public static Transform3D GetTeamSlotSpawn(int teamId, int slotIndex)
    {
        // Spread 4 planes cleanly along Z and altitude so teammates never collide on spawn/respawn
        float zOffset = (slotIndex - 1.5f) * 58.0f;
        float yOffset = (slotIndex % 2) * 18.0f;
        if (teamId == TeamBlue)
        {
            Vector3 pos = BlueSpawnCenter + new Vector3(0.0f, yOffset, zOffset);
            return new Transform3D(Basis.LookingAt(Vector3.Right, Vector3.Up), pos);
        }
        else
        {
            Vector3 pos = RedSpawnCenter + new Vector3(0.0f, yOffset, zOffset);
            return new Transform3D(Basis.LookingAt(Vector3.Left, Vector3.Up), pos);
        }
    }

    public Transform3D GetBattlefieldSpawn(int teamId, int slotIndex) =>
        OrbitalBattlefield ? OrbitalBattlefieldLayout.GetSpawn(teamId, slotIndex) : GetTeamSlotSpawn(teamId, slotIndex);

    private void StepZonesAndScoring(float dt)
    {
        float baseRate = 1.0f / Mathf.Max(0.5f, Config.CaptureSecondsSinglePlane);

        foreach (CaptureZoneState z in _zones)
        {
            int blueCount = 0;
            int redCount = 0;

            if (_combatSim != null)
            {
                foreach (ICombatActor actor in _combatSim.Actors.Values)
                {
                    if (!actor.CombatState.IsAlive)
                    {
                        continue;
                    }

                    if (z.ContainsPosition(actor.CombatPosition))
                    {
                        if (actor.TeamId == TeamBlue) blueCount++;
                        else if (actor.TeamId == TeamRed) redCount++;
                    }
                }
            }

            z.BluePlanesInZone = blueCount;
            z.RedPlanesInZone = redCount;
            z.IsContested = blueCount > 0 && redCount > 0;

            if (z.IsContested)
            {
                // Contested rule: freeze capture progress AND pause scoring from this zone!
                continue;
            }

            int presentTeam = blueCount > 0 ? TeamBlue : (redCount > 0 ? TeamRed : TeamNeutral);
            int planeCount = blueCount > 0 ? blueCount : redCount;

            if (presentTeam != TeamNeutral)
            {
                float speedMult = Mathf.Min(1.6f, 1.0f + (planeCount - 1) * Config.ExtraPlaneSpeedBonus);
                float step = baseRate * speedMult * dt;

                if (z.OwnerTeam == presentTeam)
                {
                    // Friendly team securing own point clears any partial enemy capture progress
                    if (z.CaptureProgress01 > 0.0f)
                    {
                        z.CaptureProgress01 = Mathf.Max(0.0f, z.CaptureProgress01 - step);
                        if (z.CaptureProgress01 <= 0.001f)
                        {
                            z.CapturingTeam = TeamNeutral;
                        }
                    }
                }
                else
                {
                    // Either Neutral point OR Enemy-owned point being captured!
                    if (z.CapturingTeam != TeamNeutral && z.CapturingTeam != presentTeam && z.CaptureProgress01 > 0.0f)
                    {
                        // Reverse rival team's uncompleted capture progress first
                        z.CaptureProgress01 = Mathf.Max(0.0f, z.CaptureProgress01 - step);
                        if (z.CaptureProgress01 <= 0.001f)
                        {
                            z.CapturingTeam = presentTeam;
                        }
                    }
                    else
                    {
                        z.CapturingTeam = presentTeam;
                        float prevProg = z.CaptureProgress01;
                        z.CaptureProgress01 = Mathf.Min(1.0f, z.CaptureProgress01 + step);

                        // If previously owned by rival team, crossing 50% neutralizes it first!
                        if (z.OwnerTeam != TeamNeutral && z.OwnerTeam != presentTeam && prevProg < 0.5f && z.CaptureProgress01 >= 0.5f)
                        {
                            z.OwnerTeam = TeamNeutral;
                            ZoneOwnerChanged?.Invoke(z.Id, TeamNeutral);
                        }

                        if (z.CaptureProgress01 >= 1.0f)
                        {
                            z.OwnerTeam = presentTeam;
                            z.CapturingTeam = TeamNeutral;
                            z.CaptureProgress01 = 0.0f;
                            ZoneOwnerChanged?.Invoke(z.Id, presentTeam);
                        }
                    }
                }
            }
            else
            {
                // Empty zone: uncompleted partial capture decays slowly
                if (z.CaptureProgress01 > 0.0f)
                {
                    z.CaptureProgress01 = Mathf.Max(0.0f, z.CaptureProgress01 - baseRate * Config.AbandonedDecayMultiplier * dt);
                    if (z.CaptureProgress01 <= 0.001f)
                    {
                        z.CapturingTeam = TeamNeutral;
                    }
                }
            }

            // Award time-based points for uncontested owned zones
            if (z.OwnerTeam == TeamBlue)
            {
                _blueScoreExact += Config.ScorePerZonePerSecond * dt;
            }
            else if (z.OwnerTeam == TeamRed)
            {
                _redScoreExact += Config.ScorePerZonePerSecond * dt;
            }
        }
    }

    private void ResolveMatchEnd()
    {
        IsMatchActive = false;
        int b = BlueScore;
        int r = RedScore;

        Outcome = b > r
            ? MatchOutcome.BlueVictory
            : (r > b ? MatchOutcome.RedVictory : MatchOutcome.Draw);

        MatchEnded?.Invoke(Outcome);
    }
}
