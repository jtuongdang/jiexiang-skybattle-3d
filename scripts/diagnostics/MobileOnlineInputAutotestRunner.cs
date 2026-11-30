using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Mobile;
using SkyBattle3D.Network;

namespace SkyBattle3D.Diagnostics;

/// <summary>Real loopback ENet test; isolated server/client worlds. No cloud or account access.</summary>
public partial class MobileOnlineInputAutotestRunner : Node
{
    public override async void _Ready()
    {
        try
        {
            Check(MobilePlatform.IsPlaytest && BackendEconomyClient.IsBackendDisabledByCli() &&
                !BackendEconomyClient.RequiresGoogleSignIn,"Diagnostic is confined to editor/headless offline test mode");
            var input=new MobileFlightInput { Enabled=true };
            input.RequestMissile(); input.RequestAbility();
            Check(input.ConsumeNetworkActions(true)==(InputButtons.FireMissile|InputButtons.ShieldAbility) &&
                input.ConsumeNetworkActions(true)==InputButtons.None,"Network touch weapons are edge-triggered once");
            input.RequestMissile(); input.RequestAbility();
            Check(input.ConsumeNetworkActions(false)==InputButtons.None && input.ConsumeNetworkActions(true)==InputButtons.None,
                "Blocked touch presses are discarded instead of firing later");
            var server=World("LoopbackServer");
            var combat=new CombatSimulation { Name="CombatSimulation",HasOcean=false }; server.AddChild(combat);
            server.AddChild(new DominationSimulation { Name="DominationSimulation",OrbitalBattlefield=true });
            var dedicated=new DedicatedServerNode { Name="DedicatedServerNode",BindAddress="127.0.0.1",Port=17783,BotFillEnabled=false };
            server.AddChild(dedicated);
            var first=Client("TouchClient");
            var second=Client("DesktopPeer");
            var touch=first.Player.TouchInput;
            touch.Enabled=true;
            Input.MouseMode=Input.MouseModeEnum.Visible;
            Check(first.Client.ConnectToRoom("127.0.0.1",17783,"TouchPilot",NetProtocol.OrbitalVersion),"Mobile client starts loopback connection");
            Check(second.Client.ConnectToRoom("127.0.0.1",17783,"DesktopPilot",NetProtocol.OrbitalVersion),"Second client starts loopback connection");
            await Until(()=>first.Client.State==OnlineConnectionState.InMatch && second.Client.State==OnlineConnectionState.InMatch,180);
            Check(first.Client.RemoteSlots.Count>=1,"Mobile sees another pilot through real snapshots");
            var authoritative=(ServerPlayerAircraft)combat.GetActor(first.Client.AssignedActorId)!;
            uint before=authoritative.LastAcceptedInputSeq;
            Vector3 heading=-authoritative.GlobalBasis.Z;
            touch.StickAim=new Vector2(0.3f,-0.15f);
            touch.DragAim(new Vector2(0.12f,-0.04f));
            touch.Boost=true; touch.Primary=true; touch.RequestAbility();
            await Until(()=>authoritative.CombatState.ShotsFired>0 && authoritative.CombatState.AbilityActivations>0,90);
            await Physics(24);
            Check(authoritative.LastAcceptedInputSeq>before && heading.AngleTo(-authoritative.GlobalBasis.Z)>0.01f,
                "Combined left/right touch steering reaches authoritative flight simulation");
            Check(authoritative.Flight.IsBoosting,"Touch boost reaches server");
            int activations=authoritative.CombatState.AbilityActivations;
            await Physics(12);
            Check(authoritative.CombatState.AbilityActivations==activations,"One touch skill press does not repeat");
            touch.Reset();
            await Physics(8);
            var target=(ServerPlayerAircraft)combat.GetActor(second.Client.AssignedActorId)!;
            authoritative.GlobalTransform=new Transform3D(Basis.Identity,new Vector3(0,1500,300));
            target.GlobalTransform=new Transform3D(Basis.Identity,new Vector3(0,1500,-300));
            authoritative.Flight.Reset(authoritative.Config,Basis.Identity,1500);
            target.Flight.Reset(target.Config,Basis.Identity,1500);
            target.CombatState.InvulnerableTimer=0;
            await Until(()=>authoritative.CombatState.HasFullLock,180);
            int fired=authoritative.CombatState.MissilesFired;
            int hits=authoritative.CombatState.MissilesHit;
            touch.RequestMissile();
            await Until(()=>authoritative.CombatState.MissilesFired>fired,90);
            await Until(()=>authoritative.CombatState.MissilesHit>hits,180);
            Check(authoritative.CombatState.MissilesFired==fired+1,"One touch rocket press launches once and hits on the authoritative server");
            first.Player.GameplayOverlayBlockingInput=true;
            touch.RequestMissile(); touch.RequestAbility();
            await Physics(6);
            Check(!touch.ConsumeMissile() && !touch.ConsumeAbility(),"Online overlay consumes blocked one-shot touch inputs");
            first.Player.GameplayOverlayBlockingInput=false;
            touch.RequestMissile(); touch.Primary=touch.Boost=true;
            first.Client.DisconnectFromServer(true,"");
            Check(touch.Aim==Vector2.Zero && !touch.Primary && !touch.Boost &&
                !touch.ConsumeMissile() && !touch.ConsumeAbility(),"Disconnect clears every touch control");
            second.Client.DisconnectFromServer(true,"");
            GD.Print("MOBILE ONLINE INPUT QA PASS — real ENet, two clients, steering, fire, boost, skill, overlay and disconnect");
            GetTree().Quit();
        }
        catch(Exception ex){GD.PushError(ex.ToString());GetTree().Quit(1);}
    }
    private Node3D World(string name)
    {
        var viewport=new SubViewport { Name=name,OwnWorld3D=true,Size=new Vector2I(1920,900),
            RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled };
        AddChild(viewport);
        var root=new Node3D();viewport.AddChild(root);return root;
    }
    private (PlayerAircraft Player,OnlineClientController Client) Client(string name)
    {
        var world=World(name);
        world.AddChild(new CombatSimulation { Name="CombatSimulation",HasOcean=false });
        world.AddChild(new DominationSimulation { Name="DominationSimulation",OrbitalBattlefield=true });
        var player=GD.Load<PackedScene>("res://scenes/aircraft/FalconX.tscn").Instantiate<PlayerAircraft>();
        player.Name="FalconX";world.AddChild(player);
        var client=new OnlineClientController { Name="OnlineClientController",SessionToken=Guid.NewGuid().ToString("N") };
        world.AddChild(client);return (player,client);
    }
    private async Task Until(Func<bool> condition,int frames)
    {
        for(int i=0;i<frames;i++){if(condition())return;await Physics(1);}
        throw new Exception("Timed out waiting for loopback network state");
    }
    private async Task Physics(int count){for(int i=0;i<count;i++)await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);}
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);GD.Print("MOBILE ONLINE QA: "+message);}
}
