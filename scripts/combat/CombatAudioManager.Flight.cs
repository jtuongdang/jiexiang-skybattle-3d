using System.Collections.Generic;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;

namespace SkyBattle3D.Combat;

public partial class CombatAudioManager
{
    private const float AircraftAudibleRange = 240f;
    private const float MissileAudibleRange = 175f;
    private const float SilentDb = -60f;

    private readonly record struct MovingSource(int Id, Vector3 Position, float DistanceSquared, float VolumeDb, float Pitch);

    private sealed class FlybyVoice(AudioStreamPlayer3D player)
    {
        public AudioStreamPlayer3D Player { get; } = player;
        public int? SourceId { get; set; }
    }

    private readonly FlybyVoice[] _aircraftVoices = new FlybyVoice[5];
    private readonly FlybyVoice[] _missileVoices = new FlybyVoice[4];
    private readonly List<MovingSource> _nearbySources = new(24);
    private AudioStreamPlayer _engine = null!;
    private AudioStreamPlayer _wind = null!;
    private AudioStreamPlayer _afterburner = null!;
    private bool _boosting;
    private float _flybyCooldown;

    private void InitializeFlightAudio()
    {
        _engine = CreateFlightLoop("Engine", "engine_loop");
        _wind = CreateFlightLoop("Wind", "wind_loop");
        _afterburner = CreateFlightLoop("Afterburner", "boost_loop");

        for (int i = 0; i < _aircraftVoices.Length; i++)
        {
            AudioStreamPlayer3D player = CreateWorldVoice($"PassingAircraft_{i}", 35f, AircraftAudibleRange);
            player.Stream = Clip("engine_loop");
            _aircraftVoices[i] = new FlybyVoice(player);
        }
        for (int i = 0; i < _missileVoices.Length; i++)
        {
            AudioStreamPlayer3D player = CreateWorldVoice($"PassingMissile_{i}", 19f, MissileAudibleRange);
            player.Stream = Clip("missile_flight_loop");
            _missileVoices[i] = new FlybyVoice(player);
        }
    }

    private AudioStreamPlayer CreateFlightLoop(string name, string clip)
    {
        AudioStreamPlayer voice = CreateCockpitVoice(name);
        voice.Stream = Clip(clip);
        voice.VolumeDb = SilentDb;
        return voice;
    }

    private void UpdateFlightAudio(PlayerAircraft player, CombatSimulation sim, bool threatened, float dt)
    {
        FlightState flight = player.State;
        bool alive = player.CombatState.IsAlive;
        bool boosting = alive && (flight.IsBoosting || flight.IsHyperDashActive);
        float throttle = Mathf.Clamp(flight.Throttle, 0f, 1f);
        float airspeed = Mathf.Clamp(flight.CurrentSpeed / 270f, 0f, 1.4f);
        float duck = threatened ? 7f : 0f;
        float engineVolume = Mathf.Lerp(-22f, -12f, throttle) + (boosting ? 2f : 0f) - duck;
        if (player.SelectedClassId == AircraftClassId.Titanclaw) engineVolume -= 4f;

        float response = 1f - Mathf.Exp(-dt * 11f);
        UpdateFlightLoop(_engine, alive, engineVolume, 0.76f + 0.39f * throttle + (boosting ? 0.17f : 0f), response);
        UpdateFlightLoop(_wind, alive, -31f + airspeed * 13f - duck, 0.85f + 0.28f * airspeed, response);
        UpdateFlightLoop(_afterburner, boosting, -12f - duck, 0.9f + 0.15f * airspeed, response);

        if (alive && boosting != _boosting)
            PlayCockpit(boosting ? "boost_start" : "boost_stop", (boosting ? -8f : -12f) - duck);
        _boosting = boosting;

        Vector3 listenerVelocity = alive ? player.CombatVelocity : Vector3.Zero;
        _nearbySources.Clear();
        foreach (ICombatActor actor in sim.Actors.Values)
        {
            if (actor.ActorId == player.ActorId || !actor.CombatState.IsAlive) continue;
            Vector3 offset = actor.CombatPosition - _listenerPosition;
            float distanceSquared = offset.LengthSquared();
            float range = actor.CombatState.AbilityKind == AircraftAbilityKind.RadarStealth
                ? CombatSimulation.StealthDetectionRangeMeters : AircraftAudibleRange;
            if (distanceSquared >= range * range) continue;

            var (power, usingBoost) = actor switch
            {
                BotAircraft bot => (bot.Flight.Throttle, bot.Flight.IsBoosting || bot.Flight.IsHyperDashActive),
                RemoteAircraftProxy proxy => (proxy.Throttle, proxy.IsBoosting),
                _ => (0.6f, false)
            };
            float pitch = (0.82f + 0.37f * Mathf.Clamp(power, 0f, 1f) + (usingBoost ? 0.12f : 0f))
                * DopplerPitch(offset, actor.CombatVelocity - listenerVelocity);
            _nearbySources.Add(new MovingSource(actor.ActorId, actor.CombatPosition, distanceSquared,
                (usingBoost ? -7f : -12f) - duck, pitch));
        }
        UpdateFlybys(_aircraftVoices, response);

        _nearbySources.Clear();
        foreach (MissileInstance missile in sim.ActiveMissiles)
        {
            if (!missile.Active || (missile.Age < 0.12f && missile.OwnerId == player.ActorId)) continue;
            Vector3 offset = missile.Position - _listenerPosition;
            float distanceSquared = offset.LengthSquared();
            if (distanceSquared >= MissileAudibleRange * MissileAudibleRange) continue;

            float pitch = DopplerPitch(offset, missile.Direction * missile.Speed - listenerVelocity);
            _nearbySources.Add(new MovingSource(missile.Id, missile.Position, distanceSquared, -9f, pitch));
        }
        UpdateFlybys(_missileVoices, response);

        _flybyCooldown -= dt;
        if (alive && _flybyCooldown <= 0f) UpdateNearMiss(player, sim.ActiveBullets);
    }

