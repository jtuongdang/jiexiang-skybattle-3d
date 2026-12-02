using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

public enum ServerSessionMode : byte
{
    Domination = 0,
    EndlessAirspace = 1,
    Elimination = 2,
    CarrierBattle = 3,
    OpenSurvival = 4
}

public enum NetMsgType : byte
{
    C2S_Hello = 1,
    C2S_Input = 2,
    C2S_RequestReplay = 3,
    C2S_LeaveRoom = 4,
    C2S_AircraftAppearance = 5,
    C2S_ExclusiveAppearance = 6,
    C2S_RequestCarrierControl = 7,

    S2C_Welcome = 10,
    S2C_JoinRejected = 11,
    S2C_RosterUpdate = 12,
    S2C_WorldSnapshot = 13,
    S2C_CombatEvent = 14,
    S2C_SessionMode = 15,
    S2C_EndlessState = 16,
    S2C_EndlessEvent = 17,
    S2C_RoomState = 18,
    S2C_RoomFeed = 19,
    S2C_RoomClosed = 20,
    S2C_AircraftAppearance = 21,
    S2C_ExclusiveAppearance = 22,
    S2C_MatchConfigSync = 23,
    S2C_ResumeMatch = 24,
    S2C_SurvivalWorld = 25,
    S2C_SurvivalScouts = 26,
    S2C_SurvivalHotspot = 27,
    S2C_SurvivalBots = 28
}

public enum CombatNetEventKind : byte
{
    GunShot = 1,
    Damage = 2,
    ActorExploded = 3,
    MissileDetonated = 4,
    MatchReset = 5,
    MatchEnded = 6,
    MissileLaunched = 7
}

[Flags]
public enum InputButtons : byte
{
    None = 0,
    Boost = 1 << 0,
    FireGun = 1 << 1,
    FireMissile = 1 << 2,
    ShieldAbility = 1 << 3,
    ManualReset = 1 << 4,
    DragonCrown = 1 << 5,
    OmegaSingularity = 1 << 6,
    Hover = 1 << 7
}

public readonly record struct ClientInputPacket(
    uint Seq,
    uint ClientTick,
    float ThrottleAxis,
    float Pitch,
    float Yaw,
    float Roll,
    InputButtons Buttons);

public readonly record struct SlotRosterEntry(
    byte SlotIndex,
    byte TeamId,
    int ActorId,
    bool Occupied,
    bool IsBot,
    string Callsign,
    SurvivalEscortModel EscortModel = SurvivalEscortModel.DeckFighter);

public readonly record struct ZoneNetState(
    string Id,
    byte OwnerTeam,
    byte CapturingTeam,
    float Progress01,
    bool IsContested,
    byte BlueCount,
    byte RedCount);

public sealed class ActorNetState
{
    public byte SurvivalLevel;
    public AircraftClassId SurvivalSkin;
    public int ActorId;
    public byte SlotIndex;
    public byte TeamId;
    public bool IsBot;
    public bool IsAlive;
    public string Callsign = string.Empty;
    public uint LastProcessedInputSeq;

    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 Velocity;

    public float Throttle;
    public float CurrentSpeed;
    public float BoostEnergy;
    public bool IsBoosting;

    public float Health;
    public float Shield;
    public bool IsShieldOvercharged;
    public float RespawnTimer;

    public byte MissileCharges;
    public float MissileRechargeTimer;
    public float ShieldCooldownTimer;
    public int LockTargetId = -1;
    public float LockProgress01;
    public byte IncomingMissileCount;
    public ushort Kills;
    public ushort Deaths;
    public TitanclawReactorSnapshot? Titanclaw;
    public RunwayDeparture? Departure;
    public bool CarrierBoarding;
}

public readonly record struct MissileNetState(
    int Id,
    Vector3 Position,
    Vector3 Direction,
    int VisualAircraftClass = -1,
    float VisualAge = float.PositiveInfinity,
    Vector3 VisualLaunchUp = default,
    int TargetActorId = -1);

public sealed class WorldSnapshotPacket
{
    public uint ServerTick;
    public float RemainingSeconds;
    public int BlueScore;
    public int RedScore;
    public MatchOutcome Outcome;
    public ZoneNetState[] Zones = Array.Empty<ZoneNetState>();
    public List<ActorNetState> Actors = new(8);
    public List<MissileNetState> Missiles = new(16);
    public List<LaserBeamSample> Lasers = new();
    public int RocketCatalogVersion;
}

