using System.Collections.Generic;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Combat;

/// <summary>Mixes cockpit cues and positional effects from the offline simulation or online combat events.</summary>
public partial class CombatAudioManager : Node
{
    private const string CombatBus = "Combat";
    private const string ClipDirectory = "res://assets/audio/combat/";
    private const float LaserRange = 460f;

    [Export(PropertyHint.Range, "0.0,1.0,0.05")] public float MasterVolume { get; set; } = 0.75f;

    private CombatSimulation? _sim;
    private PlayerAircraft? _player;
    private readonly RandomNumberGenerator _audioRandom = new();
    private readonly Dictionary<string, AudioStreamWav> _clips = new();
    private readonly AudioStreamPlayer[] _cockpitVoices = new AudioStreamPlayer[10];
    private readonly AudioStreamPlayer3D[] _worldVoices = new AudioStreamPlayer3D[16];
    private readonly AudioStreamPlayer3D[] _explosionVoices = new AudioStreamPlayer3D[4];
    private readonly Dictionary<int, AudioStreamPlayer3D> _worldLasers = new();
    private AudioStreamPlayer _lockVoice = null!;
    private AudioStreamPlayer _warningVoice = null!;
    private AudioStreamPlayer _laserVoice = null!;
    private int _cockpitCursor;
    private int _worldCursor;
    private int _explosionCursor;
    private float _lockCooldown;
    private float _warningCooldown;
    private float _hitCooldown;
    private float _incomingHitCooldown;
    private int _lockedTarget = -1;
    private int _lockCandidate = -1;
    private Vector3 _listenerPosition;
    private Vector3 _lastAircraftExplosion;
    private ulong? _lastAircraftExplosionTime;

    public override void _Ready()
    {
        _sim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");
        UserSettings.EnsureLoaded();
        ApplySharedUserSettings();
        UserSettings.Changed += ApplySharedUserSettings;

        if (DisplayServer.GetName() == "headless" || _sim == null || _player == null)
        {
            SetProcess(false);
            return;
        }

        EnsureCombatBus();
        for (int i = 0; i < _cockpitVoices.Length; i++) _cockpitVoices[i] = CreateCockpitVoice($"Cockpit_{i}");
        for (int i = 0; i < _worldVoices.Length; i++) _worldVoices[i] = CreateWorldVoice($"Combat3D_{i}");
        for (int i = 0; i < _explosionVoices.Length; i++) _explosionVoices[i] = CreateWorldVoice($"Explosion3D_{i}");
        _lockVoice = CreateCockpitVoice("RadarLock");
        _warningVoice = CreateCockpitVoice("MissileWarning");
        _laserVoice = CreateCockpitVoice("Laser");
        InitializeFlightAudio();

        _sim.GunShotFired += OnGunShotFired;
        _sim.LaserPhaseChanged += OnLaserPhase;
        _sim.MissileLaunched += OnMissileLaunched;
        _sim.MissileDetonated += OnMissileDetonated;
        _sim.DamageApplied += OnDamageApplied;
        _sim.ActorExploded += OnActorExploded;
        _sim.ArenaCleared += ClearEffects;
    }

    public override void _ExitTree()
    {
        UserSettings.Changed -= ApplySharedUserSettings;
        if (_sim == null) return;
        _sim.GunShotFired -= OnGunShotFired;
        _sim.LaserPhaseChanged -= OnLaserPhase;
        _sim.MissileLaunched -= OnMissileLaunched;
        _sim.MissileDetonated -= OnMissileDetonated;
        _sim.DamageApplied -= OnDamageApplied;
        _sim.ActorExploded -= OnActorExploded;
        _sim.ArenaCleared -= ClearEffects;
    }

