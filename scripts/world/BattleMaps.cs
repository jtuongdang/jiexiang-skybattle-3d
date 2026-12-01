using System;
using System.Linq;
using Godot;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;

namespace SkyBattle3D.World;

public enum BattleMapId : byte
{
    Archipelago = 0,
    Orbital = 1, // Reserved for legacy preferences and protocol rejection.
    AzureCoast = 2
}

/// <summary>Map identity stays independent of the selected game rules.</summary>
public static class BattleMaps
{
    public static bool AzureCoastAvailable => (OS.HasFeature("macos") || OS.HasFeature("windows"))
        && !OS.HasFeature("dedicated_server") && FileAccess.FileExists(AzureCoastWorld.PackPath)
        && FileAccess.FileExists(AzureCoastWorld.OffshorePackPath)
        && FileAccess.FileExists(AzureCoastWorld.SouthwestPackPath)
        && ResourceLoader.Exists(AzureCoastWorld.PropPath);

    public static BattleMapId AvailableMap(PendingLaunchMode mode, BattleMapId map) => map switch
    {
        BattleMapId.AzureCoast when (mode is PendingLaunchMode.FreeFlight or PendingLaunchMode.OpenSurvivalOnline) && AzureCoastAvailable => map,
        _ => BattleMapId.Archipelago
    };

    public static string Name(BattleMapId map) => map switch
    {
        BattleMapId.Orbital => "Vành Đai Hắc Thạch",
        BattleMapId.AzureCoast => "Azure Coast",
        _ => "Archipelago Frontier"
    };

    public static string Code(BattleMapId map) => map switch
    {
        BattleMapId.Orbital => "orbital",
        BattleMapId.AzureCoast => "azure-coast",
        _ => "archipelago"
    };

    public static string ClientScene(BattleMapId map) => map switch
    {
        BattleMapId.AzureCoast => LaunchContext.AzureCoastScenePath,
        _ => LaunchContext.FlightScenePath
    };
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
        ServerSessionMode.OpenSurvival => PendingLaunchMode.OpenSurvivalOnline,
        _ => PendingLaunchMode.DominationOnline
    };
    public static int Port(ServerSessionMode mode) => mode switch
    {
        ServerSessionMode.EndlessAirspace => NetProtocol.DefaultEndlessPort,
        ServerSessionMode.Elimination => NetProtocol.DefaultEliminationPort,
        ServerSessionMode.CarrierBattle => NetProtocol.CarrierPort,
        ServerSessionMode.OpenSurvival => SurvivalProtocol.Port,
        _ => NetProtocol.DefaultPort
    };
    public static string Protocol(ServerSessionMode mode) => mode switch
    {
        ServerSessionMode.Elimination => NetProtocol.EliminationVersion,
        ServerSessionMode.CarrierBattle => NetProtocol.CarrierVersion,
        ServerSessionMode.OpenSurvival => SurvivalProtocol.Version,
        _ => NetProtocol.CurrentVersion
    };
}
