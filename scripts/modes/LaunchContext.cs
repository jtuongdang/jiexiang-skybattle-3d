using System;
using System.Linq;
using Godot;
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
    OrbitalDomination = 11,
    OrbitalOnline = 12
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
    public const string FlightScenePath = "res://scenes/flight/FlightTestScene.tscn";
    public const string OrbitalDominationScenePath = "res://scenes/modes/OrbitalDominationScene.tscn";
    public const string FreeForAllScenePath = "res://scenes/modes/FreeForAllScene.tscn";
    public const string TeamDeathmatchScenePath = "res://scenes/modes/TeamDeathmatchScene.tscn";
    public const string SurvivalScenePath = "res://scenes/modes/SurvivalScene.tscn";
    public const string DedicatedServerScenePath = "res://scenes/network/DedicatedServerScene.tscn";
    public const string OrbitalServerScenePath = "res://scenes/network/OrbitalServerScene.tscn";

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
        PendingMode = mode;
        LaunchedFromHangar = true;
        PendingHangarOnlineAlert = string.Empty;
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
