using System.IO;
using Godot;

namespace SkyBattle3D.Network;

internal readonly record struct ScoutFlockMarker(Vector3 Center, byte Alive, SurvivalDroneKind Kind, ushort Reward);
internal readonly record struct ScoutDronePose(byte Index, SurvivalDroneKind Kind, Vector3 Position, Quaternion Rotation,
    Vector3 Velocity, ushort Health, ushort MaxHealth);
internal sealed record SurvivalScoutSnapshot(uint Tick, ScoutFlockMarker[] Flocks, ScoutDronePose[] Drones);

internal static class SurvivalScoutProtocol
{
    internal const int MaxLanes = 4;
    internal const int DroneCount = SurvivalTuning.MaxFlocks * MaxLanes;
    internal const int MaxVisibleDrones = SurvivalTuning.MaxDrones;
    internal const int FirstActorId = 910;
    internal const int TeamId = 241;

    internal static bool OwnsActor(int id) => id >= FirstActorId && id < FirstActorId + DroneCount;

    internal static byte[] Write(uint tick, System.ReadOnlySpan<ScoutFlockMarker> flocks,
        System.ReadOnlySpan<ScoutDronePose> drones)
    {
        const int headerBytes = 7;
        const int flockBytes = 16;
        const int droneBytes = 46;
        var data = new byte[headerBytes + flocks.Length * flockBytes + drones.Length * droneBytes];
        using var stream = new MemoryStream(data);
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)NetMsgType.S2C_SurvivalScouts);
        writer.Write(tick);
        writer.Write((byte)flocks.Length);
        foreach (var flock in flocks)
        {
            NetProtocol.WriteVec3(writer, flock.Center);
            writer.Write(flock.Alive);
            writer.Write((byte)flock.Kind);
            writer.Write(flock.Reward);
        }
        writer.Write((byte)drones.Length);
        foreach (var drone in drones)
        {
            writer.Write(drone.Index);
            writer.Write((byte)drone.Kind);
            NetProtocol.WriteVec3(writer, drone.Position);
            NetProtocol.WriteQuat(writer, drone.Rotation);
            NetProtocol.WriteVec3(writer, drone.Velocity);
            writer.Write(drone.Health);
            writer.Write(drone.MaxHealth);
        }
        return data;
    }

    internal static SurvivalScoutSnapshot Read(BinaryReader reader)
    {
        uint tick = reader.ReadUInt32();
        int flockCount = reader.ReadByte();
        if (flockCount > SurvivalTuning.MaxFlocks) throw new InvalidDataException("Invalid scout flock count.");
        ScoutFlockMarker[] flocks = new ScoutFlockMarker[flockCount];
        for (int i = 0; i < flocks.Length; i++)
        {
            flocks[i] = new(NetProtocol.ReadVec3(reader), reader.ReadByte(), ReadKind(reader), reader.ReadUInt16());
            if (flocks[i].Alive is < 1 or > MaxLanes || flocks[i].Reward is < 1 or > 120)
                throw new InvalidDataException("Invalid scout flock state.");
        }

        int count = reader.ReadByte();
        if (count > MaxVisibleDrones) throw new InvalidDataException("Invalid scout drone count.");
        ScoutDronePose[] drones = new ScoutDronePose[count];
        ulong seen = 0;
        for (int i = 0; i < drones.Length; i++)
        {
            byte index = reader.ReadByte();
            if (index >= DroneCount || (seen & (1UL << index)) != 0)
                throw new InvalidDataException("Invalid scout drone index.");
            seen |= 1UL << index;
            drones[i] = new(index, ReadKind(reader), NetProtocol.ReadVec3(reader), NetProtocol.ReadQuat(reader),
                NetProtocol.ReadVec3(reader), reader.ReadUInt16(), reader.ReadUInt16());
            if (drones[i].MaxHealth is < 20 or > 1600 || drones[i].Health < 1 || drones[i].Health > drones[i].MaxHealth)
                throw new InvalidDataException("Invalid scout drone health.");
        }
        return new(tick, flocks, drones);
    }

    private static SurvivalDroneKind ReadKind(BinaryReader reader)
    {
        byte value = reader.ReadByte();
        if (value > (byte)SurvivalDroneKind.C) throw new InvalidDataException("Invalid drone model.");
        return (SurvivalDroneKind)value;
    }
}
