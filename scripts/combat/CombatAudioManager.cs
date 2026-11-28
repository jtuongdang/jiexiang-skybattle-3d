using System;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Combat;

/// <summary>
/// Synthesizes crisp, distinct 16-bit PCM sound effects in memory (zero external audio asset dependencies)
/// for autocannon fire, target lock chirps, lock acquired tone, missile launch, hit confirmations, and explosions.
/// Supports live in-match volume adjustment from Settings.
/// </summary>
public partial class CombatAudioManager : Node
{
    private const int SampleRate = 22050;

    [Export(PropertyHint.Range, "0.0,1.0,0.05")] public float MasterVolume { get; set; } = 0.75f;

    private CombatSimulation? _sim;
    private PlayerAircraft? _player;

    private AudioStreamWav? _gunStream;
    private AudioStreamWav? _laserStream;
    private AudioStreamWav? _lockTickStream;
    private AudioStreamWav? _lockSolidStream;
    private AudioStreamWav? _missileStream;
    private AudioStreamWav? _hitConfirmStream;
    private AudioStreamWav? _killConfirmStream;
    private AudioStreamWav? _playerHitStream;
    private AudioStreamWav? _explosionStream;

    private readonly AudioStreamPlayer[] _pool = new AudioStreamPlayer[10];
    private int _poolCursor;
    private float _lockBeepCooldown;
    private float _laserHitSoundCooldown;
    private bool _wasFullLocked;

    public override void _Ready()
    {
        _sim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");

        for (int i = 0; i < _pool.Length; i++)
        {
            AudioStreamPlayer p = new() { Name = $"SfxChannel_{i}" };
            AddChild(p);
            _pool[i] = p;
        }

        BuildProceduralWaveforms();
        UserSettings.EnsureLoaded();
        ApplySharedUserSettings();
        UserSettings.Changed += ApplySharedUserSettings;

        if (_sim != null)
        {
            _sim.GunShotFired += OnGunShotFired;
            _sim.LaserStarted += OnLaserStarted;
            _sim.MissileLaunched += OnMissileLaunched;
            _sim.DamageApplied += OnDamageApplied;
            _sim.ActorExploded += OnActorExploded;
        }
    }

    public override void _ExitTree()
    {
        UserSettings.Changed -= ApplySharedUserSettings;
    }

    private void ApplySharedUserSettings()
    {
        SetMasterVolume(UserSettings.MasterVolume);
    }

    public override void _Process(double delta)
    {
        if (_player == null || !_player.CombatState.IsAlive)
        {
            _wasFullLocked = false;
            return;
        }

        float dt = (float)delta;
        _laserHitSoundCooldown = Mathf.Max(0.0f, _laserHitSoundCooldown - dt);
        CombatantState st = _player.CombatState;

        if (st.HasFullLock)
        {
            if (!_wasFullLocked)
            {
                _wasFullLocked = true;
                PlayStream(_lockSolidStream, -4.0f, 1.0f);
                _lockBeepCooldown = 0.42f;
            }
            else
            {
                _lockBeepCooldown -= dt;
                if (_lockBeepCooldown <= 0.0f)
                {
                    PlayStream(_lockSolidStream, -9.0f, 1.02f);
                    _lockBeepCooldown = 0.55f;
                }
            }
        }
        else
        {
            _wasFullLocked = false;
            if (st.CandidateTargetId >= 0 && st.LockProgress01 > 0.08f)
            {
                _lockBeepCooldown -= dt;
                if (_lockBeepCooldown <= 0.0f)
                {
                    float pitch = Mathf.Lerp(0.88f, 1.28f, st.LockProgress01);
                    PlayStream(_lockTickStream, -8.5f, pitch);
                    _lockBeepCooldown = Mathf.Lerp(0.28f, 0.11f, st.LockProgress01);
                }
            }
        }
    }

    public void SetMasterVolume(float linearVolume)
    {
        MasterVolume = Mathf.Clamp(linearVolume, 0.0f, 1.0f);
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }

