using System;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.UI;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

public enum HangarPanelTab
{
    ModeSelect = 0,
    OnlineConnect = 1,
    Settings = 2,
    AircraftShop = 3,
    Profile = 4,
    AircraftHangar = 5,
    ModeBrowser = 6,
    ServerSelect = 7
}

public enum HangarOnlineUiState
{
    Idle = 0,
    Connecting = 1,
    Timeout = 2,
    VersionMismatch = 3,
    Rejected = 4,
    Disconnected = 5
}

/// <summary>
/// Milestone 06 3D Hangar controller and main entry point (F5):
/// - Preserves CLI routes (--server -> DedicatedServerScene, autotest/benchmark flags -> FlightTestScene)
/// - Constructs the enclosed sci-fi industrial Hangar bay around Falcon X (Raven X9 GLB) in a 3/4 hero pose
/// - Provides full keyboard + mouse UI for Training, Free Flight, Domination Offline, Domination Online, and Shared Settings
/// - Performs live ENet handshake preflight in Hangar to surface Connecting, Timeout, Version Mismatch, and Disconnect states cleanly.
/// </summary>
public partial class HangarSceneController : Node3D
{
    private const float BaseAircraftYawDeg = -142.0f;

    private static readonly Color Accent = new("FFD47D");
    private static readonly Color Ink = new("271B0B");
    private static readonly Color Foreground = new("F3F5F7");
    private static readonly Color Muted = new("A8B8C7");
    private static readonly Color Border = new("344450");

    private Node3D? _turntablePivot;
    private MeshInstance3D? _orbitalPadShadow;
    private MeshInstance3D? _supportCradleFront;
    private MeshInstance3D? _supportCradleRearL;
    private MeshInstance3D? _supportCradleRearR;
    private AircraftVisuals? _aircraftVisuals;
    private Camera3D? _camera;
    private WorldEnvironment? _worldEnv;
    private ApexShowcase? _apexShowcase;
    private TitanclawShowcase? _titanclawShowcase;
    private HBoxContainer? _flagshipCameraControls;
    private Label? _flagshipMotto;
    private Label? _orbitHint;
    private Button? _skipFlagshipIntro;
    private float _flagshipIntro = -1f;
    private float _flagshipZoom = 1f;
    private int _flagshipView;
    private SpotLight3D? _keySpotLight;
    private SpotLight3D? _rimSpotLight;
    private StandardMaterial3D? _floorMaterial;

    // Procedural subtle UI audio feedback
    private AudioStreamPlayer? _uiAudioPlayer;
    private AudioStreamWav? _clickTone;
    private AudioStreamWav? _confirmTone;

    // UI References
    private ScrollContainer? _commandScroll;
    private Control? _gameUiRoot;
    private Label? _walletCoinLabel;
    private Button? _navSettingsBtn;
    private VBoxContainer? _modePanel;
    private VBoxContainer? _onlinePanel;
    private VBoxContainer? _settingsPanel;
    private Label? _selectedModeLabel;
    private Button? _selectedModeButton;
    private Action? _startSelectedMode;
    private Button? _startButton;

    // Economy & Ownership State (Phase 2)
    private HangarEconomySnapshot? _economySnapshot;
    private Label? _ownershipStatusLabel;
    private Button? _btnUnlockAircraft;
    private Label? _economyStatusLabel;
    private bool _unlockInFlight;

    public bool IsBackendSynced => _economySnapshot != null;
    public int CoinBalance => _economySnapshot?.CoinBalance ?? 0;
    public int DiamondBalance => _economySnapshot?.DiamondBalance ?? 0;
    public string LastEconomyStatusText => _economyStatusLabel?.Text ?? string.Empty;

    // Aircraft selection and performance.
    private readonly Button[] _aircraftClassButtons = new Button[AircraftCatalog.All.Count];
    private readonly TextureRect[] _aircraftRosterThumbs = new TextureRect[AircraftCatalog.All.Count];
    private readonly Label[] _aircraftRosterPriceLabels = new Label[AircraftCatalog.All.Count];
    private PanelContainer? _aircraftRosterDock;
    private ScrollContainer? _aircraftRosterScroll;
    private Label? _rosterPositionLabel;
    private Label? _acTitleLabel;
    private Label? _acRoleLabel;
    private Label? _acNumericsLabel;
    private ProgressBar? _barSpeed;
    private Label? _valSpeed;
    private ProgressBar? _barFirepower;
    private Label? _valFirepower;
    private ProgressBar? _barDefense;
    private Label? _valDefense;
    private ProgressBar? _barAgility;
    private Label? _valAgility;
    private Label? _abilityTitleLabel;
    private Label? _abilityDescLabel;

    // Online Sub-Panel Controls (shared between Domination Online & Endless Airspace with per-mode endpoints)
    private ServerSessionMode _onlineTargetMode = ServerSessionMode.Domination;
    private ServerSessionMode _preflightObservedServerMode = ServerSessionMode.Domination;
    private Label? _onlineTitleLabel;
    private Label? _onlineDescLabel;
    private LineEdit? _callsignInput;
    private VBoxContainer? _roomCodeRow;
    private LineEdit? _roomCodeInput;
    private SpinBox? _roomMaxPlayersInput;
    private Button? _btnCreatePrivateRoom;
    private bool _creatingPrivateRoom;
    private PanelContainer? _onlineStatusBox;
    private StyleBoxFlat? _onlineStatusStyle;
    private Label? _onlineStatusLabel;
    private Button? _btnConnectOnline;
    private Button? _btnBackFromOnline;

    // Settings Sub-Panel Controls
    private Label? _volLabel;
    private HSlider? _volSlider;
    private Label? _shakeLabel;
    private HSlider? _shakeSlider;
    private CheckBox? _reduceFxCheck;
    private Label? _sensLabel;
    private HSlider? _sensSlider;
    private CheckBox? _invertPitchCheck;
    private OptionButton? _presetOption;
    private Button? _btnResetDefaults;
    private Button? _btnCloseSettings;
    private bool _updatingSettingsControls;

    // Hangar Turntable Orbit & Idle Motion
    private bool _draggingOrbit;
    private float _userOrbitOffsetDeg;
    private float _animClock;

    // Live ENet Preflight Handshake State
    private ENetConnection? _preflightEnet;
    private ENetPacketPeer? _preflightPeer;
    private float _preflightTimeout;
    private string _preflightHost = NetProtocol.DefaultHost;
    private int _preflightPort = NetProtocol.DefaultPort;
    private string _preflightCallsign = "FalconVN";
    private string _preflightToken = string.Empty;
    private string _preflightVersion = NetProtocol.CurrentVersion;

    public HangarPanelTab CurrentTab { get; private set; } = HangarPanelTab.ModeSelect;
    public HangarOnlineUiState OnlineUiState { get; private set; } = HangarOnlineUiState.Idle;
    public string LastOnlineStatusText => _onlineStatusLabel?.Text ?? string.Empty;
    public AircraftVisuals? FalconVisuals => _aircraftVisuals;
    public Camera3D? HangarCamera => _camera;

    public override void _Ready()
    {
        if (TryRouteCommandLineStartup())
        {
            return;
        }

        UserSettings.EnsureLoaded();
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        BuildHangar3DEnvironment();
        _apexShowcase = new ApexShowcase { Name = "ExInfinityDisplayBay" };
        AddChild(_apexShowcase);
        Node3D bay = GetNode<Node3D>("HangarBayGeometry");
        _apexShowcase.Configure(_worldEnv!, bay);
        _titanclawShowcase = new TitanclawShowcase { Name = "TitanclawMagmaFoundry" };
        AddChild(_titanclawShowcase);
        _titanclawShowcase.Configure(_worldEnv!, bay);
        BuildNexusBackdrop();
        BuildUiAudioFeedback();
        BuildHangarInterface();

        UserSettings.Changed += OnUserSettingsChanged;
        ApplySettingsToHangar();
        RefreshSelectedAircraftShowcase();
        if (BackendEconomyClient.RequiresGoogleSignIn)
        {
            BuildAccountGate();
            _ = RestorePilotAsync();
        }
        else _ = RefreshBackendEconomyAsync();
        SkyBattle3D.Diagnostics.M11AcceptanceDriver.TrySpawnFromCommandLine(GetTree());

        // If returning from an Online match due to server disconnect/error, surface it immediately
        string returnAlert = LaunchContext.ConsumeHangarOnlineAlert();
        if (!string.IsNullOrEmpty(returnAlert))
        {
            if (LaunchContext.OnlineVersionOverride == NetProtocol.EliminationVersion)
                _onlineTargetMode = ServerSessionMode.Elimination;
            else if (LaunchContext.OnlineVersionOverride == SurvivalProtocol.Version)
                _onlineTargetMode = ServerSessionMode.OpenSurvival;
            ShowTab(HangarPanelTab.OnlineConnect);
            SetOnlineStatus(HangarOnlineUiState.Disconnected, $"⚠ Mất kết nối máy chủ: {returnAlert}");
        }
        else
        {
            ShowTab(HangarPanelTab.ModeSelect);
        }
    }

    public override void _ExitTree()
    {
        UserSettings.Changed -= OnUserSettingsChanged;
        _accountLifetime.Cancel();
        _accountLifetime.Dispose();
        CancelOnlinePreflight(silent: true);
    }

    private bool TryRouteCommandLineStartup()
    {
        if (LaunchContext.ConsumeSuppressCliRoutingOnce())
        {
            return false;
        }
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();

        if (OS.HasFeature("dedicated_server") || OS.HasFeature("editor") && args.Any(a => a == "--server"))
        {
            GD.Print("[BOOT] Dedicated server mode detected -> routing immediately to DedicatedServerScene.tscn...");
            SetProcess(false);
            SetPhysicsProcess(false);
            LaunchContext.RouteDedicatedServer(GetTree(), args);
            return true;
        }

        string[] flightSceneFlags =
        {
            "--autotest-flight",
            "--benchmark-route",
            "--autotest-training",
            "--benchmark-combat",
            "--capture-m03-shots",
            "--autotest-domination",
            "--benchmark-domination",
            "--capture-m04-shots",
            "--online-test-role",
            "--start-training",
            "--start-domination",
            "--start-ffa",
            "--start-tdm",
            "--start-survival",
            "--autotest-m09",
            "--endless-test-role",
            "--endless-load-clients",
            "--endless-bench-client"
        };

        if (OS.HasFeature("editor") && args.Any(a => flightSceneFlags.Contains(a)))
        {
            GD.Print("[BOOT] Flight/Test CLI flag detected -> routing immediately to FlightTestScene.tscn...");
            SetProcess(false);
            SetPhysicsProcess(false);
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, LaunchContext.FlightScenePath);
            return true;
        }

