using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Settings;
using SkyBattle3D.World;
using SkyBattle3D.Network;

namespace SkyBattle3D.Modes;

public enum GameSessionMode
{
    ModeSelect = 0,
    FreeFlight = 1,
    TrainingActive = 2,
    TrainingCompleted = 3,
    DominationActive = 4,
    DominationCompleted = 5,
    OnlineLobby = 6,
    OnlineDominationActive = 7,
    OnlineDominationCompleted = 8,
    FreeForAllActive = 9,
    FreeForAllCompleted = 10,
    TeamDeathmatchActive = 11,
    TeamDeathmatchCompleted = 12,
    SurvivalActive = 13,
    SurvivalCompleted = 14,
    OnlineEndlessActive = 15,
    OnlineElimination = 16
}

public enum TrainingStep
{
    FindTarget = 0,
    TailTarget = 1,
    GunElimination = 2,
    MissileAndDogfight = 3,
    Completed = 4
}

/// <summary>
/// Orchestrates Mode Entry (Domination 4v4 Offline, Training Offline, and Free Flight),
/// spawns 3 Allied Blue bots + 4 Enemy Red bots for Domination, and runs the 4-stage Training mission.
/// </summary>
public partial class TrainingDirector : Node
{
    [Export] public GameSessionMode InitialMode { get; set; } = GameSessionMode.ModeSelect;

    [ExportGroup("Free For All (FFA)")]
    [Export] public int FfaTargetScore { get; set; } = 12;
    [Export] public float FfaMatchDurationSeconds { get; set; } = 240.0f;

    [ExportGroup("Team Deathmatch (TDM)")]
    [Export] public int TdmTargetScore { get; set; } = 25;
    [Export] public float TdmMatchDurationSeconds { get; set; } = 240.0f;

    [ExportGroup("Survival (Waves)")]
    [Export] public float SurvivalWaveBreatherSeconds { get; set; } = 2.4f;

    public event Action? StateChanged;

    private GameSessionMode _sessionMode = GameSessionMode.ModeSelect;
    public GameSessionMode SessionMode
    {
        get => _sessionMode;
        private set
        {
            _sessionMode = value;
            if (_combatSim != null)
                _combatSim.TrainingLaserEnabled = value == GameSessionMode.TrainingActive;
        }
    }
    public TrainingStep CurrentStep { get; private set; } = TrainingStep.FindTarget;
    public float StepProgress01 { get; private set; }
    public float MissionElapsedSeconds { get; private set; }
    public string StepTitle { get; private set; } = string.Empty;
    public string StepInstruction { get; private set; } = string.Empty;

    public int Stage4MissileHits { get; private set; }
    public int Stage4Kills { get; private set; }
    public int ActiveBotCount => _spawnedBots.Count;
    public IReadOnlyList<BotAircraft> SpawnedBots => _spawnedBots;

    // Free for All state
    public float FfaRemainingSeconds { get; private set; }
    public int FfaActiveTargetScore { get; private set; } = 12;
    private readonly Dictionary<int, int> _ffaScores = new();
    private readonly Dictionary<int, string> _ffaNames = new();
    private static readonly Vector3 FfaArenaCenter = new(0.0f, 168.0f, -920.0f);
    private const float FfaRingRadius = 820.0f;

    // Team Deathmatch state
    public int TdmBlueScore { get; private set; }
    public int TdmRedScore { get; private set; }
    public float TdmRemainingSeconds { get; private set; }
    public int TdmActiveTargetScore { get; private set; } = 25;
    public MatchOutcome TdmOutcome { get; private set; } = MatchOutcome.InProgress;

    // Survival state
    public int SurvivalCurrentWave { get; private set; }
    public int SurvivalWavesCleared { get; private set; }
    public int SurvivalEnemiesRemaining { get; private set; }
    public int SurvivalTotalEnemiesDestroyed { get; private set; }
    public string SurvivalEliminationReason { get; private set; } = string.Empty;
    private float _survivalBreatherTimer;
    private float _activeSurvivalBreatherSeconds = 2.4f;

    private PlayerAircraft? _player;
    private CombatSimulation? _combatSim;
    private DominationSimulation? _domSim;
    private OnlineClientController? _onlineClient;
    private PackedScene? _botScene;
    private readonly List<BotAircraft> _spawnedBots = new();

    private float _findAccumSeconds;
    private float _tailAccumSeconds;
    private int _trainingConfigRequestId;

    private bool UsesOrbitalMap => _domSim?.OrbitalBattlefield == true;
    private Transform3D TrainingSpawnTransform => UsesOrbitalMap
        ? OrbitalBattlefieldLayout.GetSpawn(DominationSimulation.TeamBlue, 0) : CoastalTrainingSpawn;
    private Transform3D FreeFlightSpawnTransform => UsesOrbitalMap
        ? OrbitalBattlefieldLayout.GetSpawn(DominationSimulation.TeamBlue, 0) : CoastalFreeFlightSpawn;
    private Vector3 TrainingPoint(Vector3 point) => UsesOrbitalMap
        ? OrbitalBattlefieldLayout.BlueArrival + Basis.LookingAt(Vector3.Right) * (point - CoastalTrainingSpawn.Origin)
        : point;
    private Transform3D FfaSpawn(int slot)
    {
        if (!UsesOrbitalMap) return GetFfaRingSlotTransform(slot);
        float angle = Mathf.Tau * slot / 8f;
        Vector3 center = new(0, 520, 0);
        Vector3 position = center + new Vector3(Mathf.Cos(angle) * 1800, (slot % 2) * 40, Mathf.Sin(angle) * 1800);
        return new Transform3D(Basis.LookingAt((center - position).Normalized()), position);
    }

    private static readonly Transform3D CoastalTrainingSpawn = new(
        Basis.Identity,
        new Vector3(0.0f, 95.0f, 460.0f));

    private static readonly Transform3D CoastalFreeFlightSpawn = new(
        Basis.Identity,
        new Vector3(0.0f, 24.0f, 540.0f));

