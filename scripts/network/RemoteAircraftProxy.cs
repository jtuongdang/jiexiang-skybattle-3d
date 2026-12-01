using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

/// <summary>
/// Client-side visual representation of a remote human player or server-side bot.
/// Buffers timestamped ServerTick snapshots and interpolates smoothly (~65ms buffer)
/// while exposing ICombatActor so the HUD & Tactical Radar render remote aircraft seamlessly.
/// </summary>
public partial class RemoteAircraftProxy : Node3D, ICombatActor
{
    // Dedicated servers advance their snapshot tick at 60 Hz.
    private const float ServerTicksPerSecond = 60f;

    private readonly record struct BufferedState(
        double TimestampSec,
        uint ServerTick,
        Vector3 Position,
        Quaternion Rotation,
        Vector3 Velocity,
        float Throttle,
        bool IsBoosting,
        bool IsAlive);

    public int ActorId { get; private set; }
    public int TeamId { get; private set; }
    public int SlotIndex { get; private set; }
    public bool IsBot { get; private set; }
    public string DisplayName { get; set; } = "Remote";

    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity { get; private set; }
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new();
    internal bool HasLiveSnapshot => _buffer.Count != 0 && CombatState.IsAlive;
    internal float Throttle { get; private set; }
    internal bool IsBoosting { get; private set; }

    private const double InterpolationDelaySec = 0.068; // ~2 snapshots at 30 Hz

    private readonly List<BufferedState> _buffer = new(16);
    private AircraftVisuals? _visuals;
    internal Vector3 GetLaserVisualMuzzle(Vector3 offset) => _visuals?.ToModelPivotGlobal(offset) ?? ToGlobal(offset);

    public void Initialize(int slotIndex, int actorId, int teamId, bool isBot, string callsign, PackedScene? visualScene,
        string? modelPath = null, float modelScale = 1f)
    {
        // Update the rendered pose before the chase camera and HUD read it.
        ProcessPriority = -1;
        SlotIndex = slotIndex;
        ActorId = actorId;
        TeamId = teamId;
        IsBot = isBot;
        DisplayName = callsign;

        if (DisplayServer.GetName() == "headless") return;
        if (modelPath != null)
        {
            Node3D model = GD.Load<PackedScene>(modelPath).Instantiate<Node3D>();
            model.Scale = Vector3.One * modelScale;
            AddChild(model);
        }
        else if (visualScene != null)
        {
            _visuals = visualScene.Instantiate<AircraftVisuals>();
            _visuals.Name = "VisualRoot";
            AddChild(_visuals);
            TintTeamColors(teamId);
        }
    }

    public AircraftClassId AppearanceClass { get; private set; } = AircraftClassId.FalconX;
    public bool UsesApexAppearance => AppearanceClass == AircraftClassId.VelyxApex;

    public void SetApexAppearance(bool apex)
    {
        SetAppearance(apex ? AircraftClassId.VelyxApex : AircraftClassId.FalconX);
    }

    public void SetAppearance(AircraftClassId classId)
    {
        SetCosmeticAppearance(classId);
        if (CombatState.AircraftClass != classId)
        {
            float health = CombatState.Health, shield = CombatState.Shield;
            CombatState.ApplyAircraftSpec(AircraftCatalog.Get(classId), 0);
            CombatState.Health = health; CombatState.Shield = shield;
        }
    }

    internal void SetCosmeticAppearance(AircraftClassId classId)
    {
        AppearanceClass = classId;
        if (_visuals is { } visuals && visuals.CurrentClassId != classId) visuals.SetAircraftClass(classId);
    }

    internal void ApplyHeavyTuning(HeavyAircraftTuning? tuning) => _visuals?.ApplyHeavyTuning(tuning);

    public void ResetInterpolationBuffer()
    {
        _buffer.Clear();
    }

    public void PushSnapshot(uint serverTick, ActorNetState net, double localNowSec, bool hasSyncedClass = false)
    {
        if (_buffer.Count > 0 && serverTick <= _buffer[^1].ServerTick)
            return;

        if (!hasSyncedClass && net.Titanclaw.HasValue && CombatState.Titanclaw == null)
        {
            SetAppearance(AircraftClassId.Titanclaw);
        }
        else if (!hasSyncedClass && !net.Titanclaw.HasValue && CombatState.AircraftClass == AircraftClassId.Titanclaw)
        {
            SetAppearance(AircraftClassId.FalconX);
        }
        bool wasAlive = CombatState.IsAlive;
        DisplayName = net.Callsign;
        IsBot = net.IsBot;
        CombatState.IsAlive = net.IsAlive;
        CombatState.Health = net.Health;
        CombatState.Shield = net.Shield;
        if (_visuals != null)
        {
            _visuals.AbilityActive = net.IsShieldOvercharged;
            _visuals.TitanclawReactor = net.Titanclaw ?? default;
            _visuals.HullIntegrity = net.Health / Mathf.Max(1f, CombatState.MaxHealth);
        }
        CombatState.RespawnTimer = net.RespawnTimer;
        CombatState.Kills = net.Kills;
        CombatState.Deaths = net.Deaths;

        // A fast aircraft can travel farther than 35 m between snapshots when a packet is lost.
        if ((!wasAlive && net.IsAlive) || (_buffer.Count > 0 && IsPositionDiscontinuity(_buffer[^1], serverTick, net)))
        {
            _buffer.Clear();
        }

        _buffer.Add(new BufferedState(
            localNowSec,
            serverTick,
            net.Position,
            net.Rotation.Normalized(),
            net.Velocity,
            net.Throttle,
            net.IsBoosting,
            net.IsAlive));

        while (_buffer.Count > 14)
        {
            _buffer.RemoveAt(0);
        }

        Visible = net.IsAlive;
        if (_buffer.Count == 1)
        {
            GlobalPosition = net.Position;
            GlobalBasis = new Basis(net.Rotation.Normalized());
            CombatVelocity = net.Velocity;
            Throttle = net.Throttle;
            IsBoosting = net.IsBoosting;
        }
    }

