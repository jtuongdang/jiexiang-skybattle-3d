using System.Collections.Generic;
using Godot;
using SkyBattle3D.Camera;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;

namespace SkyBattle3D.Combat;

/// <summary>
/// Presentation-only VFX manager for gun tracers, homing missiles, smoke trails, shield impacts, and explosions.
/// Uses MultiMesh batching for tracers so high fire rates stay effortlessly above 60 FPS on MacBook Air M1,
/// and cleans up 100% of transient effect nodes on match reset/replay.
/// </summary>
public partial class CombatVfxManager : Node3D
{
    private sealed class OnlineLaserVisual
    {
        public required LaserWeapon Weapon;
        public TrainingLaserSpec Spec;
        public LaserBeamSample Sample;
        public bool Active;
        public bool SeenInSnapshot;
    }

    private sealed class TransientBurst
    {
        public required MeshInstance3D Node;
        public required StandardMaterial3D Material;
        public float Age;
        public float Duration;
        public float StartScale;
        public float EndScale;
        public Color BaseColor;
    }

    private sealed class SmokePuffItem
    {
        public required MeshInstance3D Node;
        public required StandardMaterial3D Material;
        public Vector3 Velocity;
        public float Age;
        public float Lifetime;
        public float StartScale;
        public float EndScale;
    }

    private CombatSimulation? _sim;
    private PlayerAircraft? _player;
    private ChaseCamera? _camera;

    private MultiMeshInstance3D? _playerTracerMm;
    private MultiMeshInstance3D? _enemyTracerMm;
    private MeshInstance3D? _playerShieldBubble;
    private readonly Dictionary<int, Node3D> _missileNodes = new();
    private readonly List<TransientBurst> _bursts = new(64);
    private readonly List<SmokePuffItem> _smokePuffs = new(128);
    private readonly Dictionary<int, OnlineLaserVisual> _onlineLasers = new();
    private readonly List<int> _retiredLaserActors = new();
    private PackedScene? _laserScene;
    private float _onlineLaserSampleAge;

    private SphereMesh? _unitSphereMesh;
    private BoxMesh? _tracerBoxMesh;
    private CylinderMesh? _missileBodyMesh;
    private StandardMaterial3D? _missileMat;
    private float _missileSmokeTimer;

    public int ActiveTransientCount => _bursts.Count + _smokePuffs.Count + _missileNodes.Count;

    public override void _Ready()
    {
        _sim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _camera = GetNodeOrNull<ChaseCamera>("../ChaseCameraRig");

        SetupSharedMeshes();
        SetupPlayerShieldBubble();

        if (_sim != null)
        {
            _sim.GunShotFired += OnGunShotFired;
            _sim.DamageApplied += OnDamageApplied;
            _sim.ActorExploded += OnActorExploded;
            _sim.MissileDetonated += OnMissileDetonated;
            _sim.ArenaCleared += ClearAllEffects;
        }
    }

    public override void _Process(double delta)
    {
        if (_sim == null)
        {
            return;
        }

        float dt = (float)delta;
        UpdateTracerMultiMeshes();
        UpdateMissileVisualsAndTrails(dt);
        UpdateBurstsAndSmoke(dt);
        UpdatePlayerShieldBubble(dt);
        UpdateOnlineLasers(dt);
    }

    public void ClearAllEffects()
    {
        foreach (OnlineLaserVisual laser in _onlineLasers.Values)
        {
            laser.Weapon.Hide();
            laser.Weapon.QueueFree();
        }
        _onlineLasers.Clear();
        foreach (Node3D node in _missileNodes.Values)
        {
            if (IsInstanceValid(node)) node.QueueFree();
        }
        _missileNodes.Clear();

        foreach (TransientBurst b in _bursts)
        {
            if (IsInstanceValid(b.Node)) b.Node.QueueFree();
        }
        _bursts.Clear();

        foreach (SmokePuffItem s in _smokePuffs)
        {
            if (IsInstanceValid(s.Node)) s.Node.QueueFree();
        }
        _smokePuffs.Clear();

        if (_playerTracerMm?.Multimesh != null)
        {
            _playerTracerMm.Multimesh.VisibleInstanceCount = 0;
        }
        if (_enemyTracerMm?.Multimesh != null)
        {
            _enemyTracerMm.Multimesh.VisibleInstanceCount = 0;
        }
    }