    public override void _Process(double delta)
    {
        if (_player == null || _sim == null) return;

        float dt = (float)delta;
        _listenerPosition = GetViewport().GetCamera3D()?.GlobalPosition ?? _player.GlobalPosition;
        _hitCooldown -= dt;
        _incomingHitCooldown -= dt;

        CombatantState state = _player.CombatState;
        bool threatened = state.IsAlive && state.IncomingMissileCount > 0;
        UpdateThreatWarning(threatened, state, dt);
        UpdateFlightAudio(_player, _sim, threatened, dt);

        foreach (var (actorId, voice) in _worldLasers)
        {
            if (_sim.GetActor(actorId) is { } actor) voice.GlobalPosition = actor.CombatPosition;
        }
    }

    private void ApplySharedUserSettings() => SetMasterVolume(UserSettings.MasterVolume);

    public void SetMasterVolume(float linearVolume)
    {
        MasterVolume = Mathf.Clamp(linearVolume, 0f, 1f);
        if (DisplayServer.GetName() == "headless") return;

        bool muted = MasterVolume <= 0.001f;
        AudioServer.SetBusVolumeDb(0, muted ? -80f : Mathf.LinearToDb(MasterVolume));
        AudioServer.SetBusMute(0, muted);
    }

    private void UpdateThreatWarning(bool threatened, CombatantState state, float dt)
    {
        if (threatened)
        {
            _warningCooldown -= dt;
            if (_warningCooldown <= 0f)
            {
                PlayCue(_warningVoice, Clip("incoming_missile"), -5f);
                _warningCooldown = state.IncomingMissileCount > 1 ? 0.45f : 0.64f;
            }
        }
        else
        {
            _warningCooldown = 0f;
            if (_warningVoice.Playing) _warningVoice.Stop();
        }

        if (!state.IsAlive || state.CandidateTargetId < 0 || state.LockProgress01 <= 0.08f)
        {
            _lockCandidate = _lockedTarget = -1;
            _lockCooldown = 0f;
            if (_lockVoice.Playing) _lockVoice.Stop();
            return;
        }

        bool acquired = state.HasFullLock && _lockedTarget != state.CandidateTargetId;
        if (_lockCandidate != state.CandidateTargetId) _lockCooldown = 0f;
        _lockCandidate = state.CandidateTargetId;
        _lockedTarget = state.HasFullLock ? _lockCandidate : -1;
        _lockCooldown -= dt;

        if (threatened)
        {
            _lockedTarget = -1;
            if (_lockVoice.Playing) _lockVoice.Stop();
            return;
        }

        if (acquired || _lockCooldown <= 0f)
        {
            AudioStreamWav clip = Clip(state.HasFullLock ? "lock_acquired" : "lock_progress");
            float pitch = state.HasFullLock ? 1f : Mathf.Lerp(0.88f, 1.25f, state.LockProgress01);
            PlayCue(_lockVoice, clip, acquired ? -7f : -12f, pitch);
            _lockCooldown = state.HasFullLock ? 0.63f : Mathf.Lerp(0.28f, 0.11f, state.LockProgress01);
        }
    }

    private void OnGunShotFired(int shooterId, Vector3 position, Vector3 _)
    {
        float pitch = _audioRandom.RandfRange(0.94f, 1.06f);
        if (shooterId == _player!.ActorId)
            PlayCockpit("autocannon", -7f, pitch);
        else
            PlayWorld("autocannon", position, -11f, 62f, 430f, pitch);
    }

    private void OnMissileLaunched(int ownerId, Vector3 position)
    {
        if (ownerId == _player!.ActorId)
            PlayCockpit("missile_launch", -5.5f);
        else
            PlayWorld("missile_launch", position, -6f, 85f, 680f);
    }

    private void OnMissileDetonated(Vector3 position, bool hitActor)
    {
        if (hitActor && _lastAircraftExplosionTime is { } last && Time.GetTicksMsec() - last <= 100
            && position.DistanceSquaredTo(_lastAircraftExplosion) < 36f)
            return;

        PlayWorld("missile_detonation", position, hitActor ? -4f : -7f, 100f, 880f, explosion: true);
    }

