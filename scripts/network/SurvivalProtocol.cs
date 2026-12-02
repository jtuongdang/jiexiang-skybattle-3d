using System;
using System.IO;
using Godot;

namespace SkyBattle3D.Network;

internal readonly record struct SurvivalPickupSnapshot(int Id, Vector3 Position, ushort Energy, byte Variant = 0);
internal readonly record struct SurvivalShipSnapshot(SurvivalConvoyKind Kind, Vector3 Position, Vector3 Velocity,
    ushort Health, ushort MaxHealth, ushort Shield, ushort MaxShield, ushort Reward, byte DockedEscorts,
    SurvivalEscortModel EscortModel, string Name);
internal readonly record struct SurvivalBountySnapshot(int ActorId, Vector3 Sector, byte Tier, ushort Reward);
internal sealed record SurvivalWorldSnapshot(uint Tick, byte Tier, byte MaxTier, ushort Energy, ushort NextTierEnergy,
    byte PilotCount, SurvivalShipSnapshot[] Ships, SurvivalPickupSnapshot[] Pickups, SurvivalBountySnapshot[] Bounties,
    byte EnergyDiameterMeters = 16, byte EnergySpinTenths = 14, byte EnergyBobTenths = 22, byte EnergyGlowTenths = 16,
    ushort SectorRadiusMeters = (ushort)SurvivalMapLayout.SectorRadius)
{
    internal string ConvoyName(SurvivalConvoyKind kind)
    {
        foreach (var ship in Ships)
            if (ship.Kind == kind) return ship.Name;
        return SurvivalConvoyTuning.DefaultName(kind);
    }
}
internal readonly record struct SurvivalHotspot(Guid Id, Vector3 Position, ulong DeadlineMsec, SurvivalConvoyKind Convoy)
{
    internal int SecondsRemaining
    {
        get
        {
            ulong now = Time.GetTicksMsec();
            return DeadlineMsec <= now ? 0 : (int)((DeadlineMsec - now + 999) / 1000);
        }
    }
}

internal static class SurvivalProtocol
{
    internal const int Port = 7783;
    internal const string Version = "skybattle-open-survival-10";
    internal const string JoinBusyMessage = "Phòng đang xử lý nhiều kết nối. Hãy thử lại.";
    internal const int MaxPilots = SurvivalRoomCapacity.Maximum;
    internal const int MaxPickups = 32;
    internal const int ConvoyCount = (int)SurvivalConvoyKind.HemoEc01 + 1;
    internal static int ConvoyActorId(SurvivalConvoyKind kind) => 900 + (int)kind;
    internal static int ConvoyTeam(SurvivalConvoyKind kind) => kind switch
    {
        SurvivalConvoyKind.TitanFreighter => 242,
        SurvivalConvoyKind.HemoEc01 => 244,
        _ => 240
    };
    internal static bool IsConvoyTeam(int team) => team is 240 or 242 or 244;
    internal static readonly Vector3 SectorCenter = new(SurvivalMapLayout.CenterX, SurvivalMapLayout.CruiseAltitude, SurvivalMapLayout.CenterZ);
    internal static readonly Vector2 PlayCenter = new(SurvivalMapLayout.PlayCenter.X, SurvivalMapLayout.PlayCenter.Z);
    private static volatile float _activeSectorRadius = SurvivalMapLayout.SectorRadius;
    internal static float SectorRadius => _activeSectorRadius;
    internal static void SetActiveSectorRadius(float meters)
    {
        float clamped = SurvivalMapLayout.ClampSectorRadius(meters);
        if (_activeSectorRadius != clamped) _activeSectorRadius = clamped;
    }
    internal const float BoundaryWarningDistance = 700f;
    internal static float DistanceToBoundary(Vector3 p) =>
        SectorRadius - new Vector2(p.X, p.Z).DistanceTo(PlayCenter);

    internal const float CombatInterestRadius = 4000f;

