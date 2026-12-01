using System;
using System.IO;
using Godot;

namespace SkyBattle3D.Network;

internal readonly record struct SurvivalPickupSnapshot(int Id, Vector3 Position, ushort Energy);
internal readonly record struct SurvivalShipSnapshot(Vector3 Position, Vector3 Velocity, ushort Health, ushort MaxHealth,
    ushort Reward, byte DockedEscorts);
internal readonly record struct SurvivalBountySnapshot(int ActorId, Vector3 Sector, byte Tier, ushort Reward);
internal sealed record SurvivalWorldSnapshot(uint Tick, byte Tier, byte MaxTier, ushort Energy, ushort NextTierEnergy,
    byte PilotCount, SurvivalShipSnapshot? Ship, SurvivalPickupSnapshot[] Pickups, SurvivalBountySnapshot[] Bounties);
internal readonly record struct SurvivalHotspot(Guid Id, Vector3 Position, ulong DeadlineMsec)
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
    internal const string Version = "skybattle-open-survival-4";
    internal const int MaxPilots = 16;
    internal const int MaxPickups = 32;
    internal const int ShipActorId = 900;
    internal const int CarrierTeamId = 240;
    internal const float CarrierDefenseRadius = 1600f;
    internal static readonly Vector3 SectorCenter = new(SurvivalMapLayout.CenterX, 3250f, SurvivalMapLayout.CenterZ);
    internal const float SectorRadius = SurvivalMapLayout.SectorRadius;
    internal const float BoundaryWarningDistance = 700f;
    internal static float DistanceToBoundary(Vector3 p) =>
        SectorRadius - new Vector2(p.X - SectorCenter.X, p.Z - SectorCenter.Z).Length();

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
            writer.Write((ushort)Math.Clamp(Math.Ceiling((raid.EndsAtUtc - DateTimeOffset.UtcNow).TotalSeconds), 0, 900));
        }
        return stream.ToArray();
    }

    internal static SurvivalHotspot? ReadHotspot(BinaryReader reader)
    {
        if (!reader.ReadBoolean()) return null;
        var id = new Guid(reader.ReadBytes(16));
        Vector3 position = new(reader.ReadSingle(), SectorCenter.Y, reader.ReadSingle());
        ushort seconds = reader.ReadUInt16();
        return new(id, position, Time.GetTicksMsec() + seconds * 1000UL);
    }

    internal static byte[] Write(SurvivalWorldSnapshot world)
    {
        const int headerBytes = 15;
        const int shipBytes = 31;
        const int pickupBytes = 18;
        const int bountyBytes = 19;
        var payload = new byte[headerBytes + (world.Ship.HasValue ? shipBytes : 0) +
            world.Pickups.Length * pickupBytes + world.Bounties.Length * bountyBytes];
        using var stream = new MemoryStream(payload);
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)NetMsgType.S2C_SurvivalWorld);
        writer.Write(world.Tick);
        writer.Write(world.Tier);
        writer.Write(world.MaxTier);
        writer.Write(world.Energy);
        writer.Write(world.NextTierEnergy);
        writer.Write(world.PilotCount);
        writer.Write(world.Ship.HasValue);
        if (world.Ship is { } ship)
        {
            NetProtocol.WriteVec3(writer, ship.Position);
            NetProtocol.WriteVec3(writer, ship.Velocity);
            writer.Write(ship.Health);
            writer.Write(ship.MaxHealth);
            writer.Write(ship.Reward);
            writer.Write(ship.DockedEscorts);
        }

        writer.Write((byte)world.Pickups.Length);
        foreach (var pickup in world.Pickups)
        {
            writer.Write(pickup.Id);
            NetProtocol.WriteVec3(writer, pickup.Position);
            writer.Write(pickup.Energy);
        }

        writer.Write((byte)world.Bounties.Length);
        foreach (var bounty in world.Bounties)
        {
            writer.Write(bounty.ActorId);
            NetProtocol.WriteVec3(writer, bounty.Sector);
            writer.Write(bounty.Tier);
            writer.Write(bounty.Reward);
        }
        return payload;
    }

    internal static SurvivalWorldSnapshot Read(BinaryReader reader)
    {
        uint tick = reader.ReadUInt32();
        byte tier = reader.ReadByte();
        byte maxTier = reader.ReadByte();
        ushort energy = reader.ReadUInt16();
        ushort next = reader.ReadUInt16();
        byte pilots = reader.ReadByte();
        SurvivalShipSnapshot? ship = reader.ReadBoolean()
            ? new(NetProtocol.ReadVec3(reader), NetProtocol.ReadVec3(reader), reader.ReadUInt16(), reader.ReadUInt16(),
                reader.ReadUInt16(), reader.ReadByte()) : null;
        int count = reader.ReadByte();
        if (count > MaxPickups) throw new InvalidDataException("Invalid survival pickup count.");
        var pickups = new SurvivalPickupSnapshot[count];
        for (int i = 0; i < count; i++)
            pickups[i] = new(reader.ReadInt32(), NetProtocol.ReadVec3(reader), reader.ReadUInt16());
        count = reader.ReadByte();
        if (count > MaxPilots) throw new InvalidDataException("Invalid survival bounty count.");
        var bounties = new SurvivalBountySnapshot[count];
        for (int i = 0; i < count; i++)
            bounties[i] = new(reader.ReadInt32(), NetProtocol.ReadVec3(reader), reader.ReadByte(), reader.ReadUInt16());
        return new(tick, tier, maxTier, energy, next, pilots, ship, pickups, bounties);
    }
}