    private void OnLaserPhase(int actorId, LaserFirePhase phase, float elapsed, float chargeSeconds)
    {
        bool local = actorId == _player!.ActorId;
        ICombatActor? actor = _sim!.GetActor(actorId);
        if (phase is LaserFirePhase.Idle or LaserFirePhase.Cooldown)
        {
            bool hadVoice;
            if (local)
            {
                hadVoice = _laserVoice.Playing;
                _laserVoice.Stop();
            }
            else
            {
                hadVoice = _worldLasers.Remove(actorId, out AudioStreamPlayer3D? voice);
                if (voice != null)
                {
                    voice.Stop();
                    voice.QueueFree();
                }
            }

            if (phase == LaserFirePhase.Cooldown && hadVoice && actor != null)
            {
                if (local) PlayCockpit("laser_stop", -10f);
                else PlayWorld("laser_stop", actor.CombatPosition, -13f, 56f, LaserRange);
            }
            return;
        }

        if (actor == null) return;
        bool charging = phase == LaserFirePhase.Charging;
        AudioStreamWav stream = Clip(charging ? "laser_charge" : "laser_loop");
        float pitch = charging ? (float)stream.GetLength() / Mathf.Max(0.01f, chargeSeconds) : 1f;
        float start = charging ? elapsed * pitch : 0f;
        if (start >= stream.GetLength()) return;

        if (local)
        {
            if (!charging) PlayCockpit("laser_start", -7f);
            StartVoice(_laserVoice, stream, charging ? -11f : -14f, pitch, start);
            return;
        }

        if (!_worldLasers.TryGetValue(actorId, out AudioStreamPlayer3D? spatial))
        {
            spatial = CreateWorldVoice($"Laser3D_{actorId}", 60f, LaserRange);
            _worldLasers.Add(actorId, spatial);
        }
        spatial.Stop();
        spatial.GlobalPosition = actor.CombatPosition;
        spatial.Stream = stream;
        spatial.VolumeDb = charging ? -12f : -15f;
        spatial.PitchScale = pitch;
        spatial.Play(start);
        if (!charging) PlayWorld("laser_start", actor.CombatPosition, -9f, 60f, LaserRange);
    }

    private void OnDamageApplied(DamageEvent ev)
    {
        int ownId = _player!.ActorId;
        if (ev.VictimId == ownId && !ev.VictimDestroyed)
        {
            if (ev.Weapon == WeaponKind.Laser && _incomingHitCooldown > 0f && !ev.ShieldJustBroke) return;
            _incomingHitCooldown = 0.16f;
            if (ev.ShieldJustBroke) PlayCockpit("shield_break", -4f);
            else if (ev.HullDamage > 0f) PlayCockpit("hull_impact", -7f);
            else if (ev.ShieldAbsorbed > 0f) PlayCockpit("shield_impact", -9f);
        }
        else if (ev.AttackerId == ownId)
        {
            if (ev.VictimDestroyed) PlayCockpit("kill_confirm", -5.5f);
            else if (ev.Weapon != WeaponKind.Laser || _hitCooldown <= 0f || ev.ShieldJustBroke)
            {
                _hitCooldown = 0.15f;
                PlayCockpit("hit_confirm", -12f, ev.ShieldAbsorbed > 0f ? 1.05f : 0.91f);
            }
        }
    }

    private void OnActorExploded(int actorId, Vector3 position)
    {
        _lastAircraftExplosion = position;
        _lastAircraftExplosionTime = Time.GetTicksMsec();
        float pitch = _audioRandom.RandfRange(0.95f, 1.05f);
        if (actorId == _player!.ActorId) PlayCockpit("aircraft_explosion", -4f, pitch);
        else PlayWorld("aircraft_explosion", position, -2.5f, 140f, 1250f, pitch, explosion: true);
    }