    internal static byte[] WriteHotspot(SurvivalMapEvent? raid)
    {
        using var stream = new MemoryStream(32);
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)NetMsgType.S2C_SurvivalHotspot);
        writer.Write(raid != null);
        if (raid != null)
        {
            writer.Write(raid.Id.ToByteArray());
            writer.Write(raid.Focus.X);
            writer.Write(raid.Focus.Z);
            writer.Write((byte)raid.Convoy);
            writer.Write((ushort)Math.Clamp(Math.Ceiling((raid.EndsAtUtc - DateTimeOffset.UtcNow).TotalSeconds), 0, 900));
        }
        return stream.ToArray();
    }

    internal static SurvivalHotspot? ReadHotspot(BinaryReader reader)
    {
        if (!reader.ReadBoolean()) return null;
        var id = new Guid(reader.ReadBytes(16));
        Vector3 position = new(reader.ReadSingle(), SectorCenter.Y, reader.ReadSingle());
        SurvivalConvoyKind kind = ReadConvoy(reader);
        ushort seconds = reader.ReadUInt16();
        return new(id, position, Time.GetTicksMsec() + seconds * 1000UL, kind);
    }

    internal static byte[] Write(SurvivalWorldSnapshot world)
    {
        const int headerBytes = 21;
        const int shipBytes = 37;
        const int pickupBytes = 19;
        const int bountyBytes = 19;
        using var stream = new MemoryStream(headerBytes + world.Ships.Length * (shipBytes + 24) +
            world.Pickups.Length * pickupBytes + world.Bounties.Length * bountyBytes);
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)NetMsgType.S2C_SurvivalWorld);
        writer.Write(world.Tick);
        writer.Write(world.Tier);
        writer.Write(world.MaxTier);
        writer.Write(world.Energy);
        writer.Write(world.NextTierEnergy);
        writer.Write(world.PilotCount);
        writer.Write(world.EnergyDiameterMeters);
        writer.Write(world.EnergySpinTenths);
        writer.Write(world.EnergyBobTenths);
        writer.Write(world.EnergyGlowTenths);
        writer.Write((byte)world.Ships.Length);
        foreach (var ship in world.Ships)
        {
            writer.Write((byte)ship.Kind);
            NetProtocol.WriteVec3(writer, ship.Position);
            NetProtocol.WriteVec3(writer, ship.Velocity);
            writer.Write(ship.Health);
            writer.Write(ship.MaxHealth);
            writer.Write(ship.Shield);
            writer.Write(ship.MaxShield);
            writer.Write(ship.Reward);
            writer.Write(ship.DockedEscorts);
            writer.Write((byte)ship.EscortModel);
            writer.Write(ship.Name);
        }

        writer.Write((byte)world.Pickups.Length);
        foreach (var pickup in world.Pickups)
        {
            writer.Write(pickup.Id);
            NetProtocol.WriteVec3(writer, pickup.Position);
            writer.Write(pickup.Energy);
            writer.Write(pickup.Variant);
        }

        writer.Write((byte)world.Bounties.Length);
        foreach (var bounty in world.Bounties)
        {
            writer.Write(bounty.ActorId);
            NetProtocol.WriteVec3(writer, bounty.Sector);
            writer.Write(bounty.Tier);
            writer.Write(bounty.Reward);
        }
        writer.Write(world.SectorRadiusMeters);
        return stream.ToArray();
    }

    internal static SurvivalWorldSnapshot Read(BinaryReader reader)
    {
        uint tick = reader.ReadUInt32();
        byte tier = reader.ReadByte();
        byte maxTier = reader.ReadByte();
        ushort energy = reader.ReadUInt16();
        ushort next = reader.ReadUInt16();
        byte pilots = reader.ReadByte();
        byte energyDiameter = reader.ReadByte();
        byte energySpin = reader.ReadByte();
        byte energyBob = reader.ReadByte();
        byte energyGlow = reader.ReadByte();
        int shipCount = reader.ReadByte();
        if (shipCount > ConvoyCount) throw new InvalidDataException("Invalid convoy count.");
        var ships = new SurvivalShipSnapshot[shipCount];
        int seen = 0;
        for (int i = 0; i < shipCount; i++)
        {
            SurvivalConvoyKind kind = ReadConvoy(reader);
            if ((seen & (1 << (int)kind)) != 0) throw new InvalidDataException("Duplicate convoy.");
            seen |= 1 << (int)kind;
            ships[i] = new(kind, NetProtocol.ReadVec3(reader), NetProtocol.ReadVec3(reader), reader.ReadUInt16(),
                reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadByte(),
                ReadEscortModel(reader), reader.ReadString());
        }
        int count = reader.ReadByte();
        if (count > MaxPickups) throw new InvalidDataException("Invalid survival pickup count.");
        var pickups = new SurvivalPickupSnapshot[count];
        for (int i = 0; i < count; i++)
            pickups[i] = new(reader.ReadInt32(), NetProtocol.ReadVec3(reader), reader.ReadUInt16(), reader.ReadByte());
        count = reader.ReadByte();
        if (count > MaxPilots) throw new InvalidDataException("Invalid survival bounty count.");
        var bounties = new SurvivalBountySnapshot[count];
        for (int i = 0; i < count; i++)
            bounties[i] = new(reader.ReadInt32(), NetProtocol.ReadVec3(reader), reader.ReadByte(), reader.ReadUInt16());
        ushort sectorRadius = reader.BaseStream.Position + 2 <= reader.BaseStream.Length
            ? reader.ReadUInt16()
            : (ushort)SurvivalMapLayout.SectorRadius;
        SetActiveSectorRadius(sectorRadius);
        return new(tick, tier, maxTier, energy, next, pilots, ships, pickups, bounties,
            energyDiameter, energySpin, energyBob, energyGlow, sectorRadius);
    }

    internal static SurvivalEscortModel ReadEscortModel(BinaryReader reader)
    {
        byte model = reader.ReadByte();
        if (model > (byte)SurvivalEscortModel.RavagerMidnight) throw new InvalidDataException("Invalid escort model.");
        return (SurvivalEscortModel)model;
    }

    private static SurvivalConvoyKind ReadConvoy(BinaryReader reader)
    {
        byte kind = reader.ReadByte();
        if (kind >= ConvoyCount) throw new InvalidDataException("Invalid convoy.");
        return (SurvivalConvoyKind)kind;
    }
}