        float db = MasterVolume <= 0.001f ? -80.0f : Mathf.LinearToDb(MasterVolume);
        AudioServer.SetBusVolumeDb(0, db);
        AudioServer.SetBusMute(0, MasterVolume <= 0.001f);
    }

    private void OnGunShotFired(int shooterId, Vector3 pos, Vector3 _vel)
    {
        if (_player != null && shooterId == _player.ActorId)
        {
            PlayStream(_gunStream, -7.5f, 0.96f + GD.Randf() * 0.08f);
        }
        else if (_player != null && _player.GlobalPosition.DistanceTo(pos) < 420.0f)
        {
            PlayStream(_gunStream, -16.0f, 0.82f);
        }
    }

    private void OnMissileLaunched(MissileInstance m)
    {
        if (_player != null && (m.OwnerId == _player.ActorId || m.TargetActorId == _player.ActorId))
        {
            PlayStream(_missileStream, -3.5f, m.OwnerId == _player.ActorId ? 1.0f : 1.18f);
        }
    }

    private void OnLaserStarted(int actorId)
    {
        if (_player == null) return;
        if (actorId == _player.ActorId)
            PlayStream(_laserStream, -9.0f, 1.0f);
        else if (_sim?.GetActor(actorId) is { } shooter && _player.GlobalPosition.DistanceTo(shooter.CombatPosition) < 420f)
            PlayStream(_laserStream, -17.0f, 1.0f);
    }

    private void OnDamageApplied(DamageEvent ev)
    {
        if (_player == null)
        {
            return;
        }

        if (ev.AttackerId == _player.ActorId)
        {
            if (ev.VictimDestroyed)
            {
                PlayStream(_killConfirmStream, -2.5f, 1.0f);
            }
            else
            {
                if (ev.Weapon == WeaponKind.Laser)
                {
                    if (_laserHitSoundCooldown > 0.0f && !ev.ShieldJustBroke) return;
                    _laserHitSoundCooldown = 0.15f;
                }
                PlayStream(_hitConfirmStream, -5.5f, ev.ShieldAbsorbed > 0.0f ? 1.12f : 0.95f);
            }
        }
        else if (ev.VictimId == _player.ActorId)
        {
            PlayStream(_playerHitStream, -3.0f, ev.ShieldJustBroke ? 0.78f : 1.0f);
        }
    }

    private void OnActorExploded(int _actorId, Vector3 pos)
    {
        if (_player != null && _player.GlobalPosition.DistanceTo(pos) < 1100.0f)
        {
            PlayStream(_explosionStream, -2.0f, 0.92f + GD.Randf() * 0.12f);
        }
    }

    private void PlayStream(AudioStreamWav? stream, float volumeDb, float pitchScale)
    {
        if (stream == null || MasterVolume <= 0.001f || DisplayServer.GetName() == "headless")
        {
            return;
        }

        AudioStreamPlayer player = _pool[_poolCursor];
        _poolCursor = (_poolCursor + 1) % _pool.Length;
        player.Stream = stream;
        player.VolumeDb = volumeDb;
        player.PitchScale = pitchScale;
        player.Play();
    }

    private void BuildProceduralWaveforms()
    {
        // 1. Punchy Plasma Autocannon Shot (75ms)
        _gunStream = GenerateWav(0.075f, (t, dur) =>
        {
            float env = MathF.Pow(1.0f - t / dur, 2.2f);
            float freq = 220.0f * MathF.Exp(-t * 24.0f) + 58.0f;
            float tone = MathF.Sin(MathF.Tau * freq * t);
            float snap = (HashNoise(t * 9500.0f) * 2.0f - 1.0f) * MathF.Exp(-t * 55.0f);
            return (tone * 0.72f + snap * 0.45f) * env;
        });

        _laserStream = GenerateWav(0.085f, (t, dur) =>
        {
            float phase = MathF.Tau * (1420.0f - 5900.0f * t) * t;
            float envelope = MathF.Min(1.0f, t * 500.0f) * MathF.Pow(1.0f - t / dur, 1.8f);
            return (MathF.Sin(phase) * 0.56f + MathF.Sin(phase * 0.5f) * 0.32f) * envelope;
        });

        // 2. Radar Lock Building Chirp (55ms)
        _lockTickStream = GenerateWav(0.055f, (t, dur) =>
        {
            float env = MathF.Sin(MathF.PI * (t / dur));
            return MathF.Sin(MathF.Tau * 980.0f * t) * env * 0.55f;
        });

        // 3. Solid Lock Acquired Dual-Tone Beep (130ms)
        _lockSolidStream = GenerateWav(0.13f, (t, dur) =>
        {
            float env = MathF.Pow(1.0f - t / dur, 0.75f);
            float f = t < 0.055f ? 1280.0f : 1680.0f;
            return (MathF.Sin(MathF.Tau * f * t) * 0.6f + MathF.Sin(MathF.Tau * f * 0.5f * t) * 0.25f) * env;
        });

        // 4. Homing Missile Ignition Whoosh (320ms)
        _missileStream = GenerateWav(0.32f, (t, dur) =>
        {
            float attack = MathF.Min(1.0f, t / 0.03f);
            float decay = MathF.Pow(1.0f - t / dur, 1.3f);
            float noise = HashNoise(t * 14000.0f) * 2.0f - 1.0f;
            float turbine = MathF.Sin(MathF.Tau * (260.0f + t * 520.0f) * t);
            return (noise * 0.58f + turbine * 0.32f) * attack * decay;
        });

        // 5. Crisp Hitmarker Tick (48ms)
        _hitConfirmStream = GenerateWav(0.048f, (t, dur) =>
        {
            float env = MathF.Exp(-t * 68.0f);
            return (MathF.Sin(MathF.Tau * 1920.0f * t) * 0.7f + MathF.Sin(MathF.Tau * 3100.0f * t) * 0.35f) * env;
        });

        // 6. Target Destroyed Double Chime (190ms)
        _killConfirmStream = GenerateWav(0.19f, (t, dur) =>
        {
            float env = MathF.Pow(1.0f - t / dur, 1.4f);
            float f = t < 0.07f ? 1480.0f : 2120.0f;
            return MathF.Sin(MathF.Tau * f * t) * env * 0.75f;
        });

        // 7. Incoming Damage Crunch (140ms)
        _playerHitStream = GenerateWav(0.14f, (t, dur) =>
        {
            float env = MathF.Pow(1.0f - t / dur, 1.8f);
            float thud = MathF.Sin(MathF.Tau * (145.0f * MathF.Exp(-t * 14.0f) + 42.0f) * t);
            float grit = (HashNoise(t * 6200.0f) * 2.0f - 1.0f) * 0.45f;
            return (thud * 0.75f + grit) * env;
        });

        // 8. Aircraft / Warhead Explosion Boom (520ms)
        _explosionStream = GenerateWav(0.52f, (t, dur) =>
        {
            float env = MathF.Pow(1.0f - t / dur, 1.65f);
            float sub = MathF.Sin(MathF.Tau * (92.0f * MathF.Exp(-t * 6.0f) + 28.0f) * t);
            float roar = (HashNoise(t * 4800.0f) * 2.0f - 1.0f) * 0.62f;
            return Math.Clamp((sub * 0.78f + roar) * env, -1.0f, 1.0f);
        });
    }

    private static AudioStreamWav GenerateWav(float durationSec, Func<float, float, float> generator)
    {
        int sampleCount = Math.Max(64, (int)(SampleRate * durationSec));
        byte[] pcmBytes = new byte[sampleCount * 2];

        for (int i = 0; i < sampleCount; i++)
        {
            float t = i / (float)SampleRate;
            float s = Math.Clamp(generator(t, durationSec), -1.0f, 1.0f);
            short pcm = (short)MathF.Round(s * 30000.0f);
            pcmBytes[i * 2] = (byte)(pcm & 0xFF);
            pcmBytes[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = SampleRate,
            Stereo = false,
            Data = pcmBytes
        };
    }

    private static float HashNoise(float x)
    {
        float s = MathF.Sin(x * 12.9898f) * 43758.5453f;
        return s - MathF.Floor(s);
    }
}
