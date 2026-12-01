using System;
using System.Linq;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.World;

namespace SkyBattle3D.Modes;

public enum PendingLaunchMode
{
    None = 0,
    TrainingOffline = 1,
    FreeFlight = 2,
    DominationOffline = 3,
    DominationOnline = 4,
    FreeForAll = 5,
    TeamDeathmatch = 6,
    Survival = 7,
    EndlessOnline = 8,
    EliminationOnline = 9,
    CarrierOnline = 10,
    OpenSurvivalOnline = 11
}

/// <summary>
/// Cross-scene navigation state between HangarScene.tscn and FlightTestScene.tscn.
/// Carries the player's selected game mode, Online ENet parameters, and any disconnect alert back to Hangar.
/// </summary>
public static class LaunchContext
{
    public const string LoginScenePath = "res://scenes/ui/LoginScene.tscn";
    public const string LoadingScenePath = "res://scenes/ui/LoadingScene.tscn";
    public const string HangarScenePath = "res://scenes/hangar/HangarScene.tscn";
    public const string AzureCoastScenePath = "res://scenes/flight/AzureCoastFlightScene.tscn";
    public const string FlightScenePath = "res://scenes/flight/FlightTestScene.tscn";
    public const string FreeForAllScenePath = "res://scenes/modes/FreeForAllScene.tscn";
    public const string TeamDeathmatchScenePath = "res://scenes/modes/TeamDeathmatchScene.tscn";
    public const string SurvivalScenePath = "res://scenes/modes/SurvivalScene.tscn";
    public const string DedicatedServerScenePath = "res://scenes/network/DedicatedServerScene.tscn";

    public const string AzureCoastServerScenePath = "res://scenes/network/AzureCoastSurvivalServerScene.tscn";

    internal static bool IsOpenSurvivalServerRequested(string[] args)
    {
        int index = Array.LastIndexOf(args, "--mode");
        return index >= 0 && index + 1 < args.Length &&
            args[index + 1].Equals("open-survival", StringComparison.OrdinalIgnoreCase);
    }