    internal void ApplyOnlineLaserSamples(IReadOnlyList<LaserBeamSample> samples, AircraftConfigSnapshot config)
    {
        if (_sim == null) return;
        _onlineLaserSampleAge = 0f;
        foreach (var laser in _onlineLasers.Values) laser.SeenInSnapshot = false;

        foreach (LaserBeamSample sample in samples)
        {
            ICombatActor? actor = _sim.GetActor(sample.ActorId);
            if (actor == null || !actor.CombatState.IsAlive) continue;
            AircraftClassId classId = actor is RemoteAircraftProxy proxy ? proxy.AppearanceClass : actor.CombatState.AircraftClass;
            if (config.Get(classId).TrainingLaser is not { } spec) continue;

            if (!_onlineLasers.TryGetValue(sample.ActorId, out var laser))
            {
                _laserScene ??= GD.Load<PackedScene>("res://scenes/combat/LaserBeam.tscn");
                var weapon = _laserScene.Instantiate<LaserWeapon>();
                weapon.Name = $"OnlineLaser_{sample.ActorId}";
                AddChild(weapon);
                laser = new OnlineLaserVisual { Weapon = weapon, Spec = spec };
                weapon.ApplySpec(spec);
                _onlineLasers.Add(sample.ActorId, laser);
            }
            else if (laser.Spec != spec)
            {
                laser.Weapon.ResetWeapon();
                laser.Weapon.ApplySpec(spec);
                laser.Spec = spec;
            }

            if (sample.Phase == LaserFirePhase.Firing && (!laser.Active || laser.Sample.Phase != LaserFirePhase.Firing))
            {
                _sim.EmitLaserStarted(sample.ActorId);
                if (sample.ActorId == _player?.ActorId) _camera?.AddShakeTrauma(0.11f);
            }
            laser.Sample = sample;
            laser.Active = laser.SeenInSnapshot = true;
        }

        _retiredLaserActors.Clear();
        foreach (var (actorId, laser) in _onlineLasers)
        {
            if (_sim.GetActor(actorId) == null)
            {
                laser.Weapon.Hide();
                laser.Weapon.QueueFree();
                _retiredLaserActors.Add(actorId);
            }
            else if (!laser.SeenInSnapshot && laser.Active)
            {
                laser.Active = false;
                laser.Weapon.ResetWeapon();
            }
        }
        foreach (int actorId in _retiredLaserActors) _onlineLasers.Remove(actorId);
    }

    private void UpdateOnlineLasers(float dt)
    {
        _onlineLaserSampleAge += dt;
        foreach (var (actorId, laser) in _onlineLasers)
        {
            if (!laser.Active) continue;
            ICombatActor? actor = _sim?.GetActor(actorId);
            if (actor == null || !actor.CombatState.IsAlive || _onlineLaserSampleAge > 0.25f)
            {
                laser.Weapon.ResetWeapon();
                laser.Active = false;
                continue;
            }

            LaserBeamSample sample = laser.Sample;
            Vector3 offset = laser.Spec.MuzzleOffset;
            Vector3 origin = actor switch
            {
                PlayerAircraft player => player.GetLaserVisualMuzzle(offset),
                RemoteAircraftProxy proxy => proxy.GetLaserVisualMuzzle(offset),
                _ => sample.Origin
            };
            Vector3 shot = sample.Endpoint - sample.Origin;
            Vector3 aim = sample.Endpoint - origin;
            // Local prediction can pass a close impact point before its snapshot arrives.
            if (shot.Dot(aim) <= 0.0f || origin.DistanceSquaredTo(sample.Origin) > 40f * 40f)
            {
                origin = sample.Origin;
                aim = shot;
            }
            Vector3 direction = aim.IsZeroApprox() ? -actor.CombatBasis.Z.Normalized() : aim.Normalized();
            Vector3 up = Mathf.Abs(direction.Y) > 0.96f ? Vector3.Right : Vector3.Up;
            laser.Weapon.GlobalTransform = new Transform3D(Basis.LookingAt(direction, up), origin);
            laser.Weapon.RenderLaser(sample.Phase, sample.Elapsed + Mathf.Min(_onlineLaserSampleAge, 0.05f),
                sample.Endpoint, sample.Normal);
        }
    }

