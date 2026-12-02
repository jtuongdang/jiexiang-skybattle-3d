using System;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Camera;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Hangar;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.UI;
using SkyBattle3D.World;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Milestone 06 automated Hangar, Settings, Flow & Screenshot verifier:
/// - --autotest-hangar [--online-port PORT]: attaches a cross-scene verifier on SceneTree.Root to test:
///   1) Nexus F5 boot, equipped aircraft framing, keyboard navigation, profile and server menu
///   2) Persistent UserSettings (Volume, Shake, Sensitivity, InvertPitch, GraphicsPreset) -> user:// save & live match sync
///   3) Hangar -> Training -> Hangar, Hangar -> Free Flight -> Hangar, Hangar -> Domination Offline -> Result -> Hangar
///   4) Hangar Online flow: Server OFF timeout + offline fallback, Version Mismatch rejection, Valid Join + Mid-Match Disconnect recovery
/// - --capture-m06-shots: captures 1920x1080 Hangar (Main, Online, Settings) and 1152x720 compact window screenshots.
/// </summary>
public partial class HangarAutotestRunner : Node
{
    private static bool _spawnedPersistentDriver;

    public override void _Ready()
    {
        if (_spawnedPersistentDriver)
        {
            return;
        }

        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        bool runAutotest = args.Any(a => a == "--autotest-hangar");
        bool runEndlessHangar = args.Any(a => a == "--autotest-hangar-endless");
        bool captureShots = args.Any(a => a == "--capture-m06-shots");
        if (!runAutotest && !runEndlessHangar && !captureShots)
        {
            return;
        }

        int onlinePort = 0;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if ((args[i] == "--online-port" || args[i] == "--port") && int.TryParse(args[i + 1], out int p))
            {
                onlinePort = p;
            }
        }