    public override void _Ready()
    {
        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _domSim = GetNodeOrNull<DominationSimulation>("../DominationSimulation");
        _onlineClient = GetNodeOrNull<OnlineClientController>("../OnlineClientController");
        _botScene = GD.Load<PackedScene>("res://scenes/aircraft/BotFighter.tscn");

        if (_combatSim != null)
        {
            _combatSim.DamageApplied += OnCombatDamageApplied;
        }

        if (_domSim != null)
        {
            _domSim.ZoneOwnerChanged += OnDominationZoneOwnerChanged;
            _domSim.MatchEnded += OnDominationMatchEnded;
        }

        if (_onlineClient != null)
        {
            _onlineClient.JoinedOnlineMatch += OnOnlineMatchSynced;
            _onlineClient.LeftOnlineMatch += EnterModeSelection;
            _onlineClient.ConnectionError += err =>
            {
                if (!(_onlineClient.TestAgentOverrideActive) && LaunchContext.LaunchedFromHangar)
                {
                    ReturnToHangar(err);
                    return;
                }

                SessionMode = GameSessionMode.OnlineLobby;
                if (_player != null) _player.GameplayOverlayBlockingInput = true;
                if (DisplayServer.GetName() != "headless") Input.MouseMode = Input.MouseModeEnum.Visible;
                StateChanged?.Invoke();
            };
        }

        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        if (args.Any(a => a == "--server"))
        {
            return;
        }

        bool isLegacyAutotestOrBench = args.Any(a => a == "--autotest-flight" || a == "--benchmark-route");
        bool isM03Test = args.Any(a => a == "--autotest-training" || a == "--benchmark-combat" || a == "--capture-m03-shots");
        bool isM04Test = args.Any(a => a == "--autotest-domination" || a == "--benchmark-domination" || a == "--capture-m04-shots");
        bool isM05Test = args.Any(a => a == "--online-test-role");
        bool isM09Test = args.Any(a => a == "--autotest-m09");
        bool isM10Test = args.Any(a => a == "--endless-test-role" || a == "--endless-load-clients");
        bool forceTraining = args.Any(a => a == "--start-training") || InitialMode == GameSessionMode.TrainingActive;
        bool forceDomination = args.Any(a => a is "--start-domination" or "--start-orbital") || InitialMode == GameSessionMode.DominationActive;
        bool forceFfa = args.Any(a => a == "--start-ffa") || InitialMode == GameSessionMode.FreeForAllActive;
        bool forceTdm = args.Any(a => a == "--start-tdm") || InitialMode == GameSessionMode.TeamDeathmatchActive;
        bool forceSurvival = args.Any(a => a == "--start-survival") || InitialMode == GameSessionMode.SurvivalActive;

        PendingLaunchMode fromHangar = LaunchContext.ConsumePendingMode();
        if (fromHangar != PendingLaunchMode.None)
        {
            switch (fromHangar)
            {
                case PendingLaunchMode.TrainingOffline:
                    StartTraining(captureMouse: true);
                    break;
                case PendingLaunchMode.FreeFlight:
                    StartFreeFlight(captureMouse: true);
                    break;
                case PendingLaunchMode.DominationOffline:
                case PendingLaunchMode.OrbitalDomination:
                    StartDominationMatch(captureMouse: true);
                    break;
                case PendingLaunchMode.FreeForAll:
                    StartFreeForAllMatch(captureMouse: true);
                    break;
                case PendingLaunchMode.TeamDeathmatch:
                    StartTeamDeathmatchMatch(captureMouse: true);
                    break;
                case PendingLaunchMode.Survival:
                    StartSurvivalMatch(captureMouse: true);
                    break;
                case PendingLaunchMode.CarrierOnline:
                    OpenOnlineLobby();
                    if (_onlineClient != null)
                    {
                        _onlineClient.SessionToken = LaunchContext.OnlineSessionToken;
                        _onlineClient.ConnectToRoom(LaunchContext.OnlineHost, LaunchContext.OnlinePort,
                            LaunchContext.OnlineCallsign, NetProtocol.CarrierVersion, resumeMatchId: LaunchContext.OnlineResumeMatchId);
                    }
                    break;

                case PendingLaunchMode.DominationOnline:
                case PendingLaunchMode.OrbitalOnline:
                case PendingLaunchMode.EndlessOnline:
                case PendingLaunchMode.EliminationOnline:
                    OpenOnlineLobby();
                    if (_onlineClient != null)
                    {
                        _onlineClient.SessionToken = LaunchContext.OnlineSessionToken;
                        _onlineClient.ConnectToRoom(
                            LaunchContext.OnlineHost,
                            LaunchContext.OnlinePort,
                            LaunchContext.OnlineCallsign,
                            LaunchContext.OnlineVersionOverride,
                            fromHangar == PendingLaunchMode.EliminationOnline ? LaunchContext.RoomCode : string.Empty,
                            LaunchContext.OnlineResumeMatchId);
                    }
                    break;
            }
            return;
        }

        if (_domSim?.OrbitalBattlefield == true && args.Contains("--start-orbital-online"))
        {
            OpenOnlineLobby();
            string host = ReadCliValue(args, "--host") ?? NetProtocol.DefaultHost;
            int port = int.TryParse(ReadCliValue(args, "--port"), out int selectedPort) ? selectedPort : NetProtocol.OrbitalPort;
            if (_onlineClient != null)
            {
                _onlineClient.SessionToken = LaunchContext.OnlineSessionToken;
                _onlineClient.ConnectToRoom(host, port, UserSettings.PilotCallsign, NetProtocol.OrbitalVersion);
            }
        }
        else if (isLegacyAutotestOrBench || isM03Test || isM04Test || isM05Test || isM09Test || isM10Test)
        {
            StartFreeFlight(captureMouse: false);
        }
        else if (forceSurvival)
        {
            StartSurvivalMatch(captureMouse: true);
        }
        else if (forceTdm)
        {
            StartTeamDeathmatchMatch(captureMouse: true);
        }
        else if (forceFfa)
        {
            StartFreeForAllMatch(captureMouse: true);
        }
        else if (forceDomination)
        {
            StartDominationMatch(captureMouse: true);
        }
        else if (forceTraining)
        {
            StartTraining(captureMouse: true);
        }
        else
        {
            EnterModeSelection();
        }
    }

