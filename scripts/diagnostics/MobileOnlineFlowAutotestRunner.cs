using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.Mobile;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Diagnostics;

/// <summary>Actual mobile scenes and HUD against isolated two-client ENet servers for all eight routes.</summary>
public partial class MobileOnlineFlowAutotestRunner : Node
{
    private string _control = "";
    public override async void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        try
        {
            Check(OS.HasFeature("editor") && DisplayServer.GetName()=="headless" && MobilePlatform.IsPlaytest,
                "Flow test is limited to the headless editor");
            Engine.MaxFps=15;
            _control=Path.Combine(Path.GetTempPath(),"skybattle-mobile-room-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_control);
            System.Environment.SetEnvironmentVariable("SKYBATTLE_ROOM_CONTROL_DIR",_control);
            System.Environment.SetEnvironmentVariable("SKYBATTLE_GAME_HOST","127.0.0.1");
            System.Environment.SetEnvironmentVariable("SKYBATTLE_GAME_PORT","17785");
            await Frames(2);
            GetTree().CurrentScene=null;
            if (OS.GetCmdlineUserArgs().Contains("--ravager-online-qa"))
            {
                await RavagerCombat();
                GetTree().Quit();
                return;
            }
            if (OS.GetCmdlineUserArgs().Contains("--resume-qa"))
            {
                await AuthenticatedResume();
                GetTree().Quit();
                return;
            }
            Check(BackendEconomyClient.IsBackendDisabledByCli() && !BackendEconomyClient.RequiresGoogleSignIn,
                "Compatibility test is isolated from cloud accounts");
            foreach(var mode in new[] {ServerSessionMode.Domination,ServerSessionMode.EndlessAirspace,
                         ServerSessionMode.Elimination,ServerSessionMode.CarrierBattle})
            foreach(var map in new[] {BattleMapId.Archipelago,BattleMapId.Orbital})
                await Route(mode,map);
            GD.Print("MOBILE ONLINE FLOW QA PASS — eight map/mode routes, two real clients, touch steering, online menu keepalive, replay, room lifecycle and mobile return");
            GetTree().Quit();
        }
        catch(Exception ex) { GD.PushError(ex.ToString());GetTree().Paused=false;GetTree().Quit(1); }
        finally { if(_control.Length>0 && Directory.Exists(_control)) Directory.Delete(_control,true); }
    }

    private async Task AuthenticatedResume()
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:18786/");
        listener.Start();
        System.Environment.SetEnvironmentVariable("SKYBATTLE_API_URL", "http://127.0.0.1:18786");
        Check(BackendEconomyClient.ResolveApiBaseUrl() == "http://127.0.0.1:18786" &&
            !BackendEconomyClient.IsBackendDisabledByCli(), "Authenticated fixture uses a loopback API");
        string accountFile = Path.Combine(_control, "qa-account.cfg");
        System.Environment.SetEnvironmentVariable("SKYBATTLE_ACCOUNT_FILE", accountFile);
        File.WriteAllText(accountFile, "player_id=qa-first\nplayer_token=local-fixture\n");
        _ = Task.Run(() => ServeFixture(listener));

        var serverView = World("AuthenticatedServer");
        var world = serverView.GetChild<Node3D>(0);
        var combat = new CombatSimulation { Name = "CombatSimulation", HasOcean = false };
        world.AddChild(combat);
        world.AddChild(new DominationSimulation { Name = "DominationSimulation" });
        world.AddChild(new EndlessAirspaceSimulation { Name = "EndlessAirspaceSimulation" });
        world.AddChild(new DedicatedServerNode { Name = "DedicatedServerNode", BindAddress = "127.0.0.1",
            Port = 17785, SessionMode = ServerSessionMode.Elimination, BotFillEnabled = false });
        string room = (await Command("create", "")).GetProperty("code").GetString()!;
        string session = Guid.NewGuid().ToString("N");
        var first = ResumeClient("ResumePilot", session, room, "");
        await Until(() => first.State == OnlineConnectionState.InMatch, 150);
        var saved = MobileMatchResume.Load("qa-first");
        Check(saved?.MatchId == room && saved.Session == session, "Verified welcome saves room and session for app restart");

