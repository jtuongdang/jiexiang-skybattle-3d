using System;
using System.IO;
using Godot;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal readonly record struct SurvivalBotPose(byte Index, SurvivalBotSkin Skin, byte Level, Vector3 Position,
    Quaternion Rotation, Vector3 Velocity, ushort Health, ushort MaxHealth, ushort Shield, ushort MaxShield);
internal sealed record SurvivalBotSnapshot(uint Tick, SurvivalBotPose[] Bots);

internal static class SurvivalBotProtocol
{
    internal const int FirstActorId = 970;
    internal const int TeamId = 243;
    internal const int SlotCount = SurvivalBotPlan.MaxLayers * SurvivalBotPlan.MaxPerLayer;
    internal static bool OwnsActor(int id) => id >= FirstActorId && id < FirstActorId + SlotCount;

    internal static AircraftClassId Aircraft(SurvivalBotSkin skin) => skin switch
    {
        SurvivalBotSkin.Viper => AircraftClassId.ViperR,
        SurvivalBotSkin.Phantom => AircraftClassId.PhantomV,
        SurvivalBotSkin.RavenII => AircraftClassId.RavenX9MkII,
        SurvivalBotSkin.RavenIII => AircraftClassId.RavenX9MkIII,
        SurvivalBotSkin.Astra => AircraftClassId.AstraS7,
        SurvivalBotSkin.Lancer => AircraftClassId.Vx97Lancer,
        SurvivalBotSkin.Ravager => AircraftClassId.RavagerMidnight,
        _ => AircraftClassId.FalconX
    };

    internal static string Callsign(int level, SurvivalBotSkin skin) => $"AI Lv.{level} · {AircraftCatalog.Get(Aircraft(skin)).DisplayName}";

    internal static byte[] Write(uint tick, ReadOnlySpan<SurvivalBotPose> bots)
    {
        const int entryBytes = 51;
        var bytes = new byte[6 + bots.Length * entryBytes];
        using var stream = new MemoryStream(bytes);
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)NetMsgType.S2C_SurvivalBots);
        writer.Write(tick);
        writer.Write((byte)bots.Length);
        foreach (var bot in bots)
        {
            writer.Write(bot.Index);
            writer.Write((byte)bot.Skin);
            writer.Write(bot.Level);
            NetProtocol.WriteVec3(writer, bot.Position);
            NetProtocol.WriteQuat(writer, bot.Rotation);
            NetProtocol.WriteVec3(writer, bot.Velocity);
            writer.Write(bot.Health);
            writer.Write(bot.MaxHealth);
            writer.Write(bot.Shield);
            writer.Write(bot.MaxShield);
        }
        return bytes;
    }

    internal static SurvivalBotSnapshot Read(BinaryReader reader)
    {
        uint tick = reader.ReadUInt32();
        int count = reader.ReadByte();
        if (count > SurvivalBotPlan.MaxActiveBots) throw new InvalidDataException("Invalid Survival pilot count.");
        var bots = new SurvivalBotPose[count];
        ulong seen = 0;
        for (int i = 0; i < bots.Length; i++)
        {
            byte index = reader.ReadByte();
            var skin = (SurvivalBotSkin)reader.ReadByte();
            byte level = reader.ReadByte();
            if (index >= SlotCount || (seen & (1UL << index)) != 0 || !Enum.IsDefined(skin) || level is < 1 or > 20)
                throw new InvalidDataException("Invalid Survival pilot identity.");
            seen |= 1UL << index;
            var bot = new SurvivalBotPose(index, skin, level, NetProtocol.ReadVec3(reader), NetProtocol.ReadQuat(reader),
                NetProtocol.ReadVec3(reader), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16());
            if (bot.Health > bot.MaxHealth || bot.MaxHealth is < 180 or > 4350 || bot.Shield > bot.MaxShield || bot.MaxShield > 1512)
                throw new InvalidDataException("Invalid Survival pilot combat state.");
            bots[i] = bot;
        }
        return new SurvivalBotSnapshot(tick, bots);
    }
}
