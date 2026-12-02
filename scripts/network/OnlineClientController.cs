using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.World;
using SkyBattle3D.Modes;
using SkyBattle3D.Camera;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Network;

public enum OnlineConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    InMatch = 2
}

/// <summary>
/// Client-side ENet network manager for Domination Online:
/// - Connects to Dedicated Server, sends C2S_Hello with ProtocolVersion + SessionToken
/// - Sends sequenced C2S_Input packets at 60 Hz
/// - Performs Client-Side Prediction + Smooth Server Reconciliation on the local Falcon X
/// - Spawns & interpolates RemoteAircraftProxy entities (ensuring strictly 1 entity per slot)
/// - Feeds server combat & Domination events to local HUD, Camera, Audio, and VFX.
/// </summary>
public partial class OnlineClientController : Node
{
    private readonly record struct PredictedInputEntry(
        uint Seq,
        float Dt,
        FlightInputSample Sample,
        bool Hovering);

    private readonly record struct DelayedPacket(
        double SendAtSec,
        int Channel,
        byte[] Data,
        int Flags);

    public event Action<string>? ConnectionError;
    public event Action? JoinedOnlineMatch;
    public event Action? LeftOnlineMatch;
    public event Action<EndlessNetEventKind, uint, int, string, Vector3>? EndlessEventReceived;
    public event Action<string>? RoomFeedReceived;

    [Export] public bool EnableClientPrediction { get; set; } = true;
    [Export(PropertyHint.Range, "0,300,10")] public int SimulatedLatencyRttMs { get; set; } = 0;