/// <summary>
/// Compact binary serializer for ENet packets between Dedicated Server and Clients.
/// </summary>
public static class NetProtocol
{
    public const int IntentionalLeave = 0x53424C56;
    public const string CurrentVersion = "SB3D-M05-V1";
    public const string EliminationVersion = "SB3D-ELIMINATION-V1";
    public const string CarrierVersion = "SB3D-CARRIER-V1";
    public const string OrbitalVersion = "SB3D-ORBITAL-V1";
    public const int CarrierPort = 7782;
    public const int DefaultPort = 7777;
    public const int DefaultEndlessPort = 7780;
    public const int DefaultEliminationPort = 7781;
    public const string DefaultHost = "127.0.0.1";
    public const int MaxRoomSlots = 8;
    public const int DefaultEndlessMaxPlayers = 24;

    // Optional appearance extension. Slot ownership and flight/combat stats remain server-authoritative.
    public static byte[] WriteAircraftAppearance(bool request, int slot, bool apex)
    {
        using MemoryStream ms = new();
        using BinaryWriter writer = new(ms);
        writer.Write((byte)(request ? NetMsgType.C2S_AircraftAppearance : NetMsgType.S2C_AircraftAppearance));
        writer.Write(slot);
        writer.Write(apex);
        return ms.ToArray();
    }

    public static byte[] WriteExclusiveAppearance(bool request, int slot, byte classId)
    {
        using MemoryStream ms = new();
        using BinaryWriter writer = new(ms);
        writer.Write((byte)(request ? NetMsgType.C2S_ExclusiveAppearance : NetMsgType.S2C_ExclusiveAppearance));
        writer.Write(slot);
        writer.Write(classId);
        return ms.ToArray();
    }