    private static string? ReadCliValue(string[] args, string key)
    {
        int index = Array.IndexOf(args, key);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (SessionMode == GameSessionMode.OnlineElimination) return;
        if (_domSim?.OrbitalBattlefield == true && _onlineClient is { State: not OnlineConnectionState.Disconnected }) return;
        if (SessionMode == GameSessionMode.ModeSelect && @event is InputEventKey key && key.Pressed && !key.Echo)
        {
            if (key.PhysicalKeycode == Key.Key1 || key.PhysicalKeycode == Key.Enter || key.PhysicalKeycode == Key.KpEnter)
            {
                StartDominationMatch(captureMouse: true);
                GetViewport()?.SetInputAsHandled();
            }
            else if (key.PhysicalKeycode == Key.Key2)
            {
                StartTraining(captureMouse: true);
                GetViewport()?.SetInputAsHandled();
            }
            else if (key.PhysicalKeycode == Key.Key3)
            {
                StartFreeFlight(captureMouse: true);
                GetViewport()?.SetInputAsHandled();
            }
            else if (key.PhysicalKeycode == Key.Key4)
            {
                OpenOnlineLobby();
                GetViewport()?.SetInputAsHandled();
            }
        }
        else if (@event is InputEventKey fKey && fKey.Pressed && !fKey.Echo)
        {
            if (fKey.PhysicalKeycode == Key.F1)
            {
                StartTraining(captureMouse: true);
            }
            else if (fKey.PhysicalKeycode == Key.F2)
            {
                StartDominationMatch(captureMouse: true);
            }
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;

        if (SessionMode == GameSessionMode.FreeForAllActive)
        {
            MissionElapsedSeconds += dt;
            FfaRemainingSeconds = Mathf.Max(0.0f, FfaRemainingSeconds - dt);
            if (FfaRemainingSeconds <= 0.0f)
            {
                CompleteFreeForAllMatch();
            }
            return;
        }

        if (SessionMode == GameSessionMode.TeamDeathmatchActive)
        {
            MissionElapsedSeconds += dt;
            TdmRemainingSeconds = Mathf.Max(0.0f, TdmRemainingSeconds - dt);
            if (TdmRemainingSeconds <= 0.0f)
            {
                CompleteTeamDeathmatchMatch();
            }
            return;
        }

        if (SessionMode == GameSessionMode.SurvivalActive)
        {
            MissionElapsedSeconds += dt;
            if (_player == null || !_player.CombatState.IsAlive)
            {
                CompleteSurvivalMatch();
                return;
            }

            if (_survivalBreatherTimer > 0.0f)
            {
                _survivalBreatherTimer -= dt;
                if (_survivalBreatherTimer <= 0.0f)
                {
                    SpawnSurvivalWave(SurvivalCurrentWave + 1);
                }
                return;
            }

            int alive = 0;
            for (int i = 0; i < _spawnedBots.Count; i++)
            {
                if (IsInstanceValid(_spawnedBots[i]) && _spawnedBots[i].CombatState.IsAlive)
                {
                    alive++;
                }
            }
            SurvivalEnemiesRemaining = alive;

            if (alive == 0 && _spawnedBots.Count > 0)
            {
                SurvivalWavesCleared = SurvivalCurrentWave;
                _player.CombatState.Shield = Mathf.Min(_player.CombatState.MaxShield, _player.CombatState.Shield + 150.0f);
                _player.CombatState.MissileCharges = _player.CombatState.MaxMissileCharges;
                _player.ShowStatusMessage($"★ VƯỢT QUA ĐỢT {SurvivalCurrentWave}! Chuẩn bị Đợt {SurvivalCurrentWave + 1}...");
                _survivalBreatherTimer = _activeSurvivalBreatherSeconds;
                StateChanged?.Invoke();
            }
            return;
        }

        if (SessionMode != GameSessionMode.TrainingActive || _player == null || _combatSim == null)
        {
            return;
        }

        MissionElapsedSeconds += dt;

        switch (CurrentStep)
        {
            case TrainingStep.FindTarget:
                StepFindTarget(dt);
                break;

            case TrainingStep.TailTarget:
                StepTailTarget(dt);
                break;

            case TrainingStep.GunElimination:
                if (_spawnedBots.Count > 0)
                {
                    CombatantState bst = _spawnedBots[0].CombatState;
                    float totalMax = _combatSim.Config.MaxHealth + _combatSim.Config.MaxShield;
                    float cur = bst.IsAlive ? (bst.Health + bst.Shield) : 0.0f;
                    StepProgress01 = Mathf.Clamp(1.0f - cur / totalMax, 0.0f, 0.98f);
                }
                break;

            case TrainingStep.MissileAndDogfight:
                float mPart = Mathf.Min(1, Stage4MissileHits) * 0.5f;
                float kPart = Mathf.Clamp(Stage4Kills / 2.0f, 0.0f, 1.0f) * 0.5f;
                StepProgress01 = mPart + kPart;
                break;
        }
    }

    public void OpenOnlineLobby()
    {
        _domSim?.StopMatch();
        ClearSpawnedBots();
        _combatSim?.ResetArena(clearActorStats: true);
        SessionMode = GameSessionMode.OnlineLobby;

        if (_player != null)
        {
            _player.GameplayOverlayBlockingInput = true;
            _player.RestoreOfflineIdentity();
            bool orbital = _domSim?.OrbitalBattlefield == true;
            _player.SetSpawnTransform(orbital ? DominationSpawn(DominationSimulation.TeamBlue, 0) : FreeFlightSpawnTransform);
            _player.ResetToSpawn(orbital ? "VÀNH ĐAI HẮC THẠCH · ĐANG KẾT NỐI" : "SẢNH DOMINATION ONLINE");
        }

        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        StateChanged?.Invoke();
    }

    public void LeaveOnlineAndReturnToMenu()
    {
        ReturnToHangar();
    }

    public void ReturnToHangar(string? onlineAlert = null)
    {
        if (_onlineClient != null && _onlineClient.State != OnlineConnectionState.Disconnected)
        {
            _onlineClient.DisconnectFromServer(notifyServer: true, reason: string.Empty);
        }

        _domSim?.StopMatch();
        ClearSpawnedBots();
        _combatSim?.ResetArena(clearActorStats: true);

        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        LaunchContext.SetReturnToHangarOnlineAlert(onlineAlert ?? string.Empty);
        GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile,
            SkyBattle3D.Mobile.MobilePlatform.IsPlaytest ? "res://scenes/mobile/MobilePlaytest.tscn" : LaunchContext.HangarScenePath);
    }