    public OnlineConnectionState State { get; private set; } = OnlineConnectionState.Disconnected;
    public bool IsReconnecting => _reconnectAttempts > 0;
    public ServerSessionMode ActiveSessionMode { get; private set; } = ServerSessionMode.Domination;
    public string ServerHost { get; private set; } = NetProtocol.DefaultHost;
    public int ServerPort { get; private set; } = NetProtocol.DefaultPort;
    public string PlayerCallsign { get; private set; } = "FalconPilot";
    public string SessionToken { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public int AssignedSlot { get; private set; } = -1;
    public int AssignedActorId { get; private set; } = -1;
    public int AssignedTeamId { get; private set; } = 1;
    public int ActiveConfigVersion { get; private set; } = 1;
    public AircraftConfigSnapshot ActiveConfigSnapshot { get; private set; } = AircraftCatalog.DefaultSnapshot;
    public bool ServerSupportsLaser { get; private set; }
    public bool UsesOnlineLaser => State == OnlineConnectionState.InMatch && ServerSupportsLaser
        && !UseLegacyHelloWithoutM11 && _localPlayer?.TrainingLaser != null;
    public bool UseLegacyHelloWithoutM11 { get; set; }
    public uint LatestServerTick { get; private set; }
    public int CurrentPingMs { get; private set; }
    public string LastErrorMessage { get; private set; } = string.Empty;
    internal SurvivalWorldSnapshot? LatestSurvivalWorld { get; private set; }
    internal int SurvivalOnlinePilots => LatestSurvivalWorld?.PilotCount ?? 0;
    internal int SurvivalPlayerCapacity => System.Math.Max(0,
        LatestRoster.Length - SurvivalProtocol.ConvoyCount * SurvivalTuning.MaxEscortsPerConvoy);
    internal SurvivalScoutSnapshot? LatestSurvivalScouts { get; private set; }
    internal SurvivalBotSnapshot? LatestSurvivalBots { get; private set; }
    internal SurvivalHotspot? LatestSurvivalHotspot { get; private set; }
    public RoomState EliminationState { get; private set; } = new(RoomPhase.Closed, 0, 0, -1, Array.Empty<RoomStanding>());
    public string SpectatedCallsign => SpectatedAircraft?.DisplayName ?? string.Empty;
    public bool RoomCanFly => EliminationState.Phase == RoomPhase.Playing &&
        Array.Exists(EliminationState.Standings, pilot => pilot.ActorId == AssignedActorId && pilot.Alive);
    internal bool IsSpectatingElimination => State == OnlineConnectionState.InMatch &&
        ActiveSessionMode == ServerSessionMode.Elimination && EliminationState.Phase == RoomPhase.Playing && !RoomCanFly;
    internal RemoteAircraftProxy? SpectatedAircraft => IsSpectatingElimination && IsInstanceValid(_spectatedAircraft)
        ? _spectatedAircraft : null;

    // External test-agent input override hooks
    public bool TestAgentOverrideActive { get; set; }
    public FlightInputSample TestAgentFlightInput { get; set; }
    public InputButtons TestAgentButtons { get; set; }

    public IReadOnlyDictionary<int, RemoteAircraftProxy> RemoteSlots => _slotProxies;
    public SlotRosterEntry[] LatestRoster { get; private set; } = Array.Empty<SlotRosterEntry>();

    private ENetConnection? _enet;
    private ENetPacketPeer? _serverPeer;

    private PlayerAircraft? _localPlayer;
    private CombatSimulation? _combatSim;
    private DominationSimulation? _domSim;
    private EndlessAirspaceSimulation? _endlessSim;
    private CombatVfxManager? _vfx;
    private ChaseCamera? _camera;
    private PackedScene? _visualScene;

    private readonly Dictionary<int, RemoteAircraftProxy> _slotProxies = new();
    private readonly Dictionary<int, uint> _survivalLastSeen = new();
    private readonly List<int> _expiredSurvivalSlots = new();
    private readonly Dictionary<int, AircraftClassId> _aircraftAppearances = new();
    private readonly HashSet<int> _configSyncedSlots = new();
    private readonly List<PredictedInputEntry> _unackedInputs = new(160);
    private readonly Queue<DelayedPacket> _outboundDelayQueue = new();

    private float _connectTimeoutTimer;
    private const int MaxMobileReconnectAttempts = 3;
    private int _reconnectAttempts;
    private float _reconnectDelay;
    private uint _inputSeq;
    private uint _clientTick;
    private bool _pendingMissilePress;
    private bool _pendingShieldPress;
    private InputButtons _pendingFlagshipAbilities;
    private bool _pendingResetPress;
    private bool _wasAliveLastSnap = true;
    private bool _serverDepartureActive;
    public bool CarrierBoarding { get; private set; }
    private bool _forceSnapNextSnapshot;
    private string _roomCode = string.Empty;
    private string _resumeMatchId = string.Empty;
    private string _serverMatchId = string.Empty;
    private RemoteAircraftProxy? _spectatedAircraft;

    public override void _Ready()
    {
        _localPlayer = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _domSim = GetNodeOrNull<DominationSimulation>("../DominationSimulation");
        _endlessSim = GetNodeOrNull<EndlessAirspaceSimulation>("../EndlessAirspaceSimulation");
        _vfx = GetNodeOrNull<CombatVfxManager>("../CombatVfxManager");
        _camera = GetNodeOrNull<ChaseCamera>("../ChaseCameraRig");
        _visualScene = GD.Load<PackedScene>("res://scenes/aircraft/FalconXVisual.tscn");

        // Auto-switch to DedicatedServerScene if launched with "--server"
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        if (args.Any(a => a == "--server"))
        {
            GD.Print("[BOOT] '--server' flag detected -> switching to DedicatedServerScene.tscn...");
            LaunchContext.RouteDedicatedServer(GetTree(), args);
        }
    }

    public override void _ExitTree()
    {
        DisconnectFromServer(notifyServer: false, reason: string.Empty);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (IsSpectatingElimination && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Tab })
        {
            CycleSpectator();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (State != OnlineConnectionState.InMatch || TestAgentOverrideActive || _localPlayer == null ||
            _localPlayer.GameplayOverlayBlockingInput || _serverDepartureActive)
        {
            return;
        }

        if (_localPlayer.CombatState.Titanclaw != null &&
            @event is InputEventKey { Pressed: true, Echo: false } flagshipKey)
        {
            Key key = flagshipKey.PhysicalKeycode == Key.None ? flagshipKey.Keycode : flagshipKey.PhysicalKeycode;
            if (key == Key.F || key == Key.R)
            {
                _pendingFlagshipAbilities |= key == Key.F ? InputButtons.DragonCrown : InputButtons.OmegaSingularity;
                return;
            }
        }

        if (ActiveSessionMode == ServerSessionMode.CarrierBattle && @event.IsActionPressed("reset_flight"))
        {
            RequestCarrierControl();
            return;
        }
        if (@event.IsActionPressed("fire_missile") &&
            (Input.MouseMode == Input.MouseModeEnum.Captured || DisplayServer.GetName() == "headless"))
        {
            _pendingMissilePress = true;
        }
        else if (@event.IsActionPressed("shield_ability"))
        {
            _pendingShieldPress = true;
        }
        else if (@event.IsActionPressed("reset_flight"))
        {
            _pendingResetPress = true;
        }
    }

    private int _connectionAttempt;
    private string _joinTicket = "";
    private bool _managedRoom;
    private ServerSessionMode _requestedMode;

    public bool ConnectToRoom(string host, int port, string callsign, string? customVersionOverride = null,
        string roomCode = "", string resumeMatchId = "", ServerSessionMode? desiredMode = null)
    {
        DisconnectFromServer(notifyServer: false, reason: string.Empty);

        ServerHost = string.IsNullOrWhiteSpace(host) ? NetProtocol.DefaultHost : host.Trim();
        ServerPort = Mathf.Clamp(port, 1024, 65535);
        PlayerCallsign = string.IsNullOrWhiteSpace(callsign) ? "FalconPilot" : callsign.Trim();
        _customProtocolVersion = customVersionOverride ?? NetProtocol.CurrentVersion;
        _requestedMode = desiredMode ?? (_customProtocolVersion switch
        {
            NetProtocol.EliminationVersion => ServerSessionMode.Elimination,
            NetProtocol.CarrierVersion => ServerSessionMode.CarrierBattle,
            SurvivalProtocol.Version => ServerSessionMode.OpenSurvival,
            _ => port == NetProtocol.DefaultEndlessPort ? ServerSessionMode.EndlessAirspace : ServerSessionMode.Domination
        });
        _managedRoom = false;
        _roomCode = roomCode;
        _resumeMatchId = resumeMatchId;
        LastErrorMessage = string.Empty;
        if (BackendEconomyClient.RequiresGoogleSignIn)
        {
            State = OnlineConnectionState.Connecting;
            _ = ConnectWithTicketAsync(_connectionAttempt);
            return true;
        }
        return OpenRoomConnection();
    }

    private async System.Threading.Tasks.Task ConnectWithTicketAsync(int attempt)
    {
        using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
        string? mode = UseLegacyHelloWithoutM11 || _requestedMode == ServerSessionMode.Elimination ||
            (_customProtocolVersion != NetProtocol.CurrentVersion && _customProtocolVersion != NetProtocol.CarrierVersion &&
                _customProtocolVersion != SurvivalProtocol.Version) ? null : _requestedMode.ToString();
        (string? ticket, BackendEconomyClient.AssignedRoom? endpoint, string message) result;
        try
        {
            result = await BackendEconomyClient.GetRoomJoinTicketAsync(mode,
                mode == nameof(ServerSessionMode.CarrierBattle) && LaunchContext.CarrierCaptainRequested,
                _resumeMatchId, deadline.Token);
        }
        catch (OperationCanceledException) { result = (null, null, "Hết thời gian chờ xác nhận tài khoản."); }
        if (!IsInstanceValid(this) || !IsInsideTree() || _connectionAttempt != attempt) return;
        if (result.ticket == null)
        {
            if (result.message == "Phiên vào lại đã hết hạn hoặc trận đã kết thúc.")
            {
                ClearMobileMatch();
                FailConnection(result.message);
            }
            else HandleTransportLoss(result.message);
            return;
        }
        if (result.endpoint is { } room)
        {
            _managedRoom = true;
            ServerHost = room.Host;
            ServerPort = room.Port;
        }
        _joinTicket = result.ticket;
        OpenRoomConnection();
    }

    private bool OpenRoomConnection()
    {
        _enet = new ENetConnection();
        Error err = _enet.CreateHost(maxPeers: 2, maxChannels: 2);
        if (err != Error.Ok)
        {
            GD.PushWarning($"[CLIENT] Network setup failed: {err}");
            HandleTransportLoss("Không thể bắt đầu kết nối. Hãy thử lại.");
            return false;
        }

        _serverPeer = _enet.ConnectToHost(ServerHost, ServerPort, channels: 2);
        if (_serverPeer == null)
        {
            HandleTransportLoss($"Không thể kết nối với {SkyBattleNetwork.DisplayName}.");
            return false;
        }

        if (SkyBattle3D.Mobile.MobilePlatform.IsPlaytest)
            _serverPeer.SetTimeout(16, 6000, 12000);
        else
            _serverPeer.SetTimeout(16, 3500, 7500);
        State = OnlineConnectionState.Connecting;
        _connectTimeoutTimer = 4.5f;
        GD.Print($"[CLIENT] Connecting to ENet server {ServerHost}:{ServerPort} as '{PlayerCallsign}'...");
        return true;
    }

    private string _customProtocolVersion = NetProtocol.CurrentVersion;

    public void DisconnectFromServer(bool notifyServer, string reason) =>
        ResetConnection(notifyServer, reason, reconnecting: false);

    private void ResetConnection(bool notifyServer, string reason, bool reconnecting)
    {
        if (!reconnecting)
        {
            _reconnectAttempts = 0;
            _reconnectDelay = 0;
        }
        _connectionAttempt++;
        _joinTicket = "";
        _serverMatchId = "";
        if (notifyServer) ClearMobileMatch();
        if (notifyServer && _serverPeer != null && State == OnlineConnectionState.InMatch)
        {
            _serverPeer.Send(0, NetProtocol.WriteSimple(NetMsgType.C2S_LeaveRoom), (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            _serverPeer.PeerDisconnectNow(NetProtocol.IntentionalLeave);
        }

        _enet?.Destroy();
        _enet?.Dispose();
        _enet = null;
        _serverPeer = null;
        _outboundDelayQueue.Clear();
        _localPlayer?.TouchInput.Reset();
        _pendingMissilePress=_pendingShieldPress=_pendingResetPress=false;
        _pendingFlagshipAbilities=InputButtons.None;
        _unackedInputs.Clear();
        _serverDepartureActive = false;
        if (_localPlayer != null)
        {
            _localPlayer.State.Departure = null;
            _localPlayer.CancelHover();
        }
        _camera?.SetSpectatorTarget(null);
        _spectatedAircraft = null;
        EliminationState = new RoomState(RoomPhase.Closed, 0, 0, -1, Array.Empty<RoomStanding>());

        ClearRemoteProxies();

        bool wasActive = State != OnlineConnectionState.Disconnected;
        State = reconnecting ? OnlineConnectionState.Connecting : OnlineConnectionState.Disconnected;
        ServerSupportsLaser = false;
        if (!reconnecting) ActiveSessionMode = ServerSessionMode.Domination;
        CarrierBoarding = false;
        AssignedSlot = -1;
        AssignedActorId = -1;
        LatestServerTick = 0;
        LatestSurvivalWorld = null;
        LatestSurvivalScouts = null;
        LatestSurvivalBots = null;
        LatestSurvivalHotspot = null;

        if (_combatSim != null)
        {
            _combatSim.AuthoritativeSimulation = true;
            _combatSim.ResetArena(clearActorStats: true);
        }
        if (_domSim != null)
        {
            _domSim.AuthoritativeSimulation = true;
            _domSim.CarrierBattleEnabled = false;
            _domSim.StopMatch();
        }
        if (_endlessSim != null)
        {
            _endlessSim.AuthoritativeSimulation = true;
            _endlessSim.StopSession();
        }
        _localPlayer?.RestoreOfflineIdentity();

        if (!string.IsNullOrEmpty(reason))
        {
            LastErrorMessage = reason;
            ConnectionError?.Invoke(reason);
        }
        else if (wasActive && !reconnecting)
        {
            LeftOnlineMatch?.Invoke();
        }
    }

    public void RequestMatchReplay()
    {
        if (State == OnlineConnectionState.InMatch && _serverPeer != null)
        {
            SendPacketToServer(0, NetProtocol.WriteSimple(NetMsgType.C2S_RequestReplay), (int)ENetPacketPeer.FlagReliable);
        }
    }

    public void CycleSpectator()
    {
        if (IsSpectatingElimination)
            UpdateSpectatorTarget(cycle: true);
    }

    public void RequestCarrierControl()
    {
        if (State == OnlineConnectionState.InMatch && ActiveSessionMode == ServerSessionMode.CarrierBattle &&
            _localPlayer?.GameplayOverlayBlockingInput == false)
            SendPacketToServer(0, [(byte)NetMsgType.C2S_RequestCarrierControl], (int)ENetPacketPeer.FlagReliable);
    }

    public void RequestFlagshipAbility(InputButtons ability)
    {
        if (State == OnlineConnectionState.InMatch && _localPlayer is { CombatState.Titanclaw: not null,
                GameplayOverlayBlockingInput: false } && !_serverDepartureActive)
            _pendingFlagshipAbilities |= ability & (InputButtons.DragonCrown | InputButtons.OmegaSingularity);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (IsReconnecting && _reconnectDelay > 0)
        {
            _reconnectDelay = Mathf.Max(0, _reconnectDelay - (float)delta);
            if (_reconnectDelay == 0)
            {
                if (BackendEconomyClient.RequiresGoogleSignIn) _ = ConnectWithTicketAsync(_connectionAttempt);
                else OpenRoomConnection();
            }
            return;
        }
        if (State == OnlineConnectionState.Disconnected || _enet == null)
        {
            return;
        }

        float dt = (float)delta;
        _clientTick++;

        FlushDelayedOutboundQueue();
        PollClientNetworkEvents();

        if (State == OnlineConnectionState.Connecting)
        {
            _connectTimeoutTimer -= dt;
            if (_connectTimeoutTimer <= 0.0f)
            {
                HandleTransportLoss("Hết thời gian chờ. Hãy thử kết nối lại.");
            }
            return;
        }

        if (State == OnlineConnectionState.InMatch && _localPlayer != null && _serverPeer != null)
        {
            CurrentPingMs = (int)_serverPeer.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTime) + SimulatedLatencyRttMs;
            if (ActiveSessionMode == ServerSessionMode.Elimination && !RoomCanFly)
            {
                _localPlayer.TouchInput.Reset();
                _pendingMissilePress = _pendingShieldPress = _pendingResetPress = false;
                _pendingFlagshipAbilities = InputButtons.None;
                UpdateSpectatorTarget(cycle: false);
                return;
            }
            StepLocalInputAndPrediction(dt);
        }
    }

    private void StepLocalInputAndPrediction(float dt)
    {
        if (_localPlayer == null || _serverPeer == null)
        {
            return;
        }

        InputButtons touchActions=_localPlayer.TouchInput.ConsumeNetworkActions(
            !_serverDepartureActive && !TestAgentOverrideActive && _localPlayer.CombatState.IsAlive &&
            !_localPlayer.GameplayOverlayBlockingInput && _localPlayer.CombatControlsEnabled);
        FlightInputSample sample;
        InputButtons buttons = InputButtons.None;

        if (_serverDepartureActive)
        {
            sample = default;
        }
        else if (TestAgentOverrideActive)
        {
            sample = TestAgentFlightInput;
            buttons = TestAgentButtons;
        }
        else
        {
            sample = _localPlayer.SampleCurrentFlightInput(dt);
            if (sample.BoostHeld) buttons |= InputButtons.Boost;
            if (_localPlayer.IsFireGunHeld) buttons |= InputButtons.FireGun;
            if (_pendingMissilePress) buttons |= InputButtons.FireMissile;
            if (_pendingShieldPress) buttons |= InputButtons.ShieldAbility;
            if (_pendingResetPress) buttons |= InputButtons.ManualReset;
            if (_localPlayer.IsHovering) buttons |= InputButtons.Hover;
            buttons |= _pendingFlagshipAbilities | touchActions;
        }

        _pendingMissilePress = false;
        _pendingShieldPress = false;
        _pendingResetPress = false;
        _pendingFlagshipAbilities = InputButtons.None;

        uint seq = ++_inputSeq;
        ClientInputPacket pkt = new(
            seq,
            _clientTick,
            sample.ThrottleAxis,
            sample.PitchInput,
            sample.YawInput,
            sample.ManualRollInput,
            buttons);

        SendPacketToServer(1, NetProtocol.WriteInput(pkt), (int)ENetPacketPeer.FlagUnsequenced);

        if (CarrierBoarding) { _localPlayer.UpdateThrusterVisualsOnly(dt); return; }

        if (_serverDepartureActive)
        {
            if (_localPlayer.Config is { } config)
            {
                if (EnableClientPrediction && _localPlayer.State.Departure is { } departure &&
                    departure.ElapsedSeconds < RunwayDeparture.Duration)
                {
                    departure.Step(_localPlayer, _localPlayer.State, config, dt, holdAtEnd: true);
                }
                _localPlayer.UpdateThrusterVisualsOnly(dt);
            }
            return;
        }

        if (EnableClientPrediction && _localPlayer.CombatState.IsAlive && _localPlayer.Config != null)
        {
            _localPlayer.State.IsHyperDashActive = _localPlayer.CombatState.IsHyperDashing;
            if (_localPlayer.Hover != HoverPhase.Off)
            {
                _localPlayer.StepOnlineHoverPrediction(sample, _localPlayer.Config, dt);
            }
            else
            {
                _localPlayer.GlobalBasis = FlightSimulation.Step(
                    _localPlayer.GlobalBasis,
                    _localPlayer.GlobalPosition.Y,
                    sample,
                    _localPlayer.Config,
                    _localPlayer.State,
                    dt);
            }

            _localPlayer.Velocity = _localPlayer.State.Velocity;
            _localPlayer.MoveAndSlide();
            _localPlayer.State.AltitudeMeters = _localPlayer.GlobalPosition.Y - _localPlayer.Config.SeaLevelY;
            _localPlayer.UpdateThrusterVisualsOnly(dt);

            _unackedInputs.Add(new PredictedInputEntry(seq, dt, sample, _localPlayer.IsHovering));
            while (_unackedInputs.Count > 150)
            {
                _unackedInputs.RemoveAt(0);
            }
        }
    }

    private void SendPacketToServer(int channel, byte[] bytes, int flags)
    {
        if (_serverPeer == null || _enet == null)
        {
            return;
        }

        if (SimulatedLatencyRttMs > 0)
        {
            double now = Time.GetTicksUsec() / 1_000_000.0;
            _outboundDelayQueue.Enqueue(new DelayedPacket(now + SimulatedLatencyRttMs * 0.0005, channel, bytes, flags));
            return;
        }

        _serverPeer.Send(channel, bytes, flags);
        _enet.Flush();
    }

    private void FlushDelayedOutboundQueue()
    {
        if (_serverPeer == null || _enet == null || _outboundDelayQueue.Count == 0)
        {
            return;
        }

        double now = Time.GetTicksUsec() / 1_000_000.0;
        bool sent = false;
        while (_outboundDelayQueue.Count > 0 && _outboundDelayQueue.Peek().SendAtSec <= now)
        {
            DelayedPacket dp = _outboundDelayQueue.Dequeue();
            _serverPeer.Send(dp.Channel, dp.Data, dp.Flags);
            sent = true;
        }
        if (sent) _enet.Flush();
    }

    private void PollClientNetworkEvents()
    {
        if (_enet == null)
        {
            return;
        }

        while (_enet != null)
        {
            Godot.Collections.Array ev = _enet.Service(0);
            if (ev.Count == 0) break;

            ENetConnection.EventType evType = (ENetConnection.EventType)(int)ev[0];
            if (evType == ENetConnection.EventType.None) break;

            ENetPacketPeer? peer = ev[1].Obj as ENetPacketPeer;
            switch (evType)
            {
                case ENetConnection.EventType.Connect:
                    GD.Print("[CLIENT] ENet transport connected -> sending C2S_Hello...");
                    BackendEconomyClient.EnsureAccountLoaded();
                    byte[] helloBytes = UseLegacyHelloWithoutM11
                        ? NetProtocol.WriteHello(_customProtocolVersion, SessionToken, PlayerCallsign, _roomCode)
                        : NetProtocol.WriteHello(
                            _customProtocolVersion,
                            SessionToken,
                            PlayerCallsign,
                            _roomCode,
                            BackendEconomyClient.RequiresGoogleSignIn ? _joinTicket : BackendEconomyClient.PlayerToken,
                            _customProtocolVersion == NetProtocol.CarrierVersion && LaunchContext.CarrierCaptainRequested
                                ? CarrierDefinition.Code : AircraftCatalog.Get(UserSettings.SelectedAircraft).CodeId,
                            supportsTitanclaw: true,
                            supportsLaser: true,
                            map: _customProtocolVersion == SurvivalProtocol.Version ? BattleMapId.AzureCoast : BattleMapId.Archipelago,
                            resumeMatchId: _managedRoom || _customProtocolVersion == SurvivalProtocol.Version ||
                                SkyBattle3D.Mobile.MobilePlatform.OnlineEnabled ? _resumeMatchId : null);
                    peer?.Send(0, helloBytes, (int)ENetPacketPeer.FlagReliable);
                    _enet?.Flush();
                    break;

                case ENetConnection.EventType.Disconnect:
                    string err = string.IsNullOrEmpty(LastErrorMessage)
                        ? "Mất kết nối tới máy chủ phòng đấu"
                        : LastErrorMessage;
                    HandleTransportLoss(err);
                    return;

                case ENetConnection.EventType.Receive:
                    if (peer != null)
                    {
                        while (_enet != null && peer.GetAvailablePacketCount() > 0)
                        {
                            byte[] raw = peer.GetPacket();
                            if (raw.Length > 0)
                            {
                                HandleServerPacket(raw);
                            }
                        }
                    }
                    break;
            }
        }
    }

    private void HandleServerPacket(byte[] raw)
    {
        using MemoryStream ms = new(raw);
        using BinaryReader br = new(ms);
        NetMsgType msgType = (NetMsgType)br.ReadByte();

        switch (msgType)
        {
            case NetMsgType.S2C_JoinRejected:
                string rejectReason = NetProtocol.ReadJoinRejected(br);
                GD.Print($"[CLIENT REJECTED] {rejectReason}");
                if (rejectReason == "Phiên vào lại đã hết hạn hoặc trận đã kết thúc.") ClearMobileMatch();
                if (IsReconnecting && (rejectReason == "Phi công này đang kết nối. Hãy thử lại khi phiên cũ đã ngắt." ||
                    rejectReason == SurvivalProtocol.JoinBusyMessage))
                    HandleTransportLoss(rejectReason);
                else
                    FailConnection(rejectReason);
                break;

            case NetMsgType.S2C_SessionMode:
                ActiveSessionMode = NetProtocol.ReadSessionMode(br);
                break;

            case NetMsgType.S2C_ResumeMatch:
                _serverMatchId = br.ReadString();
                break;

            case NetMsgType.S2C_Welcome:
                var welcome = NetProtocol.ReadWelcome(br, survival: ActiveSessionMode == ServerSessionMode.OpenSurvival);
                if (_resumeMatchId.Length != 0 && _resumeMatchId != _serverMatchId)
                {
                    ClearMobileMatch();
                    FailConnection("Máy chủ không xác nhận được trận cũ.");
                    break;
                }
                EnterMatchFromWelcome(welcome.SlotIndex, welcome.ActorId, welcome.TeamId, welcome.Roster, welcome.Snapshot);
                if (ActiveSessionMode == ServerSessionMode.OpenSurvival) _resumeMatchId = _serverMatchId;
                else SaveMobileMatch(_serverMatchId);
                break;

            case NetMsgType.S2C_AircraftAppearance:
                int appearanceSlot = br.ReadInt32();
                bool apex = br.ReadBoolean();
                if (!_configSyncedSlots.Contains(appearanceSlot) || apex)
                {
                    ApplyAircraftAppearance(appearanceSlot, apex ? AircraftClassId.VelyxApex : AircraftClassId.FalconX);
                }
                break;

            case NetMsgType.S2C_ExclusiveAppearance:
                int exclusiveSlot = br.ReadInt32();
                byte exclusiveClass = br.ReadByte();
                if (exclusiveClass == (byte)AircraftClassId.KittyNeon)
                    ApplyAircraftAppearance(exclusiveSlot, AircraftClassId.KittyNeon);
                break;

            case NetMsgType.S2C_MatchConfigSync:
                var cfgSync = NetProtocol.ReadMatchConfigSync(br);
                ServerSupportsLaser = cfgSync.SupportsLaser;
                ApplyMatchConfigSync(cfgSync.Snapshot, cfgSync.SlotClasses);
                break;

            case NetMsgType.S2C_RosterUpdate:
                SlotRosterEntry[] roster = NetProtocol.ReadRoster(br, survival: ActiveSessionMode == ServerSessionMode.OpenSurvival);
                ApplyRosterUpdate(roster);
                break;

            case NetMsgType.S2C_WorldSnapshot:
                WorldSnapshotPacket snap = NetProtocol.ReadSnapshot(br, survival: ActiveSessionMode == ServerSessionMode.OpenSurvival);
                ApplyWorldSnapshot(snap);
                break;

            case NetMsgType.S2C_CombatEvent:
                HandleCombatEvent(br);
                break;

            case NetMsgType.S2C_SurvivalWorld when ActiveSessionMode == ServerSessionMode.OpenSurvival && State == OnlineConnectionState.InMatch:
                SurvivalWorldSnapshot world = SurvivalProtocol.Read(br);
                if (LatestSurvivalWorld == null || unchecked((int)(world.Tick - LatestSurvivalWorld.Tick)) >= 0)
                    LatestSurvivalWorld = world;
                break;

            case NetMsgType.S2C_SurvivalScouts when ActiveSessionMode == ServerSessionMode.OpenSurvival && State == OnlineConnectionState.InMatch:
                SurvivalScoutSnapshot scouts = SurvivalScoutProtocol.Read(br);
                if (LatestSurvivalScouts == null || unchecked((int)(scouts.Tick - LatestSurvivalScouts.Tick)) > 0)
                    LatestSurvivalScouts = scouts;
                break;

            case NetMsgType.S2C_SurvivalHotspot when ActiveSessionMode == ServerSessionMode.OpenSurvival && State == OnlineConnectionState.InMatch:
                LatestSurvivalHotspot = SurvivalProtocol.ReadHotspot(br);
                break;
            case NetMsgType.S2C_SurvivalBots when ActiveSessionMode == ServerSessionMode.OpenSurvival && State == OnlineConnectionState.InMatch:
                var bots = SurvivalBotProtocol.Read(br);
                if (LatestSurvivalBots == null || unchecked((int)(bots.Tick - LatestSurvivalBots.Tick)) > 0)
                    LatestSurvivalBots = bots;
                break;

            case NetMsgType.S2C_EndlessState:
                EndlessNetSnapshot eSnap = NetProtocol.ReadEndlessState(br);
                _endlessSim?.ApplyNetworkSnapshot(eSnap);
                break;

            case NetMsgType.S2C_EndlessEvent:
                var eEv = NetProtocol.ReadEndlessEvent(br);
                EndlessEventReceived?.Invoke(eEv.Kind, eEv.EventId, eEv.ActorId, eEv.Callsign, eEv.Position);
                break;

            case NetMsgType.S2C_RoomState when ActiveSessionMode == ServerSessionMode.Elimination:
                bool wasFlying = RoomCanFly;
                EliminationState = NetProtocol.ReadRoomState(br);
                if (EliminationState.Phase is RoomPhase.Finished or RoomPhase.Closed) ClearMobileMatch();
                if (wasFlying != RoomCanFly && _localPlayer != null)
                {
                    bool capture = RoomCanFly && GetNodeOrNull<SkyBattle3D.UI.FlightHud>("../FlightHud")?.SettingsMenuOpen != true;
                    _localPlayer.GameplayOverlayBlockingInput = !capture;
                    if (capture) _localPlayer.SuppressNextClickFire();
                    if (!TestAgentOverrideActive && !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && DisplayServer.GetName() != "headless")
                        Input.MouseMode = capture ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
                }
                UpdateSpectatorTarget(cycle: false);
                break;

            case NetMsgType.S2C_RoomFeed when ActiveSessionMode == ServerSessionMode.Elimination:
                RoomFeedReceived?.Invoke(br.ReadString());
                break;

            case NetMsgType.S2C_RoomClosed when ActiveSessionMode == ServerSessionMode.Elimination:
                ClearMobileMatch();
                FailConnection("Quản trị viên đã đóng phòng.");
                break;
        }
    }

    private void UpdateSpectatorTarget(bool cycle)
    {
        RemoteAircraftProxy? current = SpectatedAircraft;
        if (!cycle && current != null && _slotProxies.GetValueOrDefault(current.SlotIndex) == current && CanSpectate(current))
            return;

        RemoteAircraftProxy? target = null;
        if (IsSpectatingElimination)
        {
            var candidates = _slotProxies.Values.Where(CanSpectate).OrderBy(proxy => proxy.SlotIndex).ToArray();
            if (candidates.Length != 0)
            {
                int index = Array.IndexOf(candidates, current);
                target = candidates[(index + 1) % candidates.Length];
            }
        }
        _spectatedAircraft = target;
        _camera?.SetSpectatorTarget(target);
    }

    private bool CanSpectate(RemoteAircraftProxy proxy) => proxy.HasLiveSnapshot &&
        Array.Exists(EliminationState.Standings, pilot => pilot.ActorId == proxy.ActorId && pilot.Alive);

    private void EnterMatchFromWelcome(
        int slotIndex,
        int actorId,
        int teamId,
        SlotRosterEntry[] roster,
        WorldSnapshotPacket initialSnapshot)
    {
        AssignedSlot = slotIndex;
        AssignedActorId = actorId;
        AssignedTeamId = teamId;
        State = OnlineConnectionState.InMatch;
        _reconnectAttempts = 0;
        _unackedInputs.Clear();

        if (_combatSim != null)
        {
            _combatSim.AuthoritativeSimulation = false;
            _combatSim.ResetArena(clearActorStats: true);
        }
        if (_domSim != null)
        {
            _domSim.AuthoritativeSimulation = false;
            if (ActiveSessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle)
            {
                _domSim.EnsureZonesInitialized();
            }
            else
            {
                _domSim.StopMatch();
            }
        }
        if (_endlessSim != null)
        {
            _endlessSim.AuthoritativeSimulation = false;
            if (ActiveSessionMode != ServerSessionMode.EndlessAirspace)
            {
                _endlessSim.StopSession();
            }
        }

        if (_localPlayer != null)
        {
            bool reactor = initialSnapshot.Actors.Exists(actor => actor.ActorId == actorId && actor.Titanclaw.HasValue);
            AircraftClassId initialClass = AircraftClassId.FalconX;
            if (reactor)
                initialClass = TitanclawDefinition.UsesReactor(_localPlayer.SelectedClassId)
                    ? _localPlayer.SelectedClassId
                    : AircraftClassId.Titanclaw;
            _localPlayer.ApplyAircraftClass(initialClass);
            _localPlayer.TouchInput.Reset();
            _localPlayer.OnlineNetworkControlled = true;
            _localPlayer.GameplayOverlayBlockingInput = ActiveSessionMode == ServerSessionMode.Elimination;
            _localPlayer.CombatControlsEnabled = true;
            _localPlayer.SuppressNextClickFire();
            _localPlayer.SetNetworkIdentity(actorId, teamId, PlayerCallsign);
        }

        GD.Print($"[CLIENT WELCOME] Mode={ActiveSessionMode} | Joined Slot {slotIndex} | ActorId={actorId} | Team={teamId} | ServerTick={initialSnapshot.ServerTick}");

        ApplyRosterUpdate(roster);
        ApplyWorldSnapshot(initialSnapshot, forceSnapLocal: true);
        if (ActiveSessionMode is not (ServerSessionMode.CarrierBattle or ServerSessionMode.OpenSurvival) && _localPlayer is { CombatState.Titanclaw: null } && string.IsNullOrEmpty(BackendEconomyClient.PlayerToken))
        {
            byte[] appearance = UserSettings.SelectedAircraft == AircraftClassId.KittyNeon
                ? NetProtocol.WriteExclusiveAppearance(true, AssignedSlot, (byte)AircraftClassId.KittyNeon)
                : NetProtocol.WriteAircraftAppearance(true, AssignedSlot, UserSettings.SelectedAircraft == AircraftClassId.VelyxApex);
            _serverPeer?.Send(0, appearance, (int)ENetPacketPeer.FlagReliable);
        }
        JoinedOnlineMatch?.Invoke();
    }

    private void ApplyRosterUpdate(SlotRosterEntry[] roster)
    {
        LatestRoster = roster;
        if (ActiveSessionMode == ServerSessionMode.OpenSurvival)
        {
            _expiredSurvivalSlots.Clear();
            foreach (var (slot, proxy) in _slotProxies)
            {
                if (slot >= roster.Length || !roster[slot].Occupied || roster[slot].ActorId != proxy.ActorId ||
                    roster[slot].Callsign != proxy.DisplayName)
                    _expiredSurvivalSlots.Add(slot);
            }
            foreach (int slot in _expiredSurvivalSlots) RemoveProxyAtSlot(slot);
            return;
        }
        HashSet<int> validRemoteSlots = new();

        foreach (SlotRosterEntry entry in roster)
        {
            if (!entry.Occupied || entry.SlotIndex == AssignedSlot)
            {
                continue;
            }

            validRemoteSlots.Add(entry.SlotIndex);

            if (_slotProxies.TryGetValue(entry.SlotIndex, out RemoteAircraftProxy? existing))
            {
                // If slot switched between Bot and Human (or changed TeamId), recreate cleanly so 1 slot == 1 proxy
                if (existing.ActorId != entry.ActorId || existing.TeamId != entry.TeamId)
                {
                    RemoveProxyAtSlot(entry.SlotIndex);
                }
                else
                {
                    existing.DisplayName = entry.Callsign;
                    continue;
                }
            }

            CreateRemoteProxy(entry);
        }

        List<int>? staleSlots = null;
        foreach (int slot in _slotProxies.Keys)
        {
            if (!validRemoteSlots.Contains(slot))
            {
                staleSlots ??= new List<int>();
                staleSlots.Add(slot);
            }
        }

        if (staleSlots != null)
        {
            foreach (int s in staleSlots)
            {
                RemoveProxyAtSlot(s);
            }
        }
    }

    private RemoteAircraftProxy CreateRemoteProxy(SlotRosterEntry entry)
    {
        RemoteAircraftProxy proxy = new() { Name = $"RemoteSlot_{entry.SlotIndex}_{entry.Callsign}" };
        AddChild(proxy);
        bool isCarrierEscort = ActiveSessionMode == ServerSessionMode.OpenSurvival && entry.IsBot &&
            SurvivalProtocol.IsConvoyTeam(entry.TeamId);
        var visual = isCarrierEscort ? SurvivalNpcModels.EscortVisual(entry.EscortModel) : (null, 1f);
        proxy.Initialize(entry.SlotIndex, entry.ActorId, entry.TeamId, entry.IsBot, entry.Callsign, _visualScene,
            visual.Item1, visual.Item2);
        _combatSim?.RegisterActor(proxy, clearStats: true);
        _slotProxies[entry.SlotIndex] = proxy;
        proxy.SetAppearance(_aircraftAppearances.GetValueOrDefault(entry.SlotIndex));
        proxy.ApplyHeavyTuning(ActiveConfigSnapshot.Get(proxy.AppearanceClass).TrainingLaser?.Heavy);
        return proxy;
    }

    private void ApplyMatchConfigSync(
        AircraftConfigSnapshot snapshot,
        (byte SlotIndex, AircraftClassId ClassId)[] slotClasses)
    {
        bool survival = ActiveSessionMode == ServerSessionMode.OpenSurvival;
        ActiveConfigSnapshot = snapshot;
        ActiveConfigVersion = snapshot.VersionNumber;
        if (survival) return; // Survival receives levels and cosmetic models in its world snapshots.

        _configSyncedSlots.Clear();
        foreach (var (slotIdx, classId) in slotClasses)
        {
            _configSyncedSlots.Add(slotIdx);
            _aircraftAppearances[slotIdx] = classId;
            if (slotIdx == AssignedSlot && _localPlayer != null)
            {
                AircraftClassSpec spec = snapshot.Get(classId);
                float prevHp = _localPlayer.CombatState.Health;
                float prevSh = _localPlayer.CombatState.Shield;
                bool prevAlive = _localPlayer.CombatState.IsAlive;
                TitanclawReactorSnapshot? previousReactor = _localPlayer.CombatState.Titanclaw?.Timers;
                _localPlayer.ApplyAircraftSpec(spec, preserveKinematics: true);
                if (previousReactor is { } timers && _localPlayer.CombatState.Titanclaw is { } reactor)
                    reactor.Timers = timers;
                _localPlayer.CombatState.IsAlive = prevAlive;
                _localPlayer.CombatState.Health = Mathf.Min(spec.MaxHealth, prevHp);
                _localPlayer.CombatState.Shield = Mathf.Min(spec.MaxShield, prevSh);
            }
            if (_slotProxies.TryGetValue(slotIdx, out var proxy))
            {
                proxy.SetAppearance(classId);
                proxy.ApplyHeavyTuning(snapshot.Get(classId).TrainingLaser?.Heavy);
            }
        }

        GD.Print($"[CLIENT CONFIG SYNC] Applied locked ConfigVersion=v{ActiveConfigVersion} | LocalClass={_localPlayer?.SelectedClassId}");
    }

    private void ApplyAircraftAppearance(int slot, AircraftClassId classId)
    {
        _aircraftAppearances[slot] = classId;
        if (slot == AssignedSlot && _localPlayer != null && _localPlayer.SelectedClassId != classId)
            _localPlayer.ApplyAircraftSpec(ActiveConfigSnapshot.Get(classId), preserveKinematics: true);
        if (_slotProxies.TryGetValue(slot, out var proxy))
        {
            proxy.SetAppearance(classId);
            proxy.ApplyHeavyTuning(ActiveConfigSnapshot.Get(classId).TrainingLaser?.Heavy);
        }
    }

    private void RemoveProxyAtSlot(int slotIndex)
    {
        if (!_slotProxies.TryGetValue(slotIndex, out RemoteAircraftProxy? proxy))
        {
            return;
        }

        _combatSim?.UnregisterActor(proxy.ActorId);
        if (IsInstanceValid(proxy))
        {
            proxy.QueueFree();
        }
        _slotProxies.Remove(slotIndex);
        _survivalLastSeen.Remove(slotIndex);
    }

    private void ClearRemoteProxies()
    {
        foreach (RemoteAircraftProxy p in _slotProxies.Values)
        {
            _combatSim?.UnregisterActor(p.ActorId);
            if (IsInstanceValid(p))
            {
                p.QueueFree();
            }
        }
        _slotProxies.Clear();
        _survivalLastSeen.Clear();
        _aircraftAppearances.Clear();
        _configSyncedSlots.Clear();
    }

    private void ApplyWorldSnapshot(WorldSnapshotPacket snap, bool forceSnapLocal = false)
    {
        if (!forceSnapLocal && snap.ServerTick <= LatestServerTick)
        {
            return;
        }

        LatestServerTick = snap.ServerTick;
        if (ActiveSessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle)
        {
            if (_domSim != null) _domSim.CarrierBattleEnabled = ActiveSessionMode == ServerSessionMode.CarrierBattle;
            _domSim?.ApplyNetworkState(snap.RemainingSeconds, snap.BlueScore, snap.RedScore, snap.Outcome, snap.Zones);
        }

        bool snapLocalNow = forceSnapLocal || _forceSnapNextSnapshot;
        bool survival = ActiveSessionMode == ServerSessionMode.OpenSurvival;
        _forceSnapNextSnapshot = false;
        double localNow = Time.GetTicksUsec() / 1_000_000.0;

        foreach (ActorNetState a in snap.Actors)
        {
            if (a.ActorId == AssignedActorId && _localPlayer != null)
            {
                if (a.SurvivalLevel > 0)
                {
                    SurvivalRules.ApplyCombatLevel(_localPlayer.CombatState, a.SurvivalLevel);
                    _localPlayer.SetCosmeticAppearance(a.SurvivalSkin);
                }
                ReconcileLocalPlayer(a, snapLocalNow);
            }
            else
            {
                _slotProxies.TryGetValue(a.SlotIndex, out RemoteAircraftProxy? proxy);
                if (survival)
                {
                    if (a.SlotIndex >= LatestRoster.Length) continue;
                    SlotRosterEntry entry = LatestRoster[a.SlotIndex];
                    if (!entry.Occupied || entry.ActorId != a.ActorId || entry.Callsign != a.Callsign) continue;
                    if (proxy == null && !a.IsAlive) continue;
                    proxy ??= CreateRemoteProxy(entry);
                    _survivalLastSeen[a.SlotIndex] = snap.ServerTick;
                }
                if (proxy == null) continue;
                if (a.SurvivalLevel > 0)
                {
                    SurvivalRules.ApplyCombatLevel(proxy.CombatState, a.SurvivalLevel);
                    proxy.SetCosmeticAppearance(a.SurvivalSkin);
                }
                proxy.PushSnapshot(snap.ServerTick, a, localNow, _configSyncedSlots.Contains(proxy.SlotIndex));
            }
        }

        if (survival)
        {
            // The server rotates secondary contacts. Keep them across omitted snapshots.
            _expiredSurvivalSlots.Clear();
            foreach (var (slot, lastSeen) in _survivalLastSeen)
                if (unchecked(snap.ServerTick - lastSeen) > 120) _expiredSurvivalSlots.Add(slot);
            foreach (int slot in _expiredSurvivalSlots) RemoveProxyAtSlot(slot);
        }

        if (_combatSim != null)
        {
            _combatSim.SyncRemoteMissiles(snap.Missiles);
        }
        _vfx?.ApplyOnlineRocketVersion(snap.RocketCatalogVersion);
        _vfx?.ApplyOnlineLaserSamples(snap.Lasers, ActiveConfigSnapshot);
    }

    private void ReconcileLocalPlayer(ActorNetState auth, bool forceSnap)
    {
        if (_localPlayer == null || _localPlayer.Config == null)
        {
            return;
        }

        CombatantState cs = _localPlayer.CombatState;
        bool justRespawned = !_wasAliveLastSnap && auth.IsAlive;
        _wasAliveLastSnap = auth.IsAlive;
        bool wasDeparting = _serverDepartureActive;
        _serverDepartureActive = auth.IsAlive && auth.Departure.HasValue;
        CarrierBoarding = auth.IsAlive && auth.CarrierBoarding;
        if (!auth.IsAlive || justRespawned || CarrierBoarding || _serverDepartureActive)
            _localPlayer.CancelHover();

        cs.IsAlive = auth.IsAlive;
        cs.Health = auth.Health;
        cs.Shield = auth.Shield;
        if (cs.Titanclaw is { } reactor && auth.Titanclaw is { } timers) reactor.Timers = timers;
        cs.ShieldOverchargeTimer = auth.IsShieldOvercharged ? 0.5f : 0.0f;
        cs.ShieldAbilityCooldownTimer = auth.ShieldCooldownTimer;
        cs.RespawnTimer = auth.RespawnTimer;
        cs.MissileCharges = auth.MissileCharges;
        cs.MissileRechargeTimer = auth.MissileRechargeTimer;
        cs.CandidateTargetId = auth.LockTargetId;
        cs.LockProgress01 = auth.LockProgress01;
        cs.IncomingMissileCount = auth.IncomingMissileCount;
        cs.Kills = auth.Kills;
        cs.Deaths = auth.Deaths;

        _localPlayer.SetVisualAliveState(auth.IsAlive);

        // Trim acknowledged predicted inputs
        _unackedInputs.RemoveAll(e => e.Seq <= auth.LastProcessedInputSeq);

        if (!auth.IsAlive)
        {
            _localPlayer.State.Departure = null;
            _unackedInputs.Clear();
            return;
        }

        Basis authBasis = new(auth.Rotation.Normalized());

        if (auth.Departure is { } departure)
        {
            RunwayDeparture? predicted = _localPlayer.State.Departure;
            bool newDeparture = !wasDeparting || forceSnap || justRespawned || predicted == null ||
                predicted.Value.Airfield != departure.Airfield || predicted.Value.Lane != departure.Lane;
            if (!EnableClientPrediction || newDeparture || departure.ElapsedSeconds > predicted!.Value.ElapsedSeconds + 0.10f)
            {
                ApplyAuthoritativeFlight(auth, authBasis);
                if (newDeparture) _camera?.SnapToTarget();
            }
            _unackedInputs.Clear();
            return;
        }

        if (CarrierBoarding || !EnableClientPrediction || forceSnap || justRespawned || wasDeparting)
        {
            ApplyAuthoritativeFlight(auth, authBasis);
            _unackedInputs.Clear();
            if (!EnableClientPrediction || forceSnap || justRespawned) _camera?.SnapToTarget();
            return;
        }

        // Replay unacknowledged local inputs on top of server's authoritative state!
        FlightState replayState = new()
        {
            Throttle = auth.Throttle,
            CurrentSpeed = auth.CurrentSpeed,
            BoostEnergy = auth.BoostEnergy,
            IsBoosting = auth.IsBoosting,
            IsHyperDashActive = cs.IsHyperDashing,
            Velocity = auth.Velocity
        };
        Vector3 reconPos = auth.Position;
        Basis reconBasis = authBasis;
        HoverMotionState reconHover = default;
        if (auth.Velocity.Length() < _localPlayer.Config.MinSpeed * 0.95f)
        {
            if (_localPlayer.IsHovering)
                reconHover.BeginBraking(replayState.Throttle);
            else if (_localPlayer.Hover == HoverPhase.Accelerating)
                reconHover.BeginAcceleration();
        }

        foreach (PredictedInputEntry entry in _unackedInputs)
        {
            if (entry.Hovering && !reconHover.IsHovering)
                reconHover.BeginBraking(replayState.Throttle);
            else if (!entry.Hovering && reconHover.IsHovering)
                reconHover.BeginAcceleration();

            reconBasis = reconHover.IsActive
                ? reconHover.Step(reconBasis, replayState.Velocity, entry.Sample, _localPlayer.Config, replayState, entry.Dt)
                : FlightSimulation.Step(reconBasis, reconPos.Y, entry.Sample, _localPlayer.Config, replayState, entry.Dt);
            reconPos += replayState.Velocity * entry.Dt;
        }

        float posError = _localPlayer.GlobalPosition.DistanceTo(reconPos);
        if (posError > 18.0f)
        {
            // Hard snap on teleport/crash-reset
            _localPlayer.GlobalPosition = reconPos;
            _localPlayer.GlobalBasis = reconBasis;
            _camera?.SnapToTarget();
        }
        else if (posError > 0.05f)
        {
            // Smooth error correction so steering under latency feels completely seamless
            _localPlayer.GlobalPosition = _localPlayer.GlobalPosition.Lerp(reconPos, 0.35f);
            Quaternion curQ = _localPlayer.GlobalBasis.Orthonormalized().GetRotationQuaternion();
            Quaternion dstQ = reconBasis.Orthonormalized().GetRotationQuaternion();
            _localPlayer.GlobalBasis = new Basis(curQ.Slerp(dstQ, 0.35f));
        }

        _localPlayer.State.Throttle = replayState.Throttle;
        _localPlayer.State.CurrentSpeed = replayState.CurrentSpeed;
        _localPlayer.State.BoostEnergy = replayState.BoostEnergy;
        _localPlayer.State.IsBoosting = replayState.IsBoosting;
        _localPlayer.State.AltitudeMeters = _localPlayer.GlobalPosition.Y - _localPlayer.Config.SeaLevelY;
    }

    private void ApplyAuthoritativeFlight(ActorNetState auth, Basis authBasis)
    {
        if (_localPlayer?.Config is not { } config) return;
        _localPlayer.GlobalPosition = auth.Position;
        _localPlayer.GlobalBasis = authBasis;
        FlightState flight = _localPlayer.State;
        flight.Departure = auth.Departure;
        flight.Throttle = auth.Throttle;
        flight.CurrentSpeed = auth.CurrentSpeed;
        flight.BoostEnergy = auth.BoostEnergy;
        flight.IsBoosting = auth.IsBoosting;
        flight.Velocity = auth.Velocity;
        _localPlayer.Velocity = auth.Velocity;
        flight.AltitudeMeters = auth.Position.Y - config.SeaLevelY;
    }

    private void HandleCombatEvent(BinaryReader br)
    {
        if (_combatSim == null) return;
        CombatNetEventKind kind = (CombatNetEventKind)br.ReadByte();

        switch (kind)
        {
            case CombatNetEventKind.GunShot:
                int shooterId = br.ReadInt32();
                Vector3 mPos = NetProtocol.ReadVec3(br);
                Vector3 mVel = NetProtocol.ReadVec3(br);
                int teamId = _combatSim.GetActor(shooterId)?.TeamId ?? 2;
                _combatSim.EmitRemoteGunShot(shooterId, teamId, mPos, mVel);
                break;

            case CombatNetEventKind.Damage:
                DamageEvent ev = new(
                    br.ReadInt32(),
                    br.ReadInt32(),
                    (WeaponKind)br.ReadByte(),
                    br.ReadSingle(),
                    br.ReadSingle(),
                    br.ReadBoolean(),
                    br.ReadBoolean(),
                    NetProtocol.ReadVec3(br));
                _combatSim.EmitRemoteDamage(ev);
                break;

            case CombatNetEventKind.ActorExploded:
                int expId = br.ReadInt32();
                Vector3 expPos = NetProtocol.ReadVec3(br);
                _combatSim.EmitRemoteExplosion(expId, expPos);
                break;

            case CombatNetEventKind.MissileDetonated:
                Vector3 dPos = NetProtocol.ReadVec3(br);
                bool hit = br.ReadBoolean();
                _combatSim.EmitRemoteMissileDetonated(dPos, hit);
                break;

            case CombatNetEventKind.MissileLaunched:
                int missileOwner = br.ReadInt32();
                _combatSim.EmitMissileLaunched(missileOwner, NetProtocol.ReadVec3(br));
                break;

            case CombatNetEventKind.MatchReset:
                uint tick = br.ReadUInt32();
                if (br.BaseStream.Position < br.BaseStream.Length) SaveMobileMatch(br.ReadString());
                LatestServerTick = tick;
                _forceSnapNextSnapshot = true;
                _combatSim.ClearRemoteArena();
                _unackedInputs.Clear();
                foreach (RemoteAircraftProxy proxy in _slotProxies.Values)
                {
                    proxy.ResetInterpolationBuffer();
                }
                JoinedOnlineMatch?.Invoke();
                break;

            case CombatNetEventKind.MatchEnded:
                ClearMobileMatch();
                MatchOutcome outcome = (MatchOutcome)br.ReadByte();
                int bScore = br.ReadInt32();
                int rScore = br.ReadInt32();
                if (_domSim != null)
                {
                    _domSim.ApplyNetworkState(0.0f, bScore, rScore, outcome, Array.Empty<ZoneNetState>());
                }
                JoinedOnlineMatch?.Invoke();
                break;
        }
    }

    public void InjectRawPacketToServerForTest(int channel, byte[] rawBytes, int flags)
    {
        SendPacketToServer(channel, rawBytes, flags);
    }

    public void SimulateAbruptSocketDropForTest(bool reconnect = false)
    {
        if (reconnect)
        {
            HandleTransportLoss("Mất kết nối giả lập trong kiểm thử.");
            return;
        }
        // Destroy local socket without sending C2S_LeaveRoom to simulate sudden network drop
        _enet?.Destroy();
        _enet?.Dispose();
        _enet = null;
        _serverPeer = null;
        _outboundDelayQueue.Clear();
        _unackedInputs.Clear();
        ClearRemoteProxies();
        State = OnlineConnectionState.Disconnected;
    }

    private void FailConnection(string reason)
    {
        GD.Print($"[CLIENT DISCONNECT] {reason}");
        DisconnectFromServer(notifyServer: false, reason: reason);
    }

    private void HandleTransportLoss(string reason)
    {
        if ((!SkyBattle3D.Mobile.MobilePlatform.IsPlaytest && !_managedRoom &&
                (ActiveSessionMode != ServerSessionMode.OpenSurvival || _resumeMatchId.Length == 0)) ||
            (State != OnlineConnectionState.InMatch && !IsReconnecting) ||
            _reconnectAttempts >= MaxMobileReconnectAttempts)
        {
            FailConnection(reason);
            return;
        }

        _reconnectAttempts++;
        _reconnectDelay = 2f * _reconnectAttempts;
        GD.Print($"[CLIENT RECONNECT] {reason}; attempt {_reconnectAttempts}/{MaxMobileReconnectAttempts}");
        ResetConnection(notifyServer: false, reason: string.Empty, reconnecting: true);
        if (_localPlayer != null) _localPlayer.GameplayOverlayBlockingInput = true;
    }

    private void SaveMobileMatch(string matchId)
    {
        if (_managedRoom && matchId.Length is >= 1 and <= 64) _resumeMatchId = matchId;
        if (!SkyBattle3D.Mobile.MobilePlatform.OnlineEnabled || matchId.Length is < 1 or > 64 ||
            BackendEconomyClient.PlayerId.Length == 0) return;
        _resumeMatchId = matchId;
        BattleMapId map = BattleMapId.Archipelago;
        new SkyBattle3D.Mobile.MobileMatchResume(BackendEconomyClient.PlayerId, matchId, SessionToken,
            ActiveSessionMode, map, _roomCode, LaunchContext.CarrierCaptainRequested).Save();
    }

    private void ClearMobileMatch()
    {
        _resumeMatchId = string.Empty;
        if (SkyBattle3D.Mobile.MobilePlatform.OnlineEnabled) SkyBattle3D.Mobile.MobileMatchResume.Clear();
    }
}
