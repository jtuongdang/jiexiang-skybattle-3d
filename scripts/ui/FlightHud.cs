using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using SkyBattle3D.Camera;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.UI;

/// <summary>
/// Full flight, combat, and Domination 4v4 HUD:
/// - Top-Center Domination Scoreboard (Blue Score, Timer, Red Score) + Colorblind-Safe A/B/C Status Cards (Symbol + Text + Color)
/// - 3D In-World Capture Zone Waypoint Badges & Allied/Enemy Aircraft Brackets
/// - Top-Right Circular Tactical Radar (Compass N/E/S/W, Zones A/B/C, Blue Allies ▲, Red Enemies ◆)
/// - Mode Menu (Domination 4v4 / Training / Free Flight), Settings Modal, and Match Result Screen.
/// </summary>
public partial class FlightHud : CanvasLayer
{
    [Export] public float RadarRangeMeters { get; set; } = 2500f;
    [Export] public float IdentificationRangeMeters { get; set; } = 2500f;
    [Export] public NodePath AircraftPath { get; set; } = new("../FalconX");

    public readonly record struct ProjectedActorHud(
        string Name,
        int TeamId,
        Vector2 ScreenPos,
        Vector2 LeadScreenPos,
        bool OnScreen,
        float DistanceMeters,
        float Health01,
        float Shield01,
        bool IsLockCandidate,
        float LockProgress01);

    public readonly record struct ProjectedZoneHud(
        string Id,
        Color BadgeColor,
        Vector2 ScreenPos,
        float DistanceMeters,
        float CaptureProgress01);

    private PlayerAircraft? _aircraft;
    private AtmosphereController? _atmosphere;
    private CombatSimulation? _combatSim;
    private DominationSimulation? _domSim;
    private EndlessAirspaceSimulation? _endlessSim;
    private CombatAudioManager? _audioManager;
    private ChaseCamera? _cameraRig;
    private TrainingDirector? _trainingDirector;
    private OnlineClientController? _onlineClient;
    private Label? _topLeftHeaderLabel;
    private Label? _pilotTeamLabel;
    private HudIcon? _aircraftIcon;

    // Aircraft meters in the bottom combat dock
    private Label? _xpLevelLabel;
    private HudMeter? _xpBar;
    private Label? _hpLabel;
    private HudMeter? _hpBar;
    private Label? _shieldLabel;
    private HudMeter? _shieldBar;
    private Label? _boostCaption;
    private Label? _boostStateLabel;
    private HudMeter? _boostBar;

    // Flight instruments and throttle
    private Label? _speedValueLabel;
    private Label? _altitudeValueLabel;
    private Label? _throttleValueLabel;
    private HudMeter? _throttleBar;
    private Control? _combatDock;
    private Control? _standardControls;
    private Control? _flagshipControls;
    private Control? _flagshipWeapons;
    private Label? _primaryWeaponLabel;
    private Label? _flagshipPrimaryWeaponLabel;
    private Label? _missileStatusLabel;
    private Label? _flagshipMissileLabel;
    private Label? _standardAbilityLabel;
    private Label? _primaryAbilityLabel;
    private Label? _crownAbilityLabel;
    private Label? _omegaAbilityLabel;

    // Domination Top-Center Scoreboard & A/B/C Strip
    private Label? _teamModeTitle;
    private Control? _captureZoneStrip;
    private Control? _dominationTopBar;
    private Label? _blueScoreLabel;
    private Label? _matchClockLabel;
    private Label? _redScoreLabel;
    private readonly Label[] _zoneChipLabels = new Label[3];
    private Label? _localZoneHintLabel;

    // Arena Combat Modes Top-Center Scoreboard (FFA / TDM / Survival)
    private PanelContainer? _arenaTopBar;
    private PanelContainer? _eliminationModal;
    private Label? _eliminationTitle;
    private Label? _eliminationStandings;
    private HBoxContainer? _quickRestartRow;
    private Label? _arenaLeftLabel;
    private Label? _arenaCenterLabel;
    private Label? _arenaRightLabel;
    private Label? _arenaSubLabel;

    // Tactical Radar & FPS
    private TacticalRadarControl? _radarControl;
    private Button? _radarSettingsBtn;
    private HudIcon? _radarSettingsIcon;
    private Label? _perfReadoutLabel;
    private bool _perfReadoutOnline;

    // Center Alerts & Reticle
    private Label? _statusBannerLabel;
    private HudFrame? _hoverStrip;
    private Label? _hoverControlsLabel;
    private HBoxContainer? _departureStrip;
    private Label? _departureMessage;
    private Label? _lockStatusLabel;
    private Label? _warningAlertLabel;
    private ColorRect? _damageVignette;
    private CombatReticleOverlay? _reticleOverlay;

    // Modals
    private PanelContainer? _modeSelectModal;
    private PanelContainer? _onlineLobbyModal;
    private LineEdit? _callsignInput;
    private Label? _onlineStatusLabel;
    private PanelContainer? _settingsModal;
    private Label? _settingsModalTitle;
    private Button? _tabControlsBtn;
    private Button? _tabSettingsBtn;
    private Control? _controlsGuideContent;
    private Control? _settingsTabContent;
    private bool _settingsShowingControls = true;
    private PanelContainer? _resultModal;
    private Label? _resultHeaderLabel;
    private Label? _resultStatsLabel;
    private Button? _btnResultReplay;
    private Button? _btnResultSecondary;
    private Label? _volValLabel;
    private HSlider? _volSlider;
    private Label? _shakeValLabel;
    private HSlider? _shakeSlider;
    private CheckBox? _reduceFxToggle;
    private Label? _sensValLabel;
    private HSlider? _sensSlider;
    private CheckBox? _invertPitchToggle;
    private OptionButton? _presetOptionBtn;
    private Button? _btnResumeMatch;
    private bool _updatingSettingsUi;

    private string _lastAircraftStatus = string.Empty;
    private string _lastTrainingStep = string.Empty;
    private float _hitmarkerTimer;
    private bool _hitmarkerWasKill;
    private bool _hitmarkerWasShield;
    private float _damageFlashTimer;
    private float _lockLostFlashTimer;
    private float _prevLockProgress;
    private bool _settingsOpen;

    public bool IsResultModalVisible => _resultModal?.Visible ?? false;
    public bool SettingsMenuOpen => _settingsOpen;

    public override void _Ready()
    {
        if (SkyBattle3D.Mobile.MobilePlatform.IsPlaytest)
        {
            var mobile = new SkyBattle3D.Mobile.MobileFlightHud();
            AddChild(mobile);
            SetProcess(false);
            SetPhysicsProcess(false);
            SetProcessUnhandledInput(false);
            return;
        }
        _aircraft = GetNodeOrNull<PlayerAircraft>(AircraftPath);
        _atmosphere = GetNodeOrNull<AtmosphereController>("../AtmosphereController");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _domSim = GetNodeOrNull<DominationSimulation>("../DominationSimulation");
        _endlessSim = GetNodeOrNull<EndlessAirspaceSimulation>("../EndlessAirspaceSimulation");
        _audioManager = GetNodeOrNull<CombatAudioManager>("../CombatAudioManager");
        _cameraRig = GetNodeOrNull<ChaseCamera>("../ChaseCameraRig");
        _trainingDirector = GetNodeOrNull<TrainingDirector>("../TrainingDirector");
        _onlineClient = GetNodeOrNull<OnlineClientController>("../OnlineClientController");

        UserSettings.EnsureLoaded();
        BuildHudLayout();
        if (_onlineClient != null) AddChild(new GameNoticePanel {Name="MatchGameNotices",InMatch=true});
        SyncSettingsModalFromUserSettings();
        UserSettings.Changed += SyncSettingsModalFromUserSettings;

        if (_aircraft != null)
        {
            _aircraft.Respawned += ShowBannerMessage;
        }
        if (_combatSim != null)
        {
            _combatSim.DamageApplied += OnDamageApplied;
        }
        if (_trainingDirector != null)
        {
            _trainingDirector.StateChanged += RefreshModalStates;
        }
        if (_onlineClient != null)
        {
            _onlineClient.EndlessEventReceived += OnEndlessNetEventReceived;
            _onlineClient.RoomFeedReceived += ShowBannerMessage;
        }

        RefreshModalStates();
    }

    public override void _ExitTree()
    {
        SaveHudPreferences();
        _targetQuery?.Dispose();
        _targetQuery = null;
        _targetVisibility.Clear();
        if (_aircraft != null) _aircraft.WorldMapBlockingInput = false;
        UserSettings.Changed -= SyncSettingsModalFromUserSettings;
        if (_aircraft != null) _aircraft.Respawned -= ShowBannerMessage;
        if (_combatSim != null) _combatSim.DamageApplied -= OnDamageApplied;
        if (_trainingDirector != null) _trainingDirector.StateChanged -= RefreshModalStates;
        if (_onlineClient != null)
        {
            _onlineClient.EndlessEventReceived -= OnEndlessNetEventReceived;
            _onlineClient.RoomFeedReceived -= ShowBannerMessage;
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed("toggle_cursor"))
        {
            if (_trainingDirector != null &&
                (_trainingDirector.SessionMode == GameSessionMode.ModeSelect ||
                 _trainingDirector.SessionMode == GameSessionMode.OnlineLobby ||
                 _trainingDirector.SessionMode == GameSessionMode.TrainingCompleted ||
                 _trainingDirector.SessionMode == GameSessionMode.DominationCompleted ||
                 _trainingDirector.SessionMode == GameSessionMode.OnlineDominationCompleted ||
                 _trainingDirector.SessionMode == GameSessionMode.FreeForAllCompleted ||
                 _trainingDirector.SessionMode == GameSessionMode.TeamDeathmatchCompleted ||
                 _trainingDirector.SessionMode == GameSessionMode.SurvivalCompleted))
            {
                return;
            }

            ToggleSettingsModal(!_settingsOpen);
            GetViewport()?.SetInputAsHandled();
        }
    }

    private const double HudRefreshInterval = 1.0 / 10;
    private double _hudRefreshRemaining;

    public override void _Process(double delta)
    {
        if (_aircraft?.Config is not { } flightConfig) return;

        bool mapOpen = _worldNavigation?.Expanded == true;
        bool refreshHud = (_hudRefreshRemaining -= delta) <= 0;
        if (refreshHud)
            _hudRefreshRemaining += HudRefreshInterval * (1 + Math.Floor(-_hudRefreshRemaining / HudRefreshInterval));

        UpdateNavigation(delta, refreshHud);
        if (refreshHud)
        {
            RefreshSurvivalStatus(mapOpen);
            RefreshRankAndCursor(mapOpen);
        }
        if (mapOpen) return;

        FlightState flight = _aircraft.State;
        CombatantState combat = _aircraft.CombatState;
        if (refreshHud)
        {
            UpdateTelemetryBars(flightConfig, flight, combat);
            UpdateHoverControls(_aircraft);
            UpdateTrainingNotification();
            UpdateDominationScoreboardAndRadar();
            UpdateEliminationDisplay();
            UpdateBanner();
        }

        bool departing = flight.Departure.HasValue;
        bool showFlightHud = _onlineClient?.ActiveSessionMode != ServerSessionMode.Elimination ||
            _onlineClient.RoomCanFly;
        if (_reticleOverlay != null)
        {
            _reticleOverlay.Visible = showFlightHud && !_aircraft.IsHovering;
            if (_reticleOverlay.DepartureOnly != departing)
            {
                _reticleOverlay.DepartureOnly = departing;
                _reticleOverlay.QueueRedraw();
            }
        }
        if (showFlightHud && !departing) UpdateCombatAlertsAndReticle((float)delta, flight, combat);
        else
        {
            if (_lockStatusLabel != null) _lockStatusLabel.Visible = false;
            if (_warningAlertLabel != null) _warningAlertLabel.Visible = false;
            if (_damageVignette != null) _damageVignette.Visible = false;
        }

        if (_perfReadoutLabel != null && (_performanceTimer -= delta) <= 0)
        {
            _performanceTimer = .5;
            double fps = Engine.GetFramesPerSecond();
            bool online = _onlineClient?.State == OnlineConnectionState.InMatch;
            if (online != _perfReadoutOnline)
            {
                _perfReadoutOnline = online;
                _perfReadoutLabel.AddThemeFontSizeOverride("font_size", online ? 14 : 17);
            }
            if (!online) _perfReadoutLabel.Text = $"FPS {fps:F0}";
            else
            {
                var client = _onlineClient!;
                bool survival = client.ActiveSessionMode == ServerSessionMode.OpenSurvival;
                int players = survival ? client.SurvivalOnlinePilots : client.LatestRoster.Count(p => p.Occupied && !p.IsBot);
                int capacity = survival ? client.SurvivalPlayerCapacity : client.LatestRoster.Length;
                _perfReadoutLabel.Text = $"{players}/{capacity} ONLINE · {client.CurrentPingMs} ms · FPS {fps:F0}";
            }
        }
    }

    public static void DescribeZoneAccessible(
        CaptureZoneState z,
        out string symbol,
        out string shortStatus,
        out Color color)
    {
        if (z.IsContested)
        {
            symbol = "⚔";
            shortStatus = "CONTESTED";
            color = new Color(1.0f, 0.72f, 0.16f);
            return;
        }

        if (z.CapturingTeam == DominationSimulation.TeamBlue && z.OwnerTeam != DominationSimulation.TeamBlue)
        {
            symbol = "▲";
            shortStatus = $"BLUE {Mathf.RoundToInt(z.CaptureProgress01 * 100)}%";
            color = new Color(0.26f, 0.78f, 1.0f);
            return;
        }

        if (z.CapturingTeam == DominationSimulation.TeamRed && z.OwnerTeam != DominationSimulation.TeamRed)
        {
            symbol = "▼";
            shortStatus = $"RED {Mathf.RoundToInt(z.CaptureProgress01 * 100)}%";
            color = new Color(1.0f, 0.36f, 0.28f);
            return;
        }

        if (z.OwnerTeam == DominationSimulation.TeamBlue)
        {
            symbol = "★";
            shortStatus = "BLUE CONTROL";
            color = new Color(0.18f, 0.68f, 1.0f);
            return;
        }

        if (z.OwnerTeam == DominationSimulation.TeamRed)
        {
            symbol = "◆";
            shortStatus = "RED CONTROL";
            color = new Color(0.98f, 0.24f, 0.24f);
            return;
        }

        symbol = "○";
        shortStatus = "NEUTRAL";
        color = new Color(0.76f, 0.84f, 0.92f);
    }