    private void ClearEffects()
    {
        foreach (var player in _cockpitVoices) player.Stop();
        foreach (var player in _worldVoices) player.Stop();
        foreach (var player in _explosionVoices) player.Stop();
        foreach (var player in _worldLasers.Values)
        {
            player.Stop();
            player.QueueFree();
        }
        _worldLasers.Clear();
        _lockVoice.Stop();
        _warningVoice.Stop();
        _laserVoice.Stop();
        _lockedTarget = _lockCandidate = -1;
        _lockCooldown = _warningCooldown = _hitCooldown = _incomingHitCooldown = 0f;
        _lastAircraftExplosionTime = null;
        ClearFlightAudio();
    }

    private static void EnsureCombatBus()
    {
        if (AudioServer.GetBusIndex(CombatBus) >= 0) return;
        AudioServer.AddBus();
        int bus = AudioServer.BusCount - 1;
        AudioServer.SetBusName(bus, CombatBus);
        AudioServer.SetBusSend(bus, "Master");
        AudioServer.AddBusEffect(bus, new AudioEffectHardLimiter { CeilingDb = -1.5f, Release = 0.085f });
    }

    private AudioStreamWav Clip(string name)
    {
        if (!_clips.TryGetValue(name, out AudioStreamWav? clip))
        {
            clip = GD.Load<AudioStreamWav>($"{ClipDirectory}{name}.wav");
            _clips.Add(name, clip);
        }
        return clip;
    }

    private AudioStreamPlayer CreateCockpitVoice(string name)
    {
        var voice = new AudioStreamPlayer { Name = name, Bus = CombatBus };
        AddChild(voice);
        return voice;
    }

    private AudioStreamPlayer3D CreateWorldVoice(string name, float unitSize = 60f, float range = 430f)
    {
        var voice = new AudioStreamPlayer3D
        {
            Name = name, Bus = CombatBus, UnitSize = unitSize, MaxDistance = range, MaxDb = -3f,
            AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance
        };
        AddChild(voice);
        return voice;
    }

    private void PlayCue(AudioStreamPlayer voice, AudioStreamWav clip, float volume, float pitch = 1f)
    {
        if (MasterVolume > 0.001f) StartVoice(voice, clip, volume, pitch);
    }

    private static void StartVoice(AudioStreamPlayer voice, AudioStreamWav clip, float volume, float pitch, float start = 0f)
    {
        voice.Stop();
        voice.Stream = clip;
        voice.VolumeDb = volume;
        voice.PitchScale = pitch;
        voice.Play(start);
    }

    private void PlayCockpit(string name, float volume, float pitch = 1f)
    {
        if (MasterVolume <= 0.001f) return;
        int index = _cockpitCursor;
        for (int i = 0; i < _cockpitVoices.Length; i++, index = (index + 1) % _cockpitVoices.Length)
        {
            if (!_cockpitVoices[index].Playing) break;
        }
        _cockpitCursor = (index + 1) % _cockpitVoices.Length;
        StartVoice(_cockpitVoices[index], Clip(name), volume, pitch);
    }

    private void PlayWorld(string name, Vector3 position, float volume, float unitSize, float range, float pitch = 1f, bool explosion = false)
    {
        if (MasterVolume <= 0.001f) return;
        Vector3 listener = GetViewport().GetCamera3D()?.GlobalPosition ?? _player!.GlobalPosition;
        if (listener.DistanceSquaredTo(position) >= range * range) return;

        AudioStreamPlayer3D[] voices = explosion ? _explosionVoices : _worldVoices;
        ref int cursor = ref (explosion ? ref _explosionCursor : ref _worldCursor);
        int index = cursor;
        for (int i = 0; i < voices.Length; i++, index = (index + 1) % voices.Length)
        {
            if (!voices[index].Playing) break;
        }
        cursor = (index + 1) % voices.Length;
        AudioStreamPlayer3D voice = voices[index];
        voice.Stop();
        voice.GlobalPosition = position;
        voice.UnitSize = unitSize;
        voice.MaxDistance = range;
        voice.VolumeDb = volume;
        voice.PitchScale = pitch;
        voice.Stream = Clip(name);
        voice.Play();
    }
}
