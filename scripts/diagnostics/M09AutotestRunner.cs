using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Settings;
using SkyBattle3D.UI;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Milestone 09 automated headless verification runner (`--autotest-m09 <subtest>`):
/// - `aircraft`: Verifies aircraft models, stats, persistence, and [Q] skills/cooldowns.
/// - `ffa`: Verifies Free for All mode (8 independent pilots, weapon kill scoring, crash 0-point rule, score/time win, replay & Hangar return).
/// - `tdm`: Verifies Team Deathmatch 4v4 mode (team spawns/respawns, friendly-fire immunity, team kill scoring, crash 0-point rule, replay & Hangar return).
/// - `survival`: Verifies Survival wave mode (wave escalation, single life, run ends on weapon kill AND on crash, WavesCleared result, replay & Hangar return).
/// </summary>
public partial class M09AutotestRunner : Node
{
    private PlayerAircraft? _player;
    private CombatSimulation? _combatSim;
    private TrainingDirector? _director;
    private FlightHud? _hud;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        int idx = Array.IndexOf(args, "--autotest-m09");
        if (idx < 0)
        {
            SetProcess(false);
            SetPhysicsProcess(false);
            return;
        }

        string subtest = idx + 1 < args.Length ? args[idx + 1].Trim().ToLowerInvariant() : "aircraft";
        _ = RunSubtestAsync(subtest);
    }

    private async Task RunSubtestAsync(string subtest)
    {
        await WaitPhysicsFrames(4);

        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _director = GetNodeOrNull<TrainingDirector>("../TrainingDirector");
        _hud = GetNodeOrNull<FlightHud>("../FlightHud");

        try
        {
            Assert(_player != null && _combatSim != null && _director != null && _hud != null,
                "Missing core scene nodes in FlightTestScene.");

            switch (subtest)
            {
                case "aircraft":
                    await VerifyAircraftClassesAndSkillsAsync();
                    UserSettings.SetSelectedAircraft(AircraftClassId.FalconX, save: true);
                    GD.Print($"[M09-AUTOTEST] PASS ({subtest})");
                    GetTree().Quit(0);
                    break;
                case "ffa":
                    await VerifyFreeForAllModeAsync();
                    break;
                case "tdm":
                    await VerifyTeamDeathmatchModeAsync();
                    break;
                case "survival":
                    await VerifySurvivalModeAsync();
                    break;
                default:
                    throw new InvalidOperationException($"Unknown --autotest-m09 subtest '{subtest}'.");
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[M09-AUTOTEST] FAIL ({subtest}): {ex.Message}\n{ex.StackTrace}");
            if (IsInsideTree()) GetTree().Quit(1);
        }
    }

    private async Task VerifyAircraftClassesAndSkillsAsync()
    {
        GD.Print($"[M09-AUTOTEST] === Testing {AircraftCatalog.All.Count} aircraft, models, stats & [Q] abilities ===");
        AircraftVisuals? visuals = _player!.GetNodeOrNull<AircraftVisuals>("VisualRoot");
        Assert(visuals != null, "PlayerAircraft VisualRoot missing.");

        var boundsByClass = new Dictionary<AircraftClassId, Vector3>();

        foreach (AircraftClassSpec spec in AircraftCatalog.All)
        {
            UserSettings.SetSelectedAircraft(spec.ClassId, save: true);
            await WaitPhysicsFrames(2);

            Assert(_player.SelectedClassId == spec.ClassId, $"Player class did not update to {spec.ClassId}");
            Assert(_player.Config != null && _player.Config.DisplayName == spec.DisplayName,
                $"FlightConfig DisplayName mismatch for {spec.DisplayName}");
            Assert(Mathf.IsEqualApprox(_player.CombatState.MaxHealth, spec.MaxHealth, 0.1f),
                $"MaxHealth mismatch for {spec.DisplayName}");
            Assert(Mathf.IsEqualApprox(_player.CombatState.MaxShield, spec.MaxShield, 0.1f),
                $"MaxShield mismatch for {spec.DisplayName}");
            Assert(_player.CombatState.MaxMissileCharges == spec.MaxMissileCharges,
                $"MaxMissileCharges mismatch for {spec.DisplayName}");
            Assert(_player.CombatState.AbilityKind == spec.AbilityKind,
                $"AbilityKind mismatch for {spec.DisplayName}");
            Assert(visuals!.CurrentClassId == spec.ClassId && visuals.LoadedMeshCount > 0,
                $"Visual mesh missing for {spec.DisplayName} (meshes={visuals.LoadedMeshCount})");

            if (spec.ImportedModelPath != null)
            {
                Node? model = visuals.GetActiveMeshRoot();
                Assert(model?.SceneFilePath == spec.ImportedModelPath, $"GLB was not instantiated for {spec.DisplayName}.");
                Node3D pivot = visuals.GetNode<Node3D>("ModelPivot");
                Node3D? leftMount = (model!.FindChild("EngineMount_L", owned: false)
                    ?? model.FindChild("EngineMount_L0", owned: false)
                    ?? model.FindChild("EngineMount_L_0", owned: false)) as Node3D;
                Assert(leftMount != null && pivot.GetNode<Node3D>("ThrusterLeft").Position.IsEqualApprox(pivot.ToLocal(leftMount.GlobalPosition)),
                    $"Exhaust effect is off the engine mount for {spec.DisplayName}.");
                if (spec.ClassId == AircraftClassId.KittyNeon)
                {
                    Assert(pivot.HasNode("EngineMount_L_1_Plasma") && pivot.HasNode("EngineMount_R_1_Plasma"),
                        "Pink Phantom is missing its outer pair of plasma engines.");
                    visuals.UpdateVisualState(1, true, 0, 0, 0.016f);
                    Assert(pivot.GetNode<Node3D>("ThrusterLeft").Scale.IsEqualApprox(
                        pivot.GetNode<Node3D>("EngineMount_L_1_Plasma").Scale),
                        "Pink Phantom engines did not boost together.");
                }
                UserSettings.ReloadFromDisk();
                Assert(UserSettings.SelectedAircraft == spec.ClassId, $"Aircraft selection was not restored for {spec.DisplayName}.");
            }

            boundsByClass[spec.ClassId] = visuals.LocalVisualBounds.Size;
            GD.Print($"[M09-AUTOTEST] Class={spec.DisplayName} Meshes={visuals.LoadedMeshCount} Bounds={visuals.LocalVisualBounds.Size} HP={spec.MaxHealth} Shield={spec.MaxShield} Speed={spec.MaxThrottleSpeed}/{spec.BoostMaxSpeed} Skill={spec.AbilityName}");
        }

        // Ensure procedural silhouettes have distinct geometry dimensions
        Assert(!boundsByClass[AircraftClassId.ViperR].IsEqualApprox(boundsByClass[AircraftClassId.TitanG]),
            "Viper R and Titan G bounds should be distinct.");
        Assert(!boundsByClass[AircraftClassId.TitanG].IsEqualApprox(boundsByClass[AircraftClassId.PhantomV]),
            "Titan G and Phantom V bounds should be distinct.");

        // Place player safely high over open water for clean [Q] skill & cooldown tests
        _director!.StartFreeFlight(captureMouse: false);
        _player.ExternalInputOverrideActive = true;
        _player.ExternalInputSample = new FlightInputSample(0.5f, 0.0f, 0.0f, 0.0f, false);

        // 1. FALCON X — Energy Shield (+160 Shield + 50% damage reduction, 14s CD)
        UserSettings.SetSelectedAircraft(AircraftClassId.FalconX, save: false);
        _player.SetSpawnTransform(new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 200.0f)));
        _player.ResetToSpawn("Test Falcon X");
        _player.CombatState.InvulnerableTimer = 0.0f;
        _player.CombatState.Shield = 80.0f;
        _player.CombatState.TimeSinceLastHit = 0.0f;

        Assert(_combatSim!.TryActivateAbility(_player.ActorId), "Falcon X [Q] failed to activate.");
        Assert(Mathf.IsEqualApprox(_player.CombatState.Shield, 240.0f, 1.0f), $"Expected shield ~240, got {_player.CombatState.Shield}");
        Assert(_player.CombatState.IsShieldOvercharged, "Falcon X should have IsShieldOvercharged=true.");
        Assert(!_combatSim.TryActivateAbility(_player.ActorId), "Falcon X [Q] must reject activation while on cooldown.");
        Assert(_player.CombatState.AbilityCooldownTimer > 13.5f, "Falcon X cooldown timer not set to 14s.");

        // 2. VIPER R — Hyper Dash (1.38x BoostMaxSpeed surge + +35 Boost + lock break, 11s CD)
        UserSettings.SetSelectedAircraft(AircraftClassId.ViperR, save: false);
        _player.SetSpawnTransform(new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 200.0f)));
        _player.ResetToSpawn("Test Viper R");
        _player.State.BoostEnergy = 40.0f;
        _player.ExternalInputSample = new FlightInputSample(1.0f, 0.0f, 0.0f, 0.0f, false);

        Assert(_combatSim.TryActivateAbility(_player.ActorId), "Viper R [Q] failed to activate.");
        Assert(_player.CombatState.IsHyperDashing, "Viper R should have IsHyperDashing=true.");
        await WaitPhysicsFrames(75); // ~1.25s of Hyper Dash acceleration
        Assert(_player.State.BoostEnergy > 65.0f, $"Viper R did not receive +35 Boost grant (got {_player.State.BoostEnergy:F1}).");
        Assert(_player.State.CurrentSpeed > 295.0f, $"Viper R Hyper Dash speed too low: {_player.State.CurrentSpeed:F1} m/s");
        Assert(_player.CombatState.AbilityCooldownTimer > 9.0f, "Viper R cooldown timer did not count from 11s.");
        GD.Print($"[M09-AUTOTEST] Viper R Hyper Dash peak speed verified: {_player.State.CurrentSpeed:F1} m/s ({_player.State.CurrentSpeed * 3.6f:F0} km/h)");

        // 3. TITAN G — Heavy Barrage (6 twin salvos = 12 heavy 92-dmg shells over ~1.1s, 12.5s CD)
        UserSettings.SetSelectedAircraft(AircraftClassId.TitanG, save: false);
        _player.SetSpawnTransform(new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 200.0f)));
        _player.ResetToSpawn("Test Titan G");
        _player.CombatState.ShotsFired = 0;
        _player.ExternalInputSample = new FlightInputSample(0.0f, 0.0f, 0.0f, 0.0f, false);

        Assert(_combatSim.TryActivateAbility(_player.ActorId), "Titan G [Q] failed to activate.");
        Assert(_player.CombatState.IsHeavyBarrageActive, "Titan G should have IsHeavyBarrageActive=true.");
        await WaitPhysicsFrames(72); // 1.2s -> all 6 salvos (12 rounds) must have fired
        Assert(_player.CombatState.ShotsFired == 12, $"Titan G Heavy Barrage expected 12 heavy shells, fired {_player.CombatState.ShotsFired}.");
        Assert(_player.CombatState.BarrageSalvosRemaining == 0, "Titan G BarrageSalvosRemaining should reach 0.");
        GD.Print($"[M09-AUTOTEST] Titan G Heavy Barrage verified: {_player.CombatState.ShotsFired} heavy shells fired.");

        // 4. PHANTOM V — Radar Stealth (breaks lock >160m & blocks radar lock acquisition >160m, 14s CD)
        UserSettings.SetSelectedAircraft(AircraftClassId.PhantomV, save: false);
        _player.SetSpawnTransform(new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 200.0f)));
        _player.ResetToSpawn("Test Phantom V");

        // Spawn a stationary test enemy bot 420m behind player, pointing directly at player (-Z toward +Z? Let's place bot at Z=620 facing -Z toward Z=200!)
        BotAircraft? seekerBot = _director.SpawnBot(
            actorId: 901,
            callsign: "Seeker-Test",
            spawnPos: new Vector3(0.0f, 220.0f, 620.0f),
            patrolCenter: new Vector3(0.0f, 220.0f, 200.0f),
            allowAttack: false);
        Assert(seekerBot != null, "Failed to spawn Seeker-Test bot.");
        seekerBot!.SetPhysicsProcess(false);
        seekerBot.GlobalTransform = new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 620.0f));
        _player.SetPhysicsProcess(false);
        _player.GlobalTransform = new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 200.0f));

        // Before stealth: seekerBot at 420m acquires lock on Phantom V
        await WaitPhysicsFrames(25);
        Assert(seekerBot.CombatState.CandidateTargetId == _player.ActorId && seekerBot.CombatState.LockProgress01 > 0.2f,
            $"Seeker should lock uncloaked Phantom V at 420m (cand={seekerBot.CombatState.CandidateTargetId}, lock={seekerBot.CombatState.LockProgress01:F2}).");

        // Activate Radar Stealth [Q]: lock must break immediately and stay unable to re-acquire at 420m!
        Assert(_combatSim.TryActivateAbility(_player.ActorId), "Phantom V [Q] failed to activate.");
        Assert(_player.CombatState.IsStealthCloaked, "Phantom V should be IsStealthCloaked=true.");
        Assert(seekerBot.CombatState.CandidateTargetId == -1 && seekerBot.CombatState.LockProgress01 <= 0.001f,
            "Phantom V Radar Stealth failed to break enemy lock at 420m.");

        await WaitPhysicsFrames(20);
        Assert(seekerBot.CombatState.CandidateTargetId == -1,
            "Enemy re-acquired lock on cloaked Phantom V beyond 160m!");

        // Within visual range (<160m, e.g. 120m), lock can still acquire
        seekerBot.GlobalTransform = new Transform3D(Basis.Identity, new Vector3(0.0f, 220.0f, 320.0f));
        await WaitPhysicsFrames(20);
        Assert(seekerBot.CombatState.CandidateTargetId == _player.ActorId && seekerBot.CombatState.LockProgress01 > 0.1f,
            "Enemy should be able to acquire visual lock within <160m.");

        _player.SetPhysicsProcess(true);
        _player.ExternalInputOverrideActive = false;
        _director.ClearSpawnedBots();
        GD.Print("[M09-AUTOTEST] Phantom V Radar Stealth (break >160m + prevent >160m + allow <160m) verified!");
    }

    private async Task VerifyFreeForAllModeAsync()
    {
        GD.Print("[M09-AUTOTEST] === Testing Mode 1: Free for All (FFA) ===");
        UserSettings.SetSelectedAircraft(AircraftClassId.ViperR, save: false);
        _director!.StartFreeForAllMatch(captureMouse: false, customTargetScore: 3, customDurationSeconds: 180.0f);
        await WaitPhysicsFrames(4);

        Assert(_director.SessionMode == GameSessionMode.FreeForAllActive, "FFA did not enter FreeForAllActive.");
        Assert(_director.ActiveBotCount == 7, $"FFA expected 7 enemy bots, got {_director.ActiveBotCount}.");
        Assert(_combatSim!.Actors.Count == 8, $"FFA expected 8 total combat actors, got {_combatSim.Actors.Count}.");

        // Verify all 8 pilots have unique TeamIds so everyone fights everyone
        HashSet<int> teamIds = new();
        foreach (ICombatActor a in _combatSim.Actors.Values)
        {
            Assert(teamIds.Add(a.TeamId), $"Duplicate TeamId {a.TeamId} in FFA!");
        }
        Assert(teamIds.Count == 8, "Expected 8 unique TeamIds in FFA.");

        // 1. Verify bot-vs-bot weapon kill awards +1 to killer bot
        BotAircraft bot0 = _director.SpawnedBots[0];
        BotAircraft bot1 = _director.SpawnedBots[1];
        bot0.SetPhysicsProcess(false);
        bot1.SetPhysicsProcess(false);
        bot0.CombatState.InvulnerableTimer = 0.0f;
        bot1.CombatState.InvulnerableTimer = 0.0f;
        bot1.CombatState.Shield = 0.0f;
        bot1.CombatState.Health = 20.0f;

        Vector3 safeAir = new(0.0f, 260.0f, -920.0f);
        bot0.GlobalTransform = new Transform3D(Basis.Identity, safeAir + new Vector3(0, 0, 35.0f));
        bot1.GlobalTransform = new Transform3D(Basis.Identity, safeAir);
        Assert(_combatSim.TryFireGun(bot0.ActorId), "Bot0 failed to fire gun in FFA.");
        await WaitPhysicsFrames(6);
        Assert(!bot1.CombatState.IsAlive, "Bot1 should be destroyed by Bot0 gun.");
        Assert(_director.GetFfaScore(bot0.ActorId) == 1, $"Bot0 FFA score should be 1, got {_director.GetFfaScore(bot0.ActorId)}.");

        // 2. Verify M07 crash rule in FFA: water crash costs 1 life (Deaths++), awards 0 points, and auto-respawns!
        _player!.ExternalInputOverrideActive = true;
        _player.ExternalInputSample = new FlightInputSample(0.0f, 0.0f, 0.0f, 0.0f, false);
        int deathsBefore = _player.CombatState.Deaths;
        _player.GlobalPosition = new Vector3(0.0f, 0.2f, -400.0f);
        await WaitPhysicsFrames(3);
        Assert(!_player.CombatState.IsAlive && _player.CombatState.Deaths == deathsBefore + 1,
            "Player water crash in FFA must cost 1 life.");
        Assert(_director.GetFfaScore(_player.ActorId) == 0 && _director.GetFfaScore(bot0.ActorId) == 1,
            "Water crash in FFA must award 0 kill points.");

        // Wait for 2.4s respawn
        await WaitPhysicsFrames(155);
        Assert(_player.CombatState.IsAlive, "Player should auto-respawn in FFA after crash.");

        // 3. Verify aircraft-to-aircraft collision in FFA: destroys both, +1 Death each, 0 points!
        BotAircraft bot2 = _director.SpawnedBots[2];
        BotAircraft bot3 = _director.SpawnedBots[3];
        int b2Deaths = bot2.CombatState.Deaths;
        int b3Deaths = bot3.CombatState.Deaths;
        bot2.SetPhysicsProcess(true);
        bot3.SetPhysicsProcess(true);
        bot2.GlobalTransform = new Transform3D(Basis.LookingAt(Vector3.Forward, Vector3.Up), new Vector3(200.0f, 250.0f, -500.0f));
        bot3.GlobalTransform = new Transform3D(Basis.LookingAt(Vector3.Back, Vector3.Up), new Vector3(200.0f, 250.0f, -512.0f));
        bot2.Flight.Reset(bot2.Config, bot2.GlobalBasis, 250.0f);
        bot3.Flight.Reset(bot3.Config, bot3.GlobalBasis, 250.0f);
        await WaitPhysicsFrames(12);
        Assert(bot2.CombatState.Deaths == b2Deaths + 1 && bot3.CombatState.Deaths == b3Deaths + 1,
            "Aircraft-to-aircraft collision in FFA must cost 1 life for both planes.");
        Assert(_director.GetFfaScore(bot2.ActorId) == 0 && _director.GetFfaScore(bot3.ActorId) == 0,
            "Aircraft-to-aircraft collision in FFA must award 0 points.");

        // 4. Score 3 weapon kills with Player to hit FfaTargetScore (3) and win!
        _player.SetPhysicsProcess(false);
        for (int k = 0; k < 3; k++)
        {
            BotAircraft victim = _director.SpawnedBots[4 + k];
            victim.SetPhysicsProcess(false);
            victim.CombatState.InvulnerableTimer = 0.0f;
            victim.CombatState.Shield = 0.0f;
            victim.CombatState.Health = 15.0f;
            Vector3 shotSpot = new(-250.0f - k * 40.0f, 270.0f, -800.0f);
            _player.GlobalTransform = new Transform3D(Basis.Identity, shotSpot + new Vector3(0, 0, 30.0f));
            victim.GlobalTransform = new Transform3D(Basis.Identity, shotSpot);
            _player.CombatState.GunCooldownTimer = 0.0f;
            Assert(_combatSim.TryFireGun(_player.ActorId), $"Player failed to fire gun on FFA kill #{k + 1}.");
            await WaitPhysicsFrames(6);
        }

        Assert(_director.SessionMode == GameSessionMode.FreeForAllCompleted,
            $"FFA should complete on reaching target score 3 (mode={_director.SessionMode}).");
        Assert(_hud!.IsResultModalVisible, "FFA Result modal must be visible on completion.");
        _director.GetFfaStanding(out int pScore, out int pRank, out _, out _, out _, out bool tie);
        Assert(pScore == 3 && pRank == 1 && !tie, $"Expected Player #1 with 3 pts, got score={pScore}, rank={pRank}, tie={tie}.");

        // 5. Verify Replay resets scores & timer, and verify Time-Limit completion!
        _player.SetPhysicsProcess(true);
        _player.ExternalInputOverrideActive = false;
        _director.StartFreeForAllMatch(captureMouse: false, customTargetScore: 15, customDurationSeconds: 5.0f);
        await WaitPhysicsFrames(2);
        Assert(_director.SessionMode == GameSessionMode.FreeForAllActive && !_hud.IsResultModalVisible,
            "FFA Replay failed to restart active match.");
        Assert(_director.GetFfaScore(_player.ActorId) == 0, "FFA Replay failed to reset player score to 0.");

        // Fast-forward 5s timer
        await WaitPhysicsFrames(310);
        Assert(_director.SessionMode == GameSessionMode.FreeForAllCompleted && _hud.IsResultModalVisible,
            "FFA did not end cleanly when match timer reached 0.");

        // 6. Verify Return to Hangar transition
        SceneTree tree = GetTree();
        LaunchContext.SuppressCliRoutingOnce = true;
        _director.ReturnToHangar();
        await WaitForHangarTransitionAsync(tree);
        GD.Print("[M09-AUTOTEST] Mode 1 Free for All (8 pilots, weapon scoring, crash 0-pt, score/time win, replay & Hangar return) verified!");
        UserSettings.SetSelectedAircraft(AircraftClassId.FalconX, save: true);
        GD.Print("[M09-AUTOTEST] PASS (ffa)");
        tree.Quit(0);
    }

    private async Task VerifyTeamDeathmatchModeAsync()
    {
        GD.Print("[M09-AUTOTEST] === Testing Mode 2: Team Deathmatch (TDM 4v4) ===");
        UserSettings.SetSelectedAircraft(AircraftClassId.TitanG, save: false);
        _director!.StartTeamDeathmatchMatch(captureMouse: false, customTargetScore: 2, customDurationSeconds: 180.0f);
        await WaitPhysicsFrames(4);

        Assert(_director.SessionMode == GameSessionMode.TeamDeathmatchActive, "TDM did not enter TeamDeathmatchActive.");
        Assert(_director.ActiveBotCount == 7, $"TDM expected 7 bots (3 Blue + 4 Red), got {_director.ActiveBotCount}.");

        List<BotAircraft> blueBots = _director.SpawnedBots.Where(b => b.BotTeamId == SkyBattle3D.Domination.DominationSimulation.TeamBlue).ToList();
        List<BotAircraft> redBots = _director.SpawnedBots.Where(b => b.BotTeamId == SkyBattle3D.Domination.DominationSimulation.TeamRed).ToList();
        Assert(blueBots.Count == 3 && redBots.Count == 4, $"TDM team split invalid: Blue={blueBots.Count}, Red={redBots.Count}.");
        Assert(_player!.GlobalPosition.X < -600.0f && redBots[0].GlobalPosition.X > 600.0f,
            $"TDM spawns should be separated West (Blue) vs East (Red): PlayerX={_player.GlobalPosition.X:F0}, RedX={redBots[0].GlobalPosition.X:F0}");

        // 1. Friendly-fire immunity: Player shooting Blue ally deals 0 damage & 0 score
        _player.SetPhysicsProcess(false);
        BotAircraft ally = blueBots[0];
        ally.SetPhysicsProcess(false);
        ally.CombatState.InvulnerableTimer = 0.0f;
        float allyTotalBefore = ally.CombatState.Health + ally.CombatState.Shield;
        Vector3 ffPos = new(-200.0f, 260.0f, -900.0f);
        _player.GlobalTransform = new Transform3D(Basis.Identity, ffPos + new Vector3(0, 0, 28.0f));
        ally.GlobalTransform = new Transform3D(Basis.Identity, ffPos);
        _combatSim!.TryFireGun(_player.ActorId);
        await WaitPhysicsFrames(6);
        Assert(Mathf.IsEqualApprox(ally.CombatState.Health + ally.CombatState.Shield, allyTotalBefore, 0.5f),
            "Friendly fire must deal 0 damage in TDM.");
        Assert(_director.TdmBlueScore == 0 && _director.TdmRedScore == 0, "Friendly fire must award 0 team points.");

        // 2. Crash rule in TDM: Red bot crashing into water costs 1 life (Deaths++), awards 0 points to Blue, and respawns at Red East spawn!
        BotAircraft redCrasher = redBots[0];
        int redDeaths = redCrasher.CombatState.Deaths;
        redCrasher.SetPhysicsProcess(true);
        redCrasher.GlobalPosition = new Vector3(300.0f, 0.2f, -400.0f);
        await WaitPhysicsFrames(3);
        Assert(!redCrasher.CombatState.IsAlive && redCrasher.CombatState.Deaths == redDeaths + 1,
            "Red water crash in TDM must cost 1 life.");
        Assert(_director.TdmBlueScore == 0 && _director.TdmRedScore == 0,
            "Water crash in TDM must award 0 team points.");
        await WaitPhysicsFrames(155);
        Assert(redCrasher.CombatState.IsAlive && redCrasher.GlobalPosition.X > 600.0f,
            $"Red bot must respawn at East team spawn in TDM (X={redCrasher.GlobalPosition.X:F0}).");

        // 3. Red bot weapon kill on Blue ally awards +1 to Red Team
        BotAircraft redShooter = redBots[1];
        redShooter.SetPhysicsProcess(false);
        redShooter.CombatState.GunCooldownTimer = 0.0f;
        ally.CombatState.InvulnerableTimer = 0.0f;
        ally.CombatState.Shield = 0.0f;
        ally.CombatState.Health = 15.0f;
        Vector3 duelPos = new(140.0f, 260.0f, -900.0f);
        redShooter.GlobalTransform = new Transform3D(Basis.Identity, duelPos + new Vector3(0, 0, 30.0f));
        ally.GlobalTransform = new Transform3D(Basis.Identity, duelPos);
        Assert(_combatSim.TryFireGun(redShooter.ActorId), "Red shooter failed to fire.");
        await WaitPhysicsFrames(6);
        Assert(_director.TdmRedScore == 1, $"Expected Red score=1, got {_director.TdmRedScore}.");

        // 4. Player scores 2 weapon kills on Red enemies to reach TdmTargetScore (2) -> BlueVictory!
        for (int k = 0; k < 2; k++)
        {
            BotAircraft target = redBots[2 + k];
            target.SetPhysicsProcess(false);
            target.CombatState.InvulnerableTimer = 0.0f;
            target.CombatState.Shield = 0.0f;
            target.CombatState.Health = 15.0f;
            Vector3 shotSpot = new(-120.0f - k * 50.0f, 270.0f, -820.0f);
            _player.GlobalTransform = new Transform3D(Basis.Identity, shotSpot + new Vector3(0, 0, 28.0f));
            target.GlobalTransform = new Transform3D(Basis.Identity, shotSpot);
            _player.CombatState.GunCooldownTimer = 0.0f;
            Assert(_combatSim.TryFireGun(_player.ActorId), $"Player gun failed on TDM kill #{k + 1}.");
            await WaitPhysicsFrames(6);
        }

        Assert(_director.SessionMode == GameSessionMode.TeamDeathmatchCompleted, "TDM did not complete at target score 2.");
        Assert(_director.TdmOutcome == SkyBattle3D.Domination.MatchOutcome.BlueVictory, $"Expected BlueVictory, got {_director.TdmOutcome}.");
        Assert(_hud!.IsResultModalVisible, "TDM Result modal must be visible.");

        // 5. Verify Replay + Time-limit Draw resolution + Return to Hangar
        _player.SetPhysicsProcess(true);
        _director.StartTeamDeathmatchMatch(captureMouse: false, customTargetScore: 25, customDurationSeconds: 2.0f);
        await WaitPhysicsFrames(2);
        Assert(_director.SessionMode == GameSessionMode.TeamDeathmatchActive && _director.TdmBlueScore == 0 && _director.TdmRedScore == 0,
            "TDM Replay failed to reset scores.");
        await WaitPhysicsFrames(130);
        Assert(_director.SessionMode == GameSessionMode.TeamDeathmatchCompleted && _hud.IsResultModalVisible,
            "TDM did not end cleanly when timer reached 0.");

        SceneTree tree = GetTree();
        LaunchContext.SuppressCliRoutingOnce = true;
        _director.ReturnToHangar();
        await WaitForHangarTransitionAsync(tree);
        GD.Print("[M09-AUTOTEST] Mode 2 Team Deathmatch (4v4 spawns/respawns, friendly-fire immunity, team scoring, crash 0-pt, replay & Hangar return) verified!");
        UserSettings.SetSelectedAircraft(AircraftClassId.FalconX, save: true);
        GD.Print("[M09-AUTOTEST] PASS (tdm)");
        tree.Quit(0);
    }

    private async Task VerifySurvivalModeAsync()
    {
        GD.Print("[M09-AUTOTEST] === Testing Mode 3: Survival (Wave-based, 1 Life) ===");
        UserSettings.SetSelectedAircraft(AircraftClassId.PhantomV, save: false);
        _director!.StartSurvivalMatch(captureMouse: false, customBreatherSeconds: 0.25f);
        await WaitPhysicsFrames(4);

        Assert(_director.SessionMode == GameSessionMode.SurvivalActive, "Survival did not enter SurvivalActive.");
        Assert(_director.SurvivalCurrentWave == 1 && _director.SurvivalWavesCleared == 0, "Survival Wave 1 initial counters invalid.");
        Assert(_director.ActiveBotCount == 2, $"Survival Wave 1 expected 2 bots, got {_director.ActiveBotCount}.");
        Assert(!_player!.CombatState.AllowAutoRespawn, "Player must have AllowAutoRespawn=false in Survival.");
        float wave1Disp = _director.SpawnedBots[0].AimDispersionDegrees;
        float wave1Throttle = _director.SpawnedBots[0].CruiseThrottleCap;

        // Clear Wave 1 (2 bots) -> Wave 2 (3 bots, harder)
        _player.SetPhysicsProcess(false);
        await EliminateAllCurrentWaveBotsAsync();
        await WaitPhysicsFrames(24);
        Assert(_director.SurvivalWavesCleared == 1 && _director.SurvivalCurrentWave == 2,
            $"Expected Wave 2 after clearing Wave 1 (cleared={_director.SurvivalWavesCleared}, cur={_director.SurvivalCurrentWave}).");
        Assert(_director.ActiveBotCount == 3, $"Survival Wave 2 expected 3 bots, got {_director.ActiveBotCount}.");
        Assert(_director.SpawnedBots[0].AimDispersionDegrees < wave1Disp && _director.SpawnedBots[0].CruiseThrottleCap > wave1Throttle,
            "Survival Wave 2 bots must escalate in accuracy and speed.");

        // Clear Wave 2 (3 bots) -> Wave 3 (4 bots, includes Titan G)
        await EliminateAllCurrentWaveBotsAsync();
        await WaitPhysicsFrames(24);
        Assert(_director.SurvivalWavesCleared == 2 && _director.SurvivalCurrentWave == 3,
            $"Expected Wave 3 after clearing Wave 2 (cleared={_director.SurvivalWavesCleared}, cur={_director.SurvivalCurrentWave}).");
        Assert(_director.ActiveBotCount == 4, $"Survival Wave 3 expected 4 bots, got {_director.ActiveBotCount}.");
        Assert(_director.SpawnedBots.Any(b => b.BotClassId == AircraftClassId.TitanG),
            "Survival Wave 3 should introduce heavy Titan G bots.");

        // 1. Verify CRASH ends Survival immediately (no respawn!) and preserves WavesCleared=2
        _player.SetPhysicsProcess(true);
        _player.ExternalInputOverrideActive = true;
        _player.ExternalInputSample = new FlightInputSample(0.0f, 0.0f, 0.0f, 0.0f, false);
        _player.GlobalPosition = new Vector3(0.0f, 0.2f, 200.0f);
        await WaitPhysicsFrames(4);
        Assert(_director.SessionMode == GameSessionMode.SurvivalCompleted && _hud!.IsResultModalVisible,
            "Water crash in Survival must immediately end the run and open Result modal.");
        Assert(_director.SurvivalWavesCleared == 2, $"Expected SurvivalWavesCleared=2, got {_director.SurvivalWavesCleared}.");
        Assert(!_player.CombatState.IsAlive, "Player must remain destroyed on Survival end.");

        // 2. Verify Replay resets to Wave 1 (WavesCleared=0), then verify BOT WEAPON KILL also ends Survival immediately!
        _director.StartSurvivalMatch(captureMouse: false, customBreatherSeconds: 0.25f);
        await WaitPhysicsFrames(4);
        Assert(_director.SessionMode == GameSessionMode.SurvivalActive && _director.SurvivalWavesCleared == 0 && _director.SurvivalCurrentWave == 1 && _player.CombatState.IsAlive,
            "Survival Replay failed to reset cleanly to Wave 1.");

        BotAircraft killer = _director.SpawnedBots[0];
        killer.SetPhysicsProcess(false);
        _player.SetPhysicsProcess(false);
        _player.CombatState.InvulnerableTimer = 0.0f;
        _player.CombatState.Shield = 0.0f;
        _player.CombatState.Health = 15.0f;
        Vector3 killSpot = new(0.0f, 240.0f, -300.0f);
        killer.GlobalTransform = new Transform3D(Basis.Identity, killSpot + new Vector3(0, 0, 28.0f));
        _player.GlobalTransform = new Transform3D(Basis.Identity, killSpot);
        killer.CombatState.GunCooldownTimer = 0.0f;
        Assert(_combatSim!.TryFireGun(killer.ActorId), "Survival bot failed to fire at player.");
        await WaitPhysicsFrames(6);
        Assert(_director.SessionMode == GameSessionMode.SurvivalCompleted && _hud!.IsResultModalVisible,
            "Bot weapon kill in Survival must immediately end the run and open Result modal.");
        Assert(_director.SurvivalWavesCleared == 0, "SurvivalWavesCleared should be 0 when eliminated in Wave 1.");

        // 3. Verify Return to Hangar
        _player.SetPhysicsProcess(true);
        _player.ExternalInputOverrideActive = false;
        SceneTree tree = GetTree();
        LaunchContext.SuppressCliRoutingOnce = true;
        _director.ReturnToHangar();
        await WaitForHangarTransitionAsync(tree);
        GD.Print("[M09-AUTOTEST] Mode 3 Survival (wave escalation, crash run-end, bot-kill run-end, WavesCleared, replay & Hangar return) verified!");
        UserSettings.SetSelectedAircraft(AircraftClassId.FalconX, save: true);
        GD.Print("[M09-AUTOTEST] PASS (survival)");
        tree.Quit(0);
    }

    private async Task EliminateAllCurrentWaveBotsAsync()
    {
        List<BotAircraft> snapshot = _director!.SpawnedBots.ToList();
        for (int i = 0; i < snapshot.Count; i++)
        {
            BotAircraft b = snapshot[i];
            if (!IsInstanceValid(b) || !b.CombatState.IsAlive) continue;
            b.SetPhysicsProcess(false);
            b.CombatState.InvulnerableTimer = 0.0f;
            b.CombatState.Shield = 0.0f;
            b.CombatState.Health = 15.0f;
            Vector3 spot = new(-160.0f + i * 70.0f, 250.0f, -620.0f);
            _player!.GlobalTransform = new Transform3D(Basis.Identity, spot + new Vector3(0, 0, 28.0f));
            b.GlobalTransform = new Transform3D(Basis.Identity, spot);
            _player.CombatState.GunCooldownTimer = 0.0f;
            Assert(_combatSim!.TryFireGun(_player.ActorId), $"Failed to shoot Survival bot {b.DisplayName}.");
            await WaitPhysicsFrames(6);
        }
    }

    private static async Task WaitForHangarTransitionAsync(SceneTree tree)
    {
        for (int i = 0; i < 60; i++)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (tree.CurrentScene?.Name == "HangarScene")
            {
                return;
            }
        }
        throw new InvalidOperationException($"Expected transition back to HangarScene, current={tree.CurrentScene?.Name}");
    }

    private async Task WaitPhysicsFrames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