        uint tick = first.LatestServerTick;
        var second = ResumeClient("SlowPilot", Guid.NewGuid().ToString("N"), room, "");
        await Until(() => first.LatestServerTick > tick + 8, 90);
        Check(second.State != OnlineConnectionState.InMatch, "Existing player receives ticks while join verification is pending");
        await Until(() => second.State == OnlineConnectionState.InMatch, 150);
        await Command("start", room);
        await Until(() => first.RoomCanFly && second.RoomCanFly, 90);
        int actorId = first.AssignedActorId;
        var originalAircraft = combat.GetActor(actorId);
        first.SimulateAbruptSocketDropForTest();
        first.QueueFree();
        await Frames(4);
        await Command("lock", room);
        var reopened = ResumeClient("ResumePilot", saved!.Session, saved.RoomCode, saved.MatchId);
        await Until(() => reopened.State == OnlineConnectionState.InMatch && reopened.RoomCanFly, 150);
        Check(reopened.AssignedActorId == actorId && originalAircraft != null &&
            ReferenceEquals(originalAircraft, combat.GetActor(actorId)),
            "Reopened client restores the same living aircraft in the locked active room");
        reopened.DisconnectFromServer(true, "");
        await Until(() => second.EliminationState.Phase == RoomPhase.Finished, 150);
        Check(MobileMatchResume.Load("qa-first") == null, "Intentional leave clears recovery and releases the slot");
        GD.Print("MOBILE AUTHENTICATED RESUME QA PASS");
    }

    private OnlineClientController ResumeClient(string callsign, string session, string room, string matchId)
    {
        var clientWorld = World(callsign).GetChild<Node3D>(0);
        clientWorld.AddChild(new CombatSimulation { Name = "CombatSimulation", HasOcean = false });
        clientWorld.AddChild(new DominationSimulation { Name = "DominationSimulation" });
        var client = new OnlineClientController { SessionToken = session };
        clientWorld.AddChild(client);
        client.ConnectToRoom("127.0.0.1", 17785, callsign, NetProtocol.EliminationVersion, room, matchId);
        return client;
    }

    private async Task RavagerCombat()
    {
        Check(MobilePlatform.OnlineEnabled && !BackendEconomyClient.IsBackendDisabledByCli(),
            "Ravager test uses authenticated mobile networking");
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:18786/");
        listener.Start();
        System.Environment.SetEnvironmentVariable("SKYBATTLE_API_URL", "http://127.0.0.1:18786");
        string account = Path.Combine(_control, "ravager-account.cfg");
        System.Environment.SetEnvironmentVariable("SKYBATTLE_ACCOUNT_FILE", account);
        File.WriteAllText(account, "player_id=qa-first\nplayer_token=local-fixture\n");
        _ = Task.Run(() => ServeFixture(listener));

        var world = World("RavagerServer").GetChild<Node3D>(0);
        var combat = new CombatSimulation { Name = "CombatSimulation", HasOcean = false };
        world.AddChild(combat);
        world.AddChild(new DominationSimulation { Name = "DominationSimulation", OrbitalBattlefield = true });
        world.AddChild(new EndlessAirspaceSimulation { Name = "EndlessAirspaceSimulation" });
        world.AddChild(new DedicatedServerNode { Name = "DedicatedServerNode", BindAddress = "127.0.0.1",
            Port = 17785, SessionMode = ServerSessionMode.Elimination, BotFillEnabled = false });
        string room = (await Command("create", "")).GetProperty("code").GetString()!;

        var pilots = new[] { AircraftClassId.RavagerMidnight, AircraftClassId.RavagerReaperOverlord };
        var clients = new OnlineClientController[pilots.Length];
        var players = new PlayerAircraft[pilots.Length];
        for (int i = 0; i < pilots.Length; i++)
        {
            AircraftClassId aircraft = pilots[i];
            var clientWorld = World(aircraft.ToString()).GetChild<Node3D>(0);
            clientWorld.AddChild(new CombatSimulation { Name = "CombatSimulation", HasOcean = false });
            clientWorld.AddChild(new DominationSimulation { Name = "DominationSimulation", OrbitalBattlefield = true });
            var player = GD.Load<PackedScene>("res://scenes/aircraft/FalconX.tscn").Instantiate<PlayerAircraft>();
            player.Name = "FalconX";
            clientWorld.AddChild(player);
            var client = new OnlineClientController { SessionToken = Guid.NewGuid().ToString("N"), TestAgentOverrideActive = true };
            clientWorld.AddChild(client);
            UserSettings.SetSelectedAircraft(aircraft, save: false);
            client.ConnectToRoom("127.0.0.1", 17785, aircraft == pilots[0] ? "Midnight" : "Overlord",
                NetProtocol.EliminationVersion, room);
            await Until(() => client.State == OnlineConnectionState.InMatch && player.SelectedClassId == aircraft, 150);
            clients[i] = client;
            players[i] = player;
        }

        await Command("start", room);
        await Until(() => clients.All(client => client.RoomCanFly), 90);
        var omega = AircraftCatalog.Get(AircraftClassId.Titanclaw);
        for (int i = 0; i < pilots.Length; i++)
        {
            var client = clients[i];
            var peer = clients[1 - i];
            var player = players[i];
            await Until(() => client.RemoteSlots.TryGetValue(peer.AssignedSlot, out var proxy) &&
                proxy.AppearanceClass == pilots[1 - i] && proxy.CombatState.Titanclaw != null, 90);
            var aircraft = (ServerPlayerAircraft)combat.GetActor(client.AssignedActorId)!;
            var target = (ServerPlayerAircraft)combat.GetActor(peer.AssignedActorId)!;
            Check(aircraft.ApprovedClassId == pilots[i] && aircraft.CombatState.MaxHealth == omega.MaxHealth &&
                aircraft.CombatState.MaxShield == omega.MaxShield && aircraft.OnlineLaserSpec?.Heavy == omega.TrainingLaser?.Heavy &&
                player.CombatState.MaxMissileCharges == omega.MaxMissileCharges,
                "Server and both clients agree on the Omega configuration and Ravager identities: " + pilots[i]);
            aircraft.GlobalTransform = new Transform3D(Basis.Identity, new Vector3(0, 520, 0));
            target.GlobalTransform = new Transform3D(Basis.Identity, new Vector3(0, 520, -250));
            aircraft.Flight.Reset(aircraft.Config, Basis.Identity, 520);
            target.Flight.Reset(target.Config, Basis.Identity, 520);
            target.CombatState.InvulnerableTimer = 0;

            int hits = aircraft.CombatState.ShotsHit;
            client.TestAgentButtons = InputButtons.FireGun;
            await Until(() => aircraft.CombatState.ShotsHit > hits, 90);
            await Until(() => aircraft.CombatState.HasFullLock, 90);
            int missileHits = aircraft.CombatState.MissilesHit;
            client.TestAgentButtons = InputButtons.FireMissile;
            await Until(() => aircraft.CombatState.MissilesHit > missileHits, 90);
            target.GlobalPosition = aircraft.GlobalPosition - aircraft.GlobalBasis.Z * 160;
            float targetDurability = target.CombatState.Health + target.CombatState.Shield;
            client.TestAgentButtons = InputButtons.ShieldAbility;
            await Until(() => aircraft.CombatState.Titanclaw?.Timers.Dominion > 0, 90);
            client.TestAgentButtons = InputButtons.None;
            await Until(() => target.CombatState.Health + target.CombatState.Shield < targetDurability, 90);
            GD.Print("RAVAGER ONLINE QA: laser, rocket and Q damage accepted by the server: " + pilots[i]);
        }
        world.GetParent().QueueFree();
        await Frames(2);
        GD.Print("RAVAGER ONLINE QA PASS");
    }

    private static async Task ServeFixture(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext request;
            try { request = await listener.GetContextAsync(); }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException) { return; }
            if (request.Request.Url?.AbsolutePath == "/api/server/verify-join")
            {
                using var body = await JsonDocument.ParseAsync(request.Request.InputStream);
                string name = body.RootElement.GetProperty("callsign").GetString()!;
                AircraftClassId approved = name switch
                {
                    "Midnight" => AircraftClassId.RavagerMidnight,
                    "Overlord" => AircraftClassId.RavagerReaperOverlord,
                    _ => AircraftClassId.FalconX
                };
                if (name == "SlowPilot") await Task.Delay(850);
                request.Response.ContentType = "application/json";
                await JsonSerializer.SerializeAsync(request.Response.OutputStream, new
                {
                    playerId = name is "SlowPilot" or "Overlord" ? "qa-second" : "qa-first",
                    approvedAircraftCode = AircraftCatalog.Get(approved).CodeId, approvedClassId = (int)approved,
                    activeConfigVersion = 1, joinAllowed = true, verifiedCallsign = name
                });
            }
            else request.Response.StatusCode = 404;
            request.Response.Close();
        }
    }
    private async Task Route(ServerSessionMode mode,BattleMapId map)
    {
        var serverView=World("Server");
        var server=serverView.GetChild<Node3D>(0);
        var combat=new CombatSimulation {Name="CombatSimulation",HasOcean=false};server.AddChild(combat);
        var dom=new DominationSimulation {Name="DominationSimulation",OrbitalBattlefield=map==BattleMapId.Orbital};server.AddChild(dom);
        server.AddChild(new EndlessAirspaceSimulation {Name="EndlessAirspaceSimulation"});
        server.AddChild(new DedicatedServerNode {Name="DedicatedServerNode",BindAddress="127.0.0.1",Port=17785,
            SessionMode=mode,BotFillEnabled=false,EndlessPatrolBotCount=0,CustomMatchDurationSeconds=300});
        string room=mode==ServerSessionMode.Elimination?(await Command("create","")).GetProperty("code").GetString()!:"";
        UserSettings.SetSelectedAircraft(AircraftClassId.FalconX,save:false);
        MobileOnlineMenu.PrepareLaunch(mode,map,"TouchPilot",room,false);
        Check(LaunchContext.PendingMode==BattleMaps.Mode(mode) && LaunchContext.SelectedMap==map &&
            LaunchContext.OnlinePort==17785,"Mobile routing uses chosen mode/map/endpoint");
        LaunchContext.TransitionViaLoading(GetTree(),BattleMaps.ClientScene(map));
        await Until(()=>GetTree().CurrentScene?.GetNodeOrNull<MobileFlightHud>("FlightHud/MobileControls")!=null,600);
        var scene=GetTree().CurrentScene;
        var hud=scene.GetNode<MobileFlightHud>("FlightHud/MobileControls");
        var player=scene.GetNode<PlayerAircraft>("FalconX");
        var client=scene.GetNode<OnlineClientController>("OnlineClientController");
        await Until(()=>client.State==OnlineConnectionState.InMatch,180);
        Check(client.ActiveSessionMode==mode && scene.SceneFilePath==BattleMaps.ClientScene(map) && hud.IsOnlineSession,
            "Real mobile flight scene joins selected server rules");
        var peerView=World("Peer");var peerWorld=peerView.GetChild<Node3D>(0);
        peerWorld.AddChild(new CombatSimulation {Name="CombatSimulation",HasOcean=false});
        peerWorld.AddChild(new DominationSimulation {Name="DominationSimulation",OrbitalBattlefield=map==BattleMapId.Orbital});
        peerWorld.AddChild(new EndlessAirspaceSimulation {Name="EndlessAirspaceSimulation"});
        var peerPlayer=GD.Load<PackedScene>("res://scenes/aircraft/FalconX.tscn").Instantiate<PlayerAircraft>();
        peerPlayer.Name="FalconX";peerWorld.AddChild(peerPlayer);
        var peer=new OnlineClientController {Name="OnlineClientController",SessionToken=Guid.NewGuid().ToString("N")};peerWorld.AddChild(peer);
        peer.ConnectToRoom("127.0.0.1",17785,"DesktopPeer",BattleMaps.Protocol(mode,map),room);
        await Until(()=>peer.State==OnlineConnectionState.InMatch && client.RemoteSlots.Count>0,180);
        Check(player.TouchInput.Enabled && client.ServerSupportsLaser,"Touch controls and laser-capable protocol are active");
        if(mode==ServerSessionMode.Elimination)
        {
            Check(client.EliminationState.Phase==RoomPhase.Waiting && player.GameplayOverlayBlockingInput,"Room waits for admin; flight input is blocked");
            await Command("start",room);
            await Until(()=>client.RoomCanFly,90);
        }
        // Opening the touch menu must clear inputs without stopping ENet snapshots or the server.
        player.TouchInput.Primary=player.TouchInput.Boost=true;
        Push(new Vector2(hud.Size.X-110*Unit(hud),60*Unit(hud)));
        Check(!GetTree().Paused && player.GameplayOverlayBlockingInput && !player.TouchInput.Primary && !player.TouchInput.Boost,
            "Online menu clears controls without pausing the tree");
        uint tick=client.LatestServerTick;
        await Physics(24);
        Check(client.LatestServerTick>tick,"Snapshots continue while online menu is open");
        Push(hud.Size/2+new Vector2(0,-25)*Unit(hud));
        Check(!player.GameplayOverlayBlockingInput,"Touch resume restores flying controls");
        await Until(()=>player.State.Departure==null,900);
        var authoritative=(ServerPlayerAircraft)combat.GetActor(client.AssignedActorId)!;
        uint inputBefore=authoritative.LastAcceptedInputSeq;
        player.TouchInput.StickAim=new Vector2(.2f,-.1f);player.TouchInput.DragAim(new Vector2(.04f,0));
        player.TouchInput.Primary=true;player.TouchInput.RequestAbility();
        await Physics(20);
        Check(authoritative.LastAcceptedInputSeq>inputBefore,"Mobile flight input reaches authoritative server");
        player.TouchInput.Reset();
        if(mode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle)
        {
            if(mode==ServerSessionMode.CarrierBattle) dom.FinishCarrierBattle(MatchOutcome.BlueVictory);
            else dom.ForceScoresAndTimeForTest(25,1,.01f);
            await Until(()=>hud.MenuOpen && player.GameplayOverlayBlockingInput,120);
            Check(!GetTree().Paused,"Online result keeps the connection alive");
            Push(hud.Size/2+new Vector2(0,80)*Unit(hud));
            await Until(()=>dom.IsMatchActive && !player.GameplayOverlayBlockingInput,180);
            Check(client.State==OnlineConnectionState.InMatch,"Touch replay restarts the authoritative match");
        }
        if(mode==ServerSessionMode.Elimination)
        {
            if (map == BattleMapId.Archipelago)
            {
                int originalSlot = client.AssignedSlot;
                client.SimulateAbruptSocketDropForTest(reconnect: true);
                Check(client.IsReconnecting && player.GameplayOverlayBlockingInput && GetTree().CurrentScene == scene,
                    "Mobile transport loss starts recovery without leaving the battle scene");
                await Until(() => client.State == OnlineConnectionState.InMatch && !client.IsReconnecting, 450);
                Check(client.AssignedSlot == originalSlot && GetTree().CurrentScene == scene,
                    "Mobile reuses the same room and slot after transport loss");
            }
            await Command("close",room);
            await Until(()=>GetTree().CurrentScene?.GetNodeOrNull<MobileLobby>("MobileLobby")!=null,180);
            Check(!GetTree().Paused,"Admin room close returns to mobile lobby");
        }
        else
        {
            Push(new Vector2(hud.Size.X-110*Unit(hud),60*Unit(hud)));
            Push(hud.Size/2+new Vector2(0,280)*Unit(hud));
            await Until(()=>GetTree().CurrentScene?.GetNodeOrNull<MobileLobby>("MobileLobby")!=null,180);
            Check(client.State==OnlineConnectionState.Disconnected && !GetTree().Paused,"Touch leave closes ENet and returns to mobile lobby");
        }
        peer.DisconnectFromServer(true,"");peerView.QueueFree();serverView.QueueFree();
        await Frames(4);
        GD.Print($"MOBILE ONLINE FLOW: {mode}/{map} PASS");
    }
    private SubViewport World(string name)
    {
        var viewport=new SubViewport {Name=name,OwnWorld3D=true,Size=new Vector2I(1920,900),RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
        AddChild(viewport);viewport.AddChild(new Node3D());return viewport;
    }
    private async Task<JsonElement> Command(string action,string code)
    {
        string path=Path.Combine(_control,Guid.NewGuid().ToString("N"));
        File.WriteAllText(path+".request.json",JsonSerializer.Serialize(new {action,code,maxPlayers=8,expiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+30}));
        await Until(()=>File.Exists(path+".response.json"),90);
        using var doc=JsonDocument.Parse(File.ReadAllText(path+".response.json"));
        var reply=doc.RootElement.Clone();File.Delete(path+".response.json");
        Check(reply.GetProperty("ok").GetBoolean(),"Local admin room command succeeds: "+action);return reply;
    }
    private void Push(Vector2 position)
    {
        GetViewport().PushInput(new InputEventScreenTouch {Index=87,Position=position,Pressed=true},true);
        GetViewport().PushInput(new InputEventScreenTouch {Index=87,Position=position,Pressed=false},true);
    }
    private static float Unit(MobileFlightHud hud)=>Mathf.Clamp(hud.Size.Y/900,.65f,1.4f);
    private async Task Until(Func<bool> condition,int frames)
    { for(int i=0;i<frames;i++){if(condition())return;await Frames(1);}throw new Exception("Timed out waiting for mobile online flow"); }
    private async Task Frames(int count){for(int i=0;i<count;i++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);}
    private async Task Physics(int count){for(int i=0;i<count;i++)await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);}
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);GD.Print("MOBILE ONLINE FLOW QA: "+message);}
}