    private void OnOnlineMatchSynced()
    {
        ClearSpawnedBots();
        if (_onlineClient?.ActiveSessionMode == ServerSessionMode.Elimination)
        {
            SessionMode = GameSessionMode.OnlineElimination;
            StateChanged?.Invoke();
            return;
        }
        if (_onlineClient != null && _onlineClient.ActiveSessionMode == ServerSessionMode.EndlessAirspace)
        {
            SessionMode = GameSessionMode.OnlineEndlessActive;
            bool isAutoAgent = _onlineClient.TestAgentOverrideActive;
            if (_player != null)
            {
                _player.GameplayOverlayBlockingInput = false;
                _player.SuppressNextClickFire();
                _player.ShowStatusMessage("ENDLESS AIRSPACE — Bay tự do giữa các khu vực & tranh kiện tiếp tế!");
            }
            if (!isAutoAgent && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
            {
                Input.MouseMode = Input.MouseModeEnum.Captured;
            }
            StateChanged?.Invoke();
            return;
        }

        if (_domSim != null && _domSim.Outcome != MatchOutcome.InProgress)
        {
            SessionMode = GameSessionMode.OnlineDominationCompleted;
            if (_player != null) _player.GameplayOverlayBlockingInput = true;
            if (DisplayServer.GetName() != "headless") Input.MouseMode = Input.MouseModeEnum.Visible;
        }
        else
        {
            SessionMode = GameSessionMode.OnlineDominationActive;
            bool isAutoAgent = _onlineClient?.TestAgentOverrideActive ?? false;
            if (_player != null)
            {
                _player.GameplayOverlayBlockingInput = false;
                _player.SuppressNextClickFire();
            }
            if (!isAutoAgent && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
            {
                Input.MouseMode = Input.MouseModeEnum.Captured;
            }
        }

        StateChanged?.Invoke();
    }

    public void EnterModeSelection()
    {
        if (!IsInsideTree())
        {
            return;
        }
        if (_onlineClient != null && _onlineClient.State != OnlineConnectionState.Disconnected)
        {
            _onlineClient.DisconnectFromServer(notifyServer: true, reason: string.Empty);
        }
        if (_combatSim != null) _combatSim.AuthoritativeSimulation = true;
        if (_domSim != null) _domSim.AuthoritativeSimulation = true;
        _player?.RestoreOfflineIdentity();
        _domSim?.StopMatch();
        ClearSpawnedBots();
        _combatSim?.ResetArena(clearActorStats: true);
        SessionMode = GameSessionMode.ModeSelect;

        if (_player != null)
        {
            _player.GameplayOverlayBlockingInput = true;
            _player.SetSpawnTransform(FreeFlightSpawnTransform);
            _player.ResetToSpawn("MENU CHỌN CHẾ ĐỘ CHƠI");
        }

        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        StateChanged?.Invoke();
    }

    public void StartFreeFlight(bool captureMouse = true)
    {
        _domSim?.StopMatch();
        ClearSpawnedBots();
        if (_combatSim != null)
        {
            _combatSim.WeaponsEnabled = true;
            _combatSim.ResetArena(clearActorStats: true);
        }

        SessionMode = GameSessionMode.FreeFlight;
        StepTitle = "BAY TỰ DO · " + BattleMaps.Name(UsesOrbitalMap ? BattleMapId.Orbital : BattleMapId.Archipelago).ToUpperInvariant();
        StepInstruction = "Nhấn T: Bay mẫu 65s · L: Hoàng hôn · P: Preset · F1: Training · F2: Domination";

        if (_player != null)
        {
            _player.RestoreOfflineIdentity();
            _player.GameplayOverlayBlockingInput = false;
            _player.CombatControlsEnabled = true;
            _player.SuppressNextClickFire();
            _player.SetSpawnTransform(FreeFlightSpawnTransform);
            _player.ResetToSpawn("CHẾ ĐỘ BAY TỰ DO — SẴN SÀNG");
            if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && _player.SelectedClassId != AircraftClassId.Colossus)
                if (!UsesOrbitalMap && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest) _player.BeginRunwayDeparture(LaunchAirfields.ForPlayer(0));
        }

        if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        StateChanged?.Invoke();
    }

    public void StartDominationMatch(bool captureMouse = true, float? customDurationSeconds = null)
    {
        ClearSpawnedBots();
        if (_combatSim != null)
        {
            _combatSim.ResetArena(clearActorStats: true);
            _combatSim.WeaponsEnabled = true;
        }

        SessionMode = GameSessionMode.DominationActive;
        MissionElapsedSeconds = 0.0f;
        _domSim?.StartNewMatch(customDurationSeconds);

        // Place Player as Blue Team Leader (Team 1, Slot 0) at West Carrier Airspace facing East toward A/B/C
        bool orbital = _domSim?.OrbitalBattlefield == true;
        Transform3D playerSpawn = DominationSpawn(DominationSimulation.TeamBlue, 0);
        if (_player != null)
        {
            _player.RestoreOfflineIdentity();
            _player.GameplayOverlayBlockingInput = false;
            _player.CombatControlsEnabled = true;
            _player.SuppressNextClickFire();
            _player.SetSpawnTransform(playerSpawn);
            _player.ResetToSpawn(orbital ? "VÀNH ĐAI HẮC THẠCH — CHIẾM CỨ ĐIỂM A, B, C!"
                : "DOMINATION 4v4 — CHIẾM & GIỮ CÁC CỨ ĐIỂM A, B, C!");
            if (!orbital && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest) _player.BeginRunwayDeparture(LaunchAirfields.ForTeam(DominationSimulation.TeamBlue, 0));
        }

        if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        // Spawn 3 Blue Team Allied Wingmen (Slots 1, 2, 3)
        string[] blueNames = { "Azure-02", "Azure-03", "Azure-04" };
        for (int i = 0; i < 3; i++)
        {
            int slot = i + 1;
            Transform3D xf = DominationSpawn(DominationSimulation.TeamBlue, slot);
            SpawnDominationBot(110 + slot, blueNames[i], DominationSimulation.TeamBlue, slot, xf);
        }

        // Spawn 4 Red Team Enemy Fighters (Slots 0, 1, 2, 3)
        string[] redNames = { "Crimson-01", "Crimson-02", "Crimson-03", "Crimson-04" };
        for (int slot = 0; slot < 4; slot++)
        {
            Transform3D xf = DominationSpawn(DominationSimulation.TeamRed, slot);
            SpawnDominationBot(210 + slot, redNames[slot], DominationSimulation.TeamRed, slot, xf);
        }

        StateChanged?.Invoke();
    }

    private Transform3D DominationSpawn(int team, int slot) =>
        _domSim?.GetBattlefieldSpawn(team, slot) ?? DominationSimulation.GetTeamSlotSpawn(team, slot);

    public void StartTraining(bool captureMouse = true)
    {
        int requestId = ++_trainingConfigRequestId;
        _domSim?.StopMatch();
        ClearSpawnedBots();
        if (_combatSim != null)
        {
            _combatSim.ResetArena(clearActorStats: true);
            _combatSim.WeaponsEnabled = false;
        }

        MissionElapsedSeconds = 0.0f;
        _findAccumSeconds = 0.0f;
        _tailAccumSeconds = 0.0f;
        Stage4MissileHits = 0;
        Stage4Kills = 0;
        SessionMode = GameSessionMode.TrainingActive;

        if (_player != null)
        {
            _player.RestoreOfflineIdentity();
            _player.GameplayOverlayBlockingInput = false;
            _player.CombatControlsEnabled = true;
            _player.SuppressNextClickFire();
            _player.SetSpawnTransform(TrainingSpawnTransform);
            _player.ResetToSpawn("BẮT ĐẦU TRAINING OFFLINE");
            if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && _player.SelectedClassId != AircraftClassId.Colossus)
                if (!UsesOrbitalMap && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest) _player.BeginRunwayDeparture(LaunchAirfields.ForPlayer(0));
        }

        if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        SpawnBot(
            actorId: 101,
            callsign: "Crimson-01",
            spawnPos: TrainingPoint(new Vector3(35.0f, 135.0f, -120.0f)),
            patrolCenter: TrainingPoint(new Vector3(0.0f, 140.0f, -220.0f)),
            allowAttack: false,
            cruiseThrottle: 0.44f);

        AdvanceToStep(TrainingStep.FindTarget);
        if (_player is { } player)
        {
            AircraftClassId classId = player.SelectedClassId;
            player.SetTrainingLaser(AircraftCatalog.Get(classId).TrainingLaser);
            if (player.TrainingLaser.HasValue)
                _ = LoadTrainingLaserAsync(classId, requestId);
        }
    }

    private async Task LoadTrainingLaserAsync(AircraftClassId classId, int requestId)
    {
        AircraftConfigSnapshot? snapshot = await BackendEconomyClient.FetchPublishedConfigAsync(2500);
        // Ignore results from a previous session and lock tuning before the weapon is unlocked.
        if (snapshot == null || requestId != _trainingConfigRequestId || !IsInsideTree()
            || SessionMode != GameSessionMode.TrainingActive || CurrentStep >= TrainingStep.GunElimination
            || _player is not { } player || player.SelectedClassId != classId)
            return;

        player.SetTrainingLaser(snapshot.Get(classId).TrainingLaser);
    }

    public BotAircraft? SpawnBot(
        int actorId,
        string callsign,
        Vector3 spawnPos,
        Vector3 patrolCenter,
        bool allowAttack,
        float cruiseThrottle = 0.52f)
    {
        if (_botScene == null || _combatSim == null)
        {
            return null;
        }

        BotAircraft bot = _botScene.Instantiate<BotAircraft>();
        bot.Name = callsign;
        bot.CruiseThrottleCap = cruiseThrottle;
        AddChild(bot);

        Transform3D xf = new(Basis.Identity, spawnPos);
        bot.Initialize(_combatSim, _player, actorId, callsign, xf, patrolCenter, allowAttack, teamId: DominationSimulation.TeamRed);
        _spawnedBots.Add(bot);
        return bot;
    }

    private BotAircraft? SpawnDominationBot(int actorId, string callsign, int teamId, int slotIndex, Transform3D spawnXf)
    {
        if (_botScene == null || _combatSim == null)
        {
            return null;
        }

        BotAircraft bot = _botScene.Instantiate<BotAircraft>();
        bot.Name = callsign;
        bot.CruiseThrottleCap = 0.58f;
        AddChild(bot);

        bot.Initialize(
            _combatSim,
            fixedPrimaryEnemy: null,
            actorId: actorId,
            callsign: callsign,
            spawnTransform: spawnXf,
            patrolAnchor: _domSim?.OrbitalBattlefield == true
                ? _domSim.Zones[slotIndex % _domSim.Zones.Count].WorldPosition
                : DominationSimulation.ZoneACenter + new Vector3(0, 155, 0),
            allowAttack: true,
            teamId: teamId,
            slotIndex: slotIndex,
            domSim: _domSim,
            teamBotsRef: _spawnedBots);

        if (_domSim?.OrbitalBattlefield != true)
            if (!UsesOrbitalMap) bot.BeginRunwayDeparture(LaunchAirfields.ForTeam(teamId, slotIndex));
        _spawnedBots.Add(bot);
        return bot;
    }