    private static bool IsPositionDiscontinuity(BufferedState previous, uint serverTick, ActorNetState next)
    {
        float elapsed = (serverTick - previous.ServerTick) / ServerTicksPerSecond;
        float speed = Mathf.Max(previous.Velocity.Length(), next.Velocity.Length());
        return previous.Position.DistanceTo(next.Position) > 35f + speed * elapsed;
    }

    public override void _Process(double delta)
    {
        if (_buffer.Count == 0 || !CombatState.IsAlive)
        {
            Visible = false;
            return;
        }

        Visible = true;
        double now = Time.GetTicksUsec() / 1_000_000.0;
        double renderTime = now - InterpolationDelaySec;

        Vector3 interpPos;
        Quaternion interpRot;
        Vector3 interpVel;
        float throttle;
        bool boosting;

        if (_buffer.Count >= 2 && renderTime <= _buffer[^1].TimestampSec)
        {
            int idx = _buffer.Count - 2;
            while (idx > 0 && _buffer[idx].TimestampSec > renderTime)
            {
                idx--;
            }

            BufferedState a = _buffer[idx];
            BufferedState b = _buffer[idx + 1];
            double span = b.TimestampSec - a.TimestampSec;
            float t = span > 0.0001 ? Mathf.Clamp((float)((renderTime - a.TimestampSec) / span), 0.0f, 1.0f) : 1.0f;

            interpPos = a.Position.Lerp(b.Position, t);
            interpRot = a.Rotation.Slerp(b.Rotation, t);
            interpVel = a.Velocity.Lerp(b.Velocity, t);
            throttle = Mathf.Lerp(a.Throttle, b.Throttle, t);
            boosting = b.IsBoosting;
        }
        else
        {
            // Short capped dead-reckoning (max 100ms) if packet is slightly delayed
            BufferedState latest = _buffer[^1];
            float extrap = Mathf.Clamp((float)(renderTime - latest.TimestampSec), 0.0f, 0.10f);
            interpPos = latest.Position + latest.Velocity * extrap;
            interpRot = latest.Rotation;
            interpVel = latest.Velocity;
            throttle = latest.Throttle;
            boosting = latest.IsBoosting;
        }

        GlobalPosition = interpPos;
        GlobalBasis = new Basis(interpRot.Normalized());
        CombatVelocity = interpVel;
        Throttle = throttle;
        IsBoosting = boosting;
        _visuals?.UpdateVisualState(throttle, boosting, 0.0f, 0.0f, (float)delta);
    }

    public void OnCombatDestroyed() => Visible = false;
    public void OnCombatRespawned() => Visible = true;

    private void TintTeamColors(int teamId)
    {
        Node? raven = _visuals?.GetNodeOrNull("ModelPivot/RavenX9Model");
        if (raven == null) return;

        Color albedo = teamId == DominationSimulation.TeamBlue
            ? new Color(0.16f, 0.74f, 1.0f, 1.0f)
            : (teamId == 3 ? new Color(1.0f, 0.56f, 0.14f, 1.0f) : new Color(1.0f, 0.16f, 0.22f, 1.0f));
        Color emission = teamId == DominationSimulation.TeamBlue
            ? new Color(0.10f, 0.62f, 1.0f)
            : (teamId == 3 ? new Color(1.0f, 0.42f, 0.08f) : new Color(1.0f, 0.12f, 0.18f));

        TintRecursive(raven, albedo, emission);
    }

    private static void TintRecursive(Node node, Color albedo, Color emission)
    {
        if (node is MeshInstance3D mesh && mesh.Mesh != null)
        {
            string n = mesh.Name.ToString();
            for (int s = 0; s < mesh.Mesh.GetSurfaceCount(); s++)
            {
                if (mesh.GetActiveMaterial(s) is StandardMaterial3D src &&
                    (n.Contains("Accent") || n.Contains("Stripe") || n.Contains("Mark") || n.Contains("Chevron") || n.Contains("Light")))
                {
                    StandardMaterial3D dup = (StandardMaterial3D)src.Duplicate();
                    dup.AlbedoColor = albedo;
                    dup.EmissionEnabled = true;
                    dup.Emission = emission;
                    dup.EmissionEnergyMultiplier = 2.2f;
                    mesh.SetSurfaceOverrideMaterial(s, dup);
                }
            }
        }

        foreach (Node child in node.GetChildren())
        {
            TintRecursive(child, albedo, emission);
        }
    }
}