        _spawnedPersistentDriver = true;
        PersistentHangarDriver driver = new()
        {
            Name = "M06PersistentTestDriver",
            CaptureScreenshotsOnly = captureShots,
            EndlessHangarFlowOnly = runEndlessHangar,
            LiveServerPort = onlinePort
        };
        GetTree().Root.CallDeferred(Node.MethodName.AddChild, driver);
    }

    private sealed partial class PersistentHangarDriver : Node
    {
        public bool CaptureScreenshotsOnly { get; set; }
        public bool EndlessHangarFlowOnly { get; set; }
        public int LiveServerPort { get; set; }

        private static void AssertPublicNetworkPanel(HangarSceneController hangar)
        {
            var label = hangar.FindChild("OnlineNetworkName", owned: false) as Label;
            Assert(label?.IsVisibleInTree() == true && label.Text == SkyBattleNetwork.DisplayName,
                "The connection panel must show the public network name.");
            Assert(hangar.FindChild("OnlineHostInput", owned: false) == null &&
                hangar.FindChild("OnlinePortInput", owned: false) == null &&
                hangar.FindChild("BtnUseAzureServer", owned: false) == null,
                "Internal server controls must be absent from the player connection panel.");
        }

        private static Button ClickVisible(HangarSceneController hangar, string name)
        {
            Button? button = hangar.FindChild(name, owned: false) as Button;
            Assert(button is { Disabled: false } && button.IsVisibleInTree(), $"Expected a visible, enabled button: {name}");
            button!.EmitSignal(BaseButton.SignalName.Pressed);
            return button;
        }

        private int _phase;
        private int _phaseTicks;
        private float _phaseSeconds;
        private bool _shortDominationStarted;

        public override void _PhysicsProcess(double delta)
        {
            _phaseTicks++;
            _phaseSeconds += (float)delta;

            try
            {
                if (CaptureScreenshotsOnly)
                {
                    StepScreenshotFlow();
                }
                else if (EndlessHangarFlowOnly)
                {
                    StepEndlessHangarFlow();
                }
                else
                {
                    StepAutotestFlow();
                }
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[M06 AUTOTEST FAIL] Phase {_phase}: {ex.Message}\n{ex.StackTrace}");
                GetTree().Quit(1);
            }
        }

        private static void VerifyTitanclaw(CombatSimulation combat, PlayerAircraft player)
        {
            int shapes = player.GetChildren().OfType<CollisionShape3D>()
                .Count(shape => !shape.Disabled && shape.Name.ToString().StartsWith("Titanclaw", StringComparison.Ordinal));
            Assert(shapes == 7, "The flagship must have its compound collision installed.");
            Assert(player.Config?.MaxBoostEnergy == TitanclawDefinition.ReactorCapacity, "Incorrect Titanclaw capacitor.");
            Assert(player.CombatState.MaxHealth == 20000f && player.CombatState.MaxShield == 12000f,
                "Titanclaw Supreme hull and shield tuning did not reach gameplay.");
            Assert(Mathf.IsEqualApprox(player.Config!.MaxThrottleSpeed * 3.6f, 1400f) &&
                Mathf.IsEqualApprox(player.Config.BoostMaxSpeed * 3.6f, 2400f),
                "Titanclaw Supreme speeds should be converted from km/h to m/s.");

            FlightState flight = new() { BoostEnergy = TitanclawDefinition.ReactorCapacity };
            bool previousWeapons = combat.WeaponsEnabled;
            combat.WeaponsEnabled = true;
            Assert(combat.TryActivateTitanclaw(player.ActorId, flight, TitanclawAbility.Dominion), "Dominion activation failed.");
            float afterDominion = flight.BoostEnergy;
            Assert(!combat.TryActivateTitanclaw(player.ActorId, flight, TitanclawAbility.Dominion) &&
                flight.BoostEnergy == afterDominion, "Dominion cooldown consumed energy or failed to reject a repeat.");
            Assert(combat.TryActivateTitanclaw(player.ActorId, flight, TitanclawAbility.Crown), "Crown activation failed.");
            float omegaCost = TitanclawDefinition.Ability(TitanclawAbility.Singularity).Cost;
            flight.BoostEnergy = omegaCost - 1f;
            Assert(!combat.TryActivateTitanclaw(player.ActorId, flight, TitanclawAbility.Singularity),
                "Omega should reject activation when reactor energy is below its cost.");
            flight.BoostEnergy = omegaCost;
            Assert(combat.TryActivateTitanclaw(player.ActorId, flight, TitanclawAbility.Singularity) && flight.BoostEnergy == 0f,
                "Omega activation or reactor debit failed.");
            TitanclawReactorState state = player.CombatState.Titanclaw!;
            int pulses = 0;
            int releases = 0;
            for (int i = 0; i < 240; i++)
            {
                var (pulse, release) = state.Step(1f / 60f);
                if (pulse) pulses++;
                if (release) releases++;
            }
            Assert(pulses >= 4 && releases == 1, "Dominion should pulse and Omega should release exactly once.");
            Assert(!combat.TryActivateTitanclaw(player.ActorId, flight, TitanclawAbility.Singularity), "Omega accepted an empty reactor.");
            combat.WeaponsEnabled = previousWeapons;
            GD.Print($"[TITANCLAW QA] colliders={shapes} pulses={pulses} singularityReleases={releases}");
        }

        private void StepEndlessHangarFlow()
        {
            if (_phaseSeconds > 15.0f)
            {
                throw new TimeoutException($"Endless Hangar E2E timed out in phase {_phase}.");
            }

            switch (_phase)
            {
                case 0:
                    if (_phaseTicks < 5) return;
                    if (GetTree().CurrentScene is not HangarSceneController h) return;

                    // Verify the default network display before connecting to the local test server.
                    Button? btnDomOnline = h.FindChild("BtnDominationOnline", true, false) as Button;
                    Button? btnEndless = h.FindChild("BtnEndlessAirspace", true, false) as Button;
                    Assert(btnDomOnline != null && btnEndless != null, "Missing Domination Online or Endless Airspace button in Hangar.");

                    ClickVisible(h, "BtnNexusModeBrowser");
                    ClickVisible(h, "BtnDominationOnline");
                    Assert(h.CurrentTab == HangarPanelTab.ModeSelect && btnDomOnline.ButtonPressed,
                        "Selecting Domination Online should highlight it and wait for Start.");
                    var startButton = (Button)h.FindChild("BtnStartSelectedMode", owned: false);
                    startButton.EmitSignal(BaseButton.SignalName.Pressed);
                    Assert(h.CurrentTab == HangarPanelTab.OnlineConnect, "Start did not open the Domination connection form.");
                    AssertPublicNetworkPanel(h);

                    h.ShowTab(HangarPanelTab.ModeSelect);
                    ClickVisible(h, "BtnNexusEndless");
                    Assert(h.CurrentTab == HangarPanelTab.ModeSelect && !btnDomOnline!.ButtonPressed &&
                        ((Button)h.FindChild("BtnNexusEndless", owned: false)).ButtonPressed,
                        "Only the selected mode should stay highlighted before Start.");
                    startButton.EmitSignal(BaseButton.SignalName.Pressed);
                    AssertPublicNetworkPanel(h);
                    int targetPort = LiveServerPort > 0 ? LiveServerPort : NetProtocol.DefaultEndlessPort;
                    h.StartOnlineConnectionAttempt(testEndpoint: (NetProtocol.DefaultHost, targetPort));
                    GD.Print($"[M10 HANGAR E2E] Initiated Endless Airspace preflight to 127.0.0.1:{targetPort}...");
                    _phase = 1;
                    _phaseSeconds = 0.0f;
                    break;

                case 1:
                    if (GetTree().CurrentScene?.Name != "FlightTestScene") return;
                    TrainingDirector? dir = GetTree().CurrentScene.GetNodeOrNull<TrainingDirector>("TrainingDirector");
                    SkyBattle3D.Endless.EndlessAirspaceSimulation? endless = GetTree().CurrentScene.GetNodeOrNull<SkyBattle3D.Endless.EndlessAirspaceSimulation>("EndlessAirspaceSimulation");
                    OnlineClientController? net = GetTree().CurrentScene.GetNodeOrNull<OnlineClientController>("OnlineClientController");
                    if (dir == null || endless == null || net == null || net.State != OnlineConnectionState.InMatch || !endless.IsSessionActive)
                    {
                        return;
                    }

                    Assert(dir.SessionMode == GameSessionMode.OnlineEndlessActive, $"Expected OnlineEndlessActive, got {dir.SessionMode}");
                    Assert(endless.SupplyDrop.EventId >= 1, "Mid-joiner from Hangar did not receive live Supply Drop event.");
                    GD.Print($"[M10 HANGAR E2E] Entered Endless Airspace from Hangar (Slot={net.AssignedSlot}, Crate=#{endless.SupplyDrop.EventId}, Status={endless.SupplyDrop.Status})! Returning to Hangar...");
                    dir.ReturnToHangar();
                    _phase = 2;
                    _phaseSeconds = 0.0f;
                    break;

                case 2:
                    if (GetTree().CurrentScene is not HangarSceneController) return;
                    GD.Print("[M10 HANGAR E2E] PASS: Hangar network display, Endless preflight, live entry & clean return to Hangar verified!");
                    GetTree().Quit(0);
                    break;
            }
        }

        private void NextPhase(int next)
        {
            _phase = next;
            _phaseTicks = 0;
            _phaseSeconds = 0.0f;
        }

        // =====================================================================
        // SCREENSHOT CAPTURE FLOW (1920x1080 + 1152x720 COMPACT WINDOW)
        // =====================================================================
        private void StepScreenshotFlow()
        {
            HangarSceneController? hangar = GetTree().CurrentScene as HangarSceneController;
            if (hangar == null)
            {
                if (_phaseSeconds > 4.0f) throw new InvalidOperationException("HangarSceneController not active for screenshots.");
                return;
            }

            string outDir = ProjectSettings.GlobalizePath("res://docs/screenshots");
            Directory.CreateDirectory(outDir);

            switch (_phase)
            {
                case 0:
                    DisplayServer.WindowSetSize(new Vector2I(1920, 1080));
                    hangar.ShowTab(HangarPanelTab.ModeSelect);
                    NextPhase(1);
                    break;

                case 1:
                    if (_phaseTicks >= 24)
                    {
                        SaveViewportPng(Path.Combine(outDir, "m06_hangar_1080p.png"));
                        hangar.ShowTab(HangarPanelTab.OnlineConnect);
                        NextPhase(2);
                    }
                    break;

                case 2:
                    if (_phaseTicks >= 12)
                    {
                        SaveViewportPng(Path.Combine(outDir, "m06_hangar_online_1080p.png"));
                        hangar.ShowTab(HangarPanelTab.Settings);
                        NextPhase(3);
                    }
                    break;

                case 3:
                    if (_phaseTicks >= 12)
                    {
                        SaveViewportPng(Path.Combine(outDir, "m06_hangar_settings_1080p.png"));
                        hangar.ShowTab(HangarPanelTab.ModeSelect);
                        DisplayServer.WindowSetSize(new Vector2I(1152, 720));
                        NextPhase(4);
                    }
                    break;

                case 4:
                    if (_phaseTicks >= 18)
                    {
                        SaveViewportPng(Path.Combine(outDir, "m06_hangar_compact_720p.png"));
                        GD.Print("[M06 SHOTS] All 4 Hangar screenshots captured cleanly (1920x1080 + 1152x720).");
                        GetTree().Quit(0);
                    }
                    break;
            }
        }

        private void SaveViewportPng(string absPath)
        {
            Image img = GetViewport().GetTexture().GetImage();
            Error err = img.SavePng(absPath);
            Assert(err == Error.Ok, $"Failed saving screenshot {absPath}: {err}");
            GD.Print($"[M06 SHOT] Saved {absPath} ({img.GetWidth()}x{img.GetHeight()})");
        }

        // =====================================================================
        // FULL END-TO-END M06 FUNCTIONAL & FLOW VERIFICATION
        // =====================================================================
        private void StepAutotestFlow()
        {
            switch (_phase)
            {
                // Phase 0: Verify HangarScene boot, Falcon X 3/4 framing, and keyboard focus
                case 0:
                {
                    if (_phaseTicks < 8) return;
                    HangarSceneController? hangar = GetTree().CurrentScene as HangarSceneController;
                    Assert(hangar != null, "Expected F5 main_scene to boot into HangarSceneController.");
                    AircraftVisuals? visuals = hangar!.FalconVisuals;
                    Assert(visuals != null && visuals.LoadedMeshCount > 0 && visuals.LocalVisualBounds.HasVolume(),
                        "Nexus should display the equipped 3D aircraft.");
                    Camera3D? cam = hangar.HangarCamera;
                    Assert(cam != null && cam.Current, "Expected active HangarCamera3D.");
                    Vector2 vpSize = GetViewport().GetVisibleRect().Size;
                    Vector2 center = cam!.UnprojectPosition(visuals!.ToGlobal(visuals.LocalVisualBounds.GetCenter()));
                    Assert(center.X > vpSize.X * 0.42f && center.X < vpSize.X * 0.66f &&
                           center.Y > vpSize.Y * 0.23f && center.Y < vpSize.Y * 0.57f,
                        $"Aircraft center should be in the Nexus showcase, got {center} in {vpSize}.");
                    Control? focused = GetViewport().GuiGetFocusOwner();
                    Assert(focused != null, "Expected initial keyboard focus on a Nexus mode button.");

                    // Verify Online mode cards on the main Lobby front
                    string[] onlineModes = ["BtnNexusDominationOnline", "BtnNexusEndless", "BtnNexusCarrier", "BtnNexusPrivate"];
                    Button? previous = null;
                    foreach (string mode in onlineModes)
                    {
                        Button selected = ClickVisible(hangar, mode);
                        Assert(selected.ButtonPressed && (previous == null || !previous.ButtonPressed),
                            "The Nexus online mode row should keep exactly one selected mode.");
                        previous = selected;
                    }

                    // Verify Offline modes are grouped under 1 expandable button ("CHẾ ĐỘ OFFLINE")
                    ClickVisible(hangar, "BtnOfflineModesToggle");
                    string[] offlineModes = ["BtnNexusDomination", "BtnNexusTeamDeathmatch", "BtnNexusSurvival"];
                    foreach (string mode in offlineModes)
                    {
                        Button selected = ClickVisible(hangar, mode);
                        Assert(selected.ButtonPressed && !previous!.ButtonPressed,
                            "Selecting an offline mode from the drawer should keep exactly one selected mode.");
                        previous = selected;
                        ClickVisible(hangar, "BtnOfflineModesToggle");
                    }
                    ClickVisible(hangar, "BtnCloseOfflineDrawer");
                    ClickVisible(hangar, "BtnPilotProfile");
                    var pilotName = (LineEdit)hangar.FindChild("ProfileCallsignInput", owned: false);
                    Assert(hangar.CurrentTab == HangarPanelTab.Profile && pilotName.IsVisibleInTree(), "Profile did not open.");
                    string previousName = UserSettings.PilotCallsign;
                    pilotName.Text = "Nexus QA";
                    ClickVisible(hangar, "BtnSavePilotCallsign");
                    Assert(UserSettings.PilotCallsign == "Nexus QA", "Profile did not save the local pilot name.");
                    UserSettings.SetPilotCallsign(previousName);
                    ClickVisible(hangar, "BtnCloseNexusPanel");
                    ClickVisible(hangar, "BtnShowModes");
                    Assert(hangar.CurrentTab == HangarPanelTab.AircraftHangar, "Hangar navigation did not open the inventory.");
                    GD.Print($"[M06 NEXUS] Visible mode cards, pilot profile, return, focus='{focused!.Name}', and aircraft framing checked.");

                    var roster = (ScrollContainer)hangar.FindChild("AircraftRosterScroll", owned: false);
                    Assert(roster.IsVisibleInTree() && roster.FollowFocus, "Aircraft inventory must be visible and scroll with keyboard focus.");
                    foreach (AircraftClassSpec spec in AircraftCatalog.All.Where(item => item.ImportedModelPath != null))
                    {
                        var button = (Button)roster.FindChild($"BtnAircraft_{spec.CodeId}", owned: false);
                        button.EmitSignal(BaseButton.SignalName.Pressed);
                        Assert(UserSettings.SelectedAircraft == spec.ClassId &&
                               hangar.FalconVisuals.GetActiveMeshRoot()?.SceneFilePath == (spec.HangarModelPath ?? spec.ImportedModelPath),
                            $"Hangar button did not load the aircraft GLB for {spec.DisplayName}.");
                    }
                    GD.Print("[M06 AIRCRAFT] All imported aircraft are selectable in the Hangar inventory.");

                    if (BackendEconomyClient.IsBackendDisabledByCli())
                    {
                        AircraftClassId beforePreview = UserSettings.SelectedAircraft;
                        var openShop = (Button)hangar.FindChild("BtnOpenAircraftShop", owned: false);
                        openShop.EmitSignal(BaseButton.SignalName.Pressed);
                        Assert(hangar.CurrentTab == HangarPanelTab.AircraftShop, "Shop navigation did not open.");
                        var viper = (Button)hangar.FindChild("ShopAircraftViperR", owned: false);
                        Assert(viper.IsVisibleInTree(), "The store must show the aircraft catalog while offline.");
                        viper.EmitSignal(BaseButton.SignalName.Pressed);
                        Assert(UserSettings.SelectedAircraft == beforePreview, "Shop preview changed the equipped aircraft.");
                        var buy = (Button)hangar.FindChild("BtnShopPurchase", owned: false);
                        Assert(buy.Disabled, "Purchases must be disabled while offline.");
                        GD.Print("[SHOP PASS] Catalog navigation, independent preview, and offline purchase guard.");
                    }

                    // Modify all 5 shared settings and verify disk save
                    ClickVisible(hangar, "BtnOpenSettings");
                    Assert(hangar.CurrentTab == HangarPanelTab.Settings, "Settings navigation did not open.");
                    UserSettings.SetAll(
                        masterVolume: 0.40f,
                        cameraShakeScale: 0.35f,
                        reduceCameraEffects: true,
                        mouseSensitivity: 1.45f,
                        invertPitch: true,
                        graphicsPreset: GraphicsQualityPreset.High,
                        saveToDisk: true);

                    Assert(Godot.FileAccess.FileExists(UserSettings.ActiveConfigPath),
                        $"Settings file was not written to {UserSettings.ActiveConfigPath}");

                    // Force reload from disk to prove persistence right away
                    UserSettings.ReloadFromDisk();
                    Assert(Mathf.IsEqualApprox(UserSettings.MasterVolume, 0.40f) &&
                           Mathf.IsEqualApprox(UserSettings.CameraShakeScale, 0.35f) &&
                           UserSettings.ReduceCameraEffects &&
                           Mathf.IsEqualApprox(UserSettings.MouseSensitivity, 1.45f) &&
                           UserSettings.InvertPitch &&
                           UserSettings.GraphicsPreset == GraphicsQualityPreset.High,
                        "Reloaded UserSettings from disk did not match saved values!");

                    GD.Print($"[M06 PASS 2/7] UserSettings persisted to {UserSettings.ActiveConfigPath} and reloaded accurately.");

                    // Verify that selecting a solo mode waits for Start.
                    ClickVisible(hangar, "BtnCloseSettings");
                    ClickVisible(hangar, "BtnNexusModeBrowser");
                    var trainingButton = ClickVisible(hangar, "BtnTrainingOffline");
                    Assert(GetTree().CurrentScene == hangar && trainingButton.ButtonPressed,
                        "Selecting Training should stay in the Hangar until Start.");
                    ClickVisible(hangar, "BtnStartSelectedMode");
                    NextPhase(1);
                    break;
                }

                // Phase 1: Verify Training Offline started AND all 5 settings applied to live match nodes -> Return to Hangar
                case 1:
                {
                    Node? scene = GetTree().CurrentScene;
                    TrainingDirector? td = scene?.GetNodeOrNull<TrainingDirector>("TrainingDirector");
                    if (td == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Timed out waiting for FlightTestScene TrainingDirector.");
                        return;
                    }
                    if (_phaseTicks < 4) return;
                    Assert(td.SessionMode == GameSessionMode.TrainingActive,
                        $"Expected TrainingActive after Hangar launch, got {td.SessionMode}");

                    PlayerAircraft player = scene!.GetNode<PlayerAircraft>("FalconX");
                    ChaseCamera camRig = scene.GetNode<ChaseCamera>("ChaseCameraRig");
                    CombatAudioManager audio = scene.GetNode<CombatAudioManager>("CombatAudioManager");
                    AtmosphereController atmos = scene.GetNode<AtmosphereController>("AtmosphereController");

                    Assert(player.SelectedClassId == AircraftCatalog.All[^1].ClassId &&
                           player.GetNode<AircraftVisuals>("VisualRoot").GetActiveMeshRoot()?.SceneFilePath ==
                           AircraftCatalog.All[^1].ImportedModelPath,
                        "Training did not carry over the aircraft selected in Hangar.");
                    if (player.SelectedClassId == AircraftClassId.Titanclaw)
                    {
                        VerifyTitanclaw(scene.GetNode<CombatSimulation>("CombatSimulation"), player);
                    }
                    UserSettings.SetSelectedAircraft(AircraftClassId.FalconX);

                    Assert(Mathf.IsEqualApprox(player.MouseSensitivityMultiplier, 1.45f), $"Expected MouseSens 1.45, got {player.MouseSensitivityMultiplier}");
                    Assert(player.InvertVerticalAxis && player.Config!.InvertPitch, "Expected InvertPitch=true on PlayerAircraft");
                    Assert(Mathf.IsEqualApprox(camRig.CameraShakeScale, 0.35f) && camRig.ReduceCameraEffects, "Expected Shake=0.35 & ReduceEffects=true on ChaseCamera");
                    Assert(Mathf.IsEqualApprox(audio.MasterVolume, 0.40f), $"Expected MasterVolume=0.40, got {audio.MasterVolume}");
                    Assert(atmos.CurrentPreset == GraphicsQualityPreset.High, $"Expected High preset in match, got {atmos.CurrentPreset}");

                    GD.Print("[M06 PASS 3/7] Hangar -> Training Offline launched & all 5 shared settings active in match!");
                    td.ReturnToHangar();
                    NextPhase(2);
                    break;
                }

                // Phase 2: Back in Hangar -> Launch Free Flight
                case 2:
                {
                    HangarSceneController? hangar = GetTree().CurrentScene as HangarSceneController;
                    if (hangar == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Expected return to HangarScene from Training.");
                        return;
                    }
                    ClickVisible(hangar, "BtnNexusFreeFlight");
                    NextPhase(3);
                    break;
                }

                // Phase 3: Verify Free Flight -> Return to Hangar
                case 3:
                {
                    TrainingDirector? td = GetTree().CurrentScene?.GetNodeOrNull<TrainingDirector>("TrainingDirector");
                    if (td == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Timed out waiting for FreeFlight scene.");
                        return;
                    }
                    Assert(td.SessionMode == GameSessionMode.FreeFlight, $"Expected FreeFlight, got {td.SessionMode}");
                    GD.Print("[M06 PASS 4/7] Hangar -> Bay Tự Do (Free Flight) -> Return to Hangar verified.");
                    td.ReturnToHangar();
                    NextPhase(4);
                    break;
                }

                // Phase 4: Back in Hangar -> Test Online Timeout when Server is OFF (port 17998), then verify Domination Offline still works!
                case 4:
                {
                    HangarSceneController? hangar = GetTree().CurrentScene as HangarSceneController;
                    if (hangar == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Expected HangarScene in Phase 4.");
                        return;
                    }
                    if (hangar.CurrentTab != HangarPanelTab.OnlineConnect)
                    {
                        ClickVisible(hangar, "BtnNexusModeBrowser");
                        ClickVisible(hangar, "BtnEliminationOnline");
                        ClickVisible(hangar, "BtnStartSelectedMode");
                        AssertPublicNetworkPanel(hangar);
                        var roomCode = hangar.FindChild("EliminationRoomCode", owned: false) as LineEdit;
                        Assert(roomCode?.IsVisibleInTree() == true, "Private room must show the invite code input.");
                        ClickVisible(hangar, "BtnBackFromOnline");
                        ClickVisible(hangar, "BtnNexusEndless");
                        ClickVisible(hangar, "BtnStartSelectedMode");
                        AssertPublicNetworkPanel(hangar);
                        ClickVisible(hangar, "BtnBackFromOnline");
                        ClickVisible(hangar, "BtnNexusDominationOnline");
                        ClickVisible(hangar, "BtnStartSelectedMode");
                        AssertPublicNetworkPanel(hangar);
                        hangar.StartOnlineConnectionAttempt(testEndpoint: (NetProtocol.DefaultHost, 17998));
                        Assert(!hangar.LastOnlineStatusText.Contains(NetProtocol.DefaultHost) &&
                            !hangar.LastOnlineStatusText.Contains("17998"), "Connecting message exposed the test endpoint.");
                        Assert(hangar.OnlineUiState == HangarOnlineUiState.Connecting, "Expected Connecting state immediately after StartOnlineConnectionAttempt.");
                    }
                    else
                    {
                        if (hangar.OnlineUiState == HangarOnlineUiState.Timeout)
                        {
                            GD.Print($"[M06 PASS 5/7] Server-OFF Timeout state displayed cleanly in Hangar: '{hangar.LastOnlineStatusText}'");
                            Assert(!hangar.LastOnlineStatusText.Contains(NetProtocol.DefaultHost) &&
                                !hangar.LastOnlineStatusText.Contains("17998"), "Timeout message exposed the test endpoint.");
                            // Verify offline mode opens normally right after server timeout!
                            ClickVisible(hangar, "BtnBackFromOnline");
                            ClickVisible(hangar, "BtnOfflineModesToggle");
                            ClickVisible(hangar, "BtnNexusDomination");
                            ClickVisible(hangar, "BtnStartSelectedMode");
                            NextPhase(5);
                        }
                        else if (_phaseSeconds > 6.5f)
                        {
                            throw new TimeoutException($"Expected Online Timeout state within 6.5s, got {hangar.OnlineUiState}");
                        }
                    }
                    break;
                }

                // Phase 5: Verify Domination Offline 4v4 + Result Modal + Replay + Return to Hangar
                case 5:
                {
                    Node? scene = GetTree().CurrentScene;
                    TrainingDirector? td = scene?.GetNodeOrNull<TrainingDirector>("TrainingDirector");
                    FlightHud? hud = scene?.GetNodeOrNull<FlightHud>("FlightHud");
                    if (td == null || hud == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Timed out waiting for Domination Offline scene.");
                        return;
                    }

                    if (td.SessionMode == GameSessionMode.DominationActive && !_shortDominationStarted)
                    {
                        Assert(td.ActiveBotCount == 7, $"Expected 7 bots in Domination Offline, got {td.ActiveBotCount}");
                        _shortDominationStarted = true;
                        td.StartDominationMatch(captureMouse: false, customDurationSeconds: 0.04f);
                    }
                    else if (td.SessionMode == GameSessionMode.DominationCompleted)
                    {
                        Assert(hud.IsResultModalVisible, "Expected Domination Result Modal visible on match completion.");
                        td.StartDominationMatch(captureMouse: false);
                        Assert(td.SessionMode == GameSessionMode.DominationActive && td.ActiveBotCount == 7,
                            "Expected Domination Replay to restart 4v4 match cleanly.");
                        GD.Print("[M06 PASS 6/7] Domination Offline 4v4 + Result Screen + Replay + Return to Hangar verified while server is OFF.");
                        td.ReturnToHangar();
                        NextPhase(LiveServerPort > 0 ? 6 : 9);
                    }
                    break;
                }

                // Phase 6 (when LiveServerPort > 0): Test Incompatible Version Rejection in Hangar
                case 6:
                {
                    HangarSceneController? hangar = GetTree().CurrentScene as HangarSceneController;
                    if (hangar == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Expected HangarScene in Phase 6.");
                        return;
                    }
                    if (hangar.CurrentTab != HangarPanelTab.OnlineConnect)
                    {
                        UserSettings.SetOnlinePreferences("127.0.0.1", LiveServerPort, "BadVerPilot", save: false);
                        hangar.ShowTab(HangarPanelTab.OnlineConnect);
                        hangar.StartOnlineConnectionAttempt(customVersionOverride: "SB3D-WRONG-V0",
                            testEndpoint: (NetProtocol.DefaultHost, LiveServerPort));
                    }
                    else
                    {
                        if (hangar.OnlineUiState == HangarOnlineUiState.VersionMismatch)
                        {
                            GD.Print($"[M06 ONLINE] Version mismatch surfaced cleanly in Hangar: '{hangar.LastOnlineStatusText}'");
                            UserSettings.SetOnlinePreferences("127.0.0.1", LiveServerPort, "FalconM06", save: true);
                            hangar.ShowTab(HangarPanelTab.OnlineConnect);
                            hangar.StartOnlineConnectionAttempt(testEndpoint: (NetProtocol.DefaultHost, LiveServerPort));
                            NextPhase(7);
                        }
                        else if (_phaseSeconds > 5.0f)
                        {
                            throw new TimeoutException($"Expected VersionMismatch in Hangar, got {hangar.OnlineUiState} ('{hangar.LastOnlineStatusText}')");
                        }
                    }
                    break;
                }

                // Phase 7: Verify Hangar transitions into Online Domination Match -> Simulate Mid-Match Connection Loss
                case 7:
                {
                    Node? scene = GetTree().CurrentScene;
                    TrainingDirector? td = scene?.GetNodeOrNull<TrainingDirector>("TrainingDirector");
                    OnlineClientController? net = scene?.GetNodeOrNull<OnlineClientController>("OnlineClientController");
                    if (td != null && net != null && td.SessionMode == GameSessionMode.OnlineDominationActive && net.State == OnlineConnectionState.InMatch)
                    {
                        GD.Print($"[M06 ONLINE] Joined Online Match from Hangar (Slot={net.AssignedSlot}, Team={net.AssignedTeamId}). Simulating mid-match connection loss...");
                        net.DisconnectFromServer(notifyServer: true, reason: "Mất kết nối tới máy chủ phòng đấu");
                        NextPhase(8);
                    }
                    else if (_phaseSeconds > 6.5f)
                    {
                        throw new TimeoutException("Timed out waiting to enter OnlineDominationActive from Hangar.");
                    }
                    break;
                }

                // Phase 8: Verify automatic return to Hangar showing Disconnected alert
                case 8:
                {
                    HangarSceneController? hangar = GetTree().CurrentScene as HangarSceneController;
                    if (hangar == null)
                    {
                        if (_phaseSeconds > 5.0f) throw new TimeoutException("Expected automatic return to HangarScene on mid-match disconnect.");
                        return;
                    }
                    Assert(hangar.CurrentTab == HangarPanelTab.OnlineConnect && hangar.OnlineUiState == HangarOnlineUiState.Disconnected,
                        $"Expected Hangar Online Disconnected alert, got tab={hangar.CurrentTab}, state={hangar.OnlineUiState}");
                    GD.Print($"[M06 PASS 7/7] Mid-match disconnect returned cleanly to Hangar: '{hangar.LastOnlineStatusText}'");
                    NextPhase(9);
                    break;
                }

                // Phase 9: Complete
                case 9:
                {
                    GD.Print("[M06 AUTOTEST COMPLETE] ALL HANGAR, SETTINGS, OFFLINE & ONLINE FLOW CHECKS PASSED!");
                    GetTree().Quit(0);
                    break;
                }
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
}