    private static float DopplerPitch(Vector3 offset, Vector3 relativeVelocity)
    {
        float radialSpeed = relativeVelocity.Dot(offset.Normalized());
        return 1f / (1f + Mathf.Clamp(radialSpeed / 850f, -0.28f, 0.36f));
    }

    private static void UpdateFlightLoop(AudioStreamPlayer voice, bool active, float volume, float pitch, float response)
    {
        if (active && !voice.Playing) voice.Play();
        voice.PitchScale = Mathf.Lerp(voice.PitchScale, pitch, response);
        voice.VolumeDb = Mathf.Lerp(voice.VolumeDb, active ? volume : SilentDb, response);
        if (!active && voice.Playing && voice.VolumeDb < SilentDb + 1f) voice.Stop();
    }

    private void UpdateFlybys(FlybyVoice[] voices, float response)
    {
        _nearbySources.Sort(static (a, b) => a.DistanceSquared.CompareTo(b.DistanceSquared));
        int count = Mathf.Min(voices.Length, _nearbySources.Count);

        foreach (FlybyVoice voice in voices)
        {
            if (!voice.SourceId.HasValue) continue;
            bool inRange = false;
            for (int i = 0; i < count; i++) inRange |= _nearbySources[i].Id == voice.SourceId;
            if (inRange) continue;
            voice.Player.Stop();
            voice.SourceId = null;
        }
        for (int i = 0; i < count; i++)
        {
            MovingSource source = _nearbySources[i];
            FlybyVoice? current = null;
            FlybyVoice? free = null;
            foreach (FlybyVoice voice in voices)
            {
                if (voice.SourceId == source.Id) current = voice;
                else if (!voice.SourceId.HasValue) free ??= voice;
            }

            FlybyVoice slot = (current ?? free)!;
            AudioStreamPlayer3D player = slot.Player;
            player.GlobalPosition = source.Position;
            if (current == null)
            {
                slot.SourceId = source.Id;
                player.PitchScale = source.Pitch;
                player.VolumeDb = SilentDb;
                player.Play(_audioRandom.Randf() * (float)player.Stream.GetLength());
            }
            player.PitchScale = Mathf.Lerp(player.PitchScale, source.Pitch, response);
            player.VolumeDb = Mathf.Lerp(player.VolumeDb, source.VolumeDb, response);
        }
    }

    private void UpdateNearMiss(PlayerAircraft player, IReadOnlyList<BulletInstance> bullets)
    {
        foreach (BulletInstance bullet in bullets)
        {
            if (!bullet.Active || bullet.OwnerId == player.ActorId) continue;
            Vector3 segment = bullet.Position - bullet.PreviousPosition;
            float lengthSquared = segment.LengthSquared();
            if (lengthSquared < 0.01f) continue;

            float closest = (player.GlobalPosition - bullet.PreviousPosition).Dot(segment) / lengthSquared;
            if (closest < 0f || closest > 1f) continue;
            Vector3 point = bullet.PreviousPosition + segment * closest;
            float distance = player.GlobalPosition.DistanceSquaredTo(point);
            if (distance <= 9f || distance >= 324f) continue;

            PlayWorld("flyby_round", point, -9f, 28f, 115f, _audioRandom.RandfRange(0.94f, 1.07f));
            _flybyCooldown = 0.13f;
            break;
        }
    }

    private void ClearFlightAudio()
    {
        foreach (var player in new[] { _engine, _wind, _afterburner })
        {
            player.Stop();
            player.VolumeDb = SilentDb;
        }
        foreach (FlybyVoice[] voices in new[] { _aircraftVoices, _missileVoices })
        {
            foreach (FlybyVoice voice in voices)
            {
                voice.Player.Stop();
                voice.SourceId = null;
            }
        }
        _boosting = false;
        _flybyCooldown = 0f;
    }
}