    internal static void RouteDedicatedServer(SceneTree tree, string[] args)
    {
        if (BattleMaps.OrbitalRequested(args))
        {
            GD.PrintErr("[SERVER] The Orbital map has been retired from the dedicated server.");
            tree.Quit(2);
            return;
        }

        tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile,
            IsOpenSurvivalServerRequested(args) ? AzureCoastServerScenePath : DedicatedServerScenePath);
    }

    public static string PendingLoadTargetScene { get; private set; } = HangarScenePath;
    public static string PendingLoadLabel { get; private set; } = "ĐANG TẢI CHIẾN TRƯỜNG...";

    public static void TransitionViaLoading(SceneTree tree, string targetScenePath, string loadingLabel = "ĐANG TẢI CHIẾN TRƯỜNG...")
    {
        PendingLoadTargetScene = string.IsNullOrWhiteSpace(targetScenePath) ? HangarScenePath : targetScenePath;
        PendingLoadLabel = string.IsNullOrWhiteSpace(loadingLabel) ? "ĐANG TẢI CHIẾN TRƯỜNG..." : loadingLabel;
        tree.ChangeSceneToFile(LoadingScenePath);
    }

    public static bool ShouldBypassLoginForCli(string[] args)
    {
        string[] bypassPrefixes =
        {
            "--server",
            "--skip-login",
            "--autotest",
            "--benchmark",
            "--capture-",
            "--online-test-role",
            "--start-",
            "--endless-",
            "--m11-"
        };
        return args.Any(arg => bypassPrefixes.Any(prefix => arg.StartsWith(prefix, StringComparison.Ordinal)));
    }

    public static PendingLaunchMode PendingMode { get; private set; } = PendingLaunchMode.None;
    public static bool LaunchedFromHangar { get; private set; }
    public static BattleMapId SelectedMap { get; set; }
    internal static AircraftClassSpec? OfflineWarshipSpec { get; set; }
    private static AzureCoastDeparture _azureCoastDeparture;

    public static string OnlineHost { get; private set; } = NetProtocol.DefaultHost;
    public static int OnlinePort { get; private set; } = NetProtocol.DefaultPort;
    public static string OnlineCallsign { get; private set; } = "FalconVN";
    public static string OnlineSessionToken { get; private set; } = Guid.NewGuid().ToString("N")[..12];
    public static string? OnlineVersionOverride { get; private set; }
    public static string OnlineResumeMatchId { get; private set; } = string.Empty;
    public static bool CarrierCaptainRequested { get; set; }
    public static string RoomCode { get; private set; } = string.Empty;
    public static string RoomHost { get; private set; } = NetProtocol.DefaultHost;
    public static int RoomPort { get; private set; } = NetProtocol.DefaultEliminationPort;
    private static string RoomToken { get; set; } = Guid.NewGuid().ToString("N");

    public static string PendingHangarOnlineAlert { get; private set; } = string.Empty;
    public static bool SuppressCliRoutingOnce { get; set; }

    public static bool ConsumeSuppressCliRoutingOnce()
    {
        bool val = SuppressCliRoutingOnce;
        SuppressCliRoutingOnce = false;
        return val;
    }

    public static void QueueOfflineMode(PendingLaunchMode mode)
    {
        OfflineWarshipSpec = null;
        PendingMode = mode;
        LaunchedFromHangar = true;
        PendingHangarOnlineAlert = string.Empty;
        _azureCoastDeparture = AzureCoastDeparture.Lighthouse;
    }

    internal static void QueueAzureCoastFreeFlight(AzureCoastDeparture departure)
    {
        QueueOfflineMode(PendingLaunchMode.FreeFlight);
        _azureCoastDeparture = departure;
    }

    internal static AzureCoastDeparture ConsumeAzureCoastDeparture()
    {
        AzureCoastDeparture departure = _azureCoastDeparture;
        _azureCoastDeparture = AzureCoastDeparture.Lighthouse;
        return departure;
    }

    public static void QueueOnlineMode(
        string host,
        int port,
        string callsign,
        string sessionToken,
        string? versionOverride = null,
        PendingLaunchMode onlineMode = PendingLaunchMode.DominationOnline,
        string resumeMatchId = "")
    {
        OfflineWarshipSpec = null;
        PendingMode = onlineMode;
        LaunchedFromHangar = true;
        OnlineHost = string.IsNullOrWhiteSpace(host) ? NetProtocol.DefaultHost : host.Trim();
        OnlinePort = port;
        OnlineCallsign = string.IsNullOrWhiteSpace(callsign) ? "FalconVN" : callsign.Trim();
        OnlineSessionToken = string.IsNullOrWhiteSpace(sessionToken) ? Guid.NewGuid().ToString("N")[..12] : sessionToken;
        OnlineVersionOverride = versionOverride;
        OnlineResumeMatchId = resumeMatchId;
        PendingHangarOnlineAlert = string.Empty;
    }

    public static void QueueEndlessOnlineMode(
        string host,
        int port,
        string callsign,
        string sessionToken,
        string? versionOverride = null)
    {
        QueueOnlineMode(host, port, callsign, sessionToken, versionOverride, PendingLaunchMode.EndlessOnline);
    }

    public static void QueueEliminationRoom(string host, int port, string callsign, string code,
        string? resumeSession = null, string resumeMatchId = "")
    {
        host = string.IsNullOrWhiteSpace(host) ? NetProtocol.DefaultHost : host.Trim();
        if (RoomHost != host || RoomPort != port || RoomCode != code) RoomToken = Guid.NewGuid().ToString("N");
        if (!string.IsNullOrEmpty(resumeSession)) RoomToken = resumeSession;
        RoomHost = host;
        RoomPort = port;
        RoomCode = code;
        QueueOnlineMode(host, port, callsign, RoomToken, NetProtocol.EliminationVersion,
            PendingLaunchMode.EliminationOnline, resumeMatchId);
    }

    public static PendingLaunchMode ConsumePendingMode()
    {
        PendingLaunchMode m = PendingMode;
        PendingMode = PendingLaunchMode.None;
        return m;
    }

    public static void SetReturnToHangarOnlineAlert(string errorMessage)
    {
        OfflineWarshipSpec = null;
        PendingMode = PendingLaunchMode.None;
        PendingHangarOnlineAlert = errorMessage ?? string.Empty;
    }

    public static string ConsumeHangarOnlineAlert()
    {
        string msg = PendingHangarOnlineAlert;
        PendingHangarOnlineAlert = string.Empty;
        return msg;
    }
}