    public void RefreshModalStates()
    {
        if (_trainingDirector == null)
        {
            return;
        }

        GameSessionMode mode = _trainingDirector.SessionMode;
        if (_modeSelectModal != null)
        {
            _modeSelectModal.Visible = mode == GameSessionMode.ModeSelect;
        }

        if (_onlineLobbyModal != null)
        {
            _onlineLobbyModal.Visible = mode == GameSessionMode.OnlineLobby;
            if (mode == GameSessionMode.OnlineLobby && _onlineStatusLabel != null)
            {
                string err = _onlineClient?.LastErrorMessage ?? string.Empty;
                _onlineStatusLabel.Text = string.IsNullOrEmpty(err)
                    ? $"Waiting to connect to {SkyBattleNetwork.DisplayName}."
                    : $"⚠ {err}";
                _onlineStatusLabel.AddThemeColorOverride(
                    "font_color",
                    string.IsNullOrEmpty(err) ? new Color(0.75f, 0.90f, 1.0f) : new Color(1.0f, 0.42f, 0.36f));
            }
        }

        if (_topLeftHeaderLabel != null && _aircraft != null)
        {
            bool isEndless = mode == GameSessionMode.OnlineEndlessActive;
            bool isFfa = mode == GameSessionMode.FreeForAllActive || mode == GameSessionMode.FreeForAllCompleted;
            bool isSurvival = mode == GameSessionMode.SurvivalActive || mode == GameSessionMode.SurvivalCompleted;
            string teamLabel = mode == GameSessionMode.OnlineOpenSurvival ? "OPEN WORLD SURVIVAL" : isEndless
                ? "ENDLESS AIRSPACE"
                : (isSurvival
                    ? "SURVIVAL"
                    : (isFfa
                        ? "FREE FOR ALL"
                        : (_aircraft.TeamId == DominationSimulation.TeamRed ? "RED TEAM" : "BLUE TEAM")));
            _topLeftHeaderLabel.Text = _onlineClient?.CarrierBoarding == true
                ? "ABOARD CARRIER · SHIFT TO LAUNCH" : _aircraft.DisplayName.ToUpperInvariant();
            _pilotTeamLabel!.Text = teamLabel;
            _aircraftIcon!.Kind = _aircraft.SelectedClassId == AircraftClassId.Titanclaw
                ? HudIconKind.Titanclaw : HudIconKind.Aircraft;
            _aircraftIcon.QueueRedraw();
            _pilotTeamLabel.AddThemeColorOverride(
                "font_color",
                isEndless
                    ? new Color(0.32f, 0.94f, 0.72f)
                    : (isSurvival
                        ? new Color(1.0f, 0.54f, 0.28f)
                        : (isFfa
                            ? new Color(1.0f, 0.84f, 0.38f)
                            : (_aircraft.TeamId == DominationSimulation.TeamRed ? new Color(1.0f, 0.55f, 0.50f) : new Color(0.55f, 0.88f, 1.0f)))));
        }

        bool showTrainingResult = mode == GameSessionMode.TrainingCompleted;
        bool showDominationResult = mode == GameSessionMode.DominationCompleted || mode == GameSessionMode.OnlineDominationCompleted;
        bool showFfaResult = mode == GameSessionMode.FreeForAllCompleted;
        bool showTdmResult = mode == GameSessionMode.TeamDeathmatchCompleted;
        bool showSurvivalResult = mode == GameSessionMode.SurvivalCompleted;

        if (_resultModal != null)
        {
            _resultModal.Visible = showTrainingResult || showDominationResult || showFfaResult || showTdmResult || showSurvivalResult;

            if (showTrainingResult && _resultHeaderLabel != null && _resultStatsLabel != null && _aircraft != null)
            {
                CombatantState st = _aircraft.CombatState;
                int mins = (int)(_trainingDirector.MissionElapsedSeconds / 60.0f);
                int secs = (int)(_trainingDirector.MissionElapsedSeconds % 60.0f);
                float acc = st.ShotsFired > 0 ? (st.ShotsHit * 100.0f / st.ShotsFired) : 0.0f;
                string primaryWeapon = _aircraft.TrainingLaser.HasValue ? "laser" : "gun";

                _resultHeaderLabel.Text = "★ OFFLINE TRAINING COMPLETE ★";
                _resultHeaderLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.84f, 0.32f));
                _resultStatsLabel.Text =
                    $"Completion time:   {mins:00}:{secs:00}\n" +
                    $"Targets destroyed:        {st.Kills}\n" +
                    $"Accuracy {primaryWeapon}: {acc:F0}% ({st.ShotsHit}/{st.ShotsFired})\n" +
                    $"Missile hits:     {st.MissilesHit}/{st.MissilesFired}\n" +
                    $"Deaths / respawns: {st.Deaths}";

                if (_btnResultReplay != null) _btnResultReplay.Text = "REPLAY TRAINING";
                if (_btnResultSecondary != null) _btnResultSecondary.Text = "RETURN TO HANGAR";
                _btnResultReplay?.CallDeferred(Control.MethodName.GrabFocus);
            }
            else if (showFfaResult && _resultHeaderLabel != null && _resultStatsLabel != null && _aircraft != null)
            {
                CombatantState st = _aircraft.CombatState;
                float acc = st.ShotsFired > 0 ? (st.ShotsHit * 100.0f / st.ShotsFired) : 0.0f;
                _trainingDirector.GetFfaStanding(
                    out int playerScore,
                    out int playerRank,
                    out int totalPilots,
                    out string leaderName,
                    out int leaderScore,
                    out bool isTopTie);

                if (playerRank == 1 && !isTopTie)
                {
                    _resultHeaderLabel.Text = "★ RANK #1 — FREE FOR ALL VICTORY! ★";
                    _resultHeaderLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.86f, 0.32f));
                }
                else if (playerRank == 1 && isTopTie)
                {
                    _resultHeaderLabel.Text = "⚖ JOINT FIRST PLACE (FFA DRAW) ⚖";
                    _resultHeaderLabel.AddThemeColorOverride("font_color", new Color(0.55f, 0.90f, 1.0f));
                }
                else
                {
                    _resultHeaderLabel.Text = $"◆ FFA COMPLETE — RANK #{playerRank}/{totalPilots} ◆";
                    _resultHeaderLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.56f, 0.36f));
                }

                _resultStatsLabel.Text =
                    $"Your score:    {playerScore} / {_trainingDirector.FfaActiveTargetScore}  (Rank #{playerRank}/{totalPilots})\n" +
                    $"Match leader:       {leaderName} ({leaderScore} points)\n" +
                    $"Aircraft & results:   {_aircraft.DisplayName} · Kills {st.Kills} · Deaths {st.Deaths}\n" +
                    $"Accuracy gun:      {acc:F0}% ({st.ShotsHit}/{st.ShotsFired}) · Ability [Q] used {st.AbilityActivations} times";

                if (_btnResultReplay != null) _btnResultReplay.Text = "REPLAY FREE FOR ALL";
                if (_btnResultSecondary != null) _btnResultSecondary.Text = "RETURN TO HANGAR";
                _btnResultReplay?.CallDeferred(Control.MethodName.GrabFocus);
            }
            else if (showTdmResult && _resultHeaderLabel != null && _resultStatsLabel != null && _aircraft != null)
            {
                CombatantState st = _aircraft.CombatState;
                float acc = st.ShotsFired > 0 ? (st.ShotsHit * 100.0f / st.ShotsFired) : 0.0f;

                (string title, Color titleCol) = _trainingDirector.TdmOutcome switch
                {
                    MatchOutcome.BlueVictory => ("★ BLUE TEAM TEAM DEATHMATCH VICTORY! ★", new Color(0.28f, 0.82f, 1.0f)),
                    MatchOutcome.RedVictory => ("◆ RED TEAM TEAM DEATHMATCH VICTORY ◆", new Color(1.0f, 0.34f, 0.30f)),
                    _ => ("⚖ TEAM DEATHMATCH DRAW ⚖", new Color(1.0f, 0.84f, 0.34f))
                };

                _resultHeaderLabel.Text = title;
                _resultHeaderLabel.AddThemeColorOverride("font_color", titleCol);
                _resultStatsLabel.Text =
                    $"Final team score:   BLUE {_trainingDirector.TdmBlueScore}  —  {_trainingDirector.TdmRedScore} RED  (Target {_trainingDirector.TdmActiveTargetScore})\n" +
                    $"Aircraft:        {_aircraft.DisplayName}\n" +
                    $"Personal results:     Kills {st.Kills}  ·  Deaths {st.Deaths}\n" +
                    $"Accuracy gun:      {acc:F0}% ({st.ShotsHit}/{st.ShotsFired}) · Ability [Q] used {st.AbilityActivations} times";

                if (_btnResultReplay != null) _btnResultReplay.Text = "REPLAY TEAM DEATHMATCH";
                if (_btnResultSecondary != null) _btnResultSecondary.Text = "RETURN TO HANGAR";
                _btnResultReplay?.CallDeferred(Control.MethodName.GrabFocus);
            }
            else if (showSurvivalResult && _resultHeaderLabel != null && _resultStatsLabel != null && _aircraft != null)
            {
                CombatantState st = _aircraft.CombatState;
                int mins = (int)(_trainingDirector.MissionElapsedSeconds / 60.0f);
                int secs = (int)(_trainingDirector.MissionElapsedSeconds % 60.0f);
                float acc = st.ShotsFired > 0 ? (st.ShotsHit * 100.0f / st.ShotsFired) : 0.0f;

                _resultHeaderLabel.Text = $"◆ SURVIVAL COMPLETE — CLEARED {_trainingDirector.SurvivalWavesCleared} WAVE ◆";
                _resultHeaderLabel.AddThemeColorOverride(
                    "font_color",
                    _trainingDirector.SurvivalWavesCleared > 0 ? new Color(1.0f, 0.84f, 0.32f) : new Color(1.0f, 0.42f, 0.32f));
                _resultStatsLabel.Text =
                    $"Waves cleared:     {_trainingDirector.SurvivalWavesCleared} waves  (Ended at wave {_trainingDirector.SurvivalCurrentWave})\n" +
                    $"End reason:   {_trainingDirector.SurvivalEliminationReason}\n" +
                    $"Bots destroyed:  {_trainingDirector.SurvivalTotalEnemiesDestroyed}  ·  Survival time: {mins:00}:{secs:00}\n" +
                    $"Aircraft & accuracy: {_aircraft.DisplayName} · Gun {acc:F0}% · Ability [Q] used {st.AbilityActivations} times";

                if (_btnResultReplay != null) _btnResultReplay.Text = "REPLAY SURVIVAL";
                if (_btnResultSecondary != null) _btnResultSecondary.Text = "RETURN TO HANGAR";
                _btnResultReplay?.CallDeferred(Control.MethodName.GrabFocus);
            }
            else if (showDominationResult && _resultHeaderLabel != null && _resultStatsLabel != null && _aircraft != null && _domSim != null)
            {
                CombatantState st = _aircraft.CombatState;
                float acc = st.ShotsFired > 0 ? (st.ShotsHit * 100.0f / st.ShotsFired) : 0.0f;

                (string title, Color titleCol) = _domSim.Outcome switch
                {
                    MatchOutcome.BlueVictory => ("★ BLUE TEAM VICTORY! ★", new Color(0.28f, 0.82f, 1.0f)),
                    MatchOutcome.RedVictory => ("◆ RED TEAM VICTORY ◆", new Color(1.0f, 0.34f, 0.30f)),
                    _ => ("⚖ MATCH DRAW ⚖", new Color(1.0f, 0.84f, 0.34f))
                };

                int blueOwned = 0, redOwned = 0;
                foreach (CaptureZoneState z in _domSim.Zones)
                {
                    if (z.OwnerTeam == DominationSimulation.TeamBlue) blueOwned++;
                    else if (z.OwnerTeam == DominationSimulation.TeamRed) redOwned++;
                }

                _resultHeaderLabel.Text = title;
                _resultHeaderLabel.AddThemeColorOverride("font_color", titleCol);
                _resultStatsLabel.Text =
                    $"Final score:       BLUE {_domSim.BlueScore}  —  {_domSim.RedScore} RED\n" +
                    $"Final capture zones: Blue {blueOwned} · Red {redOwned}\n" +
                    $"Personal results:     Kills {st.Kills}  ·  Deaths {st.Deaths}\n" +
                    $"Accuracy gun:      {acc:F0}% ({st.ShotsHit}/{st.ShotsFired})  ·  Missile hits {st.MissilesHit}";

                bool isOnlineEnd = mode == GameSessionMode.OnlineDominationCompleted;
                if (_btnResultReplay != null) _btnResultReplay.Text = isOnlineEnd ? "REQUEST ONLINE REMATCH" : "REPLAY DOMINATION 4v4";
                if (_btnResultSecondary != null) _btnResultSecondary.Text = isOnlineEnd ? "LEAVE ROOM" : "RETURN TO HANGAR";
                _btnResultReplay?.CallDeferred(Control.MethodName.GrabFocus);
            }
        }

        if (mode == GameSessionMode.ModeSelect || mode == GameSessionMode.OnlineLobby || showTrainingResult || showDominationResult || showFfaResult || showTdmResult || showSurvivalResult)
        {
            _settingsOpen = false;
            if (_settingsModal != null) _settingsModal.Visible = false;
            if (_radarSettingsIcon != null)
            {
                _radarSettingsIcon.IconColor = Colors.White;
                _radarSettingsIcon.QueueRedraw();
            }
        }
    }

    public void ToggleSettingsModal(bool open, bool openControlsTab = false)
    {
        _settingsOpen = open;
        if (_settingsModal != null)
        {
            _settingsModal.Visible = open;
        }
        if (_radarSettingsIcon != null)
        {
            _radarSettingsIcon.IconColor = open ? HudGold : Colors.White;
            _radarSettingsIcon.QueueRedraw();
        }

        if (!open) SaveHudPreferences();
        if (open)
        {
            _cursorModeActive = false;
            SetTop10Expanded(false);
            SyncCursorButtonVisual(false);
            _worldNavigation?.SetExpanded(false);
            SetSettingsModalTab(openControlsTab);
            SyncSettingsModalFromUserSettings();
            _btnResumeMatch?.CallDeferred(Control.MethodName.GrabFocus);
        }

        bool blockedInRoom = _onlineClient?.ActiveSessionMode == ServerSessionMode.Elimination && !_onlineClient.RoomCanFly;
        if (_quickRestartRow != null)
            _quickRestartRow.Visible = _trainingDirector?.IsAzureCoastFreeFlight != true
                && _onlineClient?.ActiveSessionMode != ServerSessionMode.Elimination;
        if (_aircraft != null)
        {
            _aircraft.GameplayOverlayBlockingInput = open || blockedInRoom;
            if (!open)
            {
                _aircraft.SuppressNextClickFire();
            }
        }

        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = open || blockedInRoom ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
        }
    }

    private void SyncSettingsModalFromUserSettings()
    {
        _updatingSettingsUi = true;
        int volPct = Mathf.RoundToInt(UserSettings.MasterVolume * 100.0f);
        int shakePct = Mathf.RoundToInt(UserSettings.CameraShakeScale * 100.0f);
        int sensPct = Mathf.RoundToInt(UserSettings.MouseSensitivity * 100.0f);

        if (_volValLabel != null) _volValLabel.Text = $"Effects volume: {volPct}%";
        if (_volSlider != null) _volSlider.Value = volPct;

        if (_shakeValLabel != null) _shakeValLabel.Text = $"Camera shake: {shakePct}%";
        if (_shakeSlider != null) _shakeSlider.Value = shakePct;

        if (_reduceFxToggle != null) _reduceFxToggle.ButtonPressed = UserSettings.ReduceCameraEffects;

        if (_sensValLabel != null) _sensValLabel.Text = $"Mouse sensitivity: {sensPct}%";
        if (_sensSlider != null) _sensSlider.Value = sensPct;

        if (_invertPitchToggle != null) _invertPitchToggle.ButtonPressed = UserSettings.InvertPitch;

        if (_presetOptionBtn != null)
        {
            _presetOptionBtn.Selected = UserSettings.GraphicsPreset == GraphicsQualityPreset.High ? 1 : 0;
        }
        _updatingSettingsUi = false;
    }

    private void OnDamageApplied(DamageEvent ev)
    {
        if (_aircraft == null)
        {
            return;
        }

        if (ev.AttackerId == _aircraft.ActorId)
        {
            _hitmarkerTimer = ev.VictimDestroyed ? 0.45f : 0.20f;
            _hitmarkerWasKill = ev.VictimDestroyed;
            _hitmarkerWasShield = ev.ShieldAbsorbed > 0.0f && !ev.VictimDestroyed;
        }
        else if (ev.VictimId == _aircraft.ActorId)
        {
            _damageFlashTimer = 0.35f;
            if (ev.Weapon == WeaponKind.Environment && ev.VictimDestroyed)
            {
                _aircraft.ShowStatusMessage(_onlineClient?.ActiveSessionMode == ServerSessionMode.Elimination
                    ? "COLLISION · ELIMINATED" : "COLLISION · RESPAWNING");
            }
            else if (ev.ShieldJustBroke)
            {
                ShowBannerMessage("⚠ SHIELD BROKEN · Use Q or evade!");
            }
        }
    }

    private void OnEndlessNetEventReceived(EndlessNetEventKind kind, uint eventId, int actorId, string callsign, Vector3 _pos)
    {
        string msg = kind switch
        {
            EndlessNetEventKind.SupplySpawned =>
                $"SUPPLY DROP #{eventId} · {(_aircraft?.GlobalPosition.DistanceTo(_pos) ?? 0) / 1000:F1} km · J to view history",
            EndlessNetEventKind.SupplyClaimed =>
                actorId == (_aircraft?.ActorId ?? -999)
                    ? $"★ YOU CLAIMED SUPPLY SUPPLY DROP #{eventId}! Health, shield, boost and missiles restored!"
                    : $"★ {callsign} claimed supply DROP #{eventId}! Next drop incoming.",
            EndlessNetEventKind.SupplyExpired =>
                $"⏱ Supply DROP #{eventId} expired — preparing the next drop...",
            _ => string.Empty
        };
        if (!string.IsNullOrEmpty(msg))
        {
            ShowBannerMessage(msg);
        }
    }

    private void UpdateDominationScoreboardAndRadar()
    {
        bool inCarrier = _onlineClient?.ActiveSessionMode == ServerSessionMode.CarrierBattle;
        bool inDomination = _trainingDirector != null &&
            (_trainingDirector.SessionMode == GameSessionMode.DominationActive ||
             _trainingDirector.SessionMode == GameSessionMode.DominationCompleted ||
             _trainingDirector.SessionMode == GameSessionMode.OnlineDominationActive ||
             _trainingDirector.SessionMode == GameSessionMode.OnlineDominationCompleted);

        bool inFfa = _trainingDirector != null &&
            (_trainingDirector.SessionMode == GameSessionMode.FreeForAllActive ||
             _trainingDirector.SessionMode == GameSessionMode.FreeForAllCompleted);
        bool inTdm = _trainingDirector != null &&
            (_trainingDirector.SessionMode == GameSessionMode.TeamDeathmatchActive ||
             _trainingDirector.SessionMode == GameSessionMode.TeamDeathmatchCompleted);
        bool inSurvival = _trainingDirector != null &&
            (_trainingDirector.SessionMode == GameSessionMode.SurvivalActive ||
             _trainingDirector.SessionMode == GameSessionMode.SurvivalCompleted);
        bool inEndless = _trainingDirector != null &&
            _trainingDirector.SessionMode == GameSessionMode.OnlineEndlessActive;
        bool inElimination = _onlineClient is { State: OnlineConnectionState.InMatch,
            ActiveSessionMode: ServerSessionMode.Elimination, EliminationState.Phase: RoomPhase.Playing };
        ICombatActor? radarAnchor = inElimination && _onlineClient!.IsSpectatingElimination
            ? _onlineClient.SpectatedAircraft : _aircraft;

        if (_teamModeTitle != null) _teamModeTitle.Text = inCarrier ? "CARRIER BATTLE 4v4" : "DOMINATION";
        if (_captureZoneStrip != null) _captureZoneStrip.Visible = !inCarrier;
        bool showRadar = !_minimalHud && radarAnchor != null && (inDomination || inFfa || inTdm || inSurvival || inEndless || inElimination ||
            _trainingDirector?.SessionMode == GameSessionMode.TrainingActive || _worldNavigation != null);

        if (_dominationTopBar != null)
        {
            _dominationTopBar.Visible = inDomination;
        }
        if (_arenaTopBar != null)
        {
            _arenaTopBar.Visible = inFfa || inTdm || inSurvival || inEndless ||
                _onlineClient?.ActiveSessionMode == ServerSessionMode.Elimination;
        }
        if (_radarControl != null)
        {
            _radarControl.Visible = showRadar;
        }

        if (inEndless && _endlessSim != null && _aircraft != null)
        {
            EndlessZoneKind curZone = EndlessAirspaceSimulation.ClassifyZone(_aircraft.GlobalPosition);
            Color zoneCol = EndlessAirspaceSimulation.GetZoneColor(curZone);
            string zoneTitle = EndlessAirspaceSimulation.GetZoneDisplayName(curZone);
            SupplyDropState drop = _endlessSim.SupplyDrop;

            if (_arenaLeftLabel != null)
            {
                _arenaLeftLabel.Text = $"◆ {zoneTitle}";
                _arenaLeftLabel.AddThemeColorOverride("font_color", zoneCol);
            }
            if (_arenaCenterLabel != null)
            {
                _arenaCenterLabel.Text = $"{_endlessSim.ConnectedHumansCount} PLAYERS · {_endlessSim.ActiveBotsCount} BOT";
            }
            if (_arenaRightLabel != null)
            {
                if (drop.EventId > 0 && drop.Status == SupplyDropStatus.Active)
                {
                    int rem = Mathf.CeilToInt(drop.RemainingSeconds);
                    float dist = _aircraft.GlobalPosition.DistanceTo(drop.Position);
                    _arenaRightLabel.Text = $"📦 SUPPLY DROP #{drop.EventId} · {rem / 60:00}:{rem % 60:00} ({dist:F0}m)";
                    _arenaRightLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.84f, 0.28f));
                }
                else if (drop.EventId > 0 && drop.Status == SupplyDropStatus.Claimed)
                {
                    int rem = Mathf.CeilToInt(drop.RemainingSeconds);
                    _arenaRightLabel.Text = $"★ {drop.WinnerCallsign} CLAIMED #{drop.EventId} · NEXT {rem}s";
                    _arenaRightLabel.AddThemeColorOverride("font_color", new Color(0.35f, 0.96f, 0.72f));
                }
                else
                {
                    int rem = Mathf.CeilToInt(drop.RemainingSeconds);
                    _arenaRightLabel.Text = $"⏱ WAITING FOR SUPPLY DROP NEXT ({rem}s)";
                    _arenaRightLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.88f, 0.98f));
                }
            }
            if (_arenaSubLabel != null)
            {
                _arenaSubLabel.Text = "ENDLESS AIRSPACE · Persistent session · Esc to return to Hangar";
            }
        }
        else if (inSurvival && _trainingDirector != null)
        {
            if (_arenaLeftLabel != null)
            {
                _arenaLeftLabel.Text = $"★ WAVE {_trainingDirector.SurvivalCurrentWave}";
                _arenaLeftLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.84f, 0.34f));
            }
            if (_arenaCenterLabel != null) _arenaCenterLabel.Text = $"CLEARED: {_trainingDirector.SurvivalWavesCleared} WAVE";
            if (_arenaRightLabel != null)
            {
                _arenaRightLabel.Text = $"ENEMIES LEFT: {_trainingDirector.SurvivalEnemiesRemaining} ◆";
                _arenaRightLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.36f, 0.30f));
            }
            if (_arenaSubLabel != null)
            {
                _arenaSubLabel.Text = "SURVIVAL · One life · Destruction or collision ends the run";
            }
        }
        else if (inTdm && _trainingDirector != null)
        {
            int rem = Mathf.CeilToInt(_trainingDirector.TdmRemainingSeconds);
            if (_arenaLeftLabel != null)
            {
                _arenaLeftLabel.Text = $"★ BLUE  {_trainingDirector.TdmBlueScore:00} / {_trainingDirector.TdmActiveTargetScore:00}";
                _arenaLeftLabel.AddThemeColorOverride("font_color", new Color(0.32f, 0.84f, 1.0f));
            }
            if (_arenaCenterLabel != null) _arenaCenterLabel.Text = $"{rem / 60:00}:{rem % 60:00}";
            if (_arenaRightLabel != null)
            {
                _arenaRightLabel.Text = $"{_trainingDirector.TdmRedScore:00} / {_trainingDirector.TdmActiveTargetScore:00}  RED ◆";
                _arenaRightLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.36f, 0.32f));
            }
            if (_arenaSubLabel != null)
            {
                _arenaSubLabel.Text = "TEAM DEATHMATCH 4v4 · Weapon kills +1 team point (accidents 0)";
            }
        }
        else if (inFfa && _trainingDirector != null)
        {
            _trainingDirector.GetFfaStanding(
                out int pScore,
                out int pRank,
                out int totalPilots,
                out string leaderName,
                out int leaderScore,
                out _);
            int rem = Mathf.CeilToInt(_trainingDirector.FfaRemainingSeconds);
            if (_arenaLeftLabel != null)
            {
                _arenaLeftLabel.Text = $"★ YOU  {pScore:00} / {_trainingDirector.FfaActiveTargetScore:00}";
                _arenaLeftLabel.AddThemeColorOverride("font_color", new Color(0.35f, 0.88f, 1.0f));
            }
            if (_arenaCenterLabel != null) _arenaCenterLabel.Text = $"{rem / 60:00}:{rem % 60:00}";
            if (_arenaRightLabel != null)
            {
                _arenaRightLabel.Text = $"LEADER: {leaderName} ({leaderScore:00})";
                _arenaRightLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.78f, 0.30f));
            }
            if (_arenaSubLabel != null)
            {
                _arenaSubLabel.Text = $"FREE FOR ALL · RANK #{pRank}/{totalPilots} · Weapon kills +1 point (accidents 0)";
            }
        }

        if (inCarrier && _combatSim != null)
        {
            foreach (var actor in _combatSim.Actors.Values)
            {
                if (actor.CombatState.AircraftClass != AircraftClassId.Colossus) continue;
                var label = actor.TeamId == 1 ? _blueScoreLabel : _redScoreLabel;
                if (label != null) label.Text = $"{actor.CombatState.Health / actor.CombatState.MaxHealth * 100:F0}%";
            }
            int seconds = Mathf.CeilToInt(_domSim?.RemainingSeconds ?? 0);
            if (_matchClockLabel != null) _matchClockLabel.Text = $"{seconds / 60:00}:{seconds % 60:00}";
            if (_localZoneHintLabel != null)
            {
                _localZoneHintLabel.Visible = true;
                _localZoneHintLabel.Text = _onlineClient?.CarrierBoarding == true ? "SHIFT · LAUNCH"
                    : "DESTROY ENEMY CARRIER · R TO BOARD AN EMPTY CARRIER";
            }
        }
        if (inDomination && !inCarrier && _domSim != null && _aircraft != null)
        {
            if (_blueScoreLabel != null) _blueScoreLabel.Text = $"{_domSim.BlueScore:000}";
            if (_redScoreLabel != null) _redScoreLabel.Text = $"{_domSim.RedScore:000}";

            int rem = Mathf.CeilToInt(_domSim.RemainingSeconds);
            int mins = rem / 60;
            int secs = rem % 60;
            if (_matchClockLabel != null) _matchClockLabel.Text = $"{mins:00}:{secs:00}";

            string localHint = string.Empty;
            for (int i = 0; i < _domSim.Zones.Count && i < 3; i++)
            {
                CaptureZoneState z = _domSim.Zones[i];
                DescribeZoneAccessible(z, out string sym, out string stText, out Color col);

                if (_zoneChipLabels[i] is { } label)
                {
                    bool neutral = sym == "○";
                    label.Text = neutral ? $"{z.Id}  {sym}" : $"{z.Id} {sym}  {stText}";
                    if (label.GetThemeColor("font_color") != col) label.AddThemeColorOverride("font_color", col);
                }

                if (_aircraft.CombatState.IsAlive)
                {
                    if (z.ContainsPosition(_aircraft.GlobalPosition))
                    {
                        localHint = z.IsContested
                            ? $"⚔ CONTESTED [{z.Id} · {z.Title}] (Blue {z.BluePlanesInZone} - Red {z.RedPlanesInZone}) · Capture paused!"
                            : $"IN ZONE [{z.Id} · {z.Title}] — {sym} {stText}";
                    }
                    else if (z.IsAboveCeiling(_aircraft.GlobalPosition))
                    {
                        localHint = $"⚠ ABOVE CAPTURE CEILING [{z.Id}] (> {z.MaxAltitudeY:F0}m) — Descend below {z.MaxAltitudeY:F0}m to capture!";
                    }
                }
            }

            if (_localZoneHintLabel != null)
            {
                _localZoneHintLabel.Visible = !string.IsNullOrEmpty(localHint);
                _localZoneHintLabel.Text = localHint;
            }
        }

        if (showRadar && _radarControl != null && radarAnchor != null)
        {
            _radarControl.RangeMeters = Mathf.Max(100, RadarRangeMeters);
            _radarControl.PlayerPos = radarAnchor.CombatPosition;
            Vector3 fwd = -radarAnchor.CombatBasis.Z;
            _radarControl.PlayerHeadingRad = Mathf.Atan2(fwd.X, -fwd.Z);
            _radarControl.Zones = inDomination && !inCarrier && _domSim != null ? _domSim.Zones : null;
            _radarControl.EndlessSim = inEndless ? _endlessSim : null;
            _radarControl.Actors = _combatSim?.Actors;
            _radarControl.PlayerActorId = radarAnchor.ActorId;
            _radarControl.PlayerTeamId = radarAnchor.TeamId;
            _radarControl.Waypoint = _worldNavigation?.Waypoint;
            _radarControl.QueueRedraw();
        }
    }

    private void UpdateTelemetryBars(FlightConfig fCfg, FlightState fSt, CombatantState cSt)
    {
        if (_hpLabel != null) _hpLabel.Text = $"{Mathf.CeilToInt(cSt.Health)}";
        _hpBar?.SetMeter(cSt.Health / Mathf.Max(1.0f, cSt.MaxHealth), HudHealthColor);

        string shieldState = cSt.IsShieldOvercharged ? " · MAX"
            : cSt.IsStealthCloaked ? " · STEALTH"
            : cSt.IsHyperDashing ? " · DASH"
            : cSt.MaxShield > 0.0f && cSt.Shield <= 0.5f ? " · !" : "";
        if (_shieldLabel != null)
            _shieldLabel.Text = $"{Mathf.CeilToInt(cSt.Shield)}{shieldState}";
        Color shieldColor = cSt.IsShieldOvercharged ? new Color("#59ffde")
            : cSt.IsStealthCloaked ? new Color("#b77bff") : HudCyan;
        _shieldBar?.SetMeter(cSt.Shield / Mathf.Max(1.0f, cSt.MaxShield), shieldColor);
        UpdateLiveXpMeter();

        bool flagship = cSt.Titanclaw != null;
        if (_boostCaption != null) _boostCaption.Text = flagship ? "REACTOR" : "BOOST";
        if (_boostStateLabel != null)
        {
            int boostPct = Mathf.RoundToInt(fSt.BoostEnergy / Mathf.Max(1.0f, fCfg.MaxBoostEnergy) * 100.0f);
            _boostStateLabel.Text = $"{boostPct}%";
        }
        _boostBar?.SetMeter(fSt.BoostEnergy / Mathf.Max(1.0f, fCfg.MaxBoostEnergy), HudGold);

        if (_speedValueLabel != null) _speedValueLabel.Text = $"{Mathf.RoundToInt(fSt.CurrentSpeed * fCfg.HudSpeedMultiplier)}";
        if (_altitudeValueLabel != null) _altitudeValueLabel.Text = $"{Mathf.RoundToInt(Mathf.Max(0.0f, fSt.AltitudeMeters))}";
        if (_throttleValueLabel != null) _throttleValueLabel.Text = $"THR {Mathf.RoundToInt(fSt.Throttle * 100.0f)}%";
        _throttleBar?.SetMeter(fSt.Throttle, HudCyan);

        if (_standardControls == null || _flagshipControls == null || _flagshipWeapons == null) return;
        _standardControls.Visible = !_minimalHud && !flagship;
        _flagshipControls.Visible = !_minimalHud && flagship;
        _flagshipWeapons.Visible = !_minimalHud && flagship && fSt.Departure == null && cSt.IsAlive;
        if (_combatDock != null) _combatDock.Visible = !_minimalHud;
        if (_minimalHud) return;

        if (_primaryWeaponLabel != null) _primaryWeaponLabel.Modulate = cSt.IsAlive ? Colors.White : Colors.Gray;
        if (_missileStatusLabel != null) _missileStatusLabel.Modulate = cSt.MissileCharges > 0 ? Colors.White : Colors.Gray;
        if (_flagshipMissileLabel != null) _flagshipMissileLabel.Modulate = cSt.MissileCharges > 0 ? Colors.White : Colors.Gray;
        string recharge = cSt.MissileCharges < cSt.MaxMissileCharges ? $" +{cSt.MissileRechargeTimer:F1}s" : "";
        string missiles = $"MISSILE {cSt.MissileCharges}/{cSt.MaxMissileCharges}{recharge}";
        bool usesLaser = UsesLaserPrimary;
        string primaryWeapon = usesLaser ? "LASER" : "GUN";
        if (usesLaser && _aircraft?.TrainingLaser?.Heavy is { } heavy)
            primaryWeapon = $"LASER · {heavy.LockSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}s";
        if (cSt.Titanclaw is { } reactor)
        {
            _flagshipPrimaryWeaponLabel!.Text = primaryWeapon;
            _flagshipMissileLabel!.Text = missiles;
            TitanclawReactorSnapshot t = reactor.Timers;
            _primaryAbilityLabel!.Text = FormatReactorHint("DOMINION", t.Dominion, t.DominionCooldown, fSt.BoostEnergy, TitanclawAbility.Dominion);
            _crownAbilityLabel!.Text = FormatReactorHint("CROWN", t.Crown, t.CrownCooldown, fSt.BoostEnergy, TitanclawAbility.Crown);
            _omegaAbilityLabel!.Text = FormatReactorHint("OMEGA", t.Singularity, t.SingularityCooldown, fSt.BoostEnergy, TitanclawAbility.Singularity);
        }
        else
        {
            _primaryWeaponLabel!.Text = primaryWeapon;
            _missileStatusLabel!.Text = missiles;
            AircraftClassSpec spec = AircraftCatalog.Get(cSt.AircraftClass);
            string state = cSt.AbilityActiveTimer > 0.05f ? $" ▶ {cSt.AbilityActiveTimer:F1}s"
                : cSt.AbilityCooldownTimer > 0.05f ? $" · {cSt.AbilityCooldownTimer:F0}s" : "";
            string ability = spec.AbilityKind switch
            {
                AircraftAbilityKind.HyperDash => "DASH",
                AircraftAbilityKind.HeavyBarrage => "BURST",
                AircraftAbilityKind.RadarStealth => "STEALTH",
                _ => "SHIELD"
            };
            _standardAbilityLabel!.Text = ability + state;
        }
    }

    private bool UsesLaserPrimary => _onlineClient?.UsesOnlineLaser == true
        || (_aircraft != null && _combatSim?.CanUseTrainingLaser(_aircraft) == true);

    private static string FormatReactorHint(string name, float active, float cooldown, float energy, TitanclawAbility ability)
    {
        if (active > 0f) return $"{name} ▶ {active:F1}s";
        if (cooldown > 0f) return $"{name} · {Mathf.CeilToInt(cooldown)}s";
        return energy >= TitanclawDefinition.Ability(ability).Cost ? name : $"{name} · LOW ENERGY";
    }

    private void UpdateTrainingNotification()
    {
        if (_trainingDirector?.SessionMode != GameSessionMode.TrainingActive)
        {
            _lastTrainingStep = string.Empty;
            return;
        }

        if (_lastTrainingStep == _trainingDirector.StepTitle) return;
        _lastTrainingStep = _trainingDirector.StepTitle;
        PushNotification(_lastTrainingStep + " · " + _trainingDirector.StepInstruction);
    }

    private void UpdateCombatAlertsAndReticle(float dt, FlightState fSt, CombatantState cSt)
    {
        if (_aircraft == null)
        {
            return;
        }

        if (_prevLockProgress > 0.25f && cSt.CandidateTargetId < 0 && cSt.LockProgress01 <= 0.01f)
        {
            _lockLostFlashTimer = 1.1f;
        }
        _prevLockProgress = cSt.LockProgress01;

        if (_lockLostFlashTimer > 0.0f) _lockLostFlashTimer = Mathf.Max(0.0f, _lockLostFlashTimer - dt);
        if (_hitmarkerTimer > 0.0f) _hitmarkerTimer = Mathf.Max(0.0f, _hitmarkerTimer - dt);
        if (_damageFlashTimer > 0.0f) _damageFlashTimer = Mathf.Max(0.0f, _damageFlashTimer - dt);

        if (_damageVignette != null)
        {
            _damageVignette.Visible = _damageFlashTimer > 0.0f;
            if (_damageVignette.Visible)
            {
                _damageVignette.Color = new Color(0.95f, 0.14f, 0.12f, (_damageFlashTimer / 0.35f) * 0.26f);
            }
        }

        if (_lockStatusLabel != null)
        {
            if (!cSt.IsAlive)
            {
                _lockStatusLabel.Visible = true;
                _lockStatusLabel.Text = cSt.AllowAutoRespawn
                    ? $"RESPAWN IN {cSt.RespawnTimer:F1} SECONDS..."
                    : "AIRCRAFT DESTROYED";
                _lockStatusLabel.Modulate = new Color(1.0f, 0.55f, 0.35f);
            }
            else if (cSt.HasFullLock)
            {
                _lockStatusLabel.Visible = true;
                _lockStatusLabel.Text = cSt.Titanclaw != null
                    ? "◆ TARGET LOCKED · RMB OR E ◆"
                    : "◆ TARGET LOCKED · PRESS RMB OR E ◆";
                _lockStatusLabel.Modulate = new Color(1.0f, 0.26f, 0.26f);
            }
            else if (cSt.CandidateTargetId >= 0 && cSt.LockProgress01 > 0.02f)
            {
                _lockStatusLabel.Visible = true;
                _lockStatusLabel.Text = $"ACQUIRING TARGET... {Mathf.RoundToInt(cSt.LockProgress01 * 100.0f)}%";
                _lockStatusLabel.Modulate = new Color(1.0f, 0.84f, 0.28f);
            }
            else if (_lockLostFlashTimer > 0.0f)
            {
                _lockStatusLabel.Visible = true;
                _lockStatusLabel.Text = "LOCK LOST";
                _lockStatusLabel.Modulate = new Color(0.92f, 0.65f, 0.45f, _lockLostFlashTimer);
            }
            else
            {
                _lockStatusLabel.Visible = false;
            }
        }

        if (_warningAlertLabel != null)
        {
            string warning = cSt.IncomingMissileCount > 0 ? "⚠ MISSILE INCOMING · EVADE / BOOST"
                : cSt.Health < cSt.MaxHealth * .2f ? "⚠ LOW HEALTH"
                : _onlineClient?.State == OnlineConnectionState.Connecting ? "CONNECTING TO SERVER…"
                : _onlineClient?.LastErrorMessage is { Length: > 0 } error ? error : "";
            _warningAlertLabel.Text = warning;
            _warningAlertLabel.Visible = cSt.IsAlive && warning.Length > 0;
            if (_warningAlertLabel.Visible)
            {
                float pulse = 0.65f + 0.35f * Mathf.Sin(Time.GetTicksMsec() * 0.018f);
                _warningAlertLabel.Modulate = new Color(1.0f, 0.24f, 0.20f, pulse);
            }
        }

        if (_aircraft.LastStatusMessage != _lastAircraftStatus && !string.IsNullOrEmpty(_aircraft.LastStatusMessage))
        {
            _lastAircraftStatus = _aircraft.LastStatusMessage;
            ShowBannerMessage(_lastAircraftStatus);
        }

        if (_reticleOverlay is { Visible: true } reticle)
        {
            Vector2 aim = _aircraft.MouseAimNormalized;
            float hitmarkerAlpha = Mathf.Clamp(_hitmarkerTimer / 0.20f, 0.0f, 1.0f);
            bool redraw = reticle.AimOffset != aim || reticle.IsBoosting != fSt.IsBoosting ||
                reticle.HitmarkerAlpha != hitmarkerAlpha || reticle.Actors.Count > 0 || reticle.Zones.Count > 0;
            reticle.AimOffset = aim;
            reticle.IsBoosting = fSt.IsBoosting;
            reticle.HitmarkerAlpha = hitmarkerAlpha;
            reticle.HitmarkerKill = _hitmarkerWasKill;
            reticle.HitmarkerShield = _hitmarkerWasShield;
            reticle.LocalTeamId = _aircraft.TeamId;

            BuildProjectedActorAndZoneLists(reticle.Actors, reticle.Zones, cSt);
            if (redraw || reticle.Actors.Count > 0 || reticle.Zones.Count > 0) reticle.QueueRedraw();
        }
    }

    private void ShowBannerMessage(string message)
    {
        if (message.Equals("MODE FREE FLIGHT — READY", StringComparison.Ordinal)) return;
        PushNotification(message);
    }

    private void UpdateEliminationDisplay()
    {
        if (_eliminationModal == null || _eliminationTitle == null || _eliminationStandings == null) return;
        if (_onlineClient?.ActiveSessionMode != ServerSessionMode.Elimination)
        {
            _eliminationModal.Visible = false;
            return;
        }

        RoomState room = _onlineClient.EliminationState;
        int seconds = Mathf.CeilToInt(room.SecondsLeft);
        if (_arenaLeftLabel != null) _arenaLeftLabel.Text = "PRIVATE ROOM · ELIMINATION";
        if (_arenaCenterLabel != null) _arenaCenterLabel.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        if (_arenaRightLabel != null) _arenaRightLabel.Text = $"ALIVE: {room.Standings.Count(pilot => pilot.Alive)}";
        if (_arenaSubLabel != null)
        {
            _arenaSubLabel.Text = room.Phase != RoomPhase.Playing ? string.Empty : _onlineClient.RoomCanFly
                ? "Last pilot standing wins"
                : _onlineClient.SpectatedAircraft == null ? "WAITING FOR A PILOT TO SPECTATE · ESC for Hangar"
                : $"SPECTATING: {_onlineClient.SpectatedCallsign} · TAB switch pilot · ESC for Hangar";
        }

        _eliminationModal.Visible = !_settingsOpen && (room.Phase is RoomPhase.Waiting or RoomPhase.Finished);
        if (!_eliminationModal.Visible) return;
        if (room.Phase == RoomPhase.Waiting)
        {
            _eliminationTitle.Text = $"LOBBY · {room.Standings.Length}/{room.Capacity}";
            _eliminationStandings.Text = "Waiting for the host to start the match.\n\n" + string.Join("\n", room.Standings.Select(pilot => pilot.Callsign));
        }
        else
        {
            string? winner = room.Standings.FirstOrDefault(pilot => pilot.ActorId == room.WinnerActorId).Callsign;
            _eliminationTitle.Text = string.IsNullOrEmpty(winner) ? "RESULT · DRAW" : $"VICTORY · {winner}";
            _eliminationStandings.Text = string.Join("\n", room.Standings.Select(pilot => $"#{pilot.Place}  {pilot.Callsign}  ·  Kills {pilot.Kills}"));
        }
    }

    private void UpdateHoverControls(PlayerAircraft aircraft)
    {
        if (_hoverStrip == null || _hoverControlsLabel == null) return;
        _hoverStrip.Visible = !_minimalHud && aircraft.IsHovering && aircraft.CombatState.IsAlive && !aircraft.GameplayOverlayBlockingInput;
        if (!_hoverStrip.Visible) return;
        string instruction = aircraft.Hover == HoverPhase.Braking
            ? "ĐANG PHANH ĐỨNG YÊN · H / W để bay tiếp"
            : "ĐANG ĐỨNG YÊN · Di chuột quan sát · A / D xoay · H / W bay tiếp";
        if (_hoverControlsLabel.Text != instruction)
            _hoverControlsLabel.Text = instruction;
    }

    private void UpdateBanner()
    {
        if (_statusBannerLabel == null)
        {
            return;
        }

        Control? topPanel = _dominationTopBar?.Visible == true ? _dominationTopBar
            : _arenaTopBar?.Visible == true ? _arenaTopBar : null;
        float bannerTop = topPanel?.Visible == true ? topPanel.GetRect().End.Y + 7.0f : 105.0f;
        if (_localZoneHintLabel?.IsVisibleInTree() == true) bannerTop += 22.0f;
        _statusBannerLabel.OffsetTop = bannerTop;
        if (_warningAlertLabel != null) _warningAlertLabel.OffsetTop = bannerTop + 30.0f;

        bool overlayOpen = (_modeSelectModal?.Visible ?? false) ||
                           (_onlineLobbyModal?.Visible ?? false) ||
                           (_settingsModal?.Visible ?? false) ||
                           (_resultModal?.Visible ?? false);

        _departureStrip!.Visible = !overlayOpen && _aircraft?.State.Departure != null;
        if (_departureStrip.Visible && _aircraft?.State.Departure is { } departure)
        {
            int seconds = Mathf.CeilToInt(RunwayDeparture.Duration - departure.ElapsedSeconds);
            string phase = departure.IsRolling ? "TAKEOFF ROLL" : "CLIMBING";
            _departureMessage!.Text = seconds > 0 ? $"{phase} · {seconds}s" : "CONTROLS READY";
            _departureStrip.OffsetTop = bannerTop;
            _statusBannerLabel.Visible = false;
            return;
        }

        bool cursorUnlocked = DisplayServer.GetName() != "headless"
            && Input.MouseMode != Input.MouseModeEnum.Captured
            && !overlayOpen
            && !_cursorModeActive
            && (_onlineClient?.ActiveSessionMode != ServerSessionMode.Elimination || _onlineClient.RoomCanFly)
            && (_aircraft == null || !_aircraft.ExternalInputOverrideActive);

        _statusBannerLabel.Visible = cursorUnlocked;
        if (cursorUnlocked)
        {
            _statusBannerLabel.Text = "CURSOR RELEASED · Click to resume flight";
            _statusBannerLabel.Modulate = new Color(1.0f, 0.92f, 0.65f, 0.95f);
        }
    }

    private void BuildHudLayout()
    {
        Control root = new()
        {
            Name = "HudRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);
        _hudRoot = root;
        root.Theme = new Theme { DefaultFont = GD.Load<Font>("res://assets/fonts/Inter.ttf"), DefaultFontSize = 18 };

        _damageVignette = new ColorRect
        {
            Color = new Color(0.95f, 0.12f, 0.10f, 0.0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        _damageVignette.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(_damageVignette);

        _reticleOverlay = new CombatReticleOverlay
        {
            Name = "CombatReticleOverlay",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _reticleOverlay.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(_reticleOverlay);

        BuildAircraftHud(root);

        BuildDominationHud(root);

        // Top-Center Arena Scoreboard (Free for All / Team Deathmatch / Survival)
        _arenaTopBar = CreateHudPanel();
        _arenaTopBar.AnchorLeft = 0.5f;
        _arenaTopBar.AnchorRight = 0.5f;
        _arenaTopBar.GrowHorizontal = Control.GrowDirection.Both;
        _arenaTopBar.OffsetTop = 100;
        _arenaTopBar.CustomMinimumSize = new Vector2(580, 74);
        _arenaTopBar.Visible = false;
        root.AddChild(_arenaTopBar);

        VBoxContainer arenaBox = new();
        arenaBox.AddThemeConstantOverride("separation", 4);
        _arenaTopBar.AddChild(arenaBox);

        HBoxContainer arenaTopRow = new() { Alignment = BoxContainer.AlignmentMode.Center };
        arenaTopRow.AddThemeConstantOverride("separation", 24);
        arenaBox.AddChild(arenaTopRow);

        _arenaLeftLabel = CreateLabel("★ YOU  00 / 12", 18, new Color(0.35f, 0.88f, 1.0f));
        arenaTopRow.AddChild(_arenaLeftLabel);
        _arenaCenterLabel = CreateLabel("04:00", 19, Colors.White);
        arenaTopRow.AddChild(_arenaCenterLabel);
        _arenaRightLabel = CreateLabel("LEADER: --", 18, new Color(1.0f, 0.78f, 0.30f));
        arenaTopRow.AddChild(_arenaRightLabel);

        _arenaSubLabel = CreateLabel("", 12, new Color(0.84f, 0.93f, 1.0f));
        _arenaSubLabel.HorizontalAlignment = HorizontalAlignment.Center;
        arenaBox.AddChild(_arenaSubLabel);

        // Status & Alerts
        _statusBannerLabel = CreateLabel("", 14, Colors.White);
        _statusBannerLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _statusBannerLabel.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        _statusBannerLabel.OffsetTop = 128;
        root.AddChild(_statusBannerLabel);

        _lockStatusLabel = CreateLabel("", 15, Colors.White);
        _lockStatusLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _lockStatusLabel.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        _lockStatusLabel.GrowHorizontal = Control.GrowDirection.Both;
        _lockStatusLabel.AnchorTop = 0.5f;
        _lockStatusLabel.AnchorBottom = 0.5f;
        _lockStatusLabel.OffsetTop = 98;
        _lockStatusLabel.Visible = false;
        root.AddChild(_lockStatusLabel);

        _warningAlertLabel = CreateLabel("⚠ INCOMING MISSILE · EVADE + SHIFT BOOST!", 16, new Color(1.0f, 0.25f, 0.20f));
        _warningAlertLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _warningAlertLabel.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        _warningAlertLabel.OffsetTop = 158;
        _warningAlertLabel.Visible = false;
        root.AddChild(_warningAlertLabel);

        BuildRadarHud(root);
        BuildTelemetryHud(root);
        BuildControlStrips(root);
        BuildNavigation(root);
        BuildDepartureStrip(root);

        BuildInteractiveModals(root);
    }

    private void BuildInteractiveModals(Control root)
    {
        // 1. F5 Entry Mode Selection Modal
        _modeSelectModal = CreateModalCard(root, new Vector2(520, 350));
        VBoxContainer modeBox = new();
        modeBox.AddThemeConstantOverride("separation", 11);
        _modeSelectModal.AddChild(modeBox);

        Label modeHeader = CreateLabel("SKYBATTLE 3D · ARCHIPELAGO FRONTIER", 20, new Color(0.45f, 0.88f, 1.0f));
        modeHeader.HorizontalAlignment = HorizontalAlignment.Center;
        modeBox.AddChild(modeHeader);

        Label modeSub = CreateLabel(
            "Choose an offline flight mode:\n" +
            "• Domination 4v4 · Capture and hold zones A, B and C over five minutes.\n" +
            "• Offline Training · Learn pursuit, guns, missile lock and shields.\n" +
            "• Free Flight · Explore the world. T demo flight, L sunset, P graphics preset.",
            13,
            new Color(0.86f, 0.92f, 0.98f));
        modeSub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        modeBox.AddChild(modeSub);

        Button btnDomination = CreateActionButton("1 · OFFLINE DOMINATION 4v4 (A / B / C)", primary: true);
        btnDomination.Pressed += () => _trainingDirector?.StartDominationMatch(captureMouse: true);
        modeBox.AddChild(btnDomination);

        Button btnTraining = CreateActionButton("2 · OFFLINE TRAINING", primary: false);
        btnTraining.Pressed += () => _trainingDirector?.StartTraining(captureMouse: true);
        modeBox.AddChild(btnTraining);

        Button btnFreeFlight = CreateActionButton("3 · FREE FLIGHT", primary: false);
        btnFreeFlight.Pressed += () => _trainingDirector?.StartFreeFlight(captureMouse: true);
        modeBox.AddChild(btnFreeFlight);

        Button btnOnlineDom = CreateActionButton("4 · DOMINATION ONLINE", primary: true);
        btnOnlineDom.Pressed += () => _trainingDirector?.OpenOnlineLobby();
        modeBox.AddChild(btnOnlineDom);

        // 1B. Online Room Connection Lobby Modal
        _onlineLobbyModal = CreateModalCard(root, new Vector2(490, 350));
        _onlineLobbyModal.Visible = false;
        VBoxContainer lobbyBox = new();
        lobbyBox.AddThemeConstantOverride("separation", 10);
        _onlineLobbyModal.AddChild(lobbyBox);

        Label lobbyHeader = CreateLabel("DOMINATION ONLINE",
            19, new Color(0.45f, 0.90f, 1.0f));
        lobbyHeader.HorizontalAlignment = HorizontalAlignment.Center;
        lobbyBox.AddChild(lobbyHeader);

        lobbyBox.AddChild(CreateLabel(SkyBattleNetwork.DisplayName, 14, new Color(0.75f, 0.90f, 1.0f)));

        lobbyBox.AddChild(CreateLabel("Pilot callsign:", 12, new Color(0.82f, 0.92f, 1.0f)));
        _callsignInput = new LineEdit
        {
            Text = UserSettings.PilotCallsign,
            MaxLength = 18,
            Editable = !BackendEconomyClient.RequiresGoogleSignIn
        };
        lobbyBox.AddChild(_callsignInput);

        _onlineStatusLabel = CreateLabel(string.Empty, 12, new Color(0.75f, 0.90f, 1.0f));
        _onlineStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        lobbyBox.AddChild(_onlineStatusLabel);

        Button btnConnectNow = CreateActionButton("JOIN ONLINE ROOM", primary: true);
        btnConnectNow.Pressed += () =>
        {
            if (_onlineClient == null) return;
            var (host, port) = SkyBattleNetwork.Resolve(ServerSessionMode.Domination);
            string callsign = BackendEconomyClient.RequiresGoogleSignIn
                ? UserSettings.PilotCallsign : _callsignInput?.Text ?? "FalconPilot";
            if (_onlineStatusLabel != null)
            {
                _onlineStatusLabel.Text = $"Connecting to {SkyBattleNetwork.DisplayName}…";
                _onlineStatusLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.88f, 0.42f));
            }
            _onlineClient.ConnectToRoom(host, port, callsign);
        };
        lobbyBox.AddChild(btnConnectNow);

        Button btnLobbyBack = CreateActionButton("RETURN TO HANGAR", primary: false);
        btnLobbyBack.Pressed += () => _trainingDirector?.ReturnToHangar();
        lobbyBox.AddChild(btnLobbyBack);

        // 2. Live Shared Controls Guide & Settings Modal (Radar ⚙ button / Esc) — Synchronized with Hangar via user://settings.cfg
        _settingsModal = CreateModalCard(root, new Vector2(680, 480));
        _settingsModal.Visible = false;
        VBoxContainer modalRoot = new();
        modalRoot.AddThemeConstantOverride("separation", 12);
        _settingsModal.AddChild(modalRoot);

        // Header bar: Title + Tabs (Phím điều khiển / Cài đặt) + Close button
        HBoxContainer modalHeader = new();
        modalHeader.AddThemeConstantOverride("separation", 10);
        modalRoot.AddChild(modalHeader);

        _settingsModalTitle = CreateLabel("HƯỚNG DẪN ĐIỀU KHIỂN", 20, Colors.White);
        _settingsModalTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        modalHeader.AddChild(_settingsModalTitle);

        _tabControlsBtn = CreateTabButton("Phím điều khiển", active: true);
        _tabControlsBtn.Pressed += () => SetSettingsModalTab(showControls: true);
        modalHeader.AddChild(_tabControlsBtn);

        _tabSettingsBtn = CreateTabButton("Cài đặt", active: false);
        _tabSettingsBtn.Pressed += () => SetSettingsModalTab(showControls: false);
        modalHeader.AddChild(_tabSettingsBtn);

        Button closeModalBtn = CreateTabButton("✕", active: false);
        closeModalBtn.CustomMinimumSize = new Vector2(36, 34);
        closeModalBtn.Pressed += () => ToggleSettingsModal(false);
        modalHeader.AddChild(closeModalBtn);

        ColorRect headerDivider = new() { Color = new Color(HudCyan, 0.28f), CustomMinimumSize = new Vector2(0, 1) };
        modalRoot.AddChild(headerDivider);

        // Tab 1: Vietnamese Controls Guide (2-column grid matching hud_controls_modal_v3)
        VBoxContainer controlsContent = new();
        controlsContent.AddThemeConstantOverride("separation", 14);
        controlsContent.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        modalRoot.AddChild(controlsContent);
        _controlsGuideContent = controlsContent;

        HBoxContainer columns = new();
        columns.AddThemeConstantOverride("separation", 28);
        columns.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        controlsContent.AddChild(columns);

        VBoxContainer leftCol = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        leftCol.AddThemeConstantOverride("separation", 10);
        leftCol.AddChild(CreateLabel("BAY & CƠ ĐỘNG", 13, HudCyan));
        AddGuideRow(leftCol, "Chuột", "Điều hướng mũi máy bay");
        AddGuideRow(leftCol, "W / S", "Tăng / Giảm ga động cơ");
        AddGuideRow(leftCol, "A / D", "Nghiêng cánh trái / phải");
        AddGuideRow(leftCol, "SHIFT", "Tăng tốc Boost");
        AddGuideRow(leftCol, "H", "Đứng yên trên không (Hover)");
        columns.AddChild(leftCol);

        VBoxContainer rightCol = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rightCol.AddThemeConstantOverride("separation", 10);
        rightCol.AddChild(CreateLabel("CHIẾN ĐẤU & GIAO DIỆN", 13, HudGold));
        AddGuideRow(rightCol, "LMB", "Bắn súng chính");
        AddGuideRow(rightCol, "RMB / E", "Phóng tên lửa khóa mục tiêu");
        AddGuideRow(rightCol, "Q", "Kích hoạt kỹ năng (Lá chắn)");
        AddGuideRow(rightCol, "M", "Mở bản đồ thế giới");
        AddGuideRow(rightCol, "+ / -", "Thu phóng Minimap");
        AddGuideRow(rightCol, "F10", "Ẩn / Hiện giao diện HUD");
        columns.AddChild(rightCol);

        // Tab 2: Live Flight Settings
        VBoxContainer setBox = new();
        setBox.AddThemeConstantOverride("separation", 7);
        setBox.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        setBox.Visible = false;
        modalRoot.AddChild(setBox);
        _settingsTabContent = setBox;

        _volValLabel = CreateLabel("Effects volume: 75%", 13, Colors.White);
        setBox.AddChild(_volValLabel);
        _volSlider = new HSlider { MinValue = 0, MaxValue = 100, Step = 5, Value = 75, FocusMode = Control.FocusModeEnum.All };
        _volSlider.ValueChanged += val =>
        {
            if (_updatingSettingsUi) return;
            UserSettings.SetMasterVolume((float)(val / 100.0));
        };
        setBox.AddChild(_volSlider);

        _shakeValLabel = CreateLabel("Camera shake: 75%", 13, Colors.White);
        setBox.AddChild(_shakeValLabel);
        _shakeSlider = new HSlider { MinValue = 0, MaxValue = 100, Step = 5, Value = 75, FocusMode = Control.FocusModeEnum.All };
        _shakeSlider.ValueChanged += val =>
        {
            if (_updatingSettingsUi) return;
            UserSettings.SetCameraShakeScale((float)(val / 100.0));
        };
        setBox.AddChild(_shakeSlider);

        _reduceFxToggle = new CheckBox
        {
            Text = "Reduce FOV effects and camera shake",
            FocusMode = Control.FocusModeEnum.All
        };
        _reduceFxToggle.Toggled += pressed =>
        {
            if (_updatingSettingsUi) return;
            UserSettings.SetReduceCameraEffects(pressed);
        };
        setBox.AddChild(_reduceFxToggle);

        _sensValLabel = CreateLabel("Mouse sensitivity: 100%", 13, Colors.White);
        setBox.AddChild(_sensValLabel);
        _sensSlider = new HSlider { MinValue = 20, MaxValue = 250, Step = 5, Value = 100, FocusMode = Control.FocusModeEnum.All };
        _sensSlider.ValueChanged += val =>
        {
            if (_updatingSettingsUi) return;
            UserSettings.SetMouseSensitivity((float)(val / 100.0));
        };
        setBox.AddChild(_sensSlider);

        _invertPitchToggle = new CheckBox
        {
            Text = "Invert mouse pitch",
            FocusMode = Control.FocusModeEnum.All
        };
        _invertPitchToggle.Toggled += pressed =>
        {
            if (_updatingSettingsUi) return;
            UserSettings.SetInvertPitch(pressed);
        };
        setBox.AddChild(_invertPitchToggle);

        HBoxContainer presetRow = new();
        presetRow.AddThemeConstantOverride("separation", 10);
        presetRow.AddChild(CreateLabel("Graphics preset:", 13, Colors.White));
        _presetOptionBtn = new OptionButton
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.All
        };
        _presetOptionBtn.AddItem("Performance (Target 60 FPS)", (int)GraphicsQualityPreset.Performance);
        _presetOptionBtn.AddItem("High (MSAA 2x & High shadows)", (int)GraphicsQualityPreset.High);
        _presetOptionBtn.ItemSelected += idx =>
        {
            if (_updatingSettingsUi) return;
            UserSettings.SetGraphicsPreset(idx == 1 ? GraphicsQualityPreset.High : GraphicsQualityPreset.Performance);
        };
        presetRow.AddChild(_presetOptionBtn);
        setBox.AddChild(presetRow);

        BuildHudPreferences(setBox);
        ApplyHudPreferences();

        HBoxContainer quickRestartRow = new();
        _quickRestartRow = quickRestartRow;
        quickRestartRow.AddThemeConstantOverride("separation", 8);
        setBox.AddChild(quickRestartRow);

        Button btnRestartDom = CreateActionButton("REPLAY DOMINATION", primary: false);
        btnRestartDom.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        btnRestartDom.Pressed += () =>
        {
            ToggleSettingsModal(false);
            _trainingDirector?.StartDominationMatch(captureMouse: true);
        };
        quickRestartRow.AddChild(btnRestartDom);

        Button btnReplayTraining = CreateActionButton("REPLAY TRAINING", primary: false);
        btnReplayTraining.Visible = true;
        btnReplayTraining.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        btnReplayTraining.Pressed += () =>
        {
            ToggleSettingsModal(false);
            _trainingDirector?.StartTraining(captureMouse: true);
        };
        quickRestartRow.AddChild(btnReplayTraining);

        // Shared modal footer: hint + Return to Hangar + Continue Flight (amber)
        ColorRect footerDivider = new() { Color = new Color(HudCyan, 0.22f), CustomMinimumSize = new Vector2(0, 1) };
        modalRoot.AddChild(footerDivider);

        HBoxContainer footerRow = new();
        footerRow.AddThemeConstantOverride("separation", 10);
        modalRoot.AddChild(footerRow);

        Label footerHint = CreateLabel("Nhấn ESC để đóng bảng và tiếp tục bay", 12, new Color("#9bb8cc"));
        footerHint.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        footerRow.AddChild(footerHint);

        Button btnMainMenu = CreateActionButton("VỀ SẢNH", primary: false);
        btnMainMenu.CustomMinimumSize = new Vector2(118, 38);
        btnMainMenu.Pressed += () =>
        {
            ToggleSettingsModal(false);
            _trainingDirector?.ReturnToHangar();
        };
        footerRow.AddChild(btnMainMenu);

        _btnResumeMatch = CreateActionButton("TIẾP TỤC BAY", primary: true);
        _btnResumeMatch.CustomMinimumSize = new Vector2(150, 38);
        _btnResumeMatch.Pressed += () => ToggleSettingsModal(false);
        footerRow.AddChild(_btnResumeMatch);

        SetSettingsModalTab(showControls: true);

        _eliminationModal = CreateModalCard(root, new Vector2(480, 230));
        _eliminationModal.Name = "EliminationRoomInfo";
        _eliminationModal.Visible = false;
        VBoxContainer roomBox = new();
        roomBox.AddThemeConstantOverride("separation", 12);
        _eliminationModal.AddChild(roomBox);
        _eliminationTitle = CreateLabel(string.Empty, 22, new Color(1.0f, 0.84f, 0.32f));
        _eliminationTitle.HorizontalAlignment = HorizontalAlignment.Center;
        roomBox.AddChild(_eliminationTitle);
        _eliminationStandings = CreateLabel(string.Empty, 16, Colors.White);
        roomBox.AddChild(_eliminationStandings);
        Button leaveRoom = CreateActionButton("LEAVE ROOM", primary: false);
        leaveRoom.Pressed += () => _trainingDirector?.ReturnToHangar();
        roomBox.AddChild(leaveRoom);

        // 3. Shared Match / Training Result Modal
        _resultModal = CreateModalCard(root, new Vector2(480, 320));
        _resultModal.Visible = false;
        VBoxContainer resBox = new();
        resBox.AddThemeConstantOverride("separation", 12);
        _resultModal.AddChild(resBox);

        _resultHeaderLabel = CreateLabel("★ MATCH RESULTS ★", 20, new Color(1.0f, 0.84f, 0.32f));
        _resultHeaderLabel.HorizontalAlignment = HorizontalAlignment.Center;
        resBox.AddChild(_resultHeaderLabel);

        _resultStatsLabel = CreateLabel("", 14, Colors.White);
        resBox.AddChild(_resultStatsLabel);

        _btnResultReplay = CreateActionButton("PLAY AGAIN", primary: true);
        _btnResultReplay.Pressed += () =>
        {
            if (_trainingDirector?.SessionMode == GameSessionMode.OnlineDominationCompleted)
            {
                _onlineClient?.RequestMatchReplay();
            }
            else if (_trainingDirector?.SessionMode == GameSessionMode.DominationCompleted)
            {
                _trainingDirector.StartDominationMatch(captureMouse: true);
            }
            else if (_trainingDirector?.SessionMode == GameSessionMode.FreeForAllCompleted)
            {
                _trainingDirector.StartFreeForAllMatch(captureMouse: true);
            }
            else if (_trainingDirector?.SessionMode == GameSessionMode.TeamDeathmatchCompleted)
            {
                _trainingDirector.StartTeamDeathmatchMatch(captureMouse: true);
            }
            else if (_trainingDirector?.SessionMode == GameSessionMode.SurvivalCompleted)
            {
                _trainingDirector.StartSurvivalMatch(captureMouse: true);
            }
            else
            {
                _trainingDirector?.StartTraining(captureMouse: true);
            }
        };
        resBox.AddChild(_btnResultReplay);

        _btnResultSecondary = CreateActionButton("MAIN MENU", primary: false);
        _btnResultSecondary.Pressed += () => _trainingDirector?.LeaveOnlineAndReturnToMenu();
        resBox.AddChild(_btnResultSecondary);
    }

    private void SetSettingsModalTab(bool showControls)
    {
        _settingsShowingControls = showControls;
        if (_controlsGuideContent != null) _controlsGuideContent.Visible = showControls;
        if (_settingsTabContent != null) _settingsTabContent.Visible = !showControls;
        if (_settingsModalTitle != null)
            _settingsModalTitle.Text = showControls ? "HƯỚNG DẪN ĐIỀU KHIỂN" : "CÀI ĐẶT BAY";
        if (_tabControlsBtn != null) ApplyTabButtonStyle(_tabControlsBtn, showControls);
        if (_tabSettingsBtn != null) ApplyTabButtonStyle(_tabSettingsBtn, !showControls);
    }

    private static Button CreateTabButton(string text, bool active)
    {
        Button btn = new()
        {
            Text = text,
            CustomMinimumSize = new Vector2(110, 34),
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 13);
        ApplyTabButtonStyle(btn, active);
        return btn;
    }

    private static void ApplyTabButtonStyle(Button btn, bool active)
    {
        StyleBoxFlat normal = new()
        {
            BgColor = active ? HudGold : new Color("#102638", 0.92f),
            BorderColor = active ? HudGold : new Color(HudCyan, 0.35f)
        };
        normal.SetBorderWidthAll(1);
        normal.SetCornerRadiusAll(16);
        normal.ContentMarginLeft = normal.ContentMarginRight = 14;
        normal.ContentMarginTop = normal.ContentMarginBottom = 5;

        StyleBoxFlat hover = new()
        {
            BgColor = active ? HudGold.Lightened(0.08f) : new Color("#193a54", 0.95f),
            BorderColor = active ? HudGold : HudCyan
        };
        hover.SetBorderWidthAll(1);
        hover.SetCornerRadiusAll(16);
        hover.ContentMarginLeft = hover.ContentMarginRight = 14;
        hover.ContentMarginTop = hover.ContentMarginBottom = 5;

        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", hover);
        Color fg = active ? new Color("#081520") : new Color("#d8ecf8");
        btn.AddThemeColorOverride("font_color", fg);
        btn.AddThemeColorOverride("font_hover_color", fg);
        btn.AddThemeColorOverride("font_pressed_color", fg);
    }

    private void AddGuideRow(VBoxContainer parent, string key, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 12);
        parent.AddChild(row);

        PanelContainer badge = new() { CustomMinimumSize = new Vector2(86, 32) };
        StyleBoxFlat style = new()
        {
            BgColor = new Color("#0d2234", 0.95f),
            BorderColor = new Color("#567c99", 0.85f)
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(6);
        style.ContentMarginLeft = style.ContentMarginRight = 8;
        style.ContentMarginTop = style.ContentMarginBottom = 4;
        badge.AddThemeStyleboxOverride("panel", style);
        Label keyLabel = CreateLabel($"[{key}]", 13, Colors.White);
        keyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        keyLabel.VerticalAlignment = VerticalAlignment.Center;
        badge.AddChild(keyLabel);
        row.AddChild(badge);

        Label desc = CreateLabel(description, 14, new Color("#e2f1fb"));
        desc.VerticalAlignment = VerticalAlignment.Center;
        desc.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(desc);
    }

    private static PanelContainer CreateModalCard(Control parent, Vector2 minSize)
    {
        PanelContainer card = new()
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = minSize
        };
        card.AnchorLeft = 0.5f;
        card.AnchorRight = 0.5f;
        card.AnchorTop = 0.5f;
        card.AnchorBottom = 0.5f;
        card.GrowHorizontal = Control.GrowDirection.Both;
        card.GrowVertical = Control.GrowDirection.Both;

        StyleBoxFlat style = new()
        {
            BgColor = new Color(0.03f, 0.08f, 0.16f, 0.92f),
            BorderColor = new Color(0.28f, 0.78f, 1.0f, 0.80f),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 12,
            CornerRadiusTopRight = 12,
            CornerRadiusBottomLeft = 12,
            CornerRadiusBottomRight = 12,
            ContentMarginLeft = 24,
            ContentMarginRight = 24,
            ContentMarginTop = 20,
            ContentMarginBottom = 20
        };
        card.AddThemeStyleboxOverride("panel", style);
        parent.AddChild(card);
        return card;
    }

    private static Button CreateActionButton(string text, bool primary)
    {
        Button btn = new()
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, 38),
            FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 14);
        StyleBoxFlat normal = new()
        {
            BgColor = primary ? new Color(0.92f, 0.46f, 0.12f, 0.95f) : new Color(0.10f, 0.24f, 0.38f, 0.92f),
            BorderColor = primary ? new Color(1.0f, 0.76f, 0.38f, 0.95f) : new Color(0.32f, 0.72f, 0.96f, 0.65f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6
        };
        StyleBoxFlat focus = new()
        {
            BgColor = new Color(0.16f, 0.40f, 0.62f, 0.32f),
            BorderColor = new Color(0.35f, 0.95f, 1.0f, 1.0f),
            BorderWidthLeft = 3,
            BorderWidthTop = 3,
            BorderWidthRight = 3,
            BorderWidthBottom = 3,
            CornerRadiusTopLeft = 7,
            CornerRadiusTopRight = 7,
            CornerRadiusBottomLeft = 7,
            CornerRadiusBottomRight = 7,
            ExpandMarginLeft = 2,
            ExpandMarginRight = 2,
            ExpandMarginTop = 2,
            ExpandMarginBottom = 2
        };
        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("focus", focus);
        return btn;
    }


    private static PanelContainer CreateHudPanel()
    {
        PanelContainer panel = new()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        StyleBoxFlat box = new()
        {
            BgColor = new Color(0.03f, 0.08f, 0.15f, 0.68f),
            BorderColor = new Color(0.24f, 0.72f, 0.96f, 0.48f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 8,
            CornerRadiusTopRight = 8,
            CornerRadiusBottomLeft = 8,
            CornerRadiusBottomRight = 8,
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        panel.AddThemeStyleboxOverride("panel", box);
        return panel;
    }

    private static Label CreateLabel(string text, int fontSize, Color color)
    {
        Label label = new()
        {
            Text = text,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.82f));
        label.AddThemeConstantOverride("shadow_offset_x", 1);
        label.AddThemeConstantOverride("shadow_offset_y", 1);
        return label;
    }

    /// <summary>
    /// Top-right circular heading-up Tactical Radar showing Compass (N=Volcano, E, S, W),
    /// Capture Zones A/B/C, Blue Allies (▲), and Red Enemies (◆).
    /// </summary>
    private sealed partial class TacticalRadarControl : Control
    {
        private readonly Vector2[] _allyMarker = new Vector2[3];
        private readonly Vector2[] _diamondMarker = new Vector2[4];
        private readonly Vector2[] _selfMarker = new Vector2[4];
        public float RangeMeters { get; set; } = 2500f;
        private float RadarWorldRange => RangeMeters;

        public Vector3 PlayerPos { get; set; }
        public Vector2? Waypoint { get; set; }
        public float PlayerHeadingRad { get; set; }
        public int PlayerActorId { get; set; }
        public int PlayerTeamId { get; set; } = 1;
        public IReadOnlyList<CaptureZoneState>? Zones { get; set; }
        public EndlessAirspaceSimulation? EndlessSim { get; set; }
        public IReadOnlyDictionary<int, ICombatActor>? Actors { get; set; }

        public override void _Draw()
        {
            Vector2 c = Size * 0.5f;
            float r = Mathf.Min(Size.X, Size.Y) * 0.475f;

            DrawCircle(c, r, new Color("#051827", 0.96f), true, -1.0f, true);
            DrawArc(c, r, 0, Mathf.Tau, 96, new Color(HudCyan, 0.19f), 6.0f, true);
            DrawArc(c, r, 0, Mathf.Tau, 96, new Color(HudCyan, 0.89f), 1.65f, true);
            DrawArc(c, r * 0.84f, 0, Mathf.Tau, 72, new Color(HudBlue, 0.46f), 1.0f, true);
            DrawArc(c, r * 0.60f, 0, Mathf.Tau, 64, new Color(HudBlue, 0.29f), 1.0f, true);
            DrawArc(c, r * 0.34f, 0, Mathf.Tau, 48, new Color(HudBlue, 0.29f), 1.0f, true);
            DrawArc(c, r + 2.2f, -0.32f, 0.32f, 16, HudGold, 1.8f, true);
            DrawArc(c, r + 2.2f, Mathf.Pi - 0.32f, Mathf.Pi + 0.32f, 16, HudGold, 1.8f, true);
            DrawArc(c, r, -2.55f, -1.77f, 18, new Color("#bdf7ff"), 2.4f, true);
            DrawArc(c, r, 0.51f, 1.22f, 18, new Color("#a0efff"), 2.1f, true);
            for (int axis = 0; axis < 4; axis++)
            {
                Vector2 direction = Vector2.FromAngle(axis * Mathf.Pi / 4.0f) * r * 0.83f;
                DrawLine(c - direction, c + direction, new Color(HudBlue, 0.20f), 1.0f, true);
            }

            // Forward view cone lines
            DrawLine(c, c + new Vector2(-r * 0.52f, -r * 0.84f), new Color(0.5f, 0.85f, 1.0f, 0.22f), 1.0f, true);
            DrawLine(c, c + new Vector2(r * 0.52f, -r * 0.84f), new Color(0.5f, 0.85f, 1.0f, 0.22f), 1.0f, true);

            Font font = GetThemeDefaultFont();

            // Rotating compass ticks (World -Z is North / Volcano)
            DrawCompassLetter(font, c, r, 0.0f, "N");
            DrawCompassLetter(font, c, r, Mathf.Pi * 0.5f, "E");
            DrawCompassLetter(font, c, r, Mathf.Pi, "S");
            DrawCompassLetter(font, c, r, -Mathf.Pi * 0.5f, "W");

            // Capture Zones A / B / C
            if (Zones != null)
            {
                foreach (CaptureZoneState z in Zones)
                {
                    Vector2 p = WorldToRadar(c, r, z.WorldPosition);
                    DescribeZoneAccessible(z, out string sym, out _, out Color col);
                    float zoneR = Mathf.Max(7.0f, (z.Radius / RadarWorldRange) * r);
                    DrawCircle(p, zoneR, new Color(col.R, col.G, col.B, 0.24f));
                    DrawArc(p, zoneR, 0, Mathf.Tau, 20, col, 1.6f, true);
                    DrawString(font, p + new Vector2(-9, 4), $"{sym}{z.Id}", HorizontalAlignment.Center, -1, 10, Colors.White);
                }
            }

            // Endless Airspace Sectors (XP / GT / TT) & Live Supply Drop Crate Blip
            if (EndlessSim != null && EndlessSim.IsSessionActive)
            {
                foreach (EndlessZoneDefinition ez in EndlessSim.Zones)
                {
                    Vector2 p = WorldToRadar(c, r, ez.WorldCenter);
                    float zoneR = Mathf.Max(9.0f, (ez.Radius / RadarWorldRange) * r);
                    DrawCircle(p, zoneR, new Color(ez.ThemeColor.R, ez.ThemeColor.G, ez.ThemeColor.B, 0.16f));
                    DrawArc(p, zoneR, 0, Mathf.Tau, 24, ez.ThemeColor, 1.4f, true);
                    DrawString(font, p + new Vector2(-8, 4), ez.ShortCode, HorizontalAlignment.Center, -1, 10, Colors.White);
                }

                SupplyDropState drop = EndlessSim.SupplyDrop;
                if (drop.EventId > 0 && drop.Status == SupplyDropStatus.Active)
                {
                    Vector2 sp = WorldToRadar(c, r, drop.Position);
                    Color gold = new(1.0f, 0.84f, 0.24f);
                    DrawCircle(sp, 6.0f, new Color(1.0f, 0.80f, 0.18f, 0.35f));
                    DrawArc(sp, 6.5f, 0, Mathf.Tau, 16, gold, 1.8f, true);
                    DrawRect(new Rect2(sp - new Vector2(3.0f, 3.0f), new Vector2(6.0f, 6.0f)), gold, true);
                }
            }

            // Allied (▲) and Enemy (◆) aircraft blips
            if (Actors != null)
            {
                foreach (ICombatActor a in Actors.Values)
                {
                    if (a.ActorId == PlayerActorId || !a.CombatState.IsAlive)
                    {
                        continue;
                    }
                    Vector3 position = a.CombatPosition;
                    float distanceSquared = PlayerPos.DistanceSquaredTo(position);
                    if (distanceSquared > RadarWorldRange * RadarWorldRange ||
                        (a.TeamId != PlayerTeamId && a.CombatState.IsStealthCloaked &&
                         distanceSquared > CombatSimulation.StealthDetectionRangeMeters * CombatSimulation.StealthDetectionRangeMeters))
                        continue;

                    Vector2 p = WorldToRadar(c, r, position);
                    if (a.TeamId == PlayerTeamId)
                    {
                        Color allyCol = a.TeamId == DominationSimulation.TeamBlue
                            ? new Color(0.25f, 0.85f, 1.0f)
                            : new Color(1.0f, 0.55f, 0.32f);
                        _allyMarker[0] = p + new Vector2(0, -4.5f);
                        _allyMarker[1] = p + new Vector2(4f, 3.5f);
                        _allyMarker[2] = p + new Vector2(-4f, 3.5f);
                        DrawColoredPolygon(_allyMarker, allyCol);
                    }
                    else
                    {
                        _diamondMarker[0] = p + new Vector2(0, -4.8f);
                        _diamondMarker[1] = p + new Vector2(4.8f, 0);
                        _diamondMarker[2] = p + new Vector2(0, 4.8f);
                        _diamondMarker[3] = p + new Vector2(-4.8f, 0);
                        DrawColoredPolygon(_diamondMarker, HudRed);
                    }
                }
            }

            DrawString(font, new Vector2(35, Size.Y - 2), $"R · {RadarWorldRange / 1000:0.#} km", fontSize: 12, modulate: HudCyan);

            if (Waypoint is Vector2 waypoint && new Vector2(PlayerPos.X, PlayerPos.Z).DistanceTo(waypoint) <= RadarWorldRange)
            {
                Vector2 point = WorldToRadar(c, r, new Vector3(waypoint.X, PlayerPos.Y, waypoint.Y));
                DrawCircle(point, 5, HudGold, false, 2, true);
            }
            // Player aircraft white chevron at radar center (pointing Up)
            _selfMarker[0] = c + new Vector2(0, -10);
            _selfMarker[1] = c + new Vector2(7.5f, 7);
            _selfMarker[2] = c + new Vector2(0, 3);
            _selfMarker[3] = c + new Vector2(-7.5f, 7);
            DrawColoredPolygon(_selfMarker, Colors.White);
        }

        private void DrawCompassLetter(Font font, Vector2 c, float r, float worldBearingRad, string text)
        {
            float relAngle = worldBearingRad - PlayerHeadingRad;
            Vector2 pos = c + new Vector2(Mathf.Sin(relAngle), -Mathf.Cos(relAngle)) * (r - 11.0f);
            DrawString(font, pos + new Vector2(-6, 5), text, HorizontalAlignment.Center, -1, 15, Colors.White);
        }

        private Vector2 WorldToRadar(Vector2 center, float radiusPx, Vector3 worldTarget)
        {
            float dx = worldTarget.X - PlayerPos.X;
            float dz = worldTarget.Z - PlayerPos.Z;
            // World bearing where (0, -1) is North (0 rad) and (+1, 0) is East (+pi/2)
            float worldAngle = Mathf.Atan2(dx, -dz);
            float relAngle = worldAngle - PlayerHeadingRad;
            float distNorm = Mathf.Clamp(Mathf.Sqrt(dx * dx + dz * dz) / RadarWorldRange, 0.0f, 1.0f);
            return center + new Vector2(Mathf.Sin(relAngle), -Mathf.Cos(relAngle)) * (distNorm * radiusPx * 0.75f);
        }
    }

    private sealed partial class CombatReticleOverlay : Control
    {
        public Vector2 AimOffset { get; set; }
        public bool DepartureOnly { get; set; }
        public bool IsBoosting { get; set; }
        public float HitmarkerAlpha { get; set; }
        public bool HitmarkerKill { get; set; }
        public bool HitmarkerShield { get; set; }
        public int LocalTeamId { get; set; } = 1;
        public List<ProjectedActorHud> Actors { get; } = new(12);
        public List<ProjectedZoneHud> Zones { get; } = new(4);

        public override void _Draw()
        {
            Vector2 center = Size * 0.5f + new Vector2(0, -28.0f);
            const float maxRadius = 105.0f;
            Color crossColor = !DepartureOnly && IsBoosting
                ? new Color(1.0f, 0.78f, 0.35f, 0.94f)
                : new Color(0.80f, 0.96f, 1.0f, 0.90f);
            Color shadow = new(0.0f, 0.0f, 0.0f, 0.72f);
            if (DepartureOnly)
            {
                DrawBoresight(center, crossColor, shadow);
                return;
            }

            Font font = GetThemeDefaultFont();

            int priorityEnemy = -1;
            int nearestOffScreen = -1;
            float bestAimDistance = float.PositiveInfinity;
            float nearestOffScreenDistance = float.PositiveInfinity;
            Vector2 aim = center + AimOffset * maxRadius;
            for (int i = 0; i < Actors.Count; i++)
            {
                ProjectedActorHud actor = Actors[i];
                if (actor.TeamId == LocalTeamId)
                {
                    continue;
                }

                if (actor.OnScreen)
                {
                    float aimDistance = actor.IsLockCandidate ? -1.0f : actor.ScreenPos.DistanceSquaredTo(aim);
                    if (aimDistance < bestAimDistance)
                    {
                        bestAimDistance = aimDistance;
                        priorityEnemy = i;
                    }
                }
                else if (actor.DistanceMeters < nearestOffScreenDistance)
                {
                    nearestOffScreenDistance = actor.DistanceMeters;
                    nearestOffScreen = i;
                }
            }

            foreach (ProjectedZoneHud zone in Zones)
            {
                bool crowded = priorityEnemy >= 0 && zone.ScreenPos.DistanceSquaredTo(Actors[priorityEnemy].ScreenPos) < 48.0f * 48.0f;
                DrawZoneWaypoint(font, zone, crowded);
            }

            for (int i = 0; i < Actors.Count; i++)
            {
                ProjectedActorHud actor = Actors[i];
                if (actor.TeamId == LocalTeamId)
                {
                    DrawAlliedWingmanMarker(actor);
                }
                else if (actor.OnScreen && i != priorityEnemy)
                {
                    DrawArc(actor.ScreenPos, 7.0f, 0.0f, Mathf.Tau, 14, new Color(0.10f, 0.04f, 0.04f, 0.85f), 3.0f, true);
                    DrawArc(actor.ScreenPos, 7.0f, 0.0f, Mathf.Tau, 14, new Color(1.0f, 0.38f, 0.30f, 0.90f), 1.3f, true);
                }
            }
            if (nearestOffScreen >= 0)
            {
                DrawOffScreenEnemyChevron(font, center, Actors[nearestOffScreen]);
            }
            if (priorityEnemy >= 0)
            {
                DrawOnScreenEnemy(font, Actors[priorityEnemy]);
            }

            DrawBoresight(center, crossColor, shadow);

            // 4. Hitmarker 'X'
            if (HitmarkerAlpha > 0.01f)
            {
                float r1 = 7.0f;
                float r2 = HitmarkerKill ? 21.0f : 15.0f;
                Color hmCol = HitmarkerKill
                    ? new Color(1.0f, 0.24f, 0.20f, HitmarkerAlpha)
                    : (HitmarkerShield
                        ? new Color(0.28f, 0.92f, 1.0f, HitmarkerAlpha)
                        : new Color(1.0f, 0.88f, 0.32f, HitmarkerAlpha));

                float w = HitmarkerKill ? 3.0f : 2.2f;
                DrawOutlinedLine(center + new Vector2(-r2, -r2), center + new Vector2(-r1, -r1), hmCol, shadow, w);
                DrawOutlinedLine(center + new Vector2(r2, -r2), center + new Vector2(r1, -r1), hmCol, shadow, w);
                DrawOutlinedLine(center + new Vector2(-r2, r2), center + new Vector2(-r1, r1), hmCol, shadow, w);
                DrawOutlinedLine(center + new Vector2(r2, r2), center + new Vector2(r1, r1), hmCol, shadow, w);
            }

            // 5. Virtual Mouse Aim Cursor
            if (AimOffset.LengthSquared() > 0.002f)
            {
                DrawArc(aim, 6.0f, 0.0f, Mathf.Tau, 20, shadow, 3.0f, true);
                DrawArc(aim, 6.0f, 0.0f, Mathf.Tau, 20, new Color(0.30f, 0.89f, 1.0f, 0.94f), 1.4f, true);
            }
        }

        private void DrawBoresight(Vector2 center, Color color, Color shadow)
        {
            DrawOutlinedLine(center + new Vector2(-17, 0), center + new Vector2(-10, 0), color, shadow, 1.65f);
            DrawOutlinedLine(center + new Vector2(10, 0), center + new Vector2(17, 0), color, shadow, 1.65f);
            DrawOutlinedLine(center + new Vector2(0, -17), center + new Vector2(0, -10), color, shadow, 1.65f);
            DrawOutlinedLine(center + new Vector2(0, 10), center + new Vector2(0, 17), color, shadow, 1.65f);
            Color guide = new(color, 0.32f);
            DrawLine(center + new Vector2(-65, 0), center + new Vector2(-35, 0), guide, 1.1f, true);
            DrawLine(center + new Vector2(35, 0), center + new Vector2(65, 0), guide, 1.1f, true);
        }

        private void DrawZoneWaypoint(Font font, in ProjectedZoneHud z, bool crowded)
        {
            Vector2 p = z.ScreenPos;
            float r = 16.0f;
            DrawCircle(p, r, new Color(0.03f, 0.08f, 0.16f, 0.82f));
            DrawArc(p, r, 0, Mathf.Tau, 24, z.BadgeColor, 2.2f, true);

            if (z.CaptureProgress01 > 0.02f)
            {
                DrawArc(p, r + 4.0f, -(Mathf.Pi * 0.5f), -(Mathf.Pi * 0.5f) + Mathf.Tau * z.CaptureProgress01, 24, Colors.White, 2.4f, true);
            }

            DrawString(font, p + new Vector2(-5, 5), z.Id, HorizontalAlignment.Center, -1, 14, Colors.White);
            if (!crowded)
            {
                string tag = $"{Mathf.RoundToInt(z.DistanceMeters)} m";
                DrawOutlinedLabel(font, p + new Vector2(0, r + 16), tag, 13, Colors.White);
            }
        }

        private void DrawAlliedWingmanMarker(in ProjectedActorHud a)
        {
            Vector2 p = a.ScreenPos;
            Color col = new(0.26f, 0.86f, 1.0f, 0.90f);
            Color shadow = new(0, 0, 0, 0.7f);
            DrawOutlinedLine(p + new Vector2(0, -11), p + new Vector2(10, 8), col, shadow, 1.8f);
            DrawOutlinedLine(p + new Vector2(0, -11), p + new Vector2(-10, 8), col, shadow, 1.8f);
        }

        private void DrawOnScreenEnemy(Font font, in ProjectedActorHud t)
        {
            Vector2 p = t.ScreenPos;
            float half = 21.0f;
            float corner = 7.0f;
            Color boxCol = t.LockProgress01 >= 0.999f
                ? new Color(1.0f, 0.20f, 0.20f, 0.96f)
                : new Color(1.0f, 0.38f, 0.28f, 0.88f);
            Color shadow = new(0, 0, 0, 0.75f);

            DrawOutlinedLine(p + new Vector2(-half, -half), p + new Vector2(-half + corner, -half), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(-half, -half), p + new Vector2(-half, -half + corner), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(half, -half), p + new Vector2(half - corner, -half), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(half, -half), p + new Vector2(half, -half + corner), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(-half, half), p + new Vector2(-half + corner, half), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(-half, half), p + new Vector2(-half, half - corner), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(half, half), p + new Vector2(half - corner, half), boxCol, shadow, 2.0f);
            DrawOutlinedLine(p + new Vector2(half, half), p + new Vector2(half, half - corner), boxCol, shadow, 2.0f);

            Vector2 barPos = p + new Vector2(-22, -31);
            DrawRect(new Rect2(barPos, new Vector2(44, 4)), new Color(0, 0, 0, 0.7f), true);
            DrawRect(new Rect2(barPos, new Vector2(44 * Mathf.Clamp(t.Health01, 0, 1), 4)), new Color(1.0f, 0.28f, 0.24f), true);
            if (t.Shield01 > 0.01f)
            {
                Vector2 shPos = barPos + new Vector2(0, -5);
                DrawRect(new Rect2(shPos, new Vector2(44, 3)), new Color(0, 0, 0, 0.7f), true);
                DrawRect(new Rect2(shPos, new Vector2(44 * Mathf.Clamp(t.Shield01, 0, 1), 3)), new Color(0.24f, 0.85f, 1.0f), true);
            }

            string label = $"◆ {t.Name} · {Mathf.RoundToInt(t.DistanceMeters)}m";
            DrawOutlinedLabel(font, p + new Vector2(0, half + 17), label, 14, new Color(1.0f, 0.84f, 0.80f));

            if (t.DistanceMeters < 980.0f && t.LeadScreenPos.DistanceTo(p) > 4.0f)
            {
                DrawLine(p, t.LeadScreenPos, new Color(1.0f, 0.85f, 0.35f, 0.42f), 1.2f, true);
                DrawArc(t.LeadScreenPos, 7.5f, 0.0f, Mathf.Tau, 20, shadow, 3.0f, true);
                DrawArc(t.LeadScreenPos, 7.5f, 0.0f, Mathf.Tau, 20, new Color(1.0f, 0.88f, 0.30f, 0.94f), 1.8f, true);
            }

            if (t.IsLockCandidate && t.LockProgress01 > 0.02f)
            {
                float radius = Mathf.Lerp(54.0f, 19.0f, t.LockProgress01);
                Color lockCol = t.LockProgress01 >= 0.999f
                    ? new Color(1.0f, 0.18f, 0.18f, 0.98f)
                    : new Color(1.0f, 0.82f, 0.22f, 0.92f);

                Vector2 top = p + new Vector2(0, -radius);
                Vector2 right = p + new Vector2(radius, 0);
                Vector2 bottom = p + new Vector2(0, radius);
                Vector2 left = p + new Vector2(-radius, 0);

                float w = t.LockProgress01 >= 0.999f ? 2.8f : 2.0f;
                DrawOutlinedLine(top, right, lockCol, shadow, w);
                DrawOutlinedLine(right, bottom, lockCol, shadow, w);
                DrawOutlinedLine(bottom, left, lockCol, shadow, w);
                DrawOutlinedLine(left, top, lockCol, shadow, w);
            }
        }

        private void DrawOffScreenEnemyChevron(Font font, Vector2 center, in ProjectedActorHud t)
        {
            Vector2 p = t.ScreenPos;
            Vector2 dir = (p - center).Normalized();
            Vector2 perp = new(-dir.Y, dir.X);
            Color arrowCol = new(1.0f, 0.40f, 0.26f, 0.95f);
            Color shadow = new(0, 0, 0, 0.8f);

            Vector2 tip = p + dir * 10.0f;
            Vector2 wingL = p - dir * 8.0f + perp * 9.0f;
            Vector2 wingR = p - dir * 8.0f - perp * 9.0f;

            DrawOutlinedLine(tip, wingL, arrowCol, shadow, 2.5f);
            DrawOutlinedLine(tip, wingR, arrowCol, shadow, 2.5f);
            DrawOutlinedLabel(font, p - dir * 25.0f + new Vector2(0, 4), $"{Mathf.RoundToInt(t.DistanceMeters)} m", 13, Colors.White);
        }

        private void DrawOutlinedLabel(Font font, Vector2 center, string text, int fontSize, Color color)
        {
            float width = font.GetStringSize(text, fontSize: fontSize).X;
            float left = Mathf.Clamp(center.X - width * 0.5f, 8.0f, Mathf.Max(8.0f, Size.X - width - 8.0f));
            Vector2 position = new(left, center.Y);
            DrawStringOutline(font, position, text, HorizontalAlignment.Left, -1, fontSize, 5, new Color(0.02f, 0.05f, 0.10f, 0.94f));
            DrawString(font, position, text, HorizontalAlignment.Left, -1, fontSize, color);
        }

        private void DrawOutlinedLine(Vector2 a, Vector2 b, Color fg, Color outline, float width)
        {
            DrawLine(a, b, outline, width + 2.0f, true);
            DrawLine(a, b, fg, width, true);
        }
    }
}
