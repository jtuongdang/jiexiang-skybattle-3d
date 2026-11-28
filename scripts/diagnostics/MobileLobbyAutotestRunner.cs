using System;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Mobile;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.World;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using System.Linq;

namespace SkyBattle3D.Diagnostics;

/// <summary>Exercises real touch navigation through the lobby, loader, both maps and paused return.</summary>
public partial class MobileLobbyAutotestRunner : Node
{
    public override async void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        try
        {
            await Frame(); await Frame();
            // Keep the coordinator alive while testing actual scene transitions.
            GetTree().CurrentScene = null;
            UserSettings.SetSelectedAircraft(AircraftClassId.FalconX,save:false);
            GetTree().ChangeSceneToFile("res://scenes/mobile/MobilePlaytest.tscn");
            await Lobby();
            var first=GetTree().CurrentScene.GetNode<MobileLobby>("MobileLobby");
            Touch(first,1400,55);
            bool inverted=UserSettings.InvertPitch;
            Touch(first,1450,555);
            Check(UserSettings.InvertPitch!=inverted,"Touch settings changes flight pitch inversion");
            Touch(first,1450,555);
            float volume=UserSettings.MasterVolume;
            Touch(first,1280,315);
            Check(UserSettings.MasterVolume<=volume,"Touch volume control updates saved settings");
            UserSettings.SetMasterVolume(volume);
            Touch(first,1685,200);
            // Browse the real roster, including the two favorite heavy aircraft.
            Touch(first,125,360);
            Touch(first,1660,675); Touch(first,1660,675);
            Touch(first,1450,475);
            await Preview(first,AircraftClassId.Titanclaw);
            Touch(first,1660,675);
            Touch(first,1450,285);
            await Preview(first,AircraftClassId.RavagerMidnight);
            Touch(first,1685,200);
            var basis=first.Showcase.Visuals.GlobalBasis;
            Vector2 dragStart=Point(first,800,340);
            GetViewport().PushInput(new InputEventScreenTouch { Index=81,Position=dragStart,Pressed=true },true);
            GetViewport().PushInput(new InputEventScreenDrag { Index=81,Position=dragStart+new Vector2(150,0) },true);
            GetViewport().PushInput(new InputEventScreenTouch { Index=81,Position=dragStart,Pressed=false },true);
            await Frame(); await Frame();
            Check(basis.GetRotationQuaternion().AngleTo(first.Showcase.Visuals.GlobalBasis.GetRotationQuaternion())>0.1f,"Dragging the hero aircraft rotates its actual 3D model");
            foreach (var mode in MobileGameModes.All)
            foreach (var map in new[] { BattleMapId.Archipelago, BattleMapId.Orbital })
            {
                var lobby=GetTree().CurrentScene.GetNode<MobileLobby>("MobileLobby");
                Touch(lobby,1680,575);
                await Preview(lobby,UserSettings.SelectedAircraft);
                AircraftClassId selected=UserSettings.SelectedAircraft;
                Touch(lobby,500,670); // Reset the mode browser to its first page.
                Touch(lobby,125,780);
                int modeIndex=Array.IndexOf(MobileGameModes.All,mode);
                if(modeIndex>=4) Touch(lobby,1660,675);
                Touch(lobby,1450,285+(modeIndex%4)*95);
                Touch(lobby,1450,670);
                Touch(lobby,1450,map==BattleMapId.Archipelago?330:520);
                Check(UserSettings.MapFor(mode)==map,"Map selection saved for selected mode");
                Touch(lobby,1000,775);
                Node? flight=null;
                for(int frame=0;frame<600;frame++)
                {
                    await Frame();
                    if(GetTree().CurrentScene?.GetNodeOrNull<PlayerAircraft>("FalconX") != null)
                    { flight=GetTree().CurrentScene; break; }
                }
                Check(flight!=null,"Loader reaches flight scene");
                await Frame(); await Frame();
                var player=flight!.GetNode<PlayerAircraft>("FalconX");
                var director=flight.GetNode<TrainingDirector>("TrainingDirector");
                var hud=flight.GetNode<MobileFlightHud>("FlightHud/MobileControls");
                Check(player.SelectedClassId==selected,"Selected aircraft survives scene load");
                Check(director.SessionMode!=GameSessionMode.ModeSelect && MobileGameModes.FromSession(director.SessionMode)==mode,"Correct offline mode starts");
                Check(NormalsValid(player.GetNode<AircraftVisuals>("VisualRoot").GetActiveMeshRoot()!),"In-flight aircraft retains lighting normals");
                Check(flight.SceneFilePath==BattleMaps.ClientScene(map) && LaunchContext.SelectedMap==map,"Correct map loaded");
                Check(player.TouchInput.Enabled && player.State.Departure==null && BackendEconomyClient.IsBackendDisabledByCli(),"Airborne touch session stays offline");
                float u=Mathf.Clamp(hud.Size.Y/900,0.65f,1.4f);
                if(mode is not (PendingLaunchMode.TrainingOffline or PendingLaunchMode.FreeFlight))
                {
                    Check(director.ActiveBotCount>0,"Combat mode contains live AI opponents");
                    await FinishAndReplay(flight,director,player,hud,mode);
                }
                Push(new Vector2(hud.Size.X-110*u,60*u));
                Check(GetTree().Paused,"Touch pause before return");
                Push(hud.Size/2+new Vector2(0,280)*u);
                await Lobby();
                Check(!GetTree().Paused,"Returning to lobby unpauses tree");
                UserSettings.ReloadFromDisk();
                Check(UserSettings.SelectedAircraft==selected && UserSettings.MapFor(mode)==map,"Aircraft and mode map survive preference reload");
                GD.Print($"MOBILE LOBBY QA: {selected} / {map} / {mode} PASS");
            }
            GD.Print("MOBILE LOBBY QA PASS — twelve map/mode routes, combat endings, touch replay, lighting and persistence");
            GetTree().Quit();
        }
        catch(Exception ex) { GD.PushError(ex.ToString()); GetTree().Paused=false; GetTree().Quit(1); }
    }
    private async Task FinishAndReplay(Node flight,TrainingDirector director,PlayerAircraft player,MobileFlightHud hud,PendingLaunchMode mode)
    {
        var combat=flight.GetNode<CombatSimulation>("CombatSimulation");
        if(mode==PendingLaunchMode.DominationOffline)
            flight.GetNode<DominationSimulation>("DominationSimulation").ForceScoresAndTimeForTest(10,1,0.01f);
        else if(mode is PendingLaunchMode.TeamDeathmatch or PendingLaunchMode.FreeForAll)
        {
            if(mode==PendingLaunchMode.TeamDeathmatch) director.StartTeamDeathmatchMatch(false,customTargetScore:1);
            else director.StartFreeForAllMatch(false,customTargetScore:1);
            var target=director.SpawnedBots.First(b=>b.TeamId!=player.TeamId);
            target.CombatState.InvulnerableTimer=0;
            combat.ApplyDamageToActor(player.ActorId,target,(target.CombatState.MaxHealth+target.CombatState.MaxShield)*10,
                WeaponKind.Autocannon,target.GlobalPosition);
        }
        else
        {
            player.CombatState.InvulnerableTimer=0;
            combat.ApplyDamageToActor(-1,player,(player.CombatState.MaxHealth+player.CombatState.MaxShield)*10,
                WeaponKind.Environment,player.GlobalPosition);
        }
        for(int i=0;i<30 && !GetTree().Paused;i++) await Frame();
        Check(MobileGameModes.Completed(director.SessionMode) && GetTree().Paused,"Completed match presents a paused touch result screen");
        float u=Mathf.Clamp(hud.Size.Y/900,0.65f,1.4f);
        Push(hud.Size/2-new Vector2(0,25)*u);
        Check(GetTree().Paused,"Completed result cannot resume the finished match");
        Push(hud.Size/2+new Vector2(0,80)*u);
        await Frame();
        Check(!GetTree().Paused && !MobileGameModes.Completed(director.SessionMode) &&
            MobileGameModes.FromSession(director.SessionMode)==mode && player.CombatState.IsAlive,
            "Touch replay restarts the same mode with a living player");
        Check(player.State.Departure==null,"Replay remains airborne on mobile");
        Check(player.CombatState.AllowAutoRespawn==(mode!=PendingLaunchMode.Survival),"Single-life rule is exclusive to Survival");
    }
    private void Touch(MobileLobby lobby,float x,float y)
    {
        Vector2 area=lobby.Size-new Vector2(88,44);
        float scale=Mathf.Min(area.X/1760,area.Y/820);
        Vector2 origin=lobby.Size/2-new Vector2(1760,820)*scale/2;
        Push(origin+new Vector2(x,y)*scale);
    }
    private Vector2 Point(MobileLobby lobby,float x,float y)
    {
        Vector2 area=lobby.Size-new Vector2(88,44);
        float scale=Mathf.Min(area.X/1760,area.Y/820);
        return lobby.Size/2-new Vector2(1760,820)*scale/2+new Vector2(x,y)*scale;
    }
    private async Task Preview(MobileLobby lobby,AircraftClassId selected)
    {
        for(int i=0;i<20;i++) await Frame();
        Check(lobby.Showcase.Visuals.CurrentClassId==selected && lobby.Showcase.Visuals.LoadedMeshCount>0 &&
            lobby.Showcase.Visuals.LocalVisualBounds.HasVolume(),$"Real 3D aircraft loaded: {selected}");
        Check(!lobby.Showcase.Visuals.PreferFlightModel && lobby.Showcase.Visuals.UseHangarMaterials,"Mobile hangar prefers master assets with hangar materials");
        var spec=AircraftCatalog.Get(selected);
        if(spec.HangarModelPath is { } master)
            Check(lobby.Showcase.Visuals.GetActiveMeshRoot()!.SceneFilePath==master,"Actual loaded scene is the master hangar asset");
        Check(NormalsValid(lobby.Showcase.Visuals.GetActiveMeshRoot()!),"Aircraft surfaces have usable lighting normals");
    }
    private bool NormalsValid(Node node)
    {
        if(node is MeshInstance3D mesh && mesh.Mesh!=null)
        for(int surface=0;surface<mesh.Mesh.GetSurfaceCount();surface++)
        {
            var normals=mesh.Mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Normal];
            if(normals.VariantType==Variant.Type.Nil || normals.AsVector3Array().Length==0) return false;
        }
        foreach(Node child in node.GetChildren())
            if(child is not ApexAircraftEffects && !NormalsValid(child)) return false;
        return true;
    }
    private void Push(Vector2 position)
    {
        GetViewport().PushInput(new InputEventScreenTouch{Index=80,Position=position,Pressed=true},true);
        GetViewport().PushInput(new InputEventScreenTouch{Index=80,Position=position,Pressed=false},true);
        Input.FlushBufferedEvents();
    }
    private async Task Lobby()
    {
        for(int i=0;i<120;i++)
        {
            await Frame();
            if(GetTree().CurrentScene?.GetNodeOrNull<MobileLobby>("MobileLobby")!=null) { await Frame(); return; }
        }
        throw new Exception("Mobile lobby did not open");
    }
    private async Task Frame()=>await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
    private static void Check(bool ok,string message) { if(!ok)throw new Exception(message); GD.Print("MOBILE LOBBY QA: "+message); }
}