        return false;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!CanEnterGame) return;
        if (@event.IsActionPressed("ui_cancel") ||
            (@event is InputEventKey escKey && escKey.Pressed && !escKey.Echo && escKey.PhysicalKeycode == Key.Escape))
        {
            if (CloseMonetizationOverlay())
            {
                GetViewport()?.SetInputAsHandled();
                return;
            }

            if (OnlineUiState == HangarOnlineUiState.Connecting)
            {
                CancelOnlinePreflight(silent: false);
                GetViewport()?.SetInputAsHandled();
                return;
            }

            if (IsFreeFlightMapShowcaseOpen)
            {
                CloseFreeFlightMapShowcase();
                GetViewport()?.SetInputAsHandled();
                return;
            }

            if (_offlineModesDrawer?.Visible == true)
            {
                SetOfflineDrawerOpen(false);
                GetViewport()?.SetInputAsHandled();
                return;
            }

            if (CurrentTab != HangarPanelTab.ModeSelect)
            {
                ShowTab(HangarPanelTab.ModeSelect);
                GetViewport()?.SetInputAsHandled();
                return;
            }
        }

        bool flagship = ShowcaseAircraft == AircraftClassId.Titanclaw && !UsesOrbitalDeck;
        if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            _draggingOrbit = mb.Pressed;
            if (flagship && mb.Pressed && _flagshipIntro >= 0f) SetFlagshipView(0);
        }
        else if (@event is InputEventMouseButton { Pressed: true } wheel && flagship &&
            (wheel.ButtonIndex == MouseButton.WheelUp || wheel.ButtonIndex == MouseButton.WheelDown))
        {
            if (_flagshipIntro >= 0f) SetFlagshipView(0);
            _flagshipZoom = Mathf.Clamp(_flagshipZoom + (wheel.ButtonIndex == MouseButton.WheelUp ? -0.08f : 0.08f), 0.58f, 1.48f);
        }
        else if (@event is InputEventMouseMotion mm && _draggingOrbit)
        {
            float rotation = _userOrbitOffsetDeg + mm.Relative.X * 0.22f;
            _userOrbitOffsetDeg = flagship ? Mathf.Wrap(rotation, -180f, 180f) : Mathf.Clamp(rotation, -55f, 55f);
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _animClock += dt;

        // Subtle idle engine glow & gentle turntable breathing
        if (_aircraftVisuals != null)
        {
            float idlePulse = 0.26f + 0.06f * Mathf.Sin(_animClock * 2.2f);
            _aircraftVisuals.UpdateVisualState(idlePulse, isBoosting: false, 0.0f, 0.0f, dt);
        }

        if (_draggingOrbit && !Input.IsMouseButtonPressed(MouseButton.Left))
        {
            _draggingOrbit = false;
        }

        bool flagship = ShowcaseAircraft == AircraftClassId.Titanclaw;
        if (_turntablePivot != null)
        {
            if ((UsesOrbitalDeck || !flagship) && !_draggingOrbit && Mathf.Abs(_userOrbitOffsetDeg) > 0.05f)
            {
                _userOrbitOffsetDeg = Mathf.Lerp(_userOrbitOffsetDeg, 0.0f, 1.0f - Mathf.Exp(-1.8f * dt));
            }
            float subtleSway = Mathf.Sin(_animClock * 0.45f) * 1.4f;
            float baseYaw = flagship ? -132f : ShowcaseAircraft == AircraftClassId.KittyNeon ? 142f : BaseAircraftYawDeg;
            _turntablePivot.RotationDegrees = new Vector3(0f, baseYaw + _userOrbitOffsetDeg + subtleSway, 0f);
            if (UsesOrbitalDeck) FrameNexusAircraft();
            else if (flagship) UpdateFlagshipCamera(dt);
        }

        StepOnlinePreflight(dt);
    }

    // =========================================================================
    // PUBLIC NAVIGATION & TEST API
    // =========================================================================

    public void ShowOnlineConnectTab(ServerSessionMode targetMode)
    {
        SelectMapMode(BattleMaps.Mode(targetMode));
        _onlineTargetMode = targetMode;
        OnlineUiState = HangarOnlineUiState.Idle;
        ShowTab(HangarPanelTab.OnlineConnect);
    }

    public void ShowTab(HangarPanelTab tab)
    {
        if (IsFreeFlightMapShowcaseOpen) CloseFreeFlightMapShowcase();
        SetOfflineDrawerOpen(false);
        if (tab == HangarPanelTab.ModeSelect && _selectedModeButton != null)
            SelectMapMode(MapModeForButton(_selectedModeButton.Name));
        bool wasOrbital = UsesOrbitalDeck;
        bool shopWasOpen = CurrentTab == HangarPanelTab.AircraftShop;
        if (OnlineUiState == HangarOnlineUiState.Connecting && tab != HangarPanelTab.OnlineConnect)
        {
            CancelOnlinePreflight(silent: true);
        }

        CurrentTab = tab;
        if (_modePanel != null) _modePanel.Visible = tab == HangarPanelTab.ModeBrowser;
        if (_nexusServerPanel != null) _nexusServerPanel.Visible = tab == HangarPanelTab.ServerSelect;
        if (_nexusAircraftPanel != null) _nexusAircraftPanel.Visible = tab == HangarPanelTab.AircraftHangar;
        if (_onlinePanel != null) _onlinePanel.Visible = tab == HangarPanelTab.OnlineConnect;
        if (_settingsPanel != null) _settingsPanel.Visible = tab == HangarPanelTab.Settings;
        if (_profilePanel != null) _profilePanel.Visible = tab == HangarPanelTab.Profile;
        bool shopOpen = tab == HangarPanelTab.AircraftShop;
        if (_shopPanel != null) _shopPanel.Visible = shopOpen;
        if (!shopOpen) _shopConfirmation = null;

        bool inventory = tab == HangarPanelTab.AircraftHangar;
        if (_aircraftRosterDock != null) _aircraftRosterDock.Visible = inventory;
        if (_shopCarouselDock != null) _shopCarouselDock.Visible = shopOpen;
        if (_commandScroll != null)
        {
            _commandScroll.Visible = tab != HangarPanelTab.ModeSelect;
            _commandScroll.OffsetBottom = inventory ? -198 : -28;
            _commandScroll.ScrollVertical = 0;
        }
        UpdateHeaderNavHighlight();
        if (wasOrbital != UsesOrbitalDeck) SetFlagshipView(0);
        if (shopWasOpen != shopOpen || wasOrbital != UsesOrbitalDeck) RefreshSelectedAircraftShowcase();
        else FrameNexusAircraft();

        // Ensure crisp immediate keyboard focus on active view (guarded if scene changes on same frame)
        switch (tab)
        {
            case HangarPanelTab.ModeSelect:
                DeferSafeGrabFocus(_selectedModeButton?.IsVisibleInTree() == true ? _selectedModeButton : _startButton);
                break;
            case HangarPanelTab.AircraftHangar:
                DeferSafeGrabFocus(_aircraftClassButtons[(int)UserSettings.SelectedAircraft]);
                break;
            case HangarPanelTab.ServerSelect:
                DeferSafeGrabFocus(_nexusServerPanel?.GetNodeOrNull<Button>("BtnNexusServerDomination"));
                break;
            case HangarPanelTab.ModeBrowser:
                DeferSafeGrabFocus(_modePanel?.GetNodeOrNull<Button>("BtnDominationOffline"));
                break;
            case HangarPanelTab.OnlineConnect:
                SyncOnlineInputsFromSettings();
                if (OnlineUiState == HangarOnlineUiState.Idle)
                {
                    SetOnlineStatus(HangarOnlineUiState.Idle, "");
                }
                DeferSafeGrabFocus(_onlineTargetMode == ServerSessionMode.Elimination ? _roomCodeInput : _btnConnectOnline);
                break;
            case HangarPanelTab.Settings:
                SyncSettingsControlsFromModel();
                DeferSafeGrabFocus(_volSlider);
                break;
            case HangarPanelTab.AircraftShop:
                DeferSafeGrabFocus(_shopFilter);
                break;
            case HangarPanelTab.Profile:
                RefreshProfileDisplay(resetName: true);
                DeferSafeGrabFocus(_profileCallsign);
                break;
        }
    }

    private static void DeferSafeGrabFocus(Control? ctrl)
    {
        if (ctrl == null) return;
        Callable.From(() =>
        {
            if (IsInstanceValid(ctrl) && ctrl.IsInsideTree() && ctrl.IsVisibleInTree())
            {
                ctrl.GrabFocus();
            }
        }).CallDeferred();
    }

    public void SelectAircraft(AircraftClassId classId)
    {
        UserSettings.SetSelectedAircraft(classId, save: true);
        if (IsBackendSynced && IsAircraftOwned(classId))
        {
            string code = AircraftCatalog.Get(classId).CodeId;
            _ = BackendEconomyClient.NotifySelectedAircraftAsync(code);
        }
    }

    public bool IsAircraftOwned(AircraftClassId classId)
    {
        if (classId == AircraftClassId.FalconX) return true;
        if (_economySnapshot == null) return true;
        return _economySnapshot.ByClass.TryGetValue(classId, out HangarAircraftMeta? meta) && meta.IsOwned;
    }

    public async System.Threading.Tasks.Task<bool> RefreshBackendEconomyAsync()
    {
        if (!CanEnterGame) return false;
        string sessionToken = BackendEconomyClient.PlayerToken;
        HangarEconomySnapshot? snap = await BackendEconomyClient.SyncHangarStateAsync(UserSettings.PilotCallsign);
        if (!IsInstanceValid(this) || !IsInsideTree() || snap == null)
        {
            return false;
        }
        if (BackendEconomyClient.RequiresGoogleSignIn && (!CanEnterGame || sessionToken != BackendEconomyClient.PlayerToken))
            return false;

        _economySnapshot = snap;
        if (_walletCoinLabel != null)
        {
            _walletCoinLabel.Text = $"{snap.CoinBalance:N0}";
        }
        if (_walletDiamondLabel != null)
        {
            _walletDiamondLabel.Text = $"💎 {snap.DiamondBalance:N0}";
        }
        RefreshProfileDisplay();
        _ = MaybeShowStartupPromotionAsync();

        // If selected aircraft was revoked on backend (or no longer owned), automatically revert to Falcon X!
        AircraftClassId currentSelected = UserSettings.SelectedAircraft;
        if (snap.RevocationFallbackApplied ||
            (currentSelected != AircraftClassId.Titanclaw && !IsAircraftOwned(currentSelected)))
        {
            string revokedName = snap.RevokedPreviousAircraftCode ?? AircraftCatalog.Get(currentSelected).DisplayName;
            UserSettings.SetSelectedAircraft(AircraftClassId.FalconX, save: true);
            SetEconomyStatus($"⚠ Máy bay '{revokedName}' chưa sở hữu hoặc đã bị thu hồi — Hangar chuyển về Falcon X.", isError: true);
        }

        RefreshSelectedAircraftShowcase();
        return true;
    }

    public System.Threading.Tasks.Task<UnlockAttemptResult> TriggerUnlockSelectedAircraftAsync(string? explicitIdempotencyKey = null)
        => UnlockAircraftAsync(UserSettings.SelectedAircraft, explicitIdempotencyKey);

    private async System.Threading.Tasks.Task<UnlockAttemptResult> UnlockAircraftAsync(
        AircraftClassId classId, string? explicitIdempotencyKey = null, int? expectedCoinPrice = null)
    {
        AircraftClassSpec spec = AircraftCatalog.Get(classId);
        if (_unlockInFlight)
        {
            return new UnlockAttemptResult(false, false, true, "Đang xử lý yêu cầu mở khóa, vui lòng đợi...", CoinBalance);
        }

        _unlockInFlight = true;
        RefreshSelectedAircraftShowcase();

        try
        {
            UnlockAttemptResult result = await BackendEconomyClient.UnlockAircraftAsync(
                spec.CodeId, explicitIdempotencyKey ?? Guid.NewGuid().ToString("N"), expectedCoinPrice: expectedCoinPrice);
            if (!IsInstanceValid(this) || !IsInsideTree()) return result;
            if (result.Ok) PlayUiTone(_confirmTone, -5.0f);
            if (!result.NetworkError) _shopCatalogReady = await RefreshBackendEconomyAsync();
            if (IsInstanceValid(this) && IsInsideTree())
                SetEconomyStatus(result.Message, isError: !result.Ok);
            return result;
        }
        finally
        {
            _unlockInFlight = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                RefreshSelectedAircraftShowcase();
                RefreshProfileDisplay();
            }
        }
    }

    private async System.Threading.Tasks.Task<UnlockAttemptResult> UnlockAircraftWithDiamondsAsync(
        AircraftClassId classId, string? explicitIdempotencyKey = null, int? expectedDiamondPrice = null)
    {
        AircraftClassSpec spec = AircraftCatalog.Get(classId);
        if (_unlockInFlight)
        {
            return new UnlockAttemptResult(false, false, true, "Đang xử lý yêu cầu mở khóa Kim Cương, vui lòng đợi...", DiamondBalance);
        }

        _unlockInFlight = true;
        RefreshSelectedAircraftShowcase();

        try
        {
            UnlockAttemptResult result = await BackendEconomyClient.UnlockAircraftWithDiamondsAsync(
                spec.CodeId, explicitIdempotencyKey ?? Guid.NewGuid().ToString("N"), expectedDiamondPrice: expectedDiamondPrice);
            if (!IsInstanceValid(this) || !IsInsideTree()) return result;
            if (result.Ok) PlayUiTone(_confirmTone, -5.0f);
            if (!result.NetworkError) _shopCatalogReady = await RefreshBackendEconomyAsync();
            if (IsInstanceValid(this) && IsInsideTree())
                SetEconomyStatus(result.Message, isError: !result.Ok);
            return result;
        }
        finally
        {
            _unlockInFlight = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                RefreshSelectedAircraftShowcase();
                RefreshProfileDisplay();
            }
        }
    }

    private void SetEconomyStatus(string message, bool isError)
    {
        if (_economyStatusLabel == null) return;
        _economyStatusLabel.Visible = CurrentTab != HangarPanelTab.AircraftShop && !string.IsNullOrWhiteSpace(message);
        _economyStatusLabel.Text = message;
        _economyStatusLabel.AddThemeColorOverride("font_color",
            isError ? new Color(1.0f, 0.56f, 0.48f) : new Color("A9E9CD"));
    }

    private void RefreshSelectedAircraftShowcase()
    {
        if (_economyStatusLabel != null)
            _economyStatusLabel.Visible = CurrentTab != HangarPanelTab.AircraftShop && _economyStatusLabel.Text.Length > 0;
        AircraftClassSpec spec = AircraftCatalog.Get(ShowcaseAircraft);
        bool flagship = spec.ClassId == AircraftClassId.Titanclaw;
        bool dedicatedFlagshipBay = flagship && !UsesOrbitalDeck;
        if (_titanclawShowcase?.Visible == true && !dedicatedFlagshipBay) _titanclawShowcase.SetActive(false);
        _apexShowcase?.SetActive(CurrentTab == HangarPanelTab.AircraftHangar && !flagship,
            spec.ClassId == AircraftClassId.KittyNeon);
        if (dedicatedFlagshipBay) _titanclawShowcase?.SetActive(true);
        if (_orbitalPadShadow != null) _orbitalPadShadow.Visible = UsesOrbitalDeck;
        bool showCradles = !UsesOrbitalDeck;
        if (_supportCradleFront != null) _supportCradleFront.Visible = showCradles;
        if (_supportCradleRearL != null) _supportCradleRearL.Visible = showCradles;
        if (_supportCradleRearR != null) _supportCradleRearR.Visible = showCradles;
        if (_flagshipCameraControls != null) _flagshipCameraControls.Visible = flagship;
        if (_flagshipMotto != null) _flagshipMotto.Visible = flagship;
        if (_orbitHint != null) _orbitHint.Text = flagship
            ? "Kéo chuột trái để xoay 360° · Cuộn để zoom"
            : "Giữ chuột trái và kéo để xoay máy bay";
        if (!flagship && !UsesOrbitalDeck && _camera != null)
        {
            float cameraHeight = spec.ClassId == AircraftClassId.KittyNeon ? 6.0f : 3.35f;
            float cameraDistance = spec.ClassId == AircraftClassId.ObsidianLeviathan ? 13.5f : 11.6f;
            _camera.Position = new Vector3(-0.35f, cameraHeight, cameraDistance);
            _camera.Fov = spec.ClassId == AircraftClassId.VelyxApex ? 42.0f : 46.0f;
            _camera.LookAt(new Vector3(-0.65f, 0.72f, -0.45f), Vector3.Up);
        }
        if (_aircraftVisuals is { } visuals && visuals.CurrentClassId != spec.ClassId)
        {
            visuals.SetAircraftClass(spec.ClassId);
            _userOrbitOffsetDeg = 0f;
            SetFlagshipView(0);
            if (dedicatedFlagshipBay && !UserSettings.ReduceCameraEffects)
            {
                _flagshipIntro = 0f;
                if (_skipFlagshipIntro != null) _skipFlagshipIntro.Visible = true;
                if (_camera != null) _camera.Fov = 48f;
            }
        }
        if (_aircraftVisuals != null) _aircraftVisuals.Scale = Vector3.One * (spec.ClassId == AircraftClassId.Colossus ? .012f : 1f);
        UpdateFlagshipLaunchButton();

        if (_acTitleLabel != null)
        {
            _acTitleLabel.Text = spec.DisplayName.ToUpperInvariant();
            _acTitleLabel.AddThemeFontSizeOverride("font_size", flagship ? 37 : 52);
        }
        if (_acRoleLabel != null) _acRoleLabel.Text = spec.RoleSubtitle;
        if (_rosterPositionLabel != null) _rosterPositionLabel.Text = $"{(int)spec.ClassId + 1:00} / {AircraftCatalog.All.Count:00}";

        AircraftClassSpec effectiveSpec = spec;
        HangarAircraftMeta? meta = null;
        if (_economySnapshot != null && _economySnapshot.ByClass.TryGetValue(spec.ClassId, out HangarAircraftMeta? foundMeta))
        {
            meta = foundMeta;
            effectiveSpec = foundMeta.SimulationSpec;
        }

        int cruiseKmh = Mathf.RoundToInt(effectiveSpec.MaxThrottleSpeed * 3.6f);
        int boostKmh = Mathf.RoundToInt(effectiveSpec.BoostMaxSpeed * 3.6f);
        if (_acNumericsLabel != null)
        {
            string verSuffix = _economySnapshot != null ? $"  ·  Config v{_economySnapshot.ActiveConfigVersion}" : string.Empty;
            _acNumericsLabel.Text =
                $"Máu {effectiveSpec.MaxHealth:F0}  ·  Khiên {effectiveSpec.MaxShield:F0}  ·  Tên lửa ×{effectiveSpec.MaxMissileCharges}\nBay {cruiseKmh}  /  Boost {boostKmh} km/h{verSuffix}";
        }

        int spdRating = meta?.SpeedRating ?? spec.SpeedRating;
        int fpRating = meta?.FirepowerRating ?? spec.FirepowerRating;
        int defRating = meta?.DefenseRating ?? spec.DefenseRating;
        int agiRating = meta?.AgilityRating ?? spec.AgilityRating;

        if (_barSpeed != null) _barSpeed.Value = spdRating;
        if (_valSpeed != null) _valSpeed.Text = spdRating.ToString();
        if (_barFirepower != null) _barFirepower.Value = fpRating;
        if (_valFirepower != null) _valFirepower.Text = fpRating.ToString();
        if (_barDefense != null) _barDefense.Value = defRating;
        if (_valDefense != null) _valDefense.Text = defRating.ToString();
        if (_barAgility != null) _barAgility.Value = agiRating;
        if (_valAgility != null) _valAgility.Text = agiRating.ToString();

        if (_abilityTitleLabel != null)
        {
            _abilityTitleLabel.Text = $"[Q]  {effectiveSpec.AbilityName}";
            _abilityTitleLabel.AddThemeColorOverride("font_color", flagship ? new Color("FF875B") : Accent);
        }
        if (_abilityDescLabel != null) _abilityDescLabel.Text = effectiveSpec.AbilityDescription;

        if (_ownershipStatusLabel != null)
        {
            if (meta == null)
            {
                _ownershipStatusLabel.Visible = spec.ClassId == AircraftClassId.FalconX;
                _ownershipStatusLabel.Text = "✓ MÁY BAY MẶC ĐỊNH MIỄN PHÍ";
                _ownershipStatusLabel.AddThemeColorOverride("font_color", Accent);
            }
            else if (meta.IsOwned)
            {
                _ownershipStatusLabel.Visible = true;
                _ownershipStatusLabel.Text = meta.AcquisitionMode == "Free"
                    ? "✓ ĐÃ SỞ HỮU (MIỄN PHÍ)"
                    : "✓ ĐÃ SỞ HỮU TRONG KHO";
                _ownershipStatusLabel.AddThemeColorOverride("font_color", Accent);
            }
            else if (meta.AcquisitionMode == "Coins")
            {
                _ownershipStatusLabel.Visible = true;
                _ownershipStatusLabel.Text = $"🔒 CHƯA SỞ HỮU  ·  GIÁ: {meta.CoinPrice:N0} XU (Bay thử miễn phí ở Huấn luyện)";
                _ownershipStatusLabel.AddThemeColorOverride("font_color", new Color("E5C677"));
            }
            else if (meta.AcquisitionMode == "Diamonds")
            {
                _ownershipStatusLabel.Visible = true;
                _ownershipStatusLabel.Text = $"💎 ĐỘC QUYỀN KIM CƯƠNG  ·  GIÁ: {meta.DiamondPrice:N0} KC (Không bán bằng Xu)";
                _ownershipStatusLabel.AddThemeColorOverride("font_color", new Color("56E3FF"));
            }
            else
            {
                _ownershipStatusLabel.Visible = true;
                _ownershipStatusLabel.Text = "★ PHIÊN BẢN ĐẶC BIỆT  ·  CHỈ ADMIN CẤP (Bay thử ở Huấn luyện)";
                _ownershipStatusLabel.AddThemeColorOverride("font_color", new Color("FFA3C8"));
            }
        }

        if (_btnUnlockAircraft != null)
        {
            bool canUnlockInShop = meta is { IsOwned: false, AcquisitionMode: "Coins" or "Diamonds" };
            _btnUnlockAircraft.Visible = canUnlockInShop && CurrentTab != HangarPanelTab.AircraftShop;
            _btnUnlockAircraft.Disabled = _unlockInFlight;
            if (canUnlockInShop && meta != null)
            {
                _btnUnlockAircraft.Text = meta.AcquisitionMode == "Diamonds"
                    ? $"💎 MỞ KHÓA ĐỘC QUYỀN · {meta.DiamondPrice:N0} KC"
                    : $"XEM TRONG CỬA HÀNG · {meta.CoinPrice:N0} XU";
            }
        }

        for (int i = 0; i < _aircraftClassButtons.Length; i++)
        {
            Button? btn = _aircraftClassButtons[i];
            if (btn == null) continue;
            AircraftClassSpec entry = AircraftCatalog.All[i];
            bool selected = entry.ClassId == spec.ClassId;
            btn.SetPressedNoSignal(selected);
            if (_aircraftRosterThumbs[i] is { } thumb && thumb.Texture == null)
            {
                thumb.Texture = NexusUiKit.LoadAircraftThumb(entry.CodeId);
            }
            if (_aircraftRosterPriceLabels[i] is { } subLbl)
            {
                if (_economySnapshot != null && _economySnapshot.ByClass.TryGetValue(entry.ClassId, out HangarAircraftMeta? btnMeta))
                {
                    subLbl.Text = btnMeta.IsOwned ? "Đã sở hữu"
                        : btnMeta.AcquisitionMode == "Diamonds" ? $"💎 {btnMeta.DiamondPrice:N0} KC"
                        : btnMeta.AcquisitionMode == "Coins" ? $"{btnMeta.CoinPrice:N0} xu" : "Đặc biệt";
                    subLbl.AddThemeColorOverride("font_color",
                        btnMeta.IsOwned ? new Color("6EE7FF")
                        : btnMeta.AcquisitionMode == "Diamonds" ? new Color("38BDF8") : Accent);
                }
                else
                {
                    subLbl.Text = entry.ClassId == AircraftClassId.FalconX ? "Miễn phí" : "";
                }
            }
            if (selected)
            {
                Callable.From(() =>
                {
                    if (IsInstanceValid(btn) && btn.IsVisibleInTree())
                    {
                        _aircraftRosterScroll?.EnsureControlVisible(btn);
                    }
                }).CallDeferred();
            }
        }
        RefreshAircraftShop();
        UpdateNexusShowcase(spec);
    }

    private void SetFlagshipView(int view)
    {
        _flagshipView = view;
        _flagshipZoom = 1f;
        _flagshipIntro = -1f;
        if (_skipFlagshipIntro != null) _skipFlagshipIntro.Visible = false;
        UpdateFlagshipLaunchButton();
    }

    private void UpdateFlagshipLaunchButton()
    {
        if (_startButton == null) return;
        _startButton.Disabled = !UsesOrbitalDeck && _flagshipIntro >= 0f;
    }

    private void UpdateFlagshipCamera(float dt)
    {
        if (_turntablePivot == null || _camera == null) return;

        Vector3 wideTarget = new(0.25f, 1.0f, -0.45f);
        Vector3 wideOffset = new(0.0f, 9.2f, 29.8f);
        Vector3 crown = _turntablePivot.ToGlobal(new Vector3(0, 1.1f, -10.3f));
        Vector3 reactor = _turntablePivot.ToGlobal(new Vector3(0, 1.2f, 1.0f));
        Vector3 engines = _turntablePivot.ToGlobal(new Vector3(0, -0.2f, 10.4f));
        Vector3 focus = _flagshipView switch { 1 => crown, 2 => reactor, 3 => engines, _ => wideTarget };
        Vector3 offset = _flagshipView switch
        {
            1 => _turntablePivot.GlobalBasis * new Vector3(-3, 3.2f, -5.8f),
            2 => _turntablePivot.GlobalBasis * new Vector3(5, 9f, 5f),
            3 => _turntablePivot.GlobalBasis * new Vector3(3, 3.1f, 8.6f),
            _ => wideOffset
        };
        float fov = _flagshipView == 0 ? 43f : 48f;
        if (_flagshipIntro >= 0f)
        {
            _flagshipIntro += dt;
            if (_flagshipIntro < 2.3f)
            {
                float t = Mathf.SmoothStep(0, 1, _flagshipIntro / 2.3f);
                focus = crown.Lerp(reactor, t);
                offset = (_turntablePivot.GlobalBasis * new Vector3(-3.0f, 3.2f, -5.8f)).Lerp(new Vector3(-7, 7, 17), t);
            }
            else
            {
                float t = Mathf.SmoothStep(0, 1, Mathf.Clamp((_flagshipIntro - 2.3f) / 2.6f, 0f, 1f));
                focus = reactor.Lerp(wideTarget, t);
                offset = new Vector3(-7, 7, 17).Lerp(wideOffset, t);
                if (_flagshipIntro >= 4.9f) SetFlagshipView(0);
            }
        }
        _camera.GlobalPosition = focus + offset * _flagshipZoom;
        _camera.LookAt(focus, Vector3.Up);
        _camera.Fov = fov;
    }

    public void LaunchOfflineMode(PendingLaunchMode mode) =>
        RequestOfflineLaunch(mode, AzureCoastDeparture.Lighthouse);

    private void RequestOfflineLaunch(PendingLaunchMode mode, AzureCoastDeparture departure)
    {
        if (!CanEnterGame) return;
        BattleMapId map = UserSettings.MapFor(mode);
        if (BackendEconomyClient.RequiresGoogleSignIn)
        {
            _ = VerifyDeviceAndLaunchAsync(mode, map, departure);
            return;
        }
        LaunchOfflineModeCore(mode, map, departure);
    }

    private async System.Threading.Tasks.Task VerifyDeviceAndLaunchAsync(
        PendingLaunchMode mode, BattleMapId map, AzureCoastDeparture departure)
    {
        if (_accountBusy) return;
        _accountBusy = true;
        try
        {
            var reply = await BackendEconomyClient.ReadSignedInProfileAsync(_accountLifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (reply.Profile is { DeviceApproved: true, NeedsCallsign: false })
                LaunchOfflineModeCore(mode, map, departure);
            else if (reply.Profile != null || reply.Unauthorized)
                ApplyPilotProfile(reply);
            else
                SetEconomyStatus(reply.Message, isError: true);
        }
        catch (OperationCanceledException) { }
        finally { _accountBusy = false; }
    }

    private void LaunchOfflineModeCore(PendingLaunchMode mode, BattleMapId map, AzureCoastDeparture departure)
    {
        // Training Offline explicitly allows test-flying ALL aircraft (owned or unowned).
        if (mode != PendingLaunchMode.TrainingOffline &&
            IsBackendSynced &&
            UserSettings.SelectedAircraft != AircraftClassId.Titanclaw &&
            !IsAircraftOwned(UserSettings.SelectedAircraft))
        {
            AircraftClassSpec unowned = AircraftCatalog.Get(UserSettings.SelectedAircraft);
            PlayUiTone(_clickTone, -5.0f);
            SetEconomyStatus(
                $"⚠ Bạn chưa sở hữu {unowned.DisplayName}. Hãy mở khóa bằng xu, chọn Falcon X, hoặc vào Huấn luyện để bay thử!",
                isError: true);
            return;
        }

        CancelOnlinePreflight(silent: true);
        PlayUiTone(_confirmTone, -5.0f);
        if (map == BattleMapId.AzureCoast)
            LaunchContext.QueueAzureCoastFreeFlight(departure);
        else
            LaunchContext.QueueOfflineMode(mode);
        LaunchContext.SelectedMap = map;
        string label = map switch
        {
            BattleMapId.AzureCoast when departure == AzureCoastDeparture.SnowCanyon => "ĐANG TẢI HẺM NÚI TUYẾT...",
            BattleMapId.AzureCoast => "ĐANG TẢI AZURE COAST...",
            _ => "ĐANG TẢI CHIẾN TRƯỜNG..."
        };
        LaunchContext.TransitionViaLoading(GetTree(), BattleMaps.ClientScene(map), label);
    }

    internal void StartOnlineConnectionAttempt(string? customVersionOverride = null, (string Host, int Port)? testEndpoint = null)
    {
        if (!CanEnterGame || _accountBusy) return;
        if (_onlineTargetMode == ServerSessionMode.OpenSurvival)
        {
            if (!BattleMaps.AzureCoastAvailable) return;
            var endpoint = testEndpoint ?? SkyBattleNetwork.Resolve(ServerSessionMode.OpenSurvival);
            string pilot = _pilotProfile?.Player.Callsign ?? _callsignInput?.Text ?? UserSettings.PilotCallsign;
            LaunchContext.SelectedMap = BattleMapId.AzureCoast;
            LaunchContext.QueueOnlineMode(endpoint.Host, endpoint.Port, pilot, Guid.NewGuid().ToString("N"),
                SurvivalProtocol.Version, PendingLaunchMode.OpenSurvivalOnline);
            LaunchContext.TransitionViaLoading(GetTree(), LaunchContext.AzureCoastScenePath, "LOADING AZURE COAST...");
            return;
        }
        if (!(_onlineTargetMode == ServerSessionMode.CarrierBattle && LaunchContext.CarrierCaptainRequested) && IsBackendSynced &&
            UserSettings.SelectedAircraft != AircraftClassId.Titanclaw &&
            !IsAircraftOwned(UserSettings.SelectedAircraft))
        {
            AircraftClassSpec unowned = AircraftCatalog.Get(UserSettings.SelectedAircraft);
            SetOnlineStatus(
                HangarOnlineUiState.Rejected,
                $"⚠ Bạn chưa sở hữu {unowned.DisplayName}. Hãy mở khóa trong Hangar hoặc chọn Falcon X trước khi vào trận Online.");
            return;
        }
        LaunchContext.SelectedMap = UserSettings.MapFor(BattleMaps.Mode(_onlineTargetMode));
        string mapProtocol = customVersionOverride ?? BattleMaps.Protocol(_onlineTargetMode);
        var (host, port) = testEndpoint ?? SkyBattleNetwork.Resolve(_onlineTargetMode);
        if (_onlineTargetMode == ServerSessionMode.CarrierBattle)
        {
            LaunchContext.QueueOnlineMode(host, port, UserSettings.PilotCallsign, Guid.NewGuid().ToString("N"),
                NetProtocol.CarrierVersion, PendingLaunchMode.CarrierOnline);
            LaunchContext.TransitionViaLoading(GetTree(), BattleMaps.ClientScene(LaunchContext.SelectedMap), "ĐANG VÀO CHIẾN HẠM 4v4...");
            return;
        }
        string callsign = _pilotProfile?.Player.Callsign ?? _callsignInput?.Text ?? UserSettings.PilotCallsign;
        if (_onlineTargetMode == ServerSessionMode.Elimination)
        {
            string code = _roomCodeInput?.Text.Trim().ToUpperInvariant() ?? string.Empty;
            if (code.Length != 8 || !code.All(character => char.IsAsciiLetterOrDigit(character)))
            {
                SetOnlineStatus(HangarOnlineUiState.Rejected, "Nhập mã phòng gồm 8 ký tự.");
                _roomCodeInput?.GrabFocus();
                return;
            }
            UserSettings.SetPilotCallsign(callsign);
            LaunchContext.QueueEliminationRoom(host, port, UserSettings.PilotCallsign, code);
            LaunchContext.TransitionViaLoading(GetTree(), BattleMaps.ClientScene(LaunchContext.SelectedMap), "ĐANG VÀO PHÒNG RIÊNG...");
            return;
        }
        if (BackendEconomyClient.RequiresGoogleSignIn)
        {
            string sessionToken = Guid.NewGuid().ToString("N");
            if (_onlineTargetMode == ServerSessionMode.EndlessAirspace)
                LaunchContext.QueueEndlessOnlineMode(host, port, callsign, sessionToken, mapProtocol);
            else
                LaunchContext.QueueOnlineMode(host, port, callsign, sessionToken, mapProtocol);
            LaunchContext.TransitionViaLoading(GetTree(), BattleMaps.ClientScene(LaunchContext.SelectedMap), "ĐANG KẾT NỐI CHIẾN TRƯỜNG TRỰC TUYẾN...");
            return;
        }
        CancelOnlinePreflight(silent: true);
        UserSettings.SetPilotCallsign(callsign);
        _preflightHost = host;
        _preflightPort = port;
        _preflightObservedServerMode = ServerSessionMode.Domination;

        _preflightCallsign = UserSettings.PilotCallsign;
        _preflightToken = Guid.NewGuid().ToString("N")[..12];
        _preflightVersion = mapProtocol;

        _preflightEnet = new ENetConnection();
        Error err = _preflightEnet.CreateHost(maxPeers: 2, maxChannels: 2);
        if (err != Error.Ok)
        {
            _preflightEnet = null;
            GD.PushWarning($"[HANGAR] Network setup failed: {err}");
            SetOnlineStatus(HangarOnlineUiState.Rejected, "⚠ Không thể bắt đầu kết nối. Hãy thử lại.");
            return;
        }

        _preflightPeer = _preflightEnet.ConnectToHost(_preflightHost, _preflightPort, channels: 2);
        if (_preflightPeer == null)
        {
            _preflightEnet.Destroy();
            _preflightEnet = null;
            SetOnlineStatus(HangarOnlineUiState.Rejected, $"⚠ Không thể kết nối với {SkyBattleNetwork.DisplayName}.");
            return;
        }

        _preflightPeer.SetTimeout(16, 2500, 5000);
        _preflightTimeout = 3.2f;
        PlayUiTone(_clickTone, -6.0f);
        SetOnlineStatus(
            HangarOnlineUiState.Connecting,
            $"⏳ Đang kết nối với {SkyBattleNetwork.DisplayName}…");
    }

    public void CancelOnlinePreflight(bool silent)
    {
        if (_preflightPeer != null)
        {
            _preflightPeer.Send(0, NetProtocol.WriteSimple(NetMsgType.C2S_LeaveRoom), (int)ENetPacketPeer.FlagReliable);
            _preflightEnet?.Flush();
            _preflightPeer.PeerDisconnectNow(0);
        }
        _preflightEnet?.Destroy();
        _preflightEnet = null;
        _preflightPeer = null;

        if (!silent && OnlineUiState == HangarOnlineUiState.Connecting)
        {
            SetOnlineStatus(HangarOnlineUiState.Idle, "Đã hủy yêu cầu kết nối. Các chế độ Offline luôn sẵn sàng.");
        }
    }

    private void StepOnlinePreflight(float dt)
    {
        if (OnlineUiState != HangarOnlineUiState.Connecting || _preflightEnet == null)
        {
            return;
        }

        while (_preflightEnet != null)
        {
            Godot.Collections.Array ev = _preflightEnet.Service(0);
            if (ev.Count == 0) break;

            ENetConnection.EventType evType = (ENetConnection.EventType)(int)ev[0];
            if (evType == ENetConnection.EventType.None) break;

            ENetPacketPeer? peer = ev[1].Obj as ENetPacketPeer;
            switch (evType)
            {
                case ENetConnection.EventType.Connect:
                    peer?.Send(
                        0,
                        NetProtocol.WriteHello(_preflightVersion, _preflightToken, _preflightCallsign,
                            requestedAircraftCode: AircraftCatalog.Get(UserSettings.SelectedAircraft).CodeId,
                            supportsTitanclaw: true, supportsLaser: true, map: UserSettings.MapFor(_mapMode)),
                        (int)ENetPacketPeer.FlagReliable);
                    _preflightEnet?.Flush();
                    break;

                case ENetConnection.EventType.Disconnect:
                    if (OnlineUiState == HangarOnlineUiState.Connecting)
                    {
                        CancelOnlinePreflight(silent: true);
                        SetOnlineStatus(
                            HangarOnlineUiState.Disconnected,
                            $"⚠ Mất kết nối với {SkyBattleNetwork.DisplayName}.");
                    }
                    return;

                case ENetConnection.EventType.Receive:
                    if (peer != null)
                    {
                        while (_preflightEnet != null && peer.GetAvailablePacketCount() > 0)
                        {
                            byte[] raw = peer.GetPacket();
                            if (raw.Length > 0 && HandlePreflightPacket(raw))
                            {
                                return;
                            }
                        }
                    }
                    break;
            }
        }

        if (OnlineUiState == HangarOnlineUiState.Connecting)
        {
            _preflightTimeout -= dt;
            if (_preflightTimeout <= 0.0f)
            {
                CancelOnlinePreflight(silent: true);
                SetOnlineStatus(
                    HangarOnlineUiState.Timeout,
                    "⚠ Hết thời gian chờ. Hãy thử lại hoặc chọn một chế độ chơi đơn.");
            }
        }
    }

    private bool HandlePreflightPacket(byte[] raw)
    {
        using MemoryStream ms = new(raw);
        using BinaryReader br = new(ms);
        NetMsgType msgType = (NetMsgType)br.ReadByte();

        if (msgType == NetMsgType.S2C_SessionMode)
        {
            _preflightObservedServerMode = NetProtocol.ReadSessionMode(br);
            return false;
        }

        if (msgType == NetMsgType.S2C_JoinRejected)
        {
            string reason = NetProtocol.ReadJoinRejected(br);
            CancelOnlinePreflight(silent: true);
            bool isVersion = reason.Contains("phiên bản", StringComparison.OrdinalIgnoreCase) ||
                             reason.Contains("tương thích", StringComparison.OrdinalIgnoreCase);
            SetOnlineStatus(
                isVersion ? HangarOnlineUiState.VersionMismatch : HangarOnlineUiState.Rejected,
                isVersion
                    ? "⚠ Phiên bản game chưa tương thích. Hãy cập nhật game rồi thử lại."
                    : $"⚠ Bị từ chối vào phòng: {reason}");
            return true;
        }

        if (msgType == NetMsgType.S2C_Welcome)
        {
            if (_preflightObservedServerMode != _onlineTargetMode)
            {
                ServerSessionMode observed = _preflightObservedServerMode;
                CancelOnlinePreflight(silent: true);
                string mismatchMsg = observed == ServerSessionMode.Domination
                    ? "⚠ Endless Airspace hiện chưa sẵn sàng. Bạn có thể thử Domination Online."
                    : "⚠ Domination Online hiện chưa sẵn sàng. Hãy thử lại sau.";
                SetOnlineStatus(HangarOnlineUiState.Rejected, mismatchMsg);
                return true;
            }

            // Handshake verified! Release preflight socket cleanly and enter FlightTestScene with the verified token.
            string host = _preflightHost;
            int port = _preflightPort;
            string callsign = _preflightCallsign;
            string token = _preflightToken;
            bool isEndless = _onlineTargetMode == ServerSessionMode.EndlessAirspace;
            CancelOnlinePreflight(silent: true);

            PlayUiTone(_confirmTone, -4.0f);
            if (isEndless)
            {
                LaunchContext.QueueEndlessOnlineMode(host, port, callsign, token, BattleMaps.Protocol(_onlineTargetMode));
            }
            else
            {
                LaunchContext.QueueOnlineMode(host, port, callsign, token, BattleMaps.Protocol(_onlineTargetMode));
            }
            LaunchContext.TransitionViaLoading(GetTree(), BattleMaps.ClientScene(LaunchContext.SelectedMap), isEndless ? "ĐANG TẢI ENDLESS AIRSPACE..." : "ĐANG TẢI CHIẾN TRƯỜNG TRỰC TUYẾN...");
            return true;
        }

        return false;
    }

    private void SetOnlineStatus(HangarOnlineUiState state, string message)
    {
        OnlineUiState = state;
        if (_onlineStatusBox != null) _onlineStatusBox.Visible = message.Length > 0;
        if (_onlineStatusLabel != null)
        {
            _onlineStatusLabel.Text = message;
            Color textCol = state switch
            {
                HangarOnlineUiState.Connecting => new Color(1.0f, 0.88f, 0.42f),
                HangarOnlineUiState.Idle => Accent,
                _ => new Color(1.0f, 0.48f, 0.40f)
            };
            _onlineStatusLabel.AddThemeColorOverride("font_color", textCol);
        }

        if (_onlineStatusStyle != null)
        {
            _onlineStatusStyle.BorderColor = state switch
            {
                HangarOnlineUiState.Connecting => new Color(1.0f, 0.78f, 0.25f, 0.90f),
                HangarOnlineUiState.Idle => Border,
                _ => new Color(1.0f, 0.36f, 0.30f, 0.92f)
            };
        }

        if (_btnConnectOnline != null)
        {
            _btnConnectOnline.Text = state == HangarOnlineUiState.Connecting
                ? "Hủy kết nối"
                : _onlineTargetMode switch
                {
                    ServerSessionMode.EndlessAirspace => "Vào Endless Airspace",
                    ServerSessionMode.Elimination => "Vào phòng riêng",
                    _ => "Tham gia phòng online"
                };
        }
    }

    // =========================================================================
    // 3D HANGAR ENVIRONMENT & FALCON X SHOWCASE (TOP-LEFT REFERENCE)
    // =========================================================================

    private void BuildHangar3DEnvironment()
    {
        // 1. Indoor Tonemapped Environment with Hangar Sky Cubemap for PBR Metallic Reflections (Canopy, Fuselage & Deck)
        ProceduralSkyMaterial hangarReflectionSky = new()
        {
            SkyTopColor = new Color(0.46f, 0.50f, 0.57f),
            SkyHorizonColor = new Color(0.36f, 0.39f, 0.46f),
            GroundHorizonColor = new Color(0.14f, 0.24f, 0.34f),
            GroundBottomColor = new Color(0.06f, 0.10f, 0.16f),
            SunAngleMax = 35.0f,
            SunCurve = 0.15f
        };
        Godot.Environment env = new()
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.05f, 0.065f, 0.095f),
            Sky = new Sky { SkyMaterial = hangarReflectionSky },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightColor = new Color(0.32f, 0.36f, 0.44f),
            AmbientLightSkyContribution = 0.62f,
            AmbientLightEnergy = 1.45f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapWhite = 5.5f,
            GlowEnabled = true,
            GlowIntensity = 0.26f,
            GlowBloom = 0.025f,
            FogEnabled = true,
            FogLightColor = new Color(0.14f, 0.16f, 0.22f),
            FogDensity = 0.0045f
        };
        _worldEnv = new WorldEnvironment { Name = "HangarWorldEnvironment", Environment = env };
        AddChild(_worldEnv);

        Node3D bayRoot = new() { Name = "HangarBayGeometry" };
        AddChild(bayRoot);

        // Shared Architectural Materials (Showroom PBR polish)
        _floorMaterial = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.055f, 0.068f, 0.115f),
            Metallic = 0.82f,
            Roughness = 0.19f
        };
        StandardMaterial3D darkSteelMat = new()
        {
            AlbedoColor = new Color(0.085f, 0.102f, 0.155f),
            Metallic = 0.72f,
            Roughness = 0.28f
        };
        StandardMaterial3D wallPanelMat = new()
        {
            AlbedoColor = new Color(0.052f, 0.064f, 0.105f),
            Metallic = 0.54f,
            Roughness = 0.44f
        };
        StandardMaterial3D violetGlowMat = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.68f, 0.24f, 1.0f),
            EmissionEnabled = true,
            Emission = new Color(0.62f, 0.18f, 1.0f),
            EmissionEnergyMultiplier = 2.5f
        };
        StandardMaterial3D cyanGlowMat = new()
        {
            AlbedoColor = new Color(0.18f, 0.86f, 1.0f),
            EmissionEnabled = true,
            Emission = new Color(0.12f, 0.80f, 1.0f),
            EmissionEnergyMultiplier = 1.8f,
            Roughness = 0.2f
        };
        StandardMaterial3D amberGlowMat = new()
        {
            AlbedoColor = new Color(1.0f, 0.60f, 0.18f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.52f, 0.12f),
            EmissionEnergyMultiplier = 1.75f,
            Roughness = 0.2f
        };
        StandardMaterial3D warmLampMat = new()
        {
            AlbedoColor = new Color(1.0f, 0.84f, 0.58f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.72f, 0.36f),
            EmissionEnergyMultiplier = 2.6f
        };

        // 2. Main Brushed Metallic Hangar Floor Deck + Subtle Deck Seam Strips
        AddBox(bayRoot, "MainFloorDeck", new Vector3(34.0f, 0.4f, 28.0f), new Vector3(0.0f, -0.2f, -1.0f), _floorMaterial);
        for (int z = -10; z <= 6; z += 4)
        {
            AddBox(bayRoot, $"FloorSeamZ_{z}", new Vector3(28.0f, 0.015f, 0.08f), new Vector3(0.0f, 0.008f, z), darkSteelMat);
        }

        // 3. Central Circular Aircraft Turntable Platform (Positioned left-of-center so Right UI Dock never overlaps Falcon X even on 1152x720)
        Vector3 padCenter = new(-1.10f, 0.0f, -0.45f);
        AddCylinder(bayRoot, "TurntableOuterBevel", 5.25f, 5.55f, 0.14f, padCenter + new Vector3(0, 0.07f, 0), darkSteelMat, 48);
        AddCylinder(bayRoot, "TurntableInnerDeck", 4.65f, 4.75f, 0.22f, padCenter + new Vector3(0, 0.11f, 0), _floorMaterial, 48);
        AddCylinder(bayRoot, "TurntableCenterHub", 1.85f, 1.95f, 0.25f, padCenter + new Vector3(0, 0.125f, 0), darkSteelMat, 32);

        // Cyan & Violet Showroom Ring Grooves + Warm Amber Perimeter Segments
        foreach (float ringR in new[] { 4.55f, 5.42f })
        {
            MeshInstance3D ring = new()
            {
                Position = padCenter + new Vector3(0, 0.165f, 0),
                Mesh = new TorusMesh { InnerRadius = ringR - 0.035f, OuterRadius = ringR + 0.035f, Rings = 72, RingSegments = 8, Material = violetGlowMat },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            bayRoot.AddChild(ring);
        }
        int ringSegments = 12;
        for (int i = 0; i < ringSegments; i++)
        {
            float angle = (Mathf.Tau / ringSegments) * i;
            bool isAmberFront = i == 1 || i == 2 || i == 7 || i == 8;
            Vector3 segPos = padCenter + new Vector3(Mathf.Cos(angle) * 5.02f, 0.16f, Mathf.Sin(angle) * 5.02f);
            MeshInstance3D seg = AddBox(
                bayRoot,
                $"RimAccent_{i}",
                new Vector3(0.14f, 0.045f, 1.15f),
                segPos,
                isAmberFront ? amberGlowMat : violetGlowMat);
            seg.Rotation = new Vector3(0.0f, -angle, 0.0f);
        }

        // Two recessed cyan guide strips leading forward from the bay
        AddBox(bayRoot, "FloorCyanTrackL", new Vector3(0.10f, 0.02f, 4.8f), padCenter + new Vector3(-5.8f, 0.01f, -1.2f), cyanGlowMat);
        AddBox(bayRoot, "FloorCyanTrackR", new Vector3(0.10f, 0.02f, 4.8f), padCenter + new Vector3(5.8f, 0.01f, -1.2f), cyanGlowMat);

        // 4. Enclosed Industrial Bay Walls, Structural Ribs, Blast Doors & Ceiling Trusses
        AddBox(bayRoot, "RearBlastWall", new Vector3(32.0f, 12.0f, 0.8f), new Vector3(0.0f, 5.8f, -11.6f), wallPanelMat);
        AddBox(bayRoot, "RearBlastDoorLeft", new Vector3(5.8f, 7.6f, 0.35f), new Vector3(-3.0f, 3.8f, -11.0f), darkSteelMat);
        AddBox(bayRoot, "RearBlastDoorRight", new Vector3(5.8f, 7.6f, 0.35f), new Vector3(3.0f, 3.8f, -11.0f), darkSteelMat);
        AddBox(bayRoot, "BlastDoorCenterSeam", new Vector3(0.16f, 7.4f, 0.42f), new Vector3(0.0f, 3.8f, -10.95f), amberGlowMat);
        AddBox(bayRoot, "BlastDoorHeaderLight", new Vector3(11.8f, 0.14f, 0.45f), new Vector3(0.0f, 7.75f, -10.9f), cyanGlowMat);

        AddBox(bayRoot, "LeftBayWall", new Vector3(0.8f, 12.0f, 24.0f), new Vector3(-13.8f, 5.8f, -2.0f), wallPanelMat);
        AddBox(bayRoot, "RightBayWall", new Vector3(0.8f, 12.0f, 24.0f), new Vector3(13.8f, 5.8f, -2.0f), wallPanelMat);
        AddBox(bayRoot, "CeilingDeck", new Vector3(32.0f, 0.6f, 26.0f), new Vector3(0.0f, 11.4f, -2.0f), wallPanelMat);

        // Angled Structural Ribs & Warm Vertical Light Strips (visible in 3/4 background)
        float[] ribZ = { -9.2f, -4.4f, 0.6f };
        for (int i = 0; i < ribZ.Length; i++)
        {
            float z = ribZ[i];
            AddBox(bayRoot, $"LeftPillar_{i}", new Vector3(1.25f, 11.2f, 1.1f), new Vector3(-11.4f, 5.5f, z), darkSteelMat);
            AddBox(bayRoot, $"LeftPillarStrip_{i}", new Vector3(0.12f, 6.8f, 0.18f), new Vector3(-10.72f, 4.6f, z), amberGlowMat);

            AddBox(bayRoot, $"RightPillar_{i}", new Vector3(1.25f, 11.2f, 1.1f), new Vector3(11.4f, 5.5f, z), darkSteelMat);
            AddBox(bayRoot, $"RightPillarStrip_{i}", new Vector3(0.12f, 6.8f, 0.18f), new Vector3(10.72f, 4.6f, z), cyanGlowMat);

            // Overhead Gantry Beam + Ceiling Light Fixtures
            AddBox(bayRoot, $"OverheadGantry_{i}", new Vector3(23.5f, 0.75f, 0.85f), new Vector3(0.0f, 10.4f, z), darkSteelMat);
            MeshInstance3D lampL = AddBox(bayRoot, $"CeilingLampL_{i}", new Vector3(2.4f, 0.12f, 0.55f), new Vector3(-4.5f, 9.96f, z), warmLampMat);
            lampL.RotationDegrees = new Vector3(0, 0, -8);
            MeshInstance3D lampR = AddBox(bayRoot, $"CeilingLampR_{i}", new Vector3(2.4f, 0.12f, 0.55f), new Vector3(3.5f, 9.96f, z), warmLampMat);
            lampR.RotationDegrees = new Vector3(0, 0, 8);
        }

        // Background Wing Squadron Banner on Left Rear Pillar & Maintenance Crates for scale cues
        StandardMaterial3D bannerMat = new()
        {
            AlbedoColor = new Color(0.14f, 0.11f, 0.09f),
            Roughness = 0.75f
        };
        AddBox(bayRoot, "SquadronBanner", new Vector3(0.12f, 4.4f, 1.75f), new Vector3(-10.65f, 5.6f, -6.8f), bannerMat);
        AddBox(bayRoot, "SquadronBannerTrim", new Vector3(0.15f, 4.4f, 0.08f), new Vector3(-10.62f, 5.6f, -5.92f), amberGlowMat);
        AddBox(bayRoot, "SquadronBannerTrim2", new Vector3(0.15f, 4.4f, 0.08f), new Vector3(-10.62f, 5.6f, -7.68f), amberGlowMat);

        AddBox(bayRoot, "ToolConsoleRearL", new Vector3(2.4f, 1.35f, 1.2f), new Vector3(-7.4f, 0.68f, -8.4f), darkSteelMat);
        AddBox(bayRoot, "ToolConsoleScreen", new Vector3(1.6f, 0.45f, 0.08f), new Vector3(-7.4f, 1.55f, -7.78f), cyanGlowMat);
        AddBox(bayRoot, "SupplyCrateRearR1", new Vector3(1.8f, 1.15f, 1.6f), new Vector3(5.6f, 0.58f, -8.8f), darkSteelMat);
        AddBox(bayRoot, "SupplyCrateRearR2", new Vector3(1.3f, 0.85f, 1.3f), new Vector3(7.4f, 0.42f, -8.2f), darkSteelMat);

        StandardMaterial3D trimMat = new()
        {
            AlbedoColor = new Color(0.26f, 0.29f, 0.33f),
            Metallic = 0.45f,
            Roughness = 0.55f
        };
        StandardMaterial3D warningPaint = new()
        {
            AlbedoColor = new Color(0.64f, 0.39f, 0.11f),
            Roughness = 0.72f
        };
        foreach (float side in new[] { -1.0f, 1.0f })
        {
            float doorX = side * 3.0f;
            AddBox(bayRoot, $"DoorServicePanel_{side}", new Vector3(4.9f, 0.92f, 0.17f), new Vector3(doorX, 2.6f, -10.77f), wallPanelMat);
            AddBox(bayRoot, $"DoorRail_{side}", new Vector3(4.9f, 0.16f, 0.20f), new Vector3(doorX, 4.8f, -10.73f), trimMat);
            AddBox(bayRoot, $"DoorGuide_{side}", new Vector3(0.26f, 8.1f, 0.38f), new Vector3(side * 6.05f, 4.1f, -10.72f), trimMat);
            for (int stripe = 0; stripe < 5; stripe++)
            {
                MeshInstance3D paint = AddBox(bayRoot, $"DeckWarning_{side}_{stripe}", new Vector3(0.18f, 0.014f, 0.75f),
                    padCenter + new Vector3(side * (2.35f + stripe * 0.28f), 0.02f, 5.48f), warningPaint);
                paint.RotationDegrees = new Vector3(0, side * 35.0f, 0);
                paint.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
        }

        // 5. Falcon X (Exact Same Raven X9 GLB via FalconXVisual.tscn) on Turntable Pivot
        _turntablePivot = new Node3D
        {
            Name = "FalconTurntablePivot",
            Position = padCenter,
            RotationDegrees = new Vector3(0.0f, BaseAircraftYawDeg, 0.0f)
        };
        AddChild(_turntablePivot);

        // Sleek Ground Support Cradles under fuselage/landing skids (hidden on floating Orbital Lobby deck!)
        _supportCradleFront = AddBox(_turntablePivot, "SupportCradleFront", new Vector3(0.55f, 0.36f, 0.75f), new Vector3(0.0f, 0.34f, -1.95f), darkSteelMat);
        _supportCradleRearL = AddBox(_turntablePivot, "SupportCradleRearL", new Vector3(0.48f, 0.38f, 0.85f), new Vector3(-0.98f, 0.35f, 1.65f), darkSteelMat);
        _supportCradleRearR = AddBox(_turntablePivot, "SupportCradleRearR", new Vector3(0.48f, 0.38f, 0.85f), new Vector3(0.98f, 0.35f, 1.65f), darkSteelMat);

        // Contact Shadow + Golden/Violet Energy Reflection Disc under real-time 3D aircraft on Orbital Lobby deck
        Shader? padShader = GD.Load<Shader>("res://shaders/NexusPadShadow.gdshader");
        if (padShader != null)
        {
            _orbitalPadShadow = new MeshInstance3D
            {
                Name = "OrbitalPadContactShadow",
                Position = new Vector3(0.0f, 0.16f, 0.0f),
                RotationDegrees = new Vector3(-90f, 0f, 0f),
                Mesh = new QuadMesh { Size = new Vector2(11.8f, 11.8f) },
                MaterialOverride = new ShaderMaterial { Shader = padShader },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _turntablePivot.AddChild(_orbitalPadShadow);
        }

        PackedScene? falconVisualScene = GD.Load<PackedScene>("res://scenes/aircraft/FalconXVisual.tscn");
        if (falconVisualScene != null)
        {
            _aircraftVisuals = falconVisualScene.Instantiate<AircraftVisuals>();
            _aircraftVisuals.Name = "FalconXVisual";
            _aircraftVisuals.UseHangarMaterials = true;
            // Slight nose-up heroic stance above turntable deck (belly clears Y=0.22 cleanly)
            _aircraftVisuals.Position = new Vector3(0.0f, 0.92f, 0.0f);
            _aircraftVisuals.RotationDegrees = new Vector3(2.4f, 0.0f, -1.8f);
            _turntablePivot.AddChild(_aircraftVisuals);
        }

        // Neutral task lighting keeps the graphite finish readable under the warm fixtures.
        DirectionalLight3D overheadFill = new()
        {
            Name = "HangarOverheadFill",
            RotationDegrees = new Vector3(-48.0f, -28.0f, 0.0f),
            LightColor = new Color(0.89f, 0.94f, 1.0f),
            LightEnergy = 1.25f,
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 45.0f
        };
        AddChild(overheadFill);

        _keySpotLight = new SpotLight3D
        {
            Name = "NeutralKeySpotLight",
            Position = new Vector3(1.8f, 8.2f, 6.6f),
            LightColor = new Color(1.0f, 0.96f, 0.90f),
            LightEnergy = 9.0f,
            SpotRange = 26.0f,
            SpotAngle = 52.0f,
            SpotAttenuation = 0.42f,
            ShadowEnabled = true
        };
        AddChild(_keySpotLight);
        _keySpotLight.LookAt(padCenter + new Vector3(0.2f, 0.9f, 0.4f), Vector3.Up);

        _rimSpotLight = new SpotLight3D
        {
            Name = "AmberRimSpotLight",
            Position = new Vector3(-7.2f, 6.6f, -5.8f),
            LightColor = new Color(1.0f, 0.73f, 0.45f),
            LightEnergy = 5.8f,
            SpotRange = 18.0f,
            SpotAngle = 40.0f,
            SpotAttenuation = 0.9f,
            ShadowEnabled = false
        };
        AddChild(_rimSpotLight);
        _rimSpotLight.LookAt(padCenter + new Vector3(-0.2f, 1.1f, -0.2f), Vector3.Up);

        OmniLight3D cyanTurntableFill = new()
        {
            Name = "CyanTurntableFill",
            Position = padCenter + new Vector3(0.8f, 0.85f, 2.4f),
            LightColor = new Color(0.18f, 0.84f, 1.0f),
            LightEnergy = 1.2f,
            OmniRange = 9.0f,
            OmniAttenuation = 0.55f
        };
        AddChild(cyanTurntableFill);

        OmniLight3D noseFillLight = new()
        {
            Name = "NoseCanopyFillLight",
            Position = new Vector3(4.0f, 4.1f, 3.4f),
            LightColor = new Color(0.88f, 0.94f, 1.0f),
            LightEnergy = 5.0f,
            OmniRange = 15.0f,
            OmniAttenuation = 0.50f
        };
        AddChild(noseFillLight);

        OmniLight3D bayBackFill = new()
        {
            Name = "RearBayWarmGlow",
            Position = new Vector3(-1.5f, 6.8f, -6.8f),
            LightColor = new Color(1.0f, 0.72f, 0.46f),
            LightEnergy = 3.0f,
            OmniRange = 22.0f,
            OmniAttenuation = 0.45f
        };
        AddChild(bayBackFill);

        // 7. Three-Quarter Hero Camera (Frames entire nose, canopy & wings cleanly at both 1920x1080 and narrower 1152x720 windows)
        _camera = new Camera3D
        {
            Name = "HangarCamera3D",
            Position = new Vector3(-0.35f, 3.35f, 11.6f),
            Fov = 46.0f,
            Near = 0.15f,
            Far = 120.0f,
            Current = true
        };
        AddChild(_camera);
        _camera.LookAt(new Vector3(-0.65f, 0.72f, -0.45f), Vector3.Up);
    }

    private static MeshInstance3D AddBox(Node3D parent, string name, Vector3 size, Vector3 pos, Material mat)
    {
        MeshInstance3D mi = new()
        {
            Name = name,
            Position = pos,
            Mesh = new BoxMesh { Size = size, Material = mat }
        };
        parent.AddChild(mi);
        return mi;
    }

    private static MeshInstance3D AddCylinder(
        Node3D parent,
        string name,
        float topR,
        float botR,
        float height,
        Vector3 pos,
        Material mat,
        int segments)
    {
        MeshInstance3D mi = new()
        {
            Name = name,
            Position = pos,
            Mesh = new CylinderMesh
            {
                TopRadius = topR,
                BottomRadius = botR,
                Height = height,
                RadialSegments = segments,
                Material = mat
            }
        };
        parent.AddChild(mi);
        return mi;
    }

    // =========================================================================
    // RESPONSIVE, KEYBOARD-ACCESSIBLE VIETNAMESE HANGAR UI
    // =========================================================================

    private void BuildHangarInterface()
    {
        CanvasLayer uiLayer = new() { Name = "HangarUiLayer", Layer = 5 };
        AddChild(uiLayer);

        Control root = new()
        {
            Name = "HangarUiRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        uiLayer.AddChild(root);
        _gameUiRoot = root;
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        BuildNexusHeader(root);
        BuildNexusSidebar(root);
        BuildNexusHome(root);
        BuildAircraftRoster(root);
        BuildShopCarouselDock(root);
        BuildCommandDock(root);
        BuildMonetizationOverlays(root);
        var noticesLayer=new CanvasLayer {Name="GameNoticesLayer",Layer=7};
        AddChild(noticesLayer);
        noticesLayer.AddChild(new GameNoticePanel {Name="GameNotices"});
    }

    private void BuildAircraftDetails(Control root)
    {
        VBoxContainer details = new()
        {
            Name = "FalconIdentityCard",
            MouseFilter = Control.MouseFilterEnum.Pass,
            CustomMinimumSize = new Vector2(310, 0),
            Visible = false
        };
        details.AddThemeConstantOverride("separation", 11);
        root.AddChild(details);
        _nexusAircraftPanel = details;

        // Names can wrap independently of the aircraft stats.
        _acTitleLabel = CreateHeading("", 52, Foreground);
        _acTitleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        details.AddChild(_acTitleLabel);

        _acRoleLabel = CreateTextLabel("", 17, Muted);
        _acRoleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        details.AddChild(_acRoleLabel);

        PanelContainer stats = new() { MouseFilter = Control.MouseFilterEnum.Pass };
        stats.AddThemeStyleboxOverride("panel", CreateSurface(new Color(0.055f, 0.083f, 0.105f, 0.84f), Border, 12, 17));
        details.AddChild(stats);

        VBoxContainer statsContent = new() { MouseFilter = Control.MouseFilterEnum.Pass };
        statsContent.AddThemeConstantOverride("separation", 11);
        stats.AddChild(statsContent);

        GridContainer statGrid = new() { Columns = 3, MouseFilter = Control.MouseFilterEnum.Ignore };
        statGrid.AddThemeConstantOverride("h_separation", 12);
        statGrid.AddThemeConstantOverride("v_separation", 8);
        statsContent.AddChild(statGrid);

        AddHangarStatCell(statGrid, "Tốc độ", out _barSpeed, out _valSpeed);
        AddHangarStatCell(statGrid, "Hỏa lực", out _barFirepower, out _valFirepower);
        AddHangarStatCell(statGrid, "Phòng thủ", out _barDefense, out _valDefense);
        AddHangarStatCell(statGrid, "Cơ động", out _barAgility, out _valAgility);

        _acNumericsLabel = CreateTextLabel("", 13, Muted);
        _acNumericsLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statsContent.AddChild(_acNumericsLabel);

        HSeparator divider = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        divider.AddThemeStyleboxOverride("separator", new StyleBoxLine { Color = Border });
        statsContent.AddChild(divider);

        _abilityTitleLabel = CreateHeading("", 16, Accent);
        _abilityTitleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statsContent.AddChild(_abilityTitleLabel);
        _abilityDescLabel = CreateTextLabel("", 14, Foreground);
        _abilityDescLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statsContent.AddChild(_abilityDescLabel);

        _ownershipStatusLabel = CreateHeading("✓ MÁY BAY MẶC ĐỊNH MIỄN PHÍ", 13, Accent);
        _ownershipStatusLabel.Name = "AircraftOwnershipLabel";
        _ownershipStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statsContent.AddChild(_ownershipStatusLabel);

        _btnUnlockAircraft = CreateStyledButton("MỞ KHÓA BẰNG XU", primary: true, minHeight: 40);
        _btnUnlockAircraft.Name = "BtnUnlockSelectedAircraft";
        _btnUnlockAircraft.Visible = false;
        _btnUnlockAircraft.Pressed += () => OpenAircraftShop();
        statsContent.AddChild(_btnUnlockAircraft);

        _flagshipMotto = CreateHeading(TitanclawDefinition.Motto, 13, new Color("FF7B55"));
        _flagshipMotto.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _flagshipMotto.Visible = false;
        details.AddChild(_flagshipMotto);

        Label orbitHint = CreateTextLabel("Giữ chuột trái và kéo để xoay máy bay", 15, Foreground);
        orbitHint.Name = "OrbitHint";
        _orbitHint = orbitHint;
        details.AddChild(orbitHint);
        orbitHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        _flagshipCameraControls = new HBoxContainer { Name = "TitanclawCameraControls", Visible = false };
        details.AddChild(_flagshipCameraControls);
        _flagshipCameraControls.AddThemeConstantOverride("separation", 5);
        string[] views = ["Toàn cảnh", "Mũi", "Reactor", "Động cơ"];
        for (int i = 0; i < views.Length; i++)
        {
            int view = i;
            Button button = CreateStyledButton(views[i], false, 34);
            button.Name = $"BtnTitanclawView{view}";
            button.Pressed += () => SetFlagshipView(view);
            _flagshipCameraControls.AddChild(button);
        }
        _skipFlagshipIntro = CreateStyledButton("Bỏ qua giới thiệu", false, 34);
        _skipFlagshipIntro.Name = "BtnSkipTitanclawIntro";
        _skipFlagshipIntro.Pressed += () => SetFlagshipView(0);
        details.AddChild(_skipFlagshipIntro);
    }

    private void BuildAircraftRoster(Control root)
    {
        PanelContainer rosterDock = new() { Name = "AircraftRosterDock" };
        _aircraftRosterDock = rosterDock;
        root.AddChild(rosterDock);
        rosterDock.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
        rosterDock.AnchorLeft = 0.16f;
        rosterDock.OffsetLeft = 10;
        rosterDock.OffsetRight = -38;
        rosterDock.OffsetTop = -190;
        rosterDock.OffsetBottom = -20;
        rosterDock.AddThemeStyleboxOverride("panel", NexusUiKit.DockFleetTray(18, 12));

        VBoxContainer rosterBox = new();
        rosterBox.AddThemeConstantOverride("separation", 6);
        rosterDock.AddChild(rosterBox);

        HBoxContainer rosterHeader = new();
        rosterHeader.AddThemeConstantOverride("separation", 10);
        rosterBox.AddChild(rosterHeader);

        Label rosterTitle = CreateHeading("Kho máy bay", 20, Foreground);
        rosterTitle.VerticalAlignment = VerticalAlignment.Center;
        rosterHeader.AddChild(rosterTitle);
        _rosterPositionLabel = CreateTextLabel("", 13, Muted);
        _rosterPositionLabel.VerticalAlignment = VerticalAlignment.Center;
        rosterHeader.AddChild(_rosterPositionLabel);
        rosterHeader.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        Button previous = CreateNexusButton("‹", "BtnRosterPrev", 32, () => StepAircraftSelection(-1));
        previous.CustomMinimumSize = new Vector2(40, 32);
        previous.TooltipText = "Máy bay trước";
        previous.AccessibilityName = previous.TooltipText;
        rosterHeader.AddChild(previous);

        Button next = CreateNexusButton("›", "BtnRosterNext", 32, () => StepAircraftSelection(1));
        next.CustomMinimumSize = new Vector2(40, 32);
        next.TooltipText = "Máy bay tiếp theo";
        next.AccessibilityName = next.TooltipText;
        rosterHeader.AddChild(next);

        _aircraftRosterScroll = new ScrollContainer
        {
            Name = "AircraftRosterScroll",
            FollowFocus = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            ScrollHorizontalCustomStep = 172,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        rosterBox.AddChild(_aircraftRosterScroll);
        HScrollBar rosterTrack = _aircraftRosterScroll.GetHScrollBar();
        rosterTrack.AddThemeStyleboxOverride("scroll", CreateSurface(new Color("0E1A26"), new Color("0E1A26"), 4, 3));
        rosterTrack.AddThemeStyleboxOverride("grabber", CreateSurface(new Color("5B7894"), new Color("5B7894"), 4, 0));
        rosterTrack.AddThemeStyleboxOverride("grabber_highlight", CreateSurface(Accent, Accent, 4, 0));
        rosterTrack.AddThemeStyleboxOverride("grabber_pressed", CreateSurface(Accent, Accent, 4, 0));
        HBoxContainer aircraftButtons = new()
        {
            Name = "AircraftButtons",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        aircraftButtons.AddThemeConstantOverride("separation", 10);
        _aircraftRosterScroll.AddChild(aircraftButtons);

        for (int i = 0; i < AircraftCatalog.All.Count; i++)
        {
            AircraftClassSpec spec = AircraftCatalog.All[i];
            Button button = new()
            {
                Name = $"BtnAircraft_{spec.CodeId}",
                CustomMinimumSize = new Vector2(158, 108),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                ToggleMode = true,
                TooltipText = spec.RoleSubtitle,
                AccessibilityName = spec.DisplayName
            };
            NexusUiKit.StyleAircraftCardButton(button);

            VBoxContainer cardContent = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
            cardContent.AddThemeConstantOverride("separation", 2);
            button.AddChild(cardContent);
            cardContent.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            cardContent.OffsetLeft = 8;
            cardContent.OffsetRight = -8;
            cardContent.OffsetTop = 6;
            cardContent.OffsetBottom = -6;

            TextureRect thumb = new()
            {
                Texture = NexusUiKit.LoadAircraftThumb(spec.CodeId),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 52),
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            cardContent.AddChild(thumb);
            _aircraftRosterThumbs[i] = thumb;

            Label titleLbl = CreateHeading(spec.DisplayName, 14, Colors.White);
            titleLbl.HorizontalAlignment = HorizontalAlignment.Center;
            titleLbl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            cardContent.AddChild(titleLbl);

            Label subLbl = CreateTextLabel(spec.ClassId == AircraftClassId.FalconX ? "Miễn phí" : "", 12, Accent);
            subLbl.HorizontalAlignment = HorizontalAlignment.Center;
            cardContent.AddChild(subLbl);
            _aircraftRosterPriceLabels[i] = subLbl;

            button.Pressed += () =>
            {
                PlayUiTone(_clickTone, -7.0f);
                SelectAircraft(spec.ClassId);
                button.SetPressedNoSignal(true);
            };
            _aircraftClassButtons[i] = button;
            aircraftButtons.AddChild(button);
        }
    }

    private void StepAircraftSelection(int direction)
    {
        int count = AircraftCatalog.All.Count;
        int next = ((int)UserSettings.SelectedAircraft + direction + count) % count;
        PlayUiTone(_clickTone, -7.0f);
        SelectAircraft(AircraftCatalog.All[next].ClassId);
    }

    private void BuildCommandDock(Control root)
    {
        _commandScroll = new ScrollContainer
        {
            Name = "DockScroll",
            FollowFocus = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        root.AddChild(_commandScroll);
        _commandScroll.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.RightWide);
        _commandScroll.AnchorLeft = 0.706f;
        _commandScroll.OffsetLeft = 8;
        _commandScroll.OffsetRight = -38;
        _commandScroll.AnchorTop = 0.15f;
        _commandScroll.OffsetTop = 0;
        _commandScroll.OffsetBottom = -28;
        _commandScroll.Visible = false;

        PanelContainer rightDock = new() { Name = "RightCommandDock", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rightDock.AddThemeStyleboxOverride("panel", NexusUiKit.PanelGlassGold(22, 20));
        _commandScroll.AddChild(rightDock);
        VBoxContainer dockContent = new();
        rightDock.AddChild(dockContent);
        dockContent.AddThemeConstantOverride("separation", 12);
        Button close = CreateNexusButton("‹  VỀ SẢNH", "BtnCloseNexusPanel", 39, () => ShowTab(HangarPanelTab.ModeSelect));
        close.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
        dockContent.AddChild(close);

        BuildAircraftDetails(dockContent);
        BuildNexusServerPanel(dockContent);
        BuildModeSelectSubPanel(dockContent);
        BuildOnlineConnectSubPanel(dockContent);
        BuildSettingsSubPanel(dockContent);
        BuildAircraftShop(dockContent);
        BuildPilotProfilePanel(dockContent);
    }

    private void BuildModeSelectSubPanel(Control parent)
    {
        _modePanel = new VBoxContainer { Name = "ModeSelectSubPanel", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _modePanel.AddThemeConstantOverride("separation", 8);
        parent.AddChild(_modePanel);

        _modePanel.AddChild(CreateHeading("Chọn chế độ", 32, Foreground));
        _modePanel.AddChild(CreateMapPicker("ModeMapPicker"));
        AddSectionTitle(_modePanel, "CHƠI ĐƠN");

        AddModeButton(_modePanel, "BtnDominationOffline", "Domination 4v4", "Chiếm ba cứ điểm cùng bot",
            () => LaunchOfflineMode(PendingLaunchMode.DominationOffline));


        GridContainer soloModes = new() { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        soloModes.AddThemeConstantOverride("h_separation", 8);
        soloModes.AddThemeConstantOverride("v_separation", 8);
        _modePanel.AddChild(soloModes);

        AddModeButton(soloModes, "BtnFreeForAll", "Free for All", "Đấu tự do",
            () => LaunchOfflineMode(PendingLaunchMode.FreeForAll));
        AddModeButton(soloModes, "BtnTeamDeathmatch", "Team Deathmatch", "Đấu đội 4v4",
            () => LaunchOfflineMode(PendingLaunchMode.TeamDeathmatch));
        AddModeButton(soloModes, "BtnSurvival", "Survival", "Sinh tồn theo đợt",
            () => LaunchOfflineMode(PendingLaunchMode.Survival));
        AddModeButton(soloModes, "BtnTrainingOffline", "Huấn luyện", "Tập không chiến",
            () => LaunchOfflineMode(PendingLaunchMode.TrainingOffline));
        AddModeButton(_modePanel, "BtnFreeFlight", "Bay tự do", "Khám phá bản đồ đã chọn",
            () => LaunchOfflineMode(PendingLaunchMode.FreeFlight));

        AddSectionTitle(_modePanel, "TRỰC TUYẾN");
        AddModeButton(_modePanel, "BtnCarrierCaptain", "Chiến hạm 4v4 · Chỉ huy", "Lái Colossus · Laser · Ngư lôi",
            () => { LaunchContext.CarrierCaptainRequested = true; OpenOnlineMode(ServerSessionMode.CarrierBattle); });
        AddModeButton(_modePanel, "BtnCarrierPilot", "Chiến hạm 4v4 · Phi công", "Xuất kích từ tàu mẹ · SHIFT để cất cánh",
            () => { LaunchContext.CarrierCaptainRequested = false; OpenOnlineMode(ServerSessionMode.CarrierBattle); });
        AddModeButton(_modePanel, "BtnDominationOnline", "Domination Online", "Chiếm cứ điểm 4v4",
            () => OpenOnlineMode(ServerSessionMode.Domination));
        AddModeButton(_modePanel, "BtnEndlessAirspace", "Endless Airspace", "Phiên mở · Tiếp tế và kiểm soát khu vực",
            () => OpenOnlineMode(ServerSessionMode.EndlessAirspace));
        if (BattleMaps.AzureCoastAvailable)
            AddModeButton(_modePanel, "BtnOpenSurvival", "Open World Survival", "Azure Coast · Level up in battle",
                () => OpenOnlineMode(ServerSessionMode.OpenSurvival));
        AddModeButton(_modePanel, "BtnEliminationOnline", "Phòng riêng", "Nhập mã phòng · Đấu một mạng",
            () => OpenOnlineMode(ServerSessionMode.Elimination));
    }

    private void OpenOnlineMode(ServerSessionMode mode)
    {
        PlayUiTone(_clickTone, -8.0f);
        ShowOnlineConnectTab(mode);
    }

    private static void AddSectionTitle(VBoxContainer parent, string text)
    {
        PanelContainer heading = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        heading.AddThemeStyleboxOverride("panel", new StyleBoxEmpty { ContentMarginTop = 9 });
        heading.AddChild(CreateHeading(text, 15, Muted));
        parent.AddChild(heading);
    }

    private void AddModeButton(Control parent, string name, string title, string description, Action startMode, bool initiallySelected = false)
    {
        Button button = CreateStyledButton("", primary: false, minHeight: 57);
        button.ToggleMode = true;
        button.Name = name;
        button.AccessibilityName = title;
        button.AccessibilityDescription = description;
        button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        button.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8.0f);
            SelectMode(button, title, startMode);
            if (CurrentTab == HangarPanelTab.ModeBrowser) ShowTab(HangarPanelTab.ModeSelect);
        };
        parent.AddChild(button);

        MarginContainer padding = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        padding.AddThemeConstantOverride("margin_left", 12);
        padding.AddThemeConstantOverride("margin_right", 12);
        button.AddChild(padding);
        padding.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        HBoxContainer row = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 4);
        padding.AddChild(row);
        VBoxContainer copy = new()
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        copy.AddThemeConstantOverride("separation", 2);
        row.AddChild(copy);
        copy.AddChild(CreateHeading(title, 17, Foreground));
        copy.AddChild(CreateTextLabel(description, 15, Muted));
        if (parent is not GridContainer)
        {
            Label arrow = CreateTextLabel("›", 23, Accent);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(arrow);
        }
        if (initiallySelected) SelectMode(button, title, startMode);
    }

    private void SelectMode(Button button, string title, Action startMode)
    {
        SelectMapMode(MapModeForButton(button.Name));
        _selectedModeButton?.SetPressedNoSignal(false);
        _selectedModeButton = button;
        button.SetPressedNoSignal(true);
        _startSelectedMode = startMode;
        if (_selectedModeLabel != null)
        {
            _selectedModeLabel.Text = title;
            _selectedModeLabel.Visible = !_nexusModeCards.Contains(button);
        }
    }

    private void BuildOnlineConnectSubPanel(Control parent)
    {
        _onlinePanel = new VBoxContainer
        {
            Name = "OnlineConnectSubPanel",
            Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _onlinePanel.AddThemeConstantOverride("separation", 9);
        parent.AddChild(_onlinePanel);
        _onlinePanel.AddChild(CreateMapPicker("OnlineMapPicker"));

        _onlineTitleLabel = CreateHeading("Domination Online", 30, Foreground);
        _onlineTitleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _onlinePanel.AddChild(_onlineTitleLabel);
        _onlineDescLabel = CreateTextLabel(
            "Không chiến trực tuyến theo đội.",
            15,
            Muted);
        _onlineDescLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _onlinePanel.AddChild(_onlineDescLabel);

        PanelContainer networkBadge = new() { Name = "OnlineNetworkBadge" };
        networkBadge.AddThemeStyleboxOverride("panel", CreateSurface(new Color("14222B"), Border, 8, 11));
        Label networkName = CreateTextLabel(SkyBattleNetwork.DisplayName, 15, Accent);
        networkName.Name = "OnlineNetworkName";
        networkBadge.AddChild(networkName);
        _onlinePanel.AddChild(networkBadge);

        _roomCodeRow = new VBoxContainer { Visible = false };
        _roomCodeRow.AddThemeConstantOverride("separation", 6);
        _roomCodeRow.AddChild(CreateTextLabel("Mã phòng (nhập mã mời hoặc tự tạo phòng mới)", 14, Foreground));
        _roomCodeInput = CreateFocusableLineEdit(string.Empty, "8 ký tự", maxLength: 8);
        _roomCodeInput.Name = "EliminationRoomCode";
        _roomCodeRow.AddChild(_roomCodeInput);

        HBoxContainer createRow = new();
        createRow.AddThemeConstantOverride("separation", 8);
        _roomMaxPlayersInput = new SpinBox
        {
            Name = "SpinPrivateRoomCapacity",
            MinValue = 2,
            MaxValue = 8,
            Step = 1,
            Value = 8,
            Suffix = " ng",
            CustomMinimumSize = new Vector2(96, 36)
        };
        createRow.AddChild(_roomMaxPlayersInput);

        _btnCreatePrivateRoom = CreateStyledButton("+ Tạo phòng mới", primary: false, minHeight: 36);
        _btnCreatePrivateRoom.Name = "BtnCreatePrivateRoom";
        _btnCreatePrivateRoom.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _btnCreatePrivateRoom.Pressed += () => _ = CreatePlayerPrivateRoomAsync();
        createRow.AddChild(_btnCreatePrivateRoom);
        _roomCodeRow.AddChild(createRow);
        _onlinePanel.AddChild(_roomCodeRow);

        _onlinePanel.AddChild(CreateTextLabel("Tên phi công", 14, Foreground));
        _callsignInput = CreateFocusableLineEdit(UserSettings.PilotCallsign, "FalconVN", maxLength: 18);
        _callsignInput.Editable = !BackendEconomyClient.RequiresGoogleSignIn;
        _callsignInput.Name = "OnlineCallsignInput";
        _onlinePanel.AddChild(_callsignInput);

        _onlineStatusBox = new PanelContainer { Name = "OnlineStatusBox" };
        _onlineStatusStyle = CreateSurface(new Color("14222B"), Border, 8, 12);
        _onlineStatusBox.AddThemeStyleboxOverride("panel", _onlineStatusStyle);
        _onlineStatusLabel = CreateTextLabel(
            string.Empty,
            14,
            Foreground);
        _onlineStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _onlineStatusBox.AddChild(_onlineStatusLabel);
        _onlinePanel.AddChild(_onlineStatusBox);

        _btnConnectOnline = CreateStyledButton("Tham gia phòng online", primary: true, minHeight: 42);
        _btnConnectOnline.Name = "BtnConnectOnline";
        _btnConnectOnline.Pressed += () =>
        {
            if (OnlineUiState == HangarOnlineUiState.Connecting)
            {
                CancelOnlinePreflight(silent: false);
            }
            else
            {
                StartOnlineConnectionAttempt();
            }
        };
        _onlinePanel.AddChild(_btnConnectOnline);

        _btnBackFromOnline = CreateStyledButton("‹  Quay lại  (Esc)", primary: false, minHeight: 44);
        _btnBackFromOnline.Name = "BtnBackFromOnline";
        _btnBackFromOnline.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8.0f);
            ShowTab(HangarPanelTab.ModeSelect);
        };
        _onlinePanel.AddChild(_btnBackFromOnline);
    }

    private void BuildSettingsSubPanel(Control parent)
    {
        _settingsPanel = new VBoxContainer
        {
            Name = "SettingsSubPanel",
            Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _settingsPanel.AddThemeConstantOverride("separation", 8);
        parent.AddChild(_settingsPanel);

        _settingsPanel.AddChild(CreateHeading("Cài đặt", 32, Foreground));
        _settingsPanel.AddChild(CreateTextLabel("Thay đổi được lưu tự động.", 15, Muted));
        AddSectionTitle(_settingsPanel, "ÂM THANH VÀ CAMERA");

        // 1. Master Volume
        _volLabel = CreateTextLabel("Âm lượng hiệu ứng: 75%", 15, Foreground);
        _settingsPanel.AddChild(_volLabel);
        _volSlider = CreateFocusableSlider(0, 100, 5, 75);
        _volSlider.Name = "VolumeSlider";
        _volSlider.ValueChanged += val =>
        {
            if (_updatingSettingsControls) return;
            UserSettings.SetMasterVolume((float)(val / 100.0));
            PlayUiTone(_clickTone, -9.0f);
        };
        _settingsPanel.AddChild(_volSlider);

        // 2. Camera Shake
        _shakeLabel = CreateTextLabel("Rung camera chiến đấu: 75%", 15, Foreground);
        _settingsPanel.AddChild(_shakeLabel);
        _shakeSlider = CreateFocusableSlider(0, 100, 5, 75);
        _shakeSlider.Name = "ShakeSlider";
        _shakeSlider.ValueChanged += val =>
        {
            if (_updatingSettingsControls) return;
            UserSettings.SetCameraShakeScale((float)(val / 100.0));
        };
        _settingsPanel.AddChild(_shakeSlider);

        // 3. Comfort Mode (Reduce Camera Effects)
        _reduceFxCheck = CreateFocusableCheckBox("Giảm hiệu ứng camera");
        _reduceFxCheck.TooltipText = "Giảm rung chấn và thay đổi góc nhìn khi giao tranh.";
        _reduceFxCheck.Name = "ReduceFxCheck";
        _reduceFxCheck.Toggled += pressed =>
        {
            if (_updatingSettingsControls) return;
            UserSettings.SetReduceCameraEffects(pressed);
        };
        _settingsPanel.AddChild(_reduceFxCheck);

        AddSectionTitle(_settingsPanel, "ĐIỀU KHIỂN");

        // 4. Mouse Sensitivity
        _sensLabel = CreateTextLabel("Độ nhạy chuột: 100%", 15, Foreground);
        _settingsPanel.AddChild(_sensLabel);
        _sensSlider = CreateFocusableSlider(20, 250, 5, 100);
        _sensSlider.Name = "MouseSensSlider";
        _sensSlider.ValueChanged += val =>
        {
            if (_updatingSettingsControls) return;
            UserSettings.SetMouseSensitivity((float)(val / 100.0));
        };
        _settingsPanel.AddChild(_sensSlider);

        // 5. Invert Vertical Axis
        _invertPitchCheck = CreateFocusableCheckBox("Đảo trục dọc chuột");
        _invertPitchCheck.Name = "InvertPitchCheck";
        _invertPitchCheck.Toggled += pressed =>
        {
            if (_updatingSettingsControls) return;
            UserSettings.SetInvertPitch(pressed);
        };
        _settingsPanel.AddChild(_invertPitchCheck);

        // 6. Graphics Quality Preset
        AddSectionTitle(_settingsPanel, "ĐỒ HỌA");
        _presetOption = new OptionButton
        {
            Name = "PresetOptionButton",
            CustomMinimumSize = new Vector2(0, 36),
            FocusMode = Control.FocusModeEnum.All
        };
        _presetOption.AddItem("Performance · Ưu tiên tốc độ khung hình", (int)GraphicsQualityPreset.Performance);
        _presetOption.AddItem("High · Khử răng cưa và bóng đổ", (int)GraphicsQualityPreset.High);
        ApplyControlFocusTheme(_presetOption);
        _presetOption.AddThemeStyleboxOverride("normal", CreateSurface(new Color("19232D"), Border, 8, 8));
        _presetOption.AddThemeStyleboxOverride("hover", CreateSurface(new Color("233241"), Border, 8, 8));
        _presetOption.ItemSelected += idx =>
        {
            if (_updatingSettingsControls) return;
            GraphicsQualityPreset chosen = idx == 1 ? GraphicsQualityPreset.High : GraphicsQualityPreset.Performance;
            UserSettings.SetGraphicsPreset(chosen);
            PlayUiTone(_clickTone, -8.0f);
        };
        _settingsPanel.AddChild(_presetOption);

        HBoxContainer btnRow = new();
        btnRow.AddThemeConstantOverride("separation", 8);
        _settingsPanel.AddChild(btnRow);

        _btnResetDefaults = CreateStyledButton("Khôi phục mặc định", primary: false, minHeight: 44);
        _btnResetDefaults.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _btnResetDefaults.Pressed += () =>
        {
            UserSettings.ResetToDefaults();
            PlayUiTone(_clickTone, -7.0f);
        };
        btnRow.AddChild(_btnResetDefaults);

        _btnCloseSettings = CreateStyledButton("Hoàn tất", primary: true, minHeight: 44);
        _btnCloseSettings.Name = "BtnCloseSettings";
        _btnCloseSettings.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _btnCloseSettings.Pressed += () =>
        {
            PlayUiTone(_confirmTone, -6.0f);
            ShowTab(HangarPanelTab.ModeSelect);
        };
        btnRow.AddChild(_btnCloseSettings);
    }

    // =========================================================================
    // SETTINGS SYNCHRONIZATION & VISUAL PRESET APPLICATION
    // =========================================================================

    private void OnUserSettingsChanged()
    {
        ApplySettingsToHangar();
        SyncSettingsControlsFromModel();
        RefreshSelectedAircraftShowcase();
    }

    private static void AddHangarStatCell(GridContainer grid, string name, out ProgressBar bar, out Label value)
    {
        grid.AddChild(CreateTextLabel(name, 14, Muted));
        bar = new ProgressBar
        {
            MaxValue = 100,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(80, 7),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        StyleBoxFlat trackBox = CreateSurface(new Color("1B2A3A"), new Color("2C4257"), 3, 0);
        StyleBoxFlat fillBox = CreateSurface(new Color("F4B948"), new Color("FFE6A3"), 3, 0);
        fillBox.ShadowColor = new Color(1.0f, 0.74f, 0.28f, 0.42f);
        fillBox.ShadowSize = 4;
        bar.AddThemeStyleboxOverride("background", trackBox);
        bar.AddThemeStyleboxOverride("fill", fillBox);
        grid.AddChild(bar);
        value = CreateHeading("", 14, Foreground);
        value.CustomMinimumSize = new Vector2(28, 0);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        grid.AddChild(value);
    }

    private void ApplySettingsToHangar()
    {
        UserSettings.ApplyGlobalAudioBus();

        GraphicsQualityPreset preset = UserSettings.GraphicsPreset;
        Viewport? vp = GetViewport();
        if (vp != null)
        {
            vp.Msaa3D = preset == GraphicsQualityPreset.High ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled;
        }

        if (_rimSpotLight != null)
        {
            _rimSpotLight.ShadowEnabled = preset == GraphicsQualityPreset.High;
        }

        if (_worldEnv?.Environment != null)
        {
            _worldEnv.Environment.GlowIntensity = preset == GraphicsQualityPreset.High ? 0.36f : 0.26f;
        }

        if (_floorMaterial != null)
        {
            _floorMaterial.Roughness = preset == GraphicsQualityPreset.High ? 0.35f : 0.42f;
        }

    }

    private void SyncSettingsControlsFromModel()
    {
        _updatingSettingsControls = true;

        int volPct = Mathf.RoundToInt(UserSettings.MasterVolume * 100.0f);
        int shakePct = Mathf.RoundToInt(UserSettings.CameraShakeScale * 100.0f);
        int sensPct = Mathf.RoundToInt(UserSettings.MouseSensitivity * 100.0f);

        if (_volLabel != null) _volLabel.Text = $"Âm lượng hiệu ứng: {volPct}%";
        if (_volSlider != null) _volSlider.Value = volPct;

        if (_shakeLabel != null) _shakeLabel.Text = $"Rung camera chiến đấu: {shakePct}%";
        if (_shakeSlider != null) _shakeSlider.Value = shakePct;

        if (_reduceFxCheck != null) _reduceFxCheck.ButtonPressed = UserSettings.ReduceCameraEffects;

        if (_sensLabel != null) _sensLabel.Text = $"Độ nhạy chuột: {sensPct}%";
        if (_sensSlider != null) _sensSlider.Value = sensPct;

        if (_invertPitchCheck != null) _invertPitchCheck.ButtonPressed = UserSettings.InvertPitch;

        if (_presetOption != null)
        {
            _presetOption.Selected = UserSettings.GraphicsPreset == GraphicsQualityPreset.High ? 1 : 0;
        }

        _updatingSettingsControls = false;
    }

    private void SyncOnlineInputsFromSettings()
    {
        bool isEndless = _onlineTargetMode == ServerSessionMode.EndlessAirspace;
        bool isElimination = _onlineTargetMode == ServerSessionMode.Elimination;
        if (_roomCodeRow != null) _roomCodeRow.Visible = isElimination;
        if (_roomCodeInput != null && isElimination) _roomCodeInput.Text = LaunchContext.RoomCode;
        if (_onlineTitleLabel != null)
        {
            _onlineTitleLabel.Text = _onlineTargetMode == ServerSessionMode.OpenSurvival ? "Open World Survival"
                : _onlineTargetMode == ServerSessionMode.CarrierBattle ? "Chiến hạm mẹ 4v4" : isElimination ? "Phòng riêng" : isEndless ? "Endless Airspace" : "Domination Online";
        }
        if (_onlineDescLabel != null)
        {
            _onlineDescLabel.Text = _onlineTargetMode == ServerSessionMode.OpenSurvival
                ? "Azure Coast · Collect energy to level up. Your Hangar aircraft is a skin in Survival."
                : _onlineTargetMode == ServerSessionMode.CarrierBattle
                ? (LaunchContext.CarrierCaptainRequested ? "Chỉ huy Colossus · W/S lực đẩy · Chuột lái và lên/xuống · Chuột trái laser · Chuột phải ngư lôi" : "Phi công · SHIFT cất cánh từ tàu mẹ · Hồi sinh trong khoang") : isElimination ? "Nhập mã mời. Trận bắt đầu khi quản trị viên mở phòng." : isEndless
                ? "Phiên mở liên tục trên Archipelago Frontier."
                : "Không chiến trực tuyến theo đội.";
        }
        if (_callsignInput != null) _callsignInput.Text = UserSettings.PilotCallsign;
    }

    private void UpdateHeaderNavHighlight()
    {
        bool settingsActive = CurrentTab == HangarPanelTab.Settings;
        bool shopActive = CurrentTab == HangarPanelTab.AircraftShop;
        bool profileActive = CurrentTab == HangarPanelTab.Profile;
        UpdateNexusNavigation();
        _navShopButton?.SetPressedNoSignal(shopActive);
        _navProfileButton?.SetPressedNoSignal(profileActive);
        _navSettingsBtn?.SetPressedNoSignal(settingsActive);
    }

    private static StyleBoxFlat CreateSurface(Color background, Color border, int radius, int padding)
    {
        StyleBoxFlat style = new() { BgColor = background, BorderColor = border };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(radius);
        style.ContentMarginLeft = style.ContentMarginRight = padding;
        style.ContentMarginTop = style.ContentMarginBottom = padding;
        return style;
    }

    private static StyleBoxFlat CreateHighContrastFocusBox()
    {
        StyleBoxFlat focus = CreateSurface(Colors.Transparent, Accent, 9, 0);
        focus.SetBorderWidthAll(2);
        return focus;
    }

    private static void ApplyControlFocusTheme(Control ctrl)
    {
        ctrl.FocusMode = Control.FocusModeEnum.All;
        ctrl.AddThemeStyleboxOverride("focus", CreateHighContrastFocusBox());
    }

    private static Button CreateStyledButton(string text, bool primary, float minHeight)
    {
        Button button = new()
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, minHeight),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        ApplyControlFocusTheme(button);
        button.AddThemeFontSizeOverride("font_size", 15);
        Color textColor = primary ? Ink : Foreground;
        button.AddThemeColorOverride("font_color", textColor);
        button.AddThemeColorOverride("font_focus_color", textColor);
        button.AddThemeColorOverride("font_hover_color", textColor);
        button.AddThemeColorOverride("font_pressed_color", primary ? Ink : Accent);
        button.AddThemeColorOverride("font_hover_pressed_color", primary ? Ink : Accent);

        StyleBoxFlat normal = CreateSurface(primary ? Accent : new Color("19232D"), primary ? Accent : Border, 9, 11);
        normal.ContentMarginTop = normal.ContentMarginBottom = 5;
        StyleBoxFlat hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = primary ? Accent.Lightened(0.17f) : new Color("233241");
        hover.BorderColor = primary ? hover.BgColor : new Color("576D81");
        StyleBoxFlat pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = primary ? Accent.Darkened(0.12f) : new Color("493520");
        pressed.BorderColor = primary ? pressed.BgColor : Accent;
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        return button;
    }

    private static LineEdit CreateFocusableLineEdit(string text, string placeholder, int maxLength = 64)
    {
        LineEdit edit = new()
        {
            Text = text,
            PlaceholderText = placeholder,
            MaxLength = maxLength,
            CustomMinimumSize = new Vector2(0, 44)
        };
        ApplyControlFocusTheme(edit);
        edit.AddThemeColorOverride("font_color", Foreground);
        edit.AddThemeColorOverride("font_placeholder_color", Muted);
        edit.AddThemeStyleboxOverride("normal", CreateSurface(new Color("121B24"), Border, 8, 10));
        return edit;
    }

    private static HSlider CreateFocusableSlider(double min, double max, double step, double value)
    {
        HSlider slider = new()
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            Value = value,
            CustomMinimumSize = new Vector2(0, 28)
        };
        ApplyControlFocusTheme(slider);
        slider.AddThemeStyleboxOverride("slider", CreateSurface(new Color("283744"), new Color("283744"), 4, 3));
        slider.AddThemeStyleboxOverride("grabber_area", CreateSurface(Accent, Accent, 4, 3));
        slider.AddThemeStyleboxOverride("grabber_area_highlight", CreateSurface(Accent.Lightened(0.2f), Accent, 4, 3));
        return slider;
    }

    private static CheckBox CreateFocusableCheckBox(string text)
    {
        CheckBox checkBox = new() { Text = text, CustomMinimumSize = new Vector2(0, 34) };
        ApplyControlFocusTheme(checkBox);
        checkBox.AddThemeFontSizeOverride("font_size", 15);
        checkBox.AddThemeColorOverride("font_color", Foreground);
        return checkBox;
    }

    private static Label CreateHeading(string text, int fontSize, Color color)
    {
        Label label = CreateTextLabel(text, fontSize, color);
        label.AddThemeFontOverride("font", CreateHeadingFont());
        return label;
    }

    private static FontVariation CreateHeadingFont() => new()
    {
        BaseFont = ThemeDB.FallbackFont,
        VariationEmbolden = 0.55f
    };

    private static Label CreateTextLabel(string text, int fontSize, Color color)
    {
        Label label = new() { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    // =========================================================================
    // SUBTLE PROCEDURAL UI AUDIO (VERIFIES LIVE VOLUME IN HANGAR)
    // =========================================================================

    private void BuildUiAudioFeedback()
    {
        _uiAudioPlayer = new AudioStreamPlayer { Name = "HangarUiAudio" };
        AddChild(_uiAudioPlayer);

        _clickTone = BuildToneWav(0.038f, (t, dur) =>
        {
            float env = MathF.Exp(-t * 70.0f);
            return MathF.Sin(MathF.Tau * 1180.0f * t) * env * 0.45f;
        });

        _confirmTone = BuildToneWav(0.095f, (t, dur) =>
        {
            float env = MathF.Pow(1.0f - t / dur, 1.3f);
            float f = t < 0.045f ? 980.0f : 1420.0f;
            return MathF.Sin(MathF.Tau * f * t) * env * 0.55f;
        });
    }

    private void PlayUiTone(AudioStreamWav? wav, float dbOffset)
    {
        if (wav == null || _uiAudioPlayer == null || UserSettings.MasterVolume <= 0.001f || DisplayServer.GetName() == "headless")
        {
            return;
        }
        _uiAudioPlayer.Stream = wav;
        _uiAudioPlayer.VolumeDb = dbOffset;
        _uiAudioPlayer.Play();
    }

    private static AudioStreamWav BuildToneWav(float durationSec, Func<float, float, float> fn)
    {
        const int sr = 22050;
        int n = Math.Max(64, (int)(sr * durationSec));
        byte[] bytes = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)sr;
            short pcm = (short)MathF.Round(Math.Clamp(fn(t, durationSec), -1.0f, 1.0f) * 26000.0f);
            bytes[i * 2] = (byte)(pcm & 0xFF);
            bytes[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sr,
            Stereo = false,
            Data = bytes
        };
    }

    private async System.Threading.Tasks.Task CreatePlayerPrivateRoomAsync()
    {
        if (_creatingPrivateRoom) return;
        _creatingPrivateRoom = true;
        if (_btnCreatePrivateRoom != null)
        {
            _btnCreatePrivateRoom.Disabled = true;
            _btnCreatePrivateRoom.Text = "Đang tạo phòng...";
        }
        SetOnlineStatus(HangarOnlineUiState.Connecting, "Đang gửi yêu cầu tạo phòng riêng...");
        try
        {
            int maxPlayers = _roomMaxPlayersInput != null ? (int)_roomMaxPlayersInput.Value : 8;
            var res = await BackendEconomyClient.CreatePrivateRoomAsync(maxPlayers);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (res.Ok && !string.IsNullOrWhiteSpace(res.Code))
            {
                if (_roomCodeInput != null) _roomCodeInput.Text = res.Code;
                if (DisplayServer.GetName() != "headless")
                    DisplayServer.ClipboardSet(res.Code);
                SetOnlineStatus(
                    HangarOnlineUiState.Idle,
                    $"Đã tạo phòng {res.Code} ({res.Capacity} chỗ · đã sao chép mã)! Gửi mã cho bạn bè rồi bấm 'Vào phòng riêng'.");
            }
            else
            {
                SetOnlineStatus(HangarOnlineUiState.Rejected, res.Message);
            }
        }
        finally
        {
            _creatingPrivateRoom = false;
            if (IsInstanceValid(this) && _btnCreatePrivateRoom != null)
            {
                _btnCreatePrivateRoom.Disabled = false;
                _btnCreatePrivateRoom.Text = "+ Tạo phòng mới";
            }
        }
    }
}
