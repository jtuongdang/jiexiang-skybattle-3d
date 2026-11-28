using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Mobile;
using SkyBattle3D.Modes;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Diagnostics;

/// <summary>Checks real touch selection of every master model and the optimized in-flight handoff.</summary>
public partial class MobileMasterAutotestRunner : Node
{
    public override async void _Ready()
    {
        ProcessMode=ProcessModeEnum.Always;
        try
        {
            await Frame(); await Frame();
            GetTree().CurrentScene=null;
            UserSettings.SetSelectedAircraft(AircraftClassId.FalconX,save:false);
            GetTree().ChangeSceneToFile("res://scenes/mobile/MobilePlaytest.tscn");
            for(int i=0;i<60 && GetTree().CurrentScene?.GetNodeOrNull<MobileLobby>("MobileLobby")==null;i++) await Frame();
            var lobby=GetTree().CurrentScene.GetNode<MobileLobby>("MobileLobby");
            foreach(var spec in AircraftCatalog.All.Where(a=>a.ClassId!=AircraftClassId.Colossus && a.HangarModelPath!=null))
            {
                Touch(lobby,125,360);
                int page=(int)UserSettings.SelectedAircraft/4, target=(int)spec.ClassId/4;
                while(page!=target) { Touch(lobby,1660,675); page=(page+1)%4; }
                Touch(lobby,1450,285+((int)spec.ClassId%4)*95);
                for(int frame=0;frame<20;frame++) await Frame();
                var visuals=lobby.Showcase.Visuals;
                Check(UserSettings.SelectedAircraft==spec.ClassId && visuals.CurrentClassId==spec.ClassId,"Touch roster selected "+spec.DisplayName);
                Check(visuals.GetActiveMeshRoot()!.SceneFilePath==spec.HangarModelPath,"Loaded MASTER: "+spec.HangarModelPath);
                Check(visuals.LoadedMeshCount>0 && visuals.LocalVisualBounds.HasVolume(),"Master has visible geometry and valid bounds");
                Check(lobby.GetViewport().GetCamera3D().GlobalPosition.IsFinite(),"Master framing remains finite");
                Touch(lobby,1685,200);
                // Verify that the same selection continues to use its separate gameplay asset in flight.
                Touch(lobby,500,670);
                Touch(lobby,1000,775);
                Node? flight=null;
                for(int frame=0;frame<600;frame++)
                {
                    await Frame();
                    if(GetTree().CurrentScene?.GetNodeOrNull<PlayerAircraft>("FalconX")!=null) { flight=GetTree().CurrentScene; break; }
                }
                Check(flight!=null,"Training loads after master preview");
                await Frame(); await Frame();
                var player=flight!.GetNode<PlayerAircraft>("FalconX");
                var game=player.GetNode<AircraftVisuals>("VisualRoot");
                Check(player.SelectedClassId==spec.ClassId && game.GetActiveMeshRoot()!.SceneFilePath==spec.ImportedModelPath,
                    "Flight retains optimized GAME: "+spec.ImportedModelPath);
                var detail=player.GetNode<MobileFlightDetail>("MobileFlightDetail");
                for(int i=0;i<8;i++) await Frame();
                Check(detail.UsingMaster && detail.MasterRoot?.SceneFilePath==spec.HangarModelPath,"Near chase camera renders master in flight");
                player.SetPhysicsProcess(false);
                var rig=flight.GetNode<SkyBattle3D.Camera.ChaseCamera>("ChaseCameraRig");
                rig.SetPhysicsProcess(false);
                var camera=rig.ActiveCamera!;
                var master=detail.MasterRoot;
                var muzzle=player.GetNode<Marker3D>("LaserHardpoint").GlobalTransform;
                var pose=player.GlobalTransform;
                camera.GlobalPosition=game.GlobalPosition+Vector3.Back*(detail.FarDistance+20);
                for(int i=0;i<8;i++) await Frame();
                Check(!detail.UsingMaster && detail.MasterRoot==master,"Distant camera switches to prepared Game mesh without reloading");
                camera.GlobalPosition=game.GlobalPosition+Vector3.Back*((detail.NearDistance+detail.FarDistance)/2);
                for(int i=0;i<8;i++) await Frame();
                Check(!detail.UsingMaster,"Hysteresis keeps Game mesh in transition band");
                camera.GlobalPosition=game.GlobalPosition+Vector3.Back*(detail.NearDistance*0.5f);
                for(int i=0;i<8;i++) await Frame();
                Check(detail.UsingMaster && detail.MasterRoot==master,"Nearby camera restores the same Master instance");
                Check(player.GlobalTransform==pose && player.GetNode<Marker3D>("LaserHardpoint").GlobalTransform==muzzle,
                    "Detail switch preserves physics pose and weapon hardpoint");
                player.SetPhysicsProcess(true); rig.SetPhysicsProcess(true); rig.SnapToTarget();
                var hud=flight.GetNode<MobileFlightHud>("FlightHud/MobileControls");
                float u=Mathf.Clamp(hud.Size.Y/900,0.65f,1.4f);
                Push(new Vector2(hud.Size.X-110*u,60*u));
                Push(hud.Size/2+new Vector2(0,280)*u);
                for(int i=0;i<60 && GetTree().CurrentScene?.GetNodeOrNull<MobileLobby>("MobileLobby")==null;i++) await Frame();
                lobby=GetTree().CurrentScene.GetNode<MobileLobby>("MobileLobby");
                Check(!GetTree().Paused,"Returned to high-detail lobby");
            }
            GD.Print("MOBILE MASTER QA PASS — seven flight masters, near/far switching, hysteresis, hardpoints and paused return");
            GetTree().Quit();
        }
        catch(Exception ex) { GD.PushError(ex.ToString()); GetTree().Paused=false; GetTree().Quit(1); }
    }
    private void Touch(MobileLobby lobby,float x,float y)
    {
        Vector2 area=lobby.Size-new Vector2(88,44);
        float scale=Mathf.Min(area.X/1760,area.Y/820);
        Push(lobby.Size/2-new Vector2(1760,820)*scale/2+new Vector2(x,y)*scale);
    }
    private void Push(Vector2 position)
    {
        GetViewport().PushInput(new InputEventScreenTouch{Index=80,Position=position,Pressed=true},true);
        GetViewport().PushInput(new InputEventScreenTouch{Index=80,Position=position,Pressed=false},true);
        Input.FlushBufferedEvents();
    }
    private async Task Frame()=>await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
    private static void Check(bool ok,string message) { if(!ok)throw new Exception(message); GD.Print("MOBILE MASTER QA: "+message); }
}
