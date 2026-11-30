using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private readonly Dictionary<int, ICombatActor> _targetVisibility = new();
    private PhysicsRayQueryParameters3D? _targetQuery;
    private double _visibilityRefreshRemaining;

    public override void _PhysicsProcess(double delta)
    {
        if (_aircraft == null || _combatSim == null || _reticleOverlay?.Visible != true
            || _worldNavigation?.Expanded == true || _aircraft.State.Departure.HasValue
            || _cameraRig?.ActiveCamera is not { } camera)
        {
            _targetVisibility.Clear();
            _visibilityRefreshRemaining = 0;
            return;
        }

        _visibilityRefreshRemaining -= delta;
        if (_visibilityRefreshRemaining > 0) return;
        _visibilityRefreshRemaining += HudRefreshInterval;
        _targetVisibility.Clear();
        if (_combatSim.Actors.Count <= 1) return;

        _targetQuery ??= new PhysicsRayQueryParameters3D
        {
            CollisionMask = 1,
            Exclude = new Godot.Collections.Array<Rid> { _aircraft.GetRid() }
        };
        _targetQuery.From = camera.GlobalPosition;
        var space = _aircraft.GetWorld3D().DirectSpaceState;
        Vector3 playerPosition = _aircraft.GlobalPosition;
        float rangeSquared = IdentificationRangeMeters * IdentificationRangeMeters;
        foreach (ICombatActor actor in _combatSim.Actors.Values)
        {
            if (actor.ActorId == _aircraft.ActorId || !actor.CombatState.IsAlive) continue;
            Vector3 target = actor.CombatPosition;
            float distanceSquared = playerPosition.DistanceSquaredTo(target);
            if (distanceSquared > rangeSquared || IsHiddenByStealth(actor, distanceSquared)) continue;

            _targetQuery.To = target;
            using var obstruction = space.IntersectRay(_targetQuery);
            if (obstruction.Count == 0 || obstruction["collider"].AsGodotObject() == actor)
                _targetVisibility[actor.ActorId] = actor;
        }
    }

    private bool IsHiddenByStealth(ICombatActor actor, float distanceSquared) =>
        actor.TeamId != _aircraft!.TeamId && actor.CombatState.IsStealthCloaked
        && distanceSquared > CombatSimulation.StealthDetectionRangeMeters * CombatSimulation.StealthDetectionRangeMeters;

    private void BuildProjectedActorAndZoneLists(
        List<ProjectedActorHud> actorList,
        List<ProjectedZoneHud> zoneList,
        CombatantState playerState)
    {
        actorList.Clear();
        zoneList.Clear();
        Camera3D? cam = _cameraRig?.ActiveCamera;
        if (_aircraft == null || cam == null)
        {
            return;
        }

        Vector2 vpSize = GetViewport().GetVisibleRect().Size;
        Vector3 camForward = (-cam.GlobalBasis.Z).Normalized();

        // Project 3D Capture Zone Waypoint Icons when in Domination (Offline or Online)
        if (_domSim != null && _onlineClient?.ActiveSessionMode != ServerSessionMode.CarrierBattle &&
            (_trainingDirector?.SessionMode == GameSessionMode.DominationActive ||
             _trainingDirector?.SessionMode == GameSessionMode.OnlineDominationActive))
        {
            foreach (CaptureZoneState z in _domSim.Zones)
            {
                Vector3 markerWorld = z.WorldPosition + Vector3.Up * 165f;
                float dist = _aircraft.GlobalPosition.DistanceTo(markerWorld);
                ProjectPointWithEdgeClamp(cam, vpSize, camForward, markerWorld, out Vector2 screenPos, out _);
                DescribeZoneAccessible(z, out _, out _, out Color badgeColor);
                zoneList.Add(new ProjectedZoneHud(z.Id, badgeColor, screenPos, dist, z.CaptureProgress01));
            }
        }

        // Project 3D Endless Airspace Sector Beacons & Live Supply Drop Crate
        if (_endlessSim != null && _trainingDirector?.SessionMode == GameSessionMode.OnlineEndlessActive)
        {
            foreach (EndlessZoneDefinition ez in _endlessSim!.Zones)
            {
                Vector3 markerWorld = ez.WorldCenter + new Vector3(0.0f, 165.0f, 0.0f);
                float dist = _aircraft.GlobalPosition.DistanceTo(markerWorld);
                ProjectPointWithEdgeClamp(cam, vpSize, camForward, markerWorld, out Vector2 screenPos, out _);
                zoneList.Add(new ProjectedZoneHud(ez.ShortCode, ez.ThemeColor, screenPos, dist, 0.0f));
            }

            SupplyDropState drop = _endlessSim.SupplyDrop;
            if (drop.EventId > 0 && drop.Status == SupplyDropStatus.Active)
            {
                float dist = _aircraft.GlobalPosition.DistanceTo(drop.Position);
                ProjectPointWithEdgeClamp(cam, vpSize, camForward, drop.Position, out Vector2 screenPos, out _);
                float timeFrac = Mathf.Clamp(drop.RemainingSeconds / Mathf.Max(1.0f, _endlessSim.SupplyActiveDurationSeconds), 0.0f, 1.0f);
                zoneList.Add(new ProjectedZoneHud("📦", new Color(1.0f, 0.84f, 0.24f), screenPos, dist, timeFrac));
            }
        }

        if (_combatSim == null)
        {
            return;
        }

        bool usesLaser = UsesLaserPrimary;
        Vector3 playerPosition = _aircraft.GlobalPosition;
        float rangeSquared = IdentificationRangeMeters * IdentificationRangeMeters;
        float gunSpeed = Mathf.Max(200f, _combatSim.Config.GunMuzzleSpeed);
        foreach (ICombatActor actor in _targetVisibility.Values)
        {
            if (!actor.CombatState.IsAlive || !_combatSim.Actors.TryGetValue(actor.ActorId, out ICombatActor? liveActor)
                || !ReferenceEquals(actor, liveActor))
                continue;

            Vector3 worldPos = actor.CombatPosition;
            float distanceSquared = playerPosition.DistanceSquaredTo(worldPos);
            if (distanceSquared > rangeSquared || IsHiddenByStealth(actor, distanceSquared)) continue;
            float dist = Mathf.Sqrt(distanceSquared);

            ProjectPointWithEdgeClamp(cam, vpSize, camForward, worldPos, out Vector2 screenPos, out bool onScreen);

            // Friendly allies only draw when on-screen so off-screen edge arrows stay focused on enemies/objectives
            if (actor.TeamId == _aircraft.TeamId && !onScreen)
            {
                continue;
            }

            float flightTime = usesLaser ? 0.0f : dist / gunSpeed;
            Vector3 leadWorldPos = worldPos + actor.CombatVelocity * flightTime;
            Vector2 leadScreenPos = onScreen && !cam.IsPositionBehind(leadWorldPos)
                ? cam.UnprojectPosition(leadWorldPos)
                : screenPos;

            bool isLockTarget = playerState.CandidateTargetId == actor.ActorId;
            float lockPct = isLockTarget ? playerState.LockProgress01 : 0.0f;

            actorList.Add(new ProjectedActorHud(
                actor.DisplayName,
                actor.TeamId,
                screenPos,
                leadScreenPos,
                onScreen,
                dist,
                actor.CombatState.Health / Mathf.Max(1.0f, actor.CombatState.MaxHealth),
                actor.CombatState.Shield / Mathf.Max(1.0f, actor.CombatState.MaxShield),
                isLockTarget,
                lockPct));
        }
    }

    private static void ProjectPointWithEdgeClamp(
        Camera3D cam,
        Vector2 vpSize,
        Vector3 camForward,
        Vector3 worldPos,
        out Vector2 screenPos,
        out bool onScreen)
    {
        Vector3 toPoint = worldPos - cam.GlobalPosition;
        bool inFront = camForward.Dot(toPoint.Normalized()) > 0.05f;
        onScreen = false;

        if (inFront && !cam.IsPositionBehind(worldPos))
        {
            screenPos = cam.UnprojectPosition(worldPos);
            onScreen = screenPos.X >= 42 && screenPos.X <= vpSize.X - 42 &&
                       screenPos.Y >= 42 && screenPos.Y <= vpSize.Y - 42;
        }
        else
        {
            Vector3 localDir = cam.GlobalBasis.Inverse() * toPoint.Normalized();
            Vector2 dir2D = new Vector2(localDir.X, -localDir.Y);
            if (dir2D.LengthSquared() < 0.001f) dir2D = Vector2.Up;
            screenPos = vpSize * 0.5f + dir2D.Normalized() * (Mathf.Min(vpSize.X, vpSize.Y) * 0.41f);
        }

        if (!onScreen)
        {
            Vector2 fromCenter = screenPos - vpSize * 0.5f;
            if (fromCenter.LengthSquared() < 0.001f) fromCenter = Vector2.Up;
            screenPos = vpSize * 0.5f + fromCenter.Normalized() * (Mathf.Min(vpSize.X, vpSize.Y) * 0.41f);
        }
    }
}