    public void ClearSpawnedBots()
    {
        foreach (BotAircraft bot in _spawnedBots)
        {
            if (_combatSim != null)
            {
                _combatSim.UnregisterActor(bot.ActorId);
            }
            if (IsInstanceValid(bot))
            {
                bot.CollisionLayer = 0;
                bot.SetPhysicsProcess(false);
                bot.QueueFree();
            }
        }
        _spawnedBots.Clear();
    }

    private void OnDominationZoneOwnerChanged(string zoneId, int newOwnerTeam)
    {
        if (SessionMode != GameSessionMode.DominationActive && SessionMode != GameSessionMode.OnlineDominationActive)
        {
            return;
        }

        string msg = newOwnerTeam switch
        {
            DominationSimulation.TeamBlue => $"★ ĐỘI XANH ĐÃ CHIẾM CỨ ĐIỂM [{zoneId}]!",
            DominationSimulation.TeamRed => $"◆ ĐỘI ĐỎ ĐÃ CHIẾM CỨ ĐIỂM [{zoneId}]!",
            _ => $"○ CỨ ĐIỂM [{zoneId}] TRỞ VỀ TRUNG LẬP"
        };
        _player?.ShowStatusMessage(msg);
    }

    private void OnDominationMatchEnded(MatchOutcome _outcome)
    {
        if (SessionMode != GameSessionMode.DominationActive)
        {
            return;
        }

        SessionMode = GameSessionMode.DominationCompleted;
        if (_combatSim != null)
        {
            _combatSim.WeaponsEnabled = false;
        }
        if (_player != null)
        {
            _player.GameplayOverlayBlockingInput = true;
        }
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        StateChanged?.Invoke();
    }

    private void AdvanceToStep(TrainingStep next)
    {
        CurrentStep = next;
        StepProgress01 = 0.0f;

        switch (next)
        {
            case TrainingStep.FindTarget:
                StepTitle = "BƯỚC 1/4 · TÌM MỤC TIÊU";
                StepInstruction = "Di chuột hướng mũi về khung đỏ [Crimson-01] trong tầm < 850 m (giữ 1,5 giây)";
                break;

            case TrainingStep.TailTarget:
                StepTitle = "BƯỚC 2/4 · BÁM ĐUÔI MỤC TIÊU";
                StepInstruction = "Tăng ga (W) hoặc bật Boost (Shift) giữ cự ly bám đuôi < 600 m trong 5 giây";
                if (_spawnedBots.Count > 0)
                {
                    _spawnedBots[0].CruiseThrottleCap = 0.52f;
                }
                _player?.ShowStatusMessage("HOÀN THÀNH BƯỚC 1 — Tiến sát bám đuôi mục tiêu!");
                break;

            case TrainingStep.GunElimination:
                bool usesLaser = _player != null && _combatSim?.CanUseTrainingLaser(_player) == true;
                StepTitle = usesLaser ? "BƯỚC 3/4 · XẠ KÍCH LASER" : "BƯỚC 3/4 · XẠ KÍCH SÚNG MÁY";
                StepInstruction = usesLaser && _player?.TrainingLaser is { } spec
                    ? $"Ngắm thẳng vào Crimson-01. Giữ Chuột trái để nạp {spec.ChargeSeconds.ToString("0.##", CultureInfo.GetCultureInfo("vi-VN"))} giây rồi bắn laser."
                    : "Giữ Chuột trái ngắm vào vòng đón đầu (Lead Pip) bắn vỡ khiên và hạ gục Crimson-01";
                if (_combatSim != null)
                {
                    _combatSim.WeaponsEnabled = true;
                }
                _player?.ShowStatusMessage("VŨ KHÍ ĐÃ MỞ — Giữ Chuột trái để bắn hạ mục tiêu!");
                break;

            case TrainingStep.MissileAndDogfight:
                StepTitle = "BƯỚC 4/4 · TÊN LỬA KHÓA & THỰC CHIẾN";
                StepInstruction = "Giữ mục tiêu để KHÓA 100%, nhấn Chuột phải (hoặc E) bắn trúng tên lửa (0/1) & hạ 2 máy bay địch (0/2)";
                ClearSpawnedBots();
                if (_combatSim != null)
                {
                    _combatSim.WeaponsEnabled = true;
                }

                SpawnBot(201, "Crimson-Alpha", TrainingPoint(new Vector3(-160.0f, 155.0f, -280.0f)), TrainingPoint(new Vector3(-80.0f, 155.0f, -260.0f)), allowAttack: true, cruiseThrottle: 0.54f);
                SpawnBot(202, "Crimson-Bravo", TrainingPoint(new Vector3(185.0f, 175.0f, -420.0f)), TrainingPoint(new Vector3(90.0f, 165.0f, -340.0f)), allowAttack: true, cruiseThrottle: 0.54f);
                _player?.ShowStatusMessage("ĐỢT THỰC CHIẾN — 2 Tiêm kích địch xuất hiện! Dùng Q để bật Khiên khi cần");
                break;

            case TrainingStep.Completed:
                SessionMode = GameSessionMode.TrainingCompleted;
                StepTitle = "HOÀN THÀNH HUẤN LUYỆN!";
                StepInstruction = "Bạn đã nắm vững điều khiển không chiến của Falcon X.";
                if (_combatSim != null)
                {
                    _combatSim.WeaponsEnabled = false;
                }
                if (_player != null)
                {
                    _player.GameplayOverlayBlockingInput = true;
                }
                if (DisplayServer.GetName() != "headless")
                {
                    Input.MouseMode = Input.MouseModeEnum.Visible;
                }
                break;
        }

        StateChanged?.Invoke();
    }

    private void StepFindTarget(float dt)
    {
        if (_player == null || _spawnedBots.Count == 0 || !_spawnedBots[0].CombatState.IsAlive)
        {
            return;
        }

        Vector3 toBot = _spawnedBots[0].GlobalPosition - _player.GlobalPosition;
        float dist = toBot.Length();
        float dot = (-_player.GlobalBasis.Z).Normalized().Dot(toBot / Mathf.Max(1.0f, dist));

        if (dist <= 850.0f && dot >= 0.88f)
        {
            _findAccumSeconds += dt;
        }

        StepProgress01 = Mathf.Clamp(_findAccumSeconds / 1.5f, 0.0f, 1.0f);
        if (_findAccumSeconds >= 1.5f)
        {
            AdvanceToStep(TrainingStep.TailTarget);
        }
    }

    private void StepTailTarget(float dt)
    {
        if (_player == null || _spawnedBots.Count == 0 || !_spawnedBots[0].CombatState.IsAlive)
        {
            return;
        }

        Vector3 toBot = _spawnedBots[0].GlobalPosition - _player.GlobalPosition;
        float dist = toBot.Length();
        float dot = (-_player.GlobalBasis.Z).Normalized().Dot(toBot / Mathf.Max(1.0f, dist));

        if (dist <= 620.0f && dot >= 0.78f)
        {
            _tailAccumSeconds += dt;
        }

        StepProgress01 = Mathf.Clamp(_tailAccumSeconds / 5.0f, 0.0f, 1.0f);
        if (_tailAccumSeconds >= 5.0f)
        {
            AdvanceToStep(TrainingStep.GunElimination);
        }
    }

