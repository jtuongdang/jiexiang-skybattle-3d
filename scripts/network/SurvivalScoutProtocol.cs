using System.IO;
using Godot;

namespace SkyBattle3D.Network;

internal readonly record struct ScoutFlockMarker(Vector3 Center, byte Alive);
internal readonly record struct ScoutDronePose(byte Index, Vector3 Position, Quaternion Rotation, Vector3 Velocity, ushort Health);
internal sealed record SurvivalScoutSnapshot(uint Tick, ScoutFlockMarker[] Flocks, ScoutDronePose[] Drones);

internal static class SurvivalScoutProtocol
{
    internal const int FlockCount = 4;
    internal const int DronesPerFlock = 3;
    internal const int DroneCount = FlockCount * DronesPerFlock;
    internal const int FirstActorId = 910;
    internal const int TeamId = 241;
    internal const int MaxHealth = 120;
    internal const int EnergyPerDrone = 20;
    internal const string ModelPath = "res://assets/aircraft/scout_drone_x1/Scout_Drone_X1.glb";

    internal static bool OwnsActor(int id) => id >= FirstActorId && id < FirstActorId + DroneCount;

    internal static byte[] Write(uint tick, System.ReadOnlySpan<ScoutFlockMarker> flocks,
        System.ReadOnlySpan<ScoutDronePose> drones)
    {
        const int headerBytes = 7;
        const int flockBytes = 13;
        const int droneBytes = 43;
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
        }
        writer.Write((byte)drones.Length);
        foreach (var drone in drones)
        {
            writer.Write(drone.Index);
            NetProtocol.WriteVec3(writer, drone.Position);
            NetProtocol.WriteQuat(writer, drone.Rotation);
            NetProtocol.WriteVec3(writer, drone.Velocity);
            writer.Write(drone.Health);
        }
        return data;
    }

    internal static SurvivalScoutSnapshot Read(BinaryReader reader)
    {
        uint tick = reader.ReadUInt32();
        int flockCount = reader.ReadByte();
        if (flockCount > FlockCount) throw new InvalidDataException("Invalid scout flock count.");
        ScoutFlockMarker[] flocks = new ScoutFlockMarker[flockCount];
        for (int i = 0; i < flocks.Length; i++)
        {
            flocks[i] = new(NetProtocol.ReadVec3(reader), reader.ReadByte());
            if (flocks[i].Alive is < 1 or > DronesPerFlock)
                throw new InvalidDataException("Invalid scout flock size.");
        }

        int count = reader.ReadByte();
        if (count > DroneCount) throw new InvalidDataException("Invalid scout drone count.");
        ScoutDronePose[] drones = new ScoutDronePose[count];
        int seen = 0;
        for (int i = 0; i < drones.Length; i++)
        {
            byte index = reader.ReadByte();
            if (index >= DroneCount || (seen & (1 << index)) != 0)
                throw new InvalidDataException("Invalid scout drone index.");
            seen |= 1 << index;
            drones[i] = new(index, NetProtocol.ReadVec3(reader), NetProtocol.ReadQuat(reader),
                NetProtocol.ReadVec3(reader), reader.ReadUInt16());
            if (drones[i].Health is < 1 or > MaxHealth)
                throw new InvalidDataException("Invalid scout drone health.");
        }
        return new(tick, flocks, drones);
    }
}