    private void SetupSharedMeshes()
    {
        _unitSphereMesh = new SphereMesh
        {
            Radius = 1.0f,
            Height = 2.0f,
            RadialSegments = 14,
            Rings = 7
        };

        _tracerBoxMesh = new BoxMesh
        {
            Size = new Vector3(0.22f, 0.22f, 6.2f)
        };

        StandardMaterial3D playerTracerMat = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.55f, 0.95f, 1.0f),
            EmissionEnabled = true,
            Emission = new Color(0.30f, 0.90f, 1.0f),
            EmissionEnergyMultiplier = 3.5f
        };

        StandardMaterial3D enemyTracerMat = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1.0f, 0.42f, 0.22f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.28f, 0.12f),
            EmissionEnergyMultiplier = 3.5f
        };

        _playerTracerMm = CreateTracerBatch("PlayerTracers", playerTracerMat, 128);
        _enemyTracerMm = CreateTracerBatch("EnemyTracers", enemyTracerMat, 128);

        _missileBodyMesh = new CylinderMesh
        {
            TopRadius = 0.08f,
            BottomRadius = 0.22f,
            Height = 2.6f,
            RadialSegments = 10
        };

        _missileMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1.0f, 0.76f, 0.32f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.55f, 0.14f),
            EmissionEnergyMultiplier = 3.2f
        };
    }

    private MultiMeshInstance3D CreateTracerBatch(string name, Material mat, int maxCount)
    {
        BoxMesh mesh = (BoxMesh)_tracerBoxMesh!.Duplicate();
        mesh.Material = mat;

        MultiMesh mm = new()
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = mesh,
            InstanceCount = maxCount,
            VisibleInstanceCount = 0
        };

        MultiMeshInstance3D inst = new()
        {
            Name = name,
            Multimesh = mm,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(inst);
        return inst;
    }

    private void SetupPlayerShieldBubble()
    {
        if (_player == null || _unitSphereMesh == null)
        {
            return;
        }

        StandardMaterial3D bubbleMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(0.18f, 0.82f, 1.0f, 0.20f)
        };

        _playerShieldBubble = new MeshInstance3D
        {
            Name = "EnergyShieldBubble",
            Mesh = _unitSphereMesh,
            MaterialOverride = bubbleMat,
            Scale = new Vector3(4.8f, 2.2f, 4.9f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        _player.AddChild(_playerShieldBubble);
    }

    private void UpdatePlayerShieldBubble(float _dt)
    {
        if (_player == null || _playerShieldBubble == null)
        {
            return;
        }

        _playerShieldBubble.Visible = _player.CombatState.IsAlive && _player.CombatState.IsShieldOvercharged && _player.SelectedClassId != AircraftClassId.KittyNeon;
    }

    private void UpdateTracerMultiMeshes()
    {
        if (_sim == null || _playerTracerMm?.Multimesh == null || _enemyTracerMm?.Multimesh == null)
        {
            return;
        }

        int pCount = 0;
        int eCount = 0;
        int pMax = _playerTracerMm.Multimesh.InstanceCount;
        int eMax = _enemyTracerMm.Multimesh.InstanceCount;

        foreach (BulletInstance b in _sim.ActiveBullets)
        {
            if (!b.Active)
            {
                continue;
            }

            Vector3 dir = b.Velocity.Normalized();
            Vector3 up = Mathf.Abs(dir.Dot(Vector3.Up)) > 0.96f ? Vector3.Right : Vector3.Up;
            Transform3D xf = new(Basis.LookingAt(dir, up), b.Position);

            if (b.TeamId == 1 && pCount < pMax)
            {
                _playerTracerMm.Multimesh.SetInstanceTransform(pCount++, xf);
            }
            else if (b.TeamId != 1 && eCount < eMax)
            {
                _enemyTracerMm.Multimesh.SetInstanceTransform(eCount++, xf);
            }
        }

        _playerTracerMm.Multimesh.VisibleInstanceCount = pCount;
        _enemyTracerMm.Multimesh.VisibleInstanceCount = eCount;
    }

    private void UpdateMissileVisualsAndTrails(float dt)
    {
        if (_sim == null)
        {
            return;
        }

        _missileSmokeTimer += dt;
        bool emitSmokeNow = _missileSmokeTimer >= 0.035f;
        if (emitSmokeNow)
        {
            _missileSmokeTimer = 0.0f;
        }

        HashSet<int> aliveIds = new();
        foreach (MissileInstance m in _sim.ActiveMissiles)
        {
            if (!m.Active)
            {
                continue;
            }

            aliveIds.Add(m.Id);
            if (!_missileNodes.TryGetValue(m.Id, out Node3D? node))
            {
                node = CreateMissileVisualNode();
                _missileNodes[m.Id] = node;
                AddChild(node);
            }

            Vector3 up = Mathf.Abs(m.Direction.Dot(Vector3.Up)) > 0.96f ? Vector3.Right : Vector3.Up;
            node.GlobalTransform = new Transform3D(Basis.LookingAt(m.Direction, up), m.Position);

            if (emitSmokeNow && _smokePuffs.Count < 110)
            {
                SpawnSmokePuff(
                    m.Position - m.Direction * 1.4f,
                    Vector3.Up * 1.8f,
                    startScale: 0.65f,
                    endScale: 2.6f,
                    lifetime: 0.72f,
                    new Color(0.86f, 0.88f, 0.92f, 0.46f));
            }
        }

        List<int>? staleIds = null;
        foreach (int existingId in _missileNodes.Keys)
        {
            if (!aliveIds.Contains(existingId))
            {
                staleIds ??= new List<int>();
                staleIds.Add(existingId);
            }
        }

        if (staleIds != null)
        {
            foreach (int id in staleIds)
            {
                if (_missileNodes.TryGetValue(id, out Node3D? n) && IsInstanceValid(n))
                {
                    n.QueueFree();
                }
                _missileNodes.Remove(id);
            }
        }
    }

    private Node3D CreateMissileVisualNode()
    {
        Node3D root = new() { Name = "MissileVisual" };
        MeshInstance3D body = new()
        {
            Mesh = _missileBodyMesh,
            MaterialOverride = _missileMat,
            RotationDegrees = new Vector3(-90.0f, 0.0f, 0.0f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        root.AddChild(body);
        return root;
    }

    private void OnGunShotFired(int shooterId, Vector3 _pos, Vector3 _vel)
    {
        if (_player != null && shooterId == _player.ActorId)
        {
            _camera?.AddShakeTrauma(0.06f);
        }
    }

    private void OnDamageApplied(DamageEvent ev)
    {
        Color flashCol = ev.ShieldAbsorbed > 0.0f
            ? new Color(0.22f, 0.88f, 1.0f, 0.82f)
            : new Color(1.0f, 0.62f, 0.16f, 0.88f);

        if (ev.Weapon != WeaponKind.Laser)
            SpawnBurstSphere(ev.HitPoint, startScale: 1.2f, endScale: ev.ShieldJustBroke ? 6.8f : 3.6f, duration: 0.22f, flashCol);

        if (_player != null && ev.VictimId == _player.ActorId)
        {
            float trauma = ev.Weapon == WeaponKind.HomingMissile ? 0.62f : 0.24f;
            _camera?.AddShakeTrauma(trauma);
        }
    }

    private void OnMissileDetonated(Vector3 pos, bool hitActor)
    {
        SpawnBurstSphere(pos, startScale: 2.2f, endScale: hitActor ? 13.5f : 7.5f, duration: 0.38f, new Color(1.0f, 0.55f, 0.14f, 0.92f));
        SpawnSmokePuff(pos, Vector3.Up * 4.0f, 2.5f, 8.5f, 1.1f, new Color(0.26f, 0.27f, 0.30f, 0.65f));
    }

    private void OnActorExploded(int actorId, Vector3 pos)
    {
        ICombatActor? actor = _sim?.GetActor(actorId);
        bool pink = actor is PlayerAircraft player && player.SelectedClassId == AircraftClassId.KittyNeon
            || actor is RemoteAircraftProxy proxy && proxy.AppearanceClass == AircraftClassId.KittyNeon;
        SpawnBurstSphere(pos, startScale: 2.8f, endScale: 19.0f, duration: 0.52f,
            pink ? new Color(1.0f, 0.10f, 0.60f, 0.95f) : new Color(1.0f, 0.52f, 0.12f, 0.95f));
        SpawnBurstSphere(pos, startScale: 1.5f, endScale: 11.5f, duration: 0.34f,
            pink ? new Color(1.0f, 0.75f, 0.94f, 0.96f) : new Color(1.0f, 0.92f, 0.58f, 0.96f));
        if (pink)
            SpawnBurstSphere(pos, 4.0f, 25.0f, 0.7f, new Color(0.85f, 0.12f, 1, 0.35f));

        for (int i = 0; i < 6; i++)
        {
            Vector3 drift = new(
                (GD.Randf() - 0.5f) * 14.0f,
                4.0f + GD.Randf() * 8.0f,
                (GD.Randf() - 0.5f) * 14.0f);
            SpawnSmokePuff(pos + drift * 0.25f, drift, 3.2f, 11.5f, 1.55f, new Color(0.18f, 0.19f, 0.22f, 0.72f));
        }

        if (_player != null)
        {
            float dist = _player.GlobalPosition.DistanceTo(pos);
            float proxShake = actorId == _player.ActorId ? 0.85f : Mathf.Clamp(1.0f - dist / 480.0f, 0.0f, 0.55f);
            if (proxShake > 0.02f)
            {
                _camera?.AddShakeTrauma(proxShake);
            }
        }
    }

    private void SpawnBurstSphere(Vector3 pos, float startScale, float endScale, float duration, Color color)
    {
        if (_unitSphereMesh == null || _bursts.Count >= 60)
        {
            return;
        }

        StandardMaterial3D mat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = color
        };

        MeshInstance3D node = new()
        {
            Mesh = _unitSphereMesh,
            MaterialOverride = mat,
            Position = pos,
            Scale = Vector3.One * startScale,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(node);

        _bursts.Add(new TransientBurst
        {
            Node = node,
            Material = mat,
            Duration = duration,
            StartScale = startScale,
            EndScale = endScale,
            BaseColor = color
        });
    }

    private void SpawnSmokePuff(Vector3 pos, Vector3 velocity, float startScale, float endScale, float lifetime, Color color)
    {
        if (_unitSphereMesh == null)
        {
            return;
        }

        StandardMaterial3D mat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = color
        };

        MeshInstance3D node = new()
        {
            Mesh = _unitSphereMesh,
            MaterialOverride = mat,
            Position = pos,
            Scale = Vector3.One * startScale,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(node);

        _smokePuffs.Add(new SmokePuffItem
        {
            Node = node,
            Material = mat,
            Velocity = velocity,
            Lifetime = lifetime,
            StartScale = startScale,
            EndScale = endScale
        });
    }

    private void UpdateBurstsAndSmoke(float dt)
    {
        for (int i = _bursts.Count - 1; i >= 0; i--)
        {
            TransientBurst b = _bursts[i];
            b.Age += dt;
            float t = Mathf.Clamp(b.Age / b.Duration, 0.0f, 1.0f);
            if (t >= 1.0f || !IsInstanceValid(b.Node))
            {
                if (IsInstanceValid(b.Node)) b.Node.QueueFree();
                _bursts.RemoveAt(i);
                continue;
            }

            float s = Mathf.Lerp(b.StartScale, b.EndScale, 1.0f - (1.0f - t) * (1.0f - t));
            b.Node.Scale = Vector3.One * s;
            b.Material.AlbedoColor = new Color(b.BaseColor.R, b.BaseColor.G, b.BaseColor.B, b.BaseColor.A * (1.0f - t));
        }

        for (int i = _smokePuffs.Count - 1; i >= 0; i--)
        {
            SmokePuffItem s = _smokePuffs[i];
            s.Age += dt;
            float t = Mathf.Clamp(s.Age / s.Lifetime, 0.0f, 1.0f);
            if (t >= 1.0f || !IsInstanceValid(s.Node))
            {
                if (IsInstanceValid(s.Node)) s.Node.QueueFree();
                _smokePuffs.RemoveAt(i);
                continue;
            }

            s.Node.Position += s.Velocity * dt;
            float sc = Mathf.Lerp(s.StartScale, s.EndScale, t);
            s.Node.Scale = Vector3.One * sc;
            Color c = s.Material.AlbedoColor;
            s.Material.AlbedoColor = new Color(c.R, c.G, c.B, (1.0f - t) * 0.55f);
        }
    }
}