    public void StartFreeForAllMatch(bool captureMouse = true, int? customTargetScore = null, float? customDurationSeconds = null)
    {
        _domSim?.StopMatch();
        ClearSpawnedBots();
        if (_combatSim != null)
        {
            _combatSim.AuthoritativeSimulation = true;
            _combatSim.ResetArena(clearActorStats: true);
            _combatSim.WeaponsEnabled = true;
        }

        SessionMode = GameSessionMode.FreeForAllActive;
        MissionElapsedSeconds = 0.0f;
        FfaActiveTargetScore = Mathf.Max(1, customTargetScore ?? FfaTargetScore);
        FfaRemainingSeconds = Mathf.Max(5.0f, customDurationSeconds ?? FfaMatchDurationSeconds);
        _ffaScores.Clear();
        _ffaNames.Clear();

        if (_player != null)
        {
            _player.RestoreOfflineIdentity();
            _player.CustomRespawnLocator = actor => PickSafestFfaRingSpawn(actor.ActorId, preferredSlot: 0);
            _player.GameplayOverlayBlockingInput = false;
            _player.CombatControlsEnabled = true;
            _player.SuppressNextClickFire();
            Transform3D pSpawn = FfaSpawn(0);
            _player.SetSpawnTransform(pSpawn);
            _player.ResetToSpawn($"FREE FOR ALL — ĐẠT {FfaActiveTargetScore} ĐIỂM HẠ GỤC ĐẦU TIÊN!");
            if (!UsesOrbitalMap && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest) _player.BeginRunwayDeparture(LaunchAirfields.ForPlayer(0));
            _ffaScores[_player.ActorId] = 0;
            _ffaNames[_player.ActorId] = _player.DisplayName;
        }

        if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        (string Name, AircraftClassId ClassId)[] ffaBotSpecs =
        {
            ("Viper-Zero", AircraftClassId.ViperR),
            ("Ironclad", AircraftClassId.TitanG),
            ("Nightshade", AircraftClassId.PhantomV),
            ("Hawkeye", AircraftClassId.FalconX),
            ("Razorback", AircraftClassId.ViperR),
            ("Spectre-9", AircraftClassId.PhantomV),
            ("Colossus", AircraftClassId.TitanG)
        };

        for (int i = 0; i < ffaBotSpecs.Length; i++)
        {
            int ringSlot = i + 1;
            int actorId = 310 + i;
            int independentTeamId = 10 + i; // Every pilot is on their own team!
            Transform3D spawnXf = FfaSpawn(ringSlot);
            Vector3 patrolHub = (UsesOrbitalMap ? new Vector3(0, 520, 0) : FfaArenaCenter) + new Vector3(
                Mathf.Cos(ringSlot * 0.9f) * 210.0f,
                (i % 3 - 1) * 22.0f,
                Mathf.Sin(ringSlot * 0.9f) * 210.0f);

            if (_botScene != null && _combatSim != null)
            {
                BotAircraft bot = _botScene.Instantiate<BotAircraft>();
                bot.Name = ffaBotSpecs[i].Name;
                bot.CruiseThrottleCap = 0.60f;
                bot.AimDispersionDegrees = 3.1f;
                bot.CustomRespawnLocator = b => PickSafestFfaRingSpawn(b.ActorId, b.TeamSlotIndex);
                AddChild(bot);

                bot.Initialize(
                    _combatSim,
                    fixedPrimaryEnemy: null,
                    actorId: actorId,
                    callsign: ffaBotSpecs[i].Name,
                    spawnTransform: spawnXf,
                    patrolAnchor: patrolHub,
                    allowAttack: true,
                    teamId: independentTeamId,
                    slotIndex: ringSlot,
                    domSim: null,
                    teamBotsRef: null,
                    classId: ffaBotSpecs[i].ClassId);

                if (!UsesOrbitalMap) bot.BeginRunwayDeparture(LaunchAirfields.ForPlayer(ringSlot));
                _spawnedBots.Add(bot);
                _ffaScores[actorId] = 0;
                _ffaNames[actorId] = ffaBotSpecs[i].Name;
            }
        }

        StateChanged?.Invoke();
    }

    public static Transform3D GetFfaRingSlotTransform(int slotIndex)
    {
        float angle = (Mathf.Tau / 8.0f) * (slotIndex % 8);
        Vector3 pos = FfaArenaCenter + new Vector3(
            Mathf.Cos(angle) * FfaRingRadius,
            (slotIndex % 2 == 0 ? 12.0f : -10.0f),
            Mathf.Sin(angle) * FfaRingRadius);
        Vector3 inward = (FfaArenaCenter - pos).Normalized();
        return new Transform3D(Basis.LookingAt(inward, Vector3.Up), pos);
    }

    private Transform3D PickSafestFfaRingSpawn(int respawningActorId, int preferredSlot)
    {
        if (_combatSim == null)
        {
            return FfaSpawn(preferredSlot);
        }

        int bestSlot = preferredSlot % 8;
        float bestMinEnemyDist = -1.0f;

        for (int s = 0; s < 8; s++)
        {
            int candidateSlot = (preferredSlot + s) % 8;
            Transform3D xf = FfaSpawn(candidateSlot);
            float nearestEnemy = 99999.0f;
            foreach (ICombatActor actor in _combatSim.Actors.Values)
            {
                if (actor.ActorId == respawningActorId || !actor.CombatState.IsAlive)
                {
                    continue;
                }
                float d = xf.Origin.DistanceTo(actor.CombatPosition);
                if (d < nearestEnemy)
                {
                    nearestEnemy = d;
                }
            }

            if (nearestEnemy > bestMinEnemyDist)
            {
                bestMinEnemyDist = nearestEnemy;
                bestSlot = candidateSlot;
            }
        }

        return FfaSpawn(bestSlot);
    }

    public int GetFfaScore(int actorId) => _ffaScores.TryGetValue(actorId, out int s) ? s : 0;

    public void GetFfaStanding(
        out int playerScore,
        out int playerRank,
        out int totalPilots,
        out string leaderName,
        out int leaderScore,
        out bool isTopTie)
    {
        int pId = _player?.ActorId ?? 1;
        playerScore = GetFfaScore(pId);
        totalPilots = Mathf.Max(1, _ffaScores.Count);

        leaderScore = -1;
        leaderName = _player?.DisplayName ?? "Falcon X";
        foreach (var kv in _ffaScores)
        {
            if (kv.Value > leaderScore || (kv.Value == leaderScore && kv.Key == pId))
            {
                leaderScore = kv.Value;
                leaderName = _ffaNames.TryGetValue(kv.Key, out string? n) ? n : $"Pilot-{kv.Key}";
            }
        }
        if (leaderScore < 0) leaderScore = 0;

        int strictlyHigher = 0;
        int atLeaderScore = 0;
        foreach (var kv in _ffaScores)
        {
            if (kv.Value > playerScore) strictlyHigher++;
            if (kv.Value == leaderScore) atLeaderScore++;
        }

        playerRank = strictlyHigher + 1;
        isTopTie = leaderScore > 0 && atLeaderScore > 1 || (leaderScore == 0 && totalPilots > 1);
    }

