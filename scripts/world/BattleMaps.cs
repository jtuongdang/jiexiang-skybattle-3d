using System;
using System.Linq;
using Godot;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;

namespace SkyBattle3D.World;

public enum BattleMapId : byte
{
    Archipelago,
    Orbital
}

/// <summary>Map identity stays independent of the selected game rules.</summary>
public static class BattleMaps
{
    public static string Name(BattleMapId map) => map == BattleMapId.Orbital ? "Vành Đai Hắc Thạch" : "Archipelago Frontier";
    public static string Code(BattleMapId map) => map == BattleMapId.Orbital ? "orbital" : "archipelago";
    public static string ClientScene(BattleMapId map) => map == BattleMapId.Orbital
        ? LaunchContext.OrbitalDominationScenePath : LaunchContext.FlightScenePath;
    public static bool OrbitalRequested(string[] args)
    {
        int index = Array.IndexOf(args, "--map");
        return args.Contains("--orbital") || (index >= 0 && index + 1 < args.Length && args[index + 1] == "orbital");
    }
    public static PendingLaunchMode Mode(ServerSessionMode mode) => mode switch
    {
        ServerSessionMode.EndlessAirspace => PendingLaunchMode.EndlessOnline,
        ServerSessionMode.Elimination => PendingLaunchMode.EliminationOnline,
        ServerSessionMode.CarrierBattle => PendingLaunchMode.CarrierOnline,
        _ => PendingLaunchMode.DominationOnline
    };
    public static int Port(ServerSessionMode mode, BattleMapId map) => (map, mode) switch
    {
        (BattleMapId.Orbital, ServerSessionMode.Domination) => NetProtocol.OrbitalPort,
        (BattleMapId.Orbital, ServerSessionMode.EndlessAirspace) => 7784,
        (BattleMapId.Orbital, ServerSessionMode.Elimination) => 7785,
        (BattleMapId.Orbital, ServerSessionMode.CarrierBattle) => 7786,
        (_, ServerSessionMode.EndlessAirspace) => NetProtocol.DefaultEndlessPort,
        (_, ServerSessionMode.Elimination) => NetProtocol.DefaultEliminationPort,
        (_, ServerSessionMode.CarrierBattle) => NetProtocol.CarrierPort,
        _ => NetProtocol.DefaultPort
    };
    public static string Protocol(ServerSessionMode mode, BattleMapId map) => mode switch
    {
        ServerSessionMode.Elimination => NetProtocol.EliminationVersion,
        ServerSessionMode.CarrierBattle => NetProtocol.CarrierVersion,
        _ => map == BattleMapId.Orbital && mode == ServerSessionMode.Domination
            ? NetProtocol.OrbitalVersion : NetProtocol.CurrentVersion
    };
}
