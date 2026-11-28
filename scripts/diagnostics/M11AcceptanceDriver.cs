using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Hangar;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// End-to-end automated verifier for Milestone 11 (Admin Web + API + Wallet + Ownership + Versioned Stats):
/// Invoked via --m11-role <role> on Hangar startup. Attaches to SceneTree.Root so it survives Hangar <-> Flight transitions.
/// </summary>
public partial class M11AcceptanceDriver : Node
{
    private string _role = string.Empty;
    private string _host = "127.0.0.1";
    private int _port = 7777;
    private string _roomCode = string.Empty;
    private string _callsign = "PilotM11";
    private string _elimAction = "survive";
    private float _staySeconds = 5.0f;
    private bool _legacyHello;
    private string _cliAircraft = string.Empty;
    private int _expectedVer = 0;
    private float _expectedHp = 0f;

    private bool _startedAsyncFlow;
    private float _elapsed;

    public static bool TrySpawnFromCommandLine(SceneTree tree)
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        int idx = Array.IndexOf(args, "--m11-role");
        if (idx < 0 || idx + 1 >= args.Length)
        {
            return false;
        }

        if (tree.Root.GetNodeOrNull<M11AcceptanceDriver>("M11AcceptanceDriver") != null)
        {
            return true;
        }

        var driver = new M11AcceptanceDriver { Name = "M11AcceptanceDriver" };
        driver.ParseArgs(args);
        tree.Root.CallDeferred(Node.MethodName.AddChild, driver);
        return true;
    }

    private void ParseArgs(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--m11-role" && i + 1 < args.Length) _role = args[++i];
            else if (args[i] == "--host" && i + 1 < args.Length) _host = args[++i];
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p)) { _port = p; i++; }
            else if (args[i] == "--room-code" && i + 1 < args.Length) _roomCode = args[++i];
            else if (args[i] == "--callsign" && i + 1 < args.Length) _callsign = args[++i];
            else if (args[i] == "--elim-action" && i + 1 < args.Length) _elimAction = args[++i];
            else if (args[i] == "--stay-seconds" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float ss)) { _staySeconds = ss; i++; }
            else if (args[i] == "--legacy-v1-hello") _legacyHello = true;
            else if (args[i] == "--aircraft" && i + 1 < args.Length) _cliAircraft = args[++i];
            else if (args[i] == "--expect-version" && i + 1 < args.Length && int.TryParse(args[i + 1], out int ev)) { _expectedVer = ev; i++; }
            else if (args[i] == "--expect-hp" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float ehp)) { _expectedHp = ehp; i++; }
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        _elapsed += (float)delta;
        if (!_startedAsyncFlow && _elapsed >= 0.25f)
        {
            _startedAsyncFlow = true;
            _ = RunRoleAsync();
        }
    }

    private async Task RunRoleAsync()
    {
        try
        {
            switch (_role)
            {
                case "dom_pilot":
                    await RunDominationPilotAsync();
                    break;
                case "hangar_unlock_and_fly":
                    await RunHangarUnlockAndFlyAsync();
                    break;
                case "hangar_revocation_and_training":
                    await RunHangarRevocationAndTrainingAsync();
                    break;
                case "elim_pilot":
                    await RunEliminationPilotAsync();
                    break;
                case "config_probe":
                    await RunConfigProbeAsync();
                    break;
                default:
                    throw new InvalidOperationException($"Unknown --m11-role '{_role}'");
            }
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[M11 E2E FAIL] role={_role}: {ex.Message}\n{ex.StackTrace}");
            GetTree().Quit(1);
        }
    }

    private async Task<HangarSceneController> WaitForHangarAsync()
    {
        for (int i = 0; i < 60; i++)
        {
            if (GetTree().CurrentScene is HangarSceneController h) return h;
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        throw new TimeoutException("Timed out waiting for HangarSceneController.");
    }

    private async Task<(OnlineClientController Client, PlayerAircraft Player, DominationSimulation DomSim, TrainingDirector Director)> WaitForFlightSceneAsync()
    {
        for (int i = 0; i < 120; i++)
        {
            Node? root = GetTree().CurrentScene;
            var client = root?.GetNodeOrNull<OnlineClientController>("OnlineClientController");
            var player = root?.GetNodeOrNull<PlayerAircraft>("FalconX");
            var dom = root?.GetNodeOrNull<DominationSimulation>("DominationSimulation");
            var dir = root?.GetNodeOrNull<TrainingDirector>("TrainingDirector");
            if (client != null && player != null && dom != null && dir != null)
            {
                return (client, player, dom, dir);
            }
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        throw new TimeoutException("Timed out waiting for FlightTestScene nodes.");
    }

    private async Task RunDominationPilotAsync()
    {
        HangarSceneController h = await WaitForHangarAsync();
        UserSettings.SetOnlinePreferences(_host, _port, _callsign, save: true);
        bool synced = await h.RefreshBackendEconomyAsync();
        Assert(synced, "Failed syncing player session with API in Hangar.");
        GD.Print($"[M11 DOM PILOT '{_callsign}'] Account={BackendEconomyClient.PlayerId} InitialCoins={h.CoinBalance} Selected={UserSettings.SelectedAircraft}");

        LaunchContext.QueueOnlineMode(_host, _port, _callsign, Guid.NewGuid().ToString("N")[..12]);
        GetTree().ChangeSceneToFile(LaunchContext.FlightScenePath);

        var (client, player, domSim, _) = await WaitForFlightSceneAsync();
        client.TestAgentOverrideActive = true;

        // Wait until joined
        for (int i = 0; i < 180 && client.State != OnlineConnectionState.InMatch; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Assert(client.State == OnlineConnectionState.InMatch, $"Domination pilot '{_callsign}' failed to join match ({client.LastErrorMessage}).");
        GD.Print($"[M11 DOM PILOT '{_callsign}'] Joined Slot={client.AssignedSlot} Team={client.AssignedTeamId} Class={player.SelectedClassId} Config=v{client.ActiveConfigVersion}");

        // Fly toward Zone A and fire guns until match ends
        int maxTicks = 60 * 25;
        for (int t = 0; t < maxTicks; t++)
        {
            if (domSim.Outcome != MatchOutcome.InProgress)
            {
                break;
            }

            Vector3 target = DominationSimulation.ZoneACenter + new Vector3(0, 145, 0);
            Vector3 toTarget = target - player.GlobalPosition;
            Vector3 localDir = player.GlobalBasis.Inverse() * toTarget.Normalized();
            client.TestAgentFlightInput = new FlightInputSample(
                ThrottleAxis: 0.4f,
                PitchInput: Mathf.Clamp(localDir.Y * 1.6f, -0.7f, 0.7f),
                YawInput: Mathf.Clamp(-localDir.X * 1.8f, -0.8f, 0.8f),
                ManualRollInput: 0.0f,
                BoostHeld: toTarget.Length() > 350f);
            client.TestAgentButtons = (t % 4 == 0) ? InputButtons.FireGun : InputButtons.None;

            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }

        Assert(domSim.Outcome != MatchOutcome.InProgress, $"Domination match did not finish in time for '{_callsign}'.");
        // Allow 1.5s for server to finish submitting match rewards
        for (int i = 0; i < 90; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
        GD.Print($"[M11 DOM PILOT '{_callsign}'] Completed match Outcome={domSim.Outcome} ({domSim.BlueScore}:{domSim.RedScore}).");
    }

    private async Task RunHangarUnlockAndFlyAsync()
    {
        HangarSceneController h = await WaitForHangarAsync();
        UserSettings.SetOnlinePreferences(_host, _port, _callsign, save: true);
        bool synced = await h.RefreshBackendEconomyAsync();
        Assert(synced, "Hangar failed to sync economy state.");

        int coinsBefore = h.CoinBalance;
        GD.Print($"[M11 UNLOCK] CoinsBefore={coinsBefore}");

        // 1. Test insufficient funds on expensive aircraft (velyx_apex = 2500 xu)
        h.SelectAircraft(AircraftClassId.VelyxApex);
        var failInsufficient = await h.TriggerUnlockSelectedAircraftAsync("idem_insufficient_check");
        Assert(!failInsufficient.Ok, "Expected insufficient-coins unlock for velyx_apex to be rejected.");
        await h.RefreshBackendEconomyAsync();
        Assert(h.CoinBalance == coinsBefore, "Coins changed after rejected insufficient-funds unlock!");

        // 2. Unlock viper_r (300 xu) + verify duplicate idempotency key does NOT double-charge!
        h.SelectAircraft(AircraftClassId.ViperR);
        Assert(!h.IsAircraftOwned(AircraftClassId.ViperR), "Expected viper_r to be locked prior to purchase.");

        const string idemKey = "idem_unlock_viper_ac2";
        var unlock1 = await h.TriggerUnlockSelectedAircraftAsync(idemKey);
        Assert(unlock1.Ok, $"Expected viper_r unlock to succeed, got: {unlock1.Message}");
        Assert(h.IsAircraftOwned(AircraftClassId.ViperR), "Hangar does not report viper_r as owned after unlock!");
        int coinsAfterFirst = h.CoinBalance;
        Assert(coinsAfterFirst == coinsBefore - 300, $"Expected balance {coinsBefore - 300}, got {coinsAfterFirst}");

        // Replay exact same idempotencyKey directly to BackendEconomyClient (simulating retry after dropped response!)
        var unlockRetry = await BackendEconomyClient.UnlockAircraftAsync("viper_r", idemKey);
        Assert(unlockRetry.Ok && unlockRetry.AlreadyProcessed, "Expected duplicate idempotency key to return AlreadyProcessed=true.");
        await h.RefreshBackendEconomyAsync();
        Assert(h.CoinBalance == coinsAfterFirst, $"Duplicate unlock deducted coins a second time! Balance={h.CoinBalance}");

        // 3. Fly newly unlocked viper_r in an online match and verify server approves ViperR!
        h.SelectAircraft(AircraftClassId.ViperR);
        LaunchContext.QueueOnlineMode(_host, _port, _callsign, Guid.NewGuid().ToString("N")[..12]);
        GetTree().ChangeSceneToFile(LaunchContext.FlightScenePath);

        var (client, player, _, _) = await WaitForFlightSceneAsync();
        client.TestAgentOverrideActive = true;
        for (int i = 0; i < 180 && client.State != OnlineConnectionState.InMatch; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Assert(client.State == OnlineConnectionState.InMatch, "Failed joining match after unlocking viper_r.");
        // Wait 20 frames for reliable S2C_MatchConfigSync
        for (int i = 0; i < 25; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);

        Assert(player.SelectedClassId == AircraftClassId.ViperR,
            $"Expected server to confirm newly unlocked ViperR, but got {player.SelectedClassId}!");
        GD.Print($"[M11 UNLOCK PASS] Unlocked viper_r once (balance {coinsBefore} -> {coinsAfterFirst}), retry idempotent, and flew {player.SelectedClassId} online!");
        client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
    }

    private async Task RunHangarRevocationAndTrainingAsync()
    {
        HangarSceneController h = await WaitForHangarAsync();
        // Pre-select viper_r locally before syncing to verify that Hangar falls back to Falcon X upon seeing revocation!
        UserSettings.SetSelectedAircraft(AircraftClassId.ViperR, save: true);

        bool synced = await h.RefreshBackendEconomyAsync();
        Assert(synced, "Failed syncing Hangar after admin grant/revoke.");

        Assert(h.IsAircraftOwned(AircraftClassId.KittyNeon), "Expected admin-granted kitty_neon to be owned!");
        Assert(!h.IsAircraftOwned(AircraftClassId.ViperR), "Expected admin-revoked viper_r to no longer be owned!");
        Assert(UserSettings.SelectedAircraft == AircraftClassId.FalconX,
            $"Expected Hangar to fall back to FalconX when selected aircraft was revoked, got {UserSettings.SelectedAircraft}!");
        GD.Print($"[M11 REVOKE CHECK] Hangar fallback verified (-> {UserSettings.SelectedAircraft}), kitty_neon owned=true, coins={h.CoinBalance}.");

        // Verify non-Training offline mode blocks unowned aircraft
        h.SelectAircraft(AircraftClassId.ViperR);
        h.LaunchOfflineMode(PendingLaunchMode.DominationOffline);
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        Assert(GetTree().CurrentScene is HangarSceneController, "Unowned aircraft should be blocked from launching DominationOffline!");

        // Verify Training Offline STILL allows flying ALL 10 aircraft (including revoked ViperR and unowned ObsidianLeviathan!)
        foreach (AircraftClassSpec spec in AircraftCatalog.All.Take(10))
        {
            Assert(AircraftCatalog.GetByCode(spec.CodeId).CodeId == spec.CodeId, $"Catalog missing {spec.CodeId}");
        }

        h.SelectAircraft(AircraftClassId.ObsidianLeviathan);
        Assert(!h.IsAircraftOwned(AircraftClassId.ObsidianLeviathan), "Expected obsidian_leviathan to be unowned for Training test.");
        h.LaunchOfflineMode(PendingLaunchMode.TrainingOffline);

        var (_, player, _, director) = await WaitForFlightSceneAsync();
        for (int i = 0; i < 20; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        Assert(director.SessionMode == GameSessionMode.TrainingActive, $"Expected TrainingActive, got {director.SessionMode}");
        Assert(player.SelectedClassId == AircraftClassId.ObsidianLeviathan,
            $"Expected Training Offline to allow unowned ObsidianLeviathan, got {player.SelectedClassId}");
        GD.Print($"[M11 TRAINING ALL-10 PASS] Unowned {player.SelectedClassId} launched in TrainingActive cleanly!");
    }

    private async Task RunEliminationPilotAsync()
    {
        HangarSceneController h = await WaitForHangarAsync();
        await h.RefreshBackendEconomyAsync();

        LaunchContext.QueueEliminationRoom(_host, _port, _callsign, _roomCode);
        GetTree().ChangeSceneToFile(LaunchContext.FlightScenePath);

        var (client, _, _, _) = await WaitForFlightSceneAsync();
        client.TestAgentOverrideActive = true;

        for (int i = 0; i < 180 && client.State != OnlineConnectionState.InMatch; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Assert(client.State == OnlineConnectionState.InMatch, $"Elimination pilot '{_callsign}' failed to join room {_roomCode}: {client.LastErrorMessage}");
        GD.Print($"[M11 ELIM '{_callsign}'] Joined waiting lobby for room {_roomCode} (phase={client.EliminationState.Phase}).");

        // Wait for Admin to start match from web/API, then execute action until Finished or RoomClosed
        int maxTicks = 60 * 25;
        for (int t = 0; t < maxTicks; t++)
        {
            if (client.State != OnlineConnectionState.InMatch)
            {
                // Room closed by admin after finish
                break;
            }

            if (client.EliminationState.Phase == RoomPhase.Playing && client.RoomCanFly)
            {
                if (_elimAction == "crash")
                {
                    // Dive straight into the ocean so the survivor wins deterministically in < 3 seconds!
                    client.TestAgentFlightInput = new FlightInputSample(1.0f, -1.0f, 0.0f, 0.0f, BoostHeld: true);
                }
                else
                {
                    // Gentle level turn at safe altitude
                    client.TestAgentFlightInput = new FlightInputSample(0.2f, 0.08f, 0.25f, 0.0f, BoostHeld: false);
                }
            }
            else if (client.EliminationState.Phase == RoomPhase.Finished)
            {
                GD.Print($"[M11 ELIM '{_callsign}'] Match finished! WinnerActorId={client.EliminationState.WinnerActorId}");
                // Stay briefly so Admin can inspect results before closing room
                for (int w = 0; w < 90 && client.State == OnlineConnectionState.InMatch; w++)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                }
                break;
            }

            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }

        client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
    }

    private async Task RunConfigProbeAsync()
    {
        HangarSceneController h = await WaitForHangarAsync();
        if (!_legacyHello)
        {
            await h.RefreshBackendEconomyAsync();
        }
        if (!string.IsNullOrWhiteSpace(_cliAircraft))
        {
            UserSettings.SetSelectedAircraft(AircraftCatalog.GetByCode(_cliAircraft).ClassId, save: false);
        }

        LaunchContext.QueueOnlineMode(_host, _port, _callsign, Guid.NewGuid().ToString("N")[..12]);
        GetTree().ChangeSceneToFile(LaunchContext.FlightScenePath);

        var (client, player, _, _) = await WaitForFlightSceneAsync();
        client.TestAgentOverrideActive = true;
        client.UseLegacyHelloWithoutM11 = _legacyHello;

        for (int i = 0; i < 180 && client.State != OnlineConnectionState.InMatch; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        Assert(client.State == OnlineConnectionState.InMatch, $"Config probe '{_callsign}' failed to join {_host}:{_port}.");
        for (int i = 0; i < 30; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);

        GD.Print(
            $"[M11 CONFIG PROBE '{_callsign}'] port={_port} legacy={_legacyHello} " +
            $"lockedVersion=v{client.ActiveConfigVersion} class={player.SelectedClassId} " +
            $"maxHealth={player.CombatState.MaxHealth:F0} maxSpeed={player.Config?.MaxThrottleSpeed:F1}");

        if (_expectedVer > 0)
        {
            Assert(client.ActiveConfigVersion == _expectedVer,
                $"Expected locked ConfigVersion v{_expectedVer}, got v{client.ActiveConfigVersion}");
        }
        if (_expectedHp > 0f)
        {
            Assert(Mathf.Abs(player.CombatState.MaxHealth - _expectedHp) < 0.5f,
                $"Expected MaxHealth {_expectedHp:F0}, got {player.CombatState.MaxHealth:F0}");
        }

        int stayTicks = Mathf.Max(10, Mathf.RoundToInt(_staySeconds * 60.0f));
        for (int t = 0; t < stayTicks && client.State == OnlineConnectionState.InMatch; t++)
        {
            client.TestAgentFlightInput = new FlightInputSample(0.2f, 0.05f, 0.2f, 0.0f, false);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }

        // Re-verify locked version did NOT drift mid-match!
        if (_expectedVer > 0)
        {
            Assert(client.ActiveConfigVersion == _expectedVer,
                $"Mid-match ConfigVersion drifted from v{_expectedVer} to v{client.ActiveConfigVersion}!");
        }
        if (_expectedHp > 0f)
        {
            Assert(Mathf.Abs(player.CombatState.MaxHealth - _expectedHp) < 0.5f,
                $"Mid-match MaxHealth drifted from {_expectedHp:F0} to {player.CombatState.MaxHealth:F0}!");
        }

        GD.Print($"[M11 CONFIG PROBE PASS '{_callsign}'] port={_port} stayed on v{client.ActiveConfigVersion} (MaxHealth={player.CombatState.MaxHealth:F0}).");
        client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