    private void CompleteFreeForAllMatch()
    {
        if (SessionMode != GameSessionMode.FreeForAllActive)
        {
            return;
        }

        SessionMode = GameSessionMode.FreeForAllCompleted;
        if (_combatSim != null)
        {
            _combatSim.WeaponsEnabled = false;
        }
        if (_player != null)
        {
            _player.GameplayOverlayBlockingInput = true;
        }
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        StateChanged?.Invoke();
    }

    public void StartTeamDeathmatchMatch(bool captureMouse = true, int? customTargetScore = null, float? customDurationSeconds = null)
    {
        _domSim?.StopMatch();
        ClearSpawnedBots();
        if (_combatSim != null)
        {
            _combatSim.AuthoritativeSimulation = true;
            _combatSim.ResetArena(clearActorStats: true);
            _combatSim.WeaponsEnabled = true;
        }

        SessionMode = GameSessionMode.TeamDeathmatchActive;
        MissionElapsedSeconds = 0.0f;
        TdmBlueScore = 0;
        TdmRedScore = 0;
        TdmActiveTargetScore = Mathf.Max(1, customTargetScore ?? TdmTargetScore);
        TdmRemainingSeconds = Mathf.Max(2.0f, customDurationSeconds ?? TdmMatchDurationSeconds);
        TdmOutcome = MatchOutcome.InProgress;

        Transform3D playerSpawn = DominationSpawn(DominationSimulation.TeamBlue, 0);
        if (_player != null)
        {
            _player.RestoreOfflineIdentity();
            _player.CustomRespawnLocator = _ => DominationSpawn(DominationSimulation.TeamBlue, 0);
            _player.GameplayOverlayBlockingInput = false;
            _player.CombatControlsEnabled = true;
            _player.SuppressNextClickFire();
            _player.SetSpawnTransform(playerSpawn);
            _player.ResetToSpawn($"TEAM DEATHMATCH 4v4 — ĐẠT {TdmActiveTargetScore} ĐIỂM HẠ GỤC ĐỘI!");
            if (!UsesOrbitalMap && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest) _player.BeginRunwayDeparture(LaunchAirfields.ForTeam(DominationSimulation.TeamBlue, 0));
        }

        if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        Vector3 tdmHub = UsesOrbitalMap ? new Vector3(0, 450, 0) : new Vector3(0.0f, 168.0f, -1080.0f);
        (string Name, AircraftClassId ClassId)[] blueAllies =
        {
            ("Azure-Viper", AircraftClassId.ViperR),
            ("Azure-Titan", AircraftClassId.TitanG),
            ("Azure-Ghost", AircraftClassId.PhantomV)
        };
        for (int i = 0; i < blueAllies.Length; i++)
        {
            int slot = i + 1;
            SpawnTeamDeathmatchBot(410 + slot, blueAllies[i].Name, DominationSimulation.TeamBlue, slot, blueAllies[i].ClassId, tdmHub);
        }

        (string Name, AircraftClassId ClassId)[] redEnemies =
        {
            ("Crimson-Falcon", AircraftClassId.FalconX),
            ("Crimson-Viper", AircraftClassId.ViperR),
            ("Crimson-Titan", AircraftClassId.TitanG),
            ("Crimson-Ghost", AircraftClassId.PhantomV)
        };
        for (int slot = 0; slot < redEnemies.Length; slot++)
        {
            SpawnTeamDeathmatchBot(420 + slot, redEnemies[slot].Name, DominationSimulation.TeamRed, slot, redEnemies[slot].ClassId, tdmHub);
        }

        StateChanged?.Invoke();
    }

    private BotAircraft? SpawnTeamDeathmatchBot(
        int actorId,
        string callsign,
        int teamId,
        int slotIndex,
        AircraftClassId classId,
        Vector3 arenaHub)
    {
        if (_botScene == null || _combatSim == null)
        {
            return null;
        }

        Transform3D spawnXf = DominationSpawn(teamId, slotIndex);
        BotAircraft bot = _botScene.Instantiate<BotAircraft>();
        bot.Name = callsign;
        bot.CruiseThrottleCap = 0.60f;
        bot.AimDispersionDegrees = 3.1f;
        bot.CustomRespawnLocator = b => DominationSpawn(b.BotTeamId, b.TeamSlotIndex);
        AddChild(bot);

        Vector3 patrol = arenaHub + new Vector3((slotIndex - 1.5f) * 140.0f, (slotIndex % 2) * 20.0f, teamId == DominationSimulation.TeamBlue ? 80.0f : -80.0f);
        bot.Initialize(
            _combatSim,
            fixedPrimaryEnemy: null,
            actorId: actorId,
            callsign: callsign,
            spawnTransform: spawnXf,
            patrolAnchor: patrol,
            allowAttack: true,
            teamId: teamId,
            slotIndex: slotIndex,
            domSim: null,
            teamBotsRef: _spawnedBots,
            classId: classId);

        if (!UsesOrbitalMap) bot.BeginRunwayDeparture(LaunchAirfields.ForTeam(teamId, slotIndex));
        _spawnedBots.Add(bot);
        return bot;
    }

    private void CompleteTeamDeathmatchMatch()
    {
        if (SessionMode != GameSessionMode.TeamDeathmatchActive)
        {
            return;
        }

        TdmOutcome = TdmBlueScore > TdmRedScore
            ? MatchOutcome.BlueVictory
            : (TdmRedScore > TdmBlueScore ? MatchOutcome.RedVictory : MatchOutcome.Draw);
        SessionMode = GameSessionMode.TeamDeathmatchCompleted;

        if (_combatSim != null)
        {
            _combatSim.WeaponsEnabled = false;
        }
        if (_player != null)
        {
            _player.GameplayOverlayBlockingInput = true;
        }
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        StateChanged?.Invoke();
    }