    public static byte[] WriteHello(
        string version,
        string sessionToken,
        string callsign,
        string roomCode = "",
        string playerAccountToken = "",
        string requestedAircraftCode = "",
        bool supportsTitanclaw = false,
        bool supportsLaser = false,
        BattleMapId? map = null,
        string? resumeMatchId = null)
    {
        using MemoryStream ms = new(160);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.C2S_Hello);
        bw.Write(version ?? string.Empty);
        bw.Write(sessionToken ?? string.Empty);
        bw.Write(callsign ?? "Pilot");
        if (version == EliminationVersion) bw.Write(roomCode);
        if (map.HasValue || supportsTitanclaw || supportsLaser || !string.IsNullOrEmpty(playerAccountToken) || !string.IsNullOrEmpty(requestedAircraftCode))
        {
            bw.Write(playerAccountToken ?? string.Empty);
            bw.Write(requestedAircraftCode ?? "falcon_x");
            if (map.HasValue || supportsTitanclaw || supportsLaser) bw.Write(supportsTitanclaw);
            if (map.HasValue || supportsLaser) bw.Write(supportsLaser);
            if (map.HasValue)
            {
                bw.Write((byte)map.Value);
                if (resumeMatchId != null) bw.Write(resumeMatchId);
            }
        }
        return ms.ToArray();
    }

    public static (string Version, string SessionToken, string Callsign) ReadHello(BinaryReader br)
    {
        return (br.ReadString(), br.ReadString(), br.ReadString());
    }

    public static (string PlayerAccountToken, string RequestedAircraftCode) ReadHelloTrailingM11(BinaryReader br)
    {
        if (br.BaseStream.Position >= br.BaseStream.Length)
        {
            return (string.Empty, "falcon_x");
        }
        string accountToken = br.ReadString();
        string requestedCode = br.BaseStream.Position < br.BaseStream.Length ? br.ReadString() : "falcon_x";
        return (accountToken, string.IsNullOrWhiteSpace(requestedCode) ? "falcon_x" : requestedCode.Trim().ToLowerInvariant());
    }

    public static byte[] WriteMatchConfigSync(
        AircraftConfigSnapshot snapshot,
        IReadOnlyList<(byte SlotIndex, byte ClassId)> slotClasses)
    {
        using MemoryStream ms = new(1024);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_MatchConfigSync);
        bw.Write(snapshot.VersionNumber);
        bw.Write((byte)snapshot.Specs.Count);
        foreach (AircraftClassSpec s in snapshot.Specs)
        {
            bw.Write((byte)s.ClassId);
            bw.Write(s.CodeId);
            bw.Write((byte)s.AbilityKind);
            bw.Write(s.AbilityDurationSeconds);
            bw.Write(s.AbilityCooldownSeconds);
            bw.Write(s.MaxHealth);
            bw.Write(s.MaxShield);
            bw.Write(s.GunDamage);
            bw.Write(s.GunFireInterval);
            bw.Write((byte)Mathf.Clamp(s.MaxMissileCharges, 0, 16));
            bw.Write(s.MissileLockAcquireSeconds);
            bw.Write(s.MinSpeed);
            bw.Write(s.MaxThrottleSpeed);
            bw.Write(s.BoostMaxSpeed);
            bw.Write(s.Acceleration);
            bw.Write(s.Deceleration);
            bw.Write(s.BoostAcceleration);
            bw.Write(s.PitchSpeedDeg);
            bw.Write(s.YawSpeedDeg);
            bw.Write(s.RollSpeedDeg);
            bw.Write(s.AngularResponsiveness);
            bw.Write(s.RollResponsiveness);
            bw.Write(s.MouseTurnBankAngleDeg);
        }

        bw.Write((byte)slotClasses.Count);
        foreach (var pair in slotClasses)
        {
            bw.Write(pair.SlotIndex);
            bw.Write(pair.ClassId);
        }
        int laserCount = 0;
        foreach (var spec in snapshot.Specs)
            if (spec.TrainingLaser.HasValue) laserCount++;
        bw.Write((byte)laserCount);
        foreach (var spec in snapshot.Specs)
        {
            if (spec.TrainingLaser is not { } laser) continue;
            bw.Write((byte)spec.ClassId);
            bw.Write(laser.ChargeSeconds);
            bw.Write(laser.MaxDurationSeconds);
            bw.Write(laser.DamagePerSecond);
            bw.Write(laser.MaxRangeMeters);
        }
        byte heavyCount = 0;
        foreach (var spec in snapshot.Specs)
            if (spec.TrainingLaser?.Heavy != null) heavyCount++;
        bw.Write(heavyCount);
        foreach (var spec in snapshot.Specs)
        {
            if (spec.TrainingLaser?.Heavy is not { } heavy) continue;
            bw.Write((byte)spec.ClassId);
            bw.Write(JsonSerializer.Serialize(heavy, HeavyTuningJsonContext.Default.HeavyAircraftTuning));
        }
        return ms.ToArray();
    }

    internal static byte[] WriteDefaultMatchSlots(IReadOnlyList<(byte SlotIndex, byte ClassId)> slotClasses)
    {
        // The existing decoder fills omitted stats and laser values from the built-in catalog.
        using MemoryStream stream = new(9 + slotClasses.Count * 2);
        using BinaryWriter writer = new(stream);
        writer.Write((byte)NetMsgType.S2C_MatchConfigSync);
        writer.Write(AircraftCatalog.DefaultSnapshot.VersionNumber);
        writer.Write((byte)0); // Aircraft spec overrides.
        writer.Write((byte)slotClasses.Count);
        foreach (var (slot, aircraft) in slotClasses)
        {
            writer.Write(slot);
            writer.Write(aircraft);
        }
        writer.Write((byte)0); // Standard laser overrides. Presence enables online laser support.
        writer.Write((byte)0); // Heavy laser overrides.
        return stream.ToArray();
    }

    public static (AircraftConfigSnapshot Snapshot, (byte SlotIndex, AircraftClassId ClassId)[] SlotClasses, bool SupportsLaser)
        ReadMatchConfigSync(BinaryReader br)
    {
        int versionNumber = br.ReadInt32();
        int specCount = br.ReadByte();
        AircraftClassSpec[] specs = new AircraftClassSpec[AircraftCatalog.All.Count];
        for (int i = 0; i < specs.Length; i++) specs[i] = AircraftCatalog.All[i];

        for (int i = 0; i < specCount; i++)
        {
            AircraftClassId cid = (AircraftClassId)br.ReadByte();
            string codeId = br.ReadString();
            AircraftAbilityKind abKind = (AircraftAbilityKind)br.ReadByte();
            float abDur = br.ReadSingle();
            float abCd = br.ReadSingle();
            float hp = br.ReadSingle();
            float sh = br.ReadSingle();
            float gunDmg = br.ReadSingle();
            float gunInt = br.ReadSingle();
            int misMax = br.ReadByte();
            float misLock = br.ReadSingle();
            float minSpd = br.ReadSingle();
            float maxSpd = br.ReadSingle();
            float bstSpd = br.ReadSingle();
            float acc = br.ReadSingle();
            float dec = br.ReadSingle();
            float bstAcc = br.ReadSingle();
            float pitch = br.ReadSingle();
            float yaw = br.ReadSingle();
            float roll = br.ReadSingle();
            float angResp = br.ReadSingle();
            float rollResp = br.ReadSingle();
            float bankDeg = br.ReadSingle();

            int idx = (int)cid;
            if (idx >= 0 && idx < specs.Length)
            {
                AircraftClassSpec baseSpec = AircraftCatalog.Get(cid);
                specs[idx] = baseSpec with
                {
                    CodeId = string.IsNullOrEmpty(codeId) ? baseSpec.CodeId : codeId,
                    AbilityKind = abKind,
                    AbilityDurationSeconds = abDur,
                    AbilityCooldownSeconds = abCd,
                    MaxHealth = hp,
                    MaxShield = sh,
                    GunDamage = gunDmg,
                    GunFireInterval = gunInt,
                    MaxMissileCharges = misMax,
                    MissileLockAcquireSeconds = misLock,
                    MinSpeed = minSpd,
                    MaxThrottleSpeed = maxSpd,
                    BoostMaxSpeed = bstSpd,
                    Acceleration = acc,
                    Deceleration = dec,
                    BoostAcceleration = bstAcc,
                    PitchSpeedDeg = pitch,
                    YawSpeedDeg = yaw,
                    RollSpeedDeg = roll,
                    AngularResponsiveness = angResp,
                    RollResponsiveness = rollResp,
                    MouseTurnBankAngleDeg = bankDeg
                };
            }
        }

        int pairCount = br.ReadByte();
        var pairs = new (byte SlotIndex, AircraftClassId ClassId)[pairCount];
        for (int i = 0; i < pairCount; i++)
        {
            pairs[i] = (br.ReadByte(), (AircraftClassId)br.ReadByte());
        }

        bool supportsLaser = br.BaseStream.Position < br.BaseStream.Length;
        if (supportsLaser)
        {
            int count = br.ReadByte();
            for (int i = 0; i < count; i++)
            {
                int idx = br.ReadByte();
                float charge = br.ReadSingle();
                float duration = br.ReadSingle();
                float damage = br.ReadSingle();
                float range = br.ReadSingle();
                if (idx < specs.Length && specs[idx].TrainingLaser is { } mount)
                    specs[idx] = specs[idx] with
                    {
                        TrainingLaser = mount with
                        {
                            ChargeSeconds = charge, MaxDurationSeconds = duration, DamagePerSecond = damage, MaxRangeMeters = range
                        }
                    };
            }
        }
        if (br.BaseStream.Position < br.BaseStream.Length)
        {
            int count = br.ReadByte();
            for (int i = 0; i < count; i++)
            {
                int idx = br.ReadByte();
                string json = br.ReadString();
                if (json.Length > 2048) throw new InvalidDataException("Heavy aircraft config exceeds its limit.");
                var heavy = JsonSerializer.Deserialize(json, HeavyTuningJsonContext.Default.HeavyAircraftTuning);
                if (idx < specs.Length && HeavyAircraftTuning.DefaultFor(idx) != null && heavy?.IsValid() == true &&
                    specs[idx].TrainingLaser is { } mount)
                    specs[idx] = specs[idx] with { TrainingLaser = mount with { Heavy = heavy } };
            }
        }
        return (new AircraftConfigSnapshot(versionNumber, specs), pairs, supportsLaser);
    }

    public static byte[] WriteRoomState(in RoomState state)
    {
        using MemoryStream ms = new();
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_RoomState);
        bw.Write((byte)state.Phase);
        bw.Write((byte)state.Capacity);
        bw.Write(state.SecondsLeft);
        bw.Write(state.WinnerActorId);
        bw.Write((byte)state.Standings.Length);
        foreach (RoomStanding pilot in state.Standings)
        {
            bw.Write(pilot.ActorId);
            bw.Write(pilot.Callsign);
            bw.Write(pilot.Alive);
            bw.Write((byte)pilot.Kills);
            bw.Write((byte)pilot.Place);
        }
        return ms.ToArray();
    }

    public static RoomState ReadRoomState(BinaryReader br)
    {
        RoomPhase phase = (RoomPhase)br.ReadByte();
        int capacity = br.ReadByte();
        float seconds = br.ReadSingle();
        int winner = br.ReadInt32();
        RoomStanding[] pilots = new RoomStanding[br.ReadByte()];
        for (int i = 0; i < pilots.Length; i++)
        {
            pilots[i] = new RoomStanding(br.ReadInt32(), br.ReadString(), br.ReadBoolean(), br.ReadByte(), br.ReadByte());
        }
        return new RoomState(phase, capacity, seconds, winner, pilots);
    }

    public static byte[] WriteRoomFeed(string message)
    {
        using MemoryStream ms = new();
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_RoomFeed);
        bw.Write(message);
        return ms.ToArray();
    }

    public static byte[] WriteInput(in ClientInputPacket pkt)
    {
        using MemoryStream ms = new(32);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.C2S_Input);
        bw.Write(pkt.Seq);
        bw.Write(pkt.ClientTick);
        bw.Write(pkt.ThrottleAxis);
        bw.Write(pkt.Pitch);
        bw.Write(pkt.Yaw);
        bw.Write(pkt.Roll);
        bw.Write((byte)pkt.Buttons);
        return ms.ToArray();
    }

    public static ClientInputPacket ReadInput(BinaryReader br)
    {
        return new ClientInputPacket(
            br.ReadUInt32(),
            br.ReadUInt32(),
            br.ReadSingle(),
            br.ReadSingle(),
            br.ReadSingle(),
            br.ReadSingle(),
            (InputButtons)br.ReadByte());
    }

    public static byte[] WriteSimple(NetMsgType type)
    {
        return new[] { (byte)type };
    }

    public static byte[] WriteJoinRejected(string reason)
    {
        using MemoryStream ms = new(96);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_JoinRejected);
        bw.Write(reason ?? "Từ chối kết nối");
        return ms.ToArray();
    }

    public static string ReadJoinRejected(BinaryReader br) => br.ReadString();

    public static byte[] WriteWelcome(
        int slotIndex,
        int actorId,
        int teamId,
        SlotRosterEntry[] roster,
        WorldSnapshotPacket initialSnapshot, bool survival = false)
    {
        using MemoryStream ms = new(1024);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_Welcome);
        bw.Write((byte)slotIndex);
        bw.Write(actorId);
        bw.Write((byte)teamId);
        WriteRosterBody(bw, roster, survival);
        WriteSnapshotBody(bw, initialSnapshot, survival);
        return ms.ToArray();
    }

    public static byte[] WriteResumeMatch(string matchId)
    {
        using MemoryStream ms = new(48);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_ResumeMatch);
        bw.Write(matchId);
        return ms.ToArray();
    }

    public static (int SlotIndex, int ActorId, int TeamId, SlotRosterEntry[] Roster, WorldSnapshotPacket Snapshot)
        ReadWelcome(BinaryReader br, bool survival = false)
    {
        int slot = br.ReadByte();
        int actorId = br.ReadInt32();
        int teamId = br.ReadByte();
        SlotRosterEntry[] roster = ReadRosterBody(br, survival);
        WorldSnapshotPacket snap = ReadSnapshotBody(br, survival);
        return (slot, actorId, teamId, roster, snap);
    }

    public static byte[] WriteRoster(SlotRosterEntry[] roster, bool survival = false)
    {
        using MemoryStream ms = new(256);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_RosterUpdate);
        WriteRosterBody(bw, roster, survival);
        return ms.ToArray();
    }

    public static SlotRosterEntry[] ReadRoster(BinaryReader br, bool survival = false) => ReadRosterBody(br, survival);

    public static byte[] WriteSnapshot(WorldSnapshotPacket snap, bool survival = false)
    {
        using MemoryStream ms = new(1024);
        return WriteSnapshot(ms, snap, survival);
    }

    internal static byte[] WriteSnapshot(MemoryStream stream, WorldSnapshotPacket snap, bool survival)
    {
        stream.SetLength(0);
        using BinaryWriter bw = new(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        bw.Write((byte)NetMsgType.S2C_WorldSnapshot);
        WriteSnapshotBody(bw, snap, survival);
        return stream.ToArray();
    }

    public static WorldSnapshotPacket ReadSnapshot(BinaryReader br, bool survival = false) => ReadSnapshotBody(br, survival);

    public static byte[] WriteGunShotEvent(int shooterId, Vector3 pos, Vector3 vel)
    {
        using MemoryStream ms = new(40);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.GunShot);
        bw.Write(shooterId);
        WriteVec3(bw, pos);
        WriteVec3(bw, vel);
        return ms.ToArray();
    }

    public static byte[] WriteDamageEvent(in DamageEvent ev)
    {
        using MemoryStream ms = new(48);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.Damage);
        bw.Write(ev.AttackerId);
        bw.Write(ev.VictimId);
        bw.Write((byte)ev.Weapon);
        bw.Write(ev.ShieldAbsorbed);
        bw.Write(ev.HullDamage);
        bw.Write(ev.ShieldJustBroke);
        bw.Write(ev.VictimDestroyed);
        WriteVec3(bw, ev.HitPoint);
        return ms.ToArray();
    }

    public static byte[] WriteExplosionEvent(int actorId, Vector3 pos)
    {
        using MemoryStream ms = new(24);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.ActorExploded);
        bw.Write(actorId);
        WriteVec3(bw, pos);
        return ms.ToArray();
    }

    public static byte[] WriteMissileDetonatedEvent(Vector3 pos, bool hitActor)
    {
        using MemoryStream ms = new(24);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.MissileDetonated);
        WriteVec3(bw, pos);
        bw.Write(hitActor);
        return ms.ToArray();
    }

    public static byte[] WriteMissileLaunchedEvent(int ownerId, Vector3 position)
    {
        using MemoryStream ms = new(18);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.MissileLaunched);
        bw.Write(ownerId);
        WriteVec3(bw, position);
        return ms.ToArray();
    }

    public static byte[] WriteMatchResetEvent(uint serverTick, string? matchId = null)
    {
        using MemoryStream ms = new(12);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.MatchReset);
        bw.Write(serverTick);
        if (matchId != null) bw.Write(matchId);
        return ms.ToArray();
    }

    public static byte[] WriteMatchEndedEvent(MatchOutcome outcome, int blueScore, int redScore)
    {
        using MemoryStream ms = new(16);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_CombatEvent);
        bw.Write((byte)CombatNetEventKind.MatchEnded);
        bw.Write((byte)outcome);
        bw.Write(blueScore);
        bw.Write(redScore);
        return ms.ToArray();
    }

    public static byte[] WriteSessionMode(ServerSessionMode mode)
    {
        return new[] { (byte)NetMsgType.S2C_SessionMode, (byte)mode };
    }

    public static ServerSessionMode ReadSessionMode(BinaryReader br) => (ServerSessionMode)br.ReadByte();

    public static byte[] WriteEndlessState(in EndlessNetSnapshot s)
    {
        using MemoryStream ms = new(96);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_EndlessState);
        bw.Write(s.SessionElapsedSeconds);
        bw.Write(s.SupplyEventId);
        bw.Write((byte)s.SupplyStatus);
        WriteVec3(bw, s.SupplyPosition);
        bw.Write(s.SupplyClaimRadius);
        bw.Write(s.SupplyRemainingSeconds);
        bw.Write(s.WinnerActorId);
        bw.Write(s.WinnerCallsign ?? string.Empty);
        bw.Write(s.TotalClaims);
        bw.Write(s.HumanCount);
        bw.Write(s.BotCount);
        return ms.ToArray();
    }

    public static EndlessNetSnapshot ReadEndlessState(BinaryReader br)
    {
        return new EndlessNetSnapshot(
            br.ReadSingle(),
            br.ReadUInt32(),
            (SupplyDropStatus)br.ReadByte(),
            ReadVec3(br),
            br.ReadSingle(),
            br.ReadSingle(),
            br.ReadInt32(),
            br.ReadString(),
            br.ReadInt32(),
            br.ReadByte(),
            br.ReadByte());
    }

    public static byte[] WriteEndlessEvent(
        EndlessNetEventKind kind,
        uint eventId,
        int actorId,
        string callsign,
        Vector3 position)
    {
        using MemoryStream ms = new(64);
        using BinaryWriter bw = new(ms);
        bw.Write((byte)NetMsgType.S2C_EndlessEvent);
        bw.Write((byte)kind);
        bw.Write(eventId);
        bw.Write(actorId);
        bw.Write(callsign ?? string.Empty);
        WriteVec3(bw, position);
        return ms.ToArray();
    }

    public static (EndlessNetEventKind Kind, uint EventId, int ActorId, string Callsign, Vector3 Position) ReadEndlessEvent(BinaryReader br)
    {
        return (
            (EndlessNetEventKind)br.ReadByte(),
            br.ReadUInt32(),
            br.ReadInt32(),
            br.ReadString(),
            ReadVec3(br));
    }

    private static void WriteRosterBody(BinaryWriter bw, SlotRosterEntry[] roster, bool survival)
    {
        bw.Write((byte)roster.Length);
        foreach (SlotRosterEntry e in roster)
        {
            bw.Write(e.SlotIndex);
            bw.Write(e.TeamId);
            bw.Write(e.ActorId);
            bw.Write(e.Occupied);
            bw.Write(e.IsBot);
            bw.Write(e.Callsign ?? string.Empty);
            if (survival) bw.Write((byte)e.EscortModel);
        }
    }

    private static SlotRosterEntry[] ReadRosterBody(BinaryReader br, bool survival)
    {
        int count = br.ReadByte();
        SlotRosterEntry[] arr = new SlotRosterEntry[count];
        for (int i = 0; i < count; i++)
        {
            arr[i] = new SlotRosterEntry(
                br.ReadByte(),
                br.ReadByte(),
                br.ReadInt32(),
                br.ReadBoolean(),
                br.ReadBoolean(),
                br.ReadString(),
                survival ? SurvivalProtocol.ReadEscortModel(br) : SurvivalEscortModel.DeckFighter);
        }
        return arr;
    }

    private static void WriteSnapshotBody(BinaryWriter bw, WorldSnapshotPacket s, bool survival)
    {
        bw.Write(s.ServerTick);
        bw.Write(s.RemainingSeconds);
        bw.Write(s.BlueScore);
        bw.Write(s.RedScore);
        bw.Write((byte)s.Outcome);

        bw.Write((byte)s.Zones.Length);
        foreach (ZoneNetState z in s.Zones)
        {
            bw.Write(z.Id);
            bw.Write(z.OwnerTeam);
            bw.Write(z.CapturingTeam);
            bw.Write(z.Progress01);
            bw.Write(z.IsContested);
            bw.Write(z.BlueCount);
            bw.Write(z.RedCount);
        }

        bw.Write((byte)s.Actors.Count);
        foreach (ActorNetState a in s.Actors)
        {
            bw.Write(a.ActorId);
            bw.Write(a.SlotIndex);
            bw.Write(a.TeamId);
            bw.Write(a.IsBot);
            bw.Write(a.IsAlive);
            bw.Write(a.Callsign ?? string.Empty);
            bw.Write(a.LastProcessedInputSeq);
            WriteVec3(bw, a.Position);
            WriteQuat(bw, a.Rotation);
            WriteVec3(bw, a.Velocity);
            bw.Write(a.Throttle);
            bw.Write(a.CurrentSpeed);
            bw.Write(a.BoostEnergy);
            bw.Write(a.IsBoosting);
            bw.Write(a.Health);
            bw.Write(a.Shield);
            bw.Write(a.IsShieldOvercharged);
            bw.Write(a.RespawnTimer);
            bw.Write(a.MissileCharges);
            bw.Write(a.MissileRechargeTimer);
            bw.Write(a.ShieldCooldownTimer);
            bw.Write(a.LockTargetId);
            bw.Write(a.LockProgress01);
            bw.Write(a.IncomingMissileCount);
            bw.Write(a.Kills);
            bw.Write(a.Deaths);
            if (survival)
            {
                bw.Write(a.SurvivalLevel);
                bw.Write((byte)a.SurvivalSkin);
            }
        }

        bw.Write((byte)s.Missiles.Count);
        foreach (MissileNetState m in s.Missiles)
        {
            bw.Write(m.Id);
            WriteVec3(bw, m.Position);
            WriteVec3(bw, m.Direction);
        }
        // Legacy snapshots end after missiles. The opt-in flagship room accepts clients that advertise the extension.
        int flagships = 0;
        int departures = 0;
        foreach (ActorNetState actor in s.Actors)
        {
            if (actor.Titanclaw.HasValue) flagships++;
            if (actor.Departure.HasValue) departures++;
        }
        bool rocketVisuals = s.RocketCatalogVersion > 0 || s.Missiles.Count > 0 || s.Actors.Exists(actor => actor.CarrierBoarding);
        if (flagships == 0 && departures == 0 && s.Lasers.Count == 0 && !rocketVisuals) return;
        bw.Write((byte)flagships);
        for (int index = 0; index < s.Actors.Count; index++)
        {
            if (s.Actors[index].Titanclaw is not { } t) continue;
            bw.Write((byte)index);
            bw.Write(t.Dominion);
            bw.Write(t.DominionCooldown);
            bw.Write(t.Crown);
            bw.Write(t.CrownCooldown);
            bw.Write(t.Singularity);
            bw.Write(t.SingularityCooldown);
        }

        if (departures == 0 && s.Lasers.Count == 0 && !rocketVisuals) return;
        bw.Write((byte)departures);
        for (int index = 0; index < s.Actors.Count; index++)
        {
            if (s.Actors[index].Departure is not { } departure) continue;
            bw.Write((byte)index);
            bw.Write(departure.Airfield);
            bw.Write(departure.Lane);
            bw.Write(departure.ElapsedSeconds);
        }
        if (s.Lasers.Count == 0 && !rocketVisuals) return;
        bw.Write((byte)s.Lasers.Count);
        foreach (LaserBeamSample beam in s.Lasers)
        {
            bw.Write(beam.ActorId);
            bw.Write((byte)beam.Phase);
            bw.Write(beam.Elapsed);
            WriteVec3(bw, beam.Origin);
            WriteVec3(bw, beam.Endpoint);
            WriteVec3(bw, beam.Normal);
        }
        if (rocketVisuals)
        {
            bw.Write(s.RocketCatalogVersion);
            foreach (MissileNetState missile in s.Missiles)
            {
                bool atLaunch = missile.VisualAge < 0.12f && missile.VisualLaunchUp.LengthSquared() > 0.5f;
                bw.Write((byte)((missile.VisualAircraftClass + 1) | (atLaunch ? 0x80 : 0)));
                if (atLaunch)
                {
                    bw.Write((byte)Mathf.RoundToInt(missile.VisualAge * 1000));
                    WriteVec3(bw, missile.VisualLaunchUp);
                }
            }
        }
        // Optional carrier boarding bits follow the complete rocket extension.
        if (s.Actors.Exists(actor => actor.CarrierBoarding))
        {
            bw.Write((byte)0xC4);
            bw.Write((byte)s.Actors.Count);
            foreach (var actor in s.Actors) bw.Write(actor.CarrierBoarding);
        }
    }

    private static WorldSnapshotPacket ReadSnapshotBody(BinaryReader br, bool survival)
    {
        WorldSnapshotPacket s = new()
        {
            ServerTick = br.ReadUInt32(),
            RemainingSeconds = br.ReadSingle(),
            BlueScore = br.ReadInt32(),
            RedScore = br.ReadInt32(),
            Outcome = (MatchOutcome)br.ReadByte()
        };

        int zc = br.ReadByte();
        s.Zones = new ZoneNetState[zc];
        for (int i = 0; i < zc; i++)
        {
            s.Zones[i] = new ZoneNetState(
                br.ReadString(),
                br.ReadByte(),
                br.ReadByte(),
                br.ReadSingle(),
                br.ReadBoolean(),
                br.ReadByte(),
                br.ReadByte());
        }

        int ac = br.ReadByte();
        for (int i = 0; i < ac; i++)
        {
            var actor = new ActorNetState
            {
                ActorId = br.ReadInt32(),
                SlotIndex = br.ReadByte(),
                TeamId = br.ReadByte(),
                IsBot = br.ReadBoolean(),
                IsAlive = br.ReadBoolean(),
                Callsign = br.ReadString(),
                LastProcessedInputSeq = br.ReadUInt32(),
                Position = ReadVec3(br),
                Rotation = ReadQuat(br),
                Velocity = ReadVec3(br),
                Throttle = br.ReadSingle(),
                CurrentSpeed = br.ReadSingle(),
                BoostEnergy = br.ReadSingle(),
                IsBoosting = br.ReadBoolean(),
                Health = br.ReadSingle(),
                Shield = br.ReadSingle(),
                IsShieldOvercharged = br.ReadBoolean(),
                RespawnTimer = br.ReadSingle(),
                MissileCharges = br.ReadByte(),
                MissileRechargeTimer = br.ReadSingle(),
                ShieldCooldownTimer = br.ReadSingle(),
                LockTargetId = br.ReadInt32(),
                LockProgress01 = br.ReadSingle(),
                IncomingMissileCount = br.ReadByte(),
                Kills = br.ReadUInt16(),
                Deaths = br.ReadUInt16()
            };
            if (survival)
            {
                actor.SurvivalLevel = br.ReadByte();
                actor.SurvivalSkin = (AircraftClassId)br.ReadByte();
                bool validLevel = actor.IsBot ? actor.SurvivalLevel == 0 : actor.SurvivalLevel is >= 1 and <= SurvivalRules.SupportedTiers;
                if (!validLevel || !SurvivalRules.SupportsSkin(actor.SurvivalSkin))
                    throw new InvalidDataException("Invalid Survival aircraft snapshot.");
            }
            s.Actors.Add(actor);
        }

        int mc = br.ReadByte();
        for (int i = 0; i < mc; i++)
        {
            s.Missiles.Add(new MissileNetState(br.ReadInt32(), ReadVec3(br), ReadVec3(br)));
        }

        if (br.BaseStream.Position < br.BaseStream.Length)
        {
            int flagships = br.ReadByte();
            for (int i = 0; i < flagships; i++)
            {
                int index = br.ReadByte();
                if (index >= s.Actors.Count) throw new InvalidDataException("Invalid flagship snapshot index.");
                s.Actors[index].Titanclaw = new TitanclawReactorSnapshot(
                    br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
            }
        }

        if (br.BaseStream.Position < br.BaseStream.Length)
        {
            int departures = br.ReadByte();
            for (int i = 0; i < departures; i++)
            {
                int index = br.ReadByte();
                RunwayDeparture departure = new(br.ReadByte(), br.ReadByte(), br.ReadSingle());
                if (index >= s.Actors.Count || !departure.IsValid) throw new InvalidDataException("Invalid runway departure snapshot.");
                s.Actors[index].Departure = departure;
            }
        }

        if (br.BaseStream.Position < br.BaseStream.Length)
        {
            int lasers = br.ReadByte();
            for (int i = 0; i < lasers; i++)
                s.Lasers.Add(new LaserBeamSample(br.ReadInt32(), (LaserFirePhase)br.ReadByte(), br.ReadSingle(),
                    ReadVec3(br), ReadVec3(br), ReadVec3(br)));
        }
        if (br.BaseStream.Position < br.BaseStream.Length)
        {
            s.RocketCatalogVersion = br.ReadInt32();
            for (int i = 0; i < s.Missiles.Count; i++)
            {
                int visual = br.ReadByte();
                s.Missiles[i] = s.Missiles[i] with { VisualAircraftClass = (visual & 0x7f) - 1 };
                if ((visual & 0x80) != 0)
                    s.Missiles[i] = s.Missiles[i] with { VisualAge = br.ReadByte() / 1000f, VisualLaunchUp = ReadVec3(br) };
            }
        }
        if (br.BaseStream.Position < br.BaseStream.Length)
        {
            if (br.ReadByte() != 0xC4 || br.ReadByte() != s.Actors.Count)
                throw new InvalidDataException("Invalid carrier boarding snapshot.");
            foreach (var actor in s.Actors) actor.CarrierBoarding = br.ReadBoolean();
        }
        return s;
    }

    public static void WriteVec3(BinaryWriter bw, Vector3 v)
    {
        bw.Write(v.X);
        bw.Write(v.Y);
        bw.Write(v.Z);
    }

    public static Vector3 ReadVec3(BinaryReader br) => new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

    public static void WriteQuat(BinaryWriter bw, Quaternion q)
    {
        bw.Write(q.X);
        bw.Write(q.Y);
        bw.Write(q.Z);
        bw.Write(q.W);
    }

    public static Quaternion ReadQuat(BinaryReader br) => new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
}