    public void StartSurvivalMatch(bool captureMouse = true, float? customBreatherSeconds = null)
    {
        _domSim?.StopMatch();
        ClearSpawnedBots();
        if (_combatSim != null)
        {
            _combatSim.AuthoritativeSimulation = true;
            _combatSim.ResetArena(clearActorStats: true);
            _combatSim.WeaponsEnabled = true;
        }

        SessionMode = GameSessionMode.SurvivalActive;
        MissionElapsedSeconds = 0.0f;
        SurvivalCurrentWave = 0;
        SurvivalWavesCleared = 0;
        SurvivalEnemiesRemaining = 0;
        SurvivalTotalEnemiesDestroyed = 0;
        SurvivalEliminationReason = string.Empty;
        _survivalBreatherTimer = 0.0f;
        _activeSurvivalBreatherSeconds = Mathf.Max(0.15f, customBreatherSeconds ?? SurvivalWaveBreatherSeconds);

        if (_player != null)
        {
            _player.RestoreOfflineIdentity();
            _player.CombatState.AllowAutoRespawn = false; // Single life: any death or crash ends Survival!
            _player.GameplayOverlayBlockingInput = false;
            _player.CombatControlsEnabled = true;
            _player.SuppressNextClickFire();
            _player.SetSpawnTransform(UsesOrbitalMap ? OrbitalBattlefieldLayout.GetSpawn(1, 0)
                : new Transform3D(Basis.Identity, new Vector3(0.0f, 165.0f, 440.0f)));
            _player.ResetToSpawn("SURVIVAL — CHỐNG CÁC ĐỢT BOT TĂNG DẦN (1 MẠNG DUY NHẤT)!");
            if (!UsesOrbitalMap && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest) _player.BeginRunwayDeparture(LaunchAirfields.ForPlayer(5));
            _player.CombatState.AllowAutoRespawn = false;
        }

        if (captureMouse && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        SpawnSurvivalWave(1);
        StateChanged?.Invoke();
    }

    private void SpawnSurvivalWave(int waveNumber)
    {
        ClearSpawnedBots();
        SurvivalCurrentWave = waveNumber;
        int botCount = Mathf.Clamp(1 + waveNumber, 2, 6);
        float throttle = Mathf.Min(0.76f, 0.46f + waveNumber * 0.05f);
        float dispersion = Mathf.Max(1.6f, 4.3f - waveNumber * 0.35f);
        float turnCap = Mathf.Min(0.86f, 0.54f + waveNumber * 0.05f);

        AircraftClassId[] wavePool = waveNumber switch
        {
            1 => new[] { AircraftClassId.FalconX, AircraftClassId.ViperR },
            2 => new[] { AircraftClassId.ViperR, AircraftClassId.PhantomV, AircraftClassId.FalconX },
            _ => new[] { AircraftClassId.ViperR, AircraftClassId.TitanG, AircraftClassId.PhantomV, AircraftClassId.FalconX }
        };

        Vector3 hub = UsesOrbitalMap ? new Vector3(0, 480, 0) : new Vector3(0.0f, 172.0f, -860.0f);
        for (int i = 0; i < botCount; i++)
        {
            if (_botScene == null || _combatSim == null) break;
            float spread = (i - (botCount - 1) * 0.5f) * 210.0f;
            Vector3 spawnPos = UsesOrbitalMap ? new Vector3(1100 + i * 80, 500 + (i % 3) * 30, spread)
                : new Vector3(spread, 175.0f + (i % 3) * 18.0f, -840.0f - (i % 2) * 160.0f);
            Vector3 lookTarget = _player != null ? _player.GlobalPosition : new Vector3(0, 165, 440);
            Vector3 dir = (lookTarget - spawnPos).Normalized();
            if (dir.LengthSquared() < 0.01f) dir = Vector3.Back;
            Transform3D spawnXf = new(Basis.LookingAt(dir, Vector3.Up), spawnPos);

            AircraftClassId cls = wavePool[i % wavePool.Length];
            string callsign = $"W{waveNumber}-{AircraftCatalog.Get(cls).DisplayName.Split(' ')[0]}-{i + 1}";

            BotAircraft bot = _botScene.Instantiate<BotAircraft>();
            bot.Name = callsign;
            bot.AllowAutoRespawnOnDeath = false;
            bot.CruiseThrottleCap = throttle;
            bot.AimDispersionDegrees = dispersion;
            bot.BeginnerTurnCap = turnCap;
            AddChild(bot);

            bot.Initialize(
                _combatSim,
                fixedPrimaryEnemy: _player,
                actorId: 500 + waveNumber * 10 + i,
                callsign: callsign,
                spawnTransform: spawnXf,
                patrolAnchor: hub + new Vector3(spread * 0.5f, 0, 120.0f),
                allowAttack: true,
                teamId: DominationSimulation.TeamRed,
                slotIndex: i,
                domSim: null,
                teamBotsRef: _spawnedBots,
                classId: cls);
            bot.CombatState.AllowAutoRespawn = false;

            _spawnedBots.Add(bot);
        }

        SurvivalEnemiesRemaining = _spawnedBots.Count;
        _player?.ShowStatusMessage($"★ ĐỢT {waveNumber} BẮT ĐẦU — {botCount} TIÊM KÍCH ĐỊCH ĐANG TIẾN VÀO!");
    }

    private void CompleteSurvivalMatch()
    {
        if (SessionMode != GameSessionMode.SurvivalActive)
        {
            return;
        }

        if (string.IsNullOrEmpty(SurvivalEliminationReason))
        {
            SurvivalEliminationReason = "Máy bay đã bị phá hủy";
        }
        SessionMode = GameSessionMode.SurvivalCompleted;

        if (_combatSim != null)
        {
            _combatSim.WeaponsEnabled = false;
        }
        if (_player != null)
        {
            _player.GameplayOverlayBlockingInput = true;
        }
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        StateChanged?.Invoke();
    }

    private void OnCombatDamageApplied(DamageEvent ev)
    {
        if (SessionMode == GameSessionMode.SurvivalActive && _player != null)
        {
            if (ev.VictimDestroyed)
            {
                if (ev.VictimId == _player.ActorId)
                {
                    SurvivalEliminationReason = ev.Weapon == WeaponKind.Environment
                        ? "Va chạm địa hình / biển / máy bay"
                        : "Bị hỏa lực bot địch bắn hạ";
                    CompleteSurvivalMatch();
                }
                else
                {
                    SurvivalTotalEnemiesDestroyed++;
                }
            }
            return;
        }

        if (SessionMode == GameSessionMode.TeamDeathmatchActive && _combatSim != null)
        {
            if (ev.VictimDestroyed && ev.Weapon != WeaponKind.Environment && ev.AttackerId > 0)
            {
                ICombatActor? attacker = _combatSim.GetActor(ev.AttackerId);
                ICombatActor? victim = _combatSim.GetActor(ev.VictimId);
                if (attacker != null && victim != null && attacker.TeamId != victim.TeamId)
                {
                    if (attacker.TeamId == DominationSimulation.TeamBlue)
                    {
                        TdmBlueScore++;
                    }
                    else if (attacker.TeamId == DominationSimulation.TeamRed)
                    {
                        TdmRedScore++;
                    }

                    if (TdmBlueScore >= TdmActiveTargetScore || TdmRedScore >= TdmActiveTargetScore)
                    {
                        CompleteTeamDeathmatchMatch();
                    }
                }
            }
            return;
        }

        if (SessionMode == GameSessionMode.FreeForAllActive)
        {
            // Only genuine weapon kills (never crashes / Environment / self) award +1 FFA point!
            if (ev.VictimDestroyed &&
                ev.Weapon != WeaponKind.Environment &&
                ev.AttackerId > 0 &&
                ev.AttackerId != ev.VictimId &&
                _ffaScores.ContainsKey(ev.AttackerId))
            {
                _ffaScores[ev.AttackerId]++;
                if (_ffaScores[ev.AttackerId] >= FfaActiveTargetScore)
                {
                    CompleteFreeForAllMatch();
                }
            }
            return;
        }

        if (SessionMode != GameSessionMode.TrainingActive || _player == null)
        {
            return;
        }

        if (ev.AttackerId != _player.ActorId)
        {
            return;
        }

        if (CurrentStep == TrainingStep.GunElimination && ev.VictimDestroyed)
        {
            AdvanceToStep(TrainingStep.MissileAndDogfight);
            return;
        }

        if (CurrentStep == TrainingStep.MissileAndDogfight)
        {
            if (ev.Weapon == WeaponKind.HomingMissile)
            {
                Stage4MissileHits++;
            }
            if (ev.VictimDestroyed)
            {
                Stage4Kills++;
            }

            StepInstruction = $"Tên lửa trúng đích: {Mathf.Min(1, Stage4MissileHits)}/1  ·  Hạ máy bay địch: {Mathf.Min(2, Stage4Kills)}/2  (Chuột phải/E: Tên lửa, Q: Khiên)";

            if (Stage4MissileHits >= 1 && Stage4Kills >= 2)
            {
                AdvanceToStep(TrainingStep.Completed);
            }
        }
    }
}
