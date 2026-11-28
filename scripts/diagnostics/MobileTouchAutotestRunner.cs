using System;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Mobile;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.Rockets;
using SkyBattle3D.Camera;
namespace SkyBattle3D.Diagnostics;

/// <summary>Run via the diagnostic scene with --mobile-playtest and an isolated --settings-file.</summary>
public partial class MobileTouchAutotestRunner : Node
{
    private MobileFlightHud _hud = null!;
    private PlayerAircraft _player = null!;
    public override async void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        try
        {
            Check(MobilePlatform.IsPlaytest && BackendEconomyClient.IsBackendDisabledByCli(), "Prototype is offline only");
            UserSettings.SetSelectedAircraft(AircraftClassId.FalconX,save:false);
            Input.EmulateMouseFromTouch = false;
            Input.EmulateTouchFromMouse = false;
            Input.MouseMode = Input.MouseModeEnum.Visible;
            Node scene = GD.Load<PackedScene>("res://scenes/modes/TrainingScene.tscn").Instantiate();
            AddChild(scene);
            await Frame(); await Frame();
            _player = scene.GetNode<PlayerAircraft>("FalconX");
            _hud = scene.GetNode<MobileFlightHud>("FlightHud/MobileControls");
            var director = scene.GetNode<TrainingDirector>("TrainingDirector");
            Check(director.SessionMode == GameSessionMode.TrainingActive && _player.State.Departure == null, "Starts airborne in Training");
            Check(Input.MouseMode == Input.MouseModeEnum.Visible && _player.TouchInput.Enabled, "Touch input does not capture mouse");
            Vector2 size=_hud.Size;
            float u=Mathf.Clamp(size.Y/900,0.65f,1.4f);
            Vector2 stick=new(194*u,size.Y-172*u);
            Vector2 fire=size-new Vector2(140,130)*u;
            Vector2 boost=size-new Vector2(310,85)*u;
            Vector2 rocket=size-new Vector2(140,260)*u;
            Vector2 shield=size-new Vector2(140,365)*u;
            Vector2 pause=new(size.X-110*u,60*u);
            Touch(1,stick+new Vector2(55,-42)*u,true);
            Touch(2,fire,true); Touch(3,boost,true);
            Check(_player.TouchInput.Aim.X>0.2f && _player.TouchInput.Aim.Y< -0.2f && _player.TouchInput.Primary && _player.TouchInput.Boost, $"Three fingers steer, fire and boost together (viewport={size}, aim={_player.TouchInput.Aim}, fire={_player.TouchInput.Primary}, boost={_player.TouchInput.Boost})");
            FlightInputSample sample=_player.SampleCurrentFlightInput(1f/60);
            Check(sample.PitchInput>0 && sample.YawInput>0 && sample.BoostHeld,"Touch axes reach flight simulation");
            var camera = scene.GetNode<ChaseCamera>("ChaseCameraRig");
            Vector2 swipeStart = size * new Vector2(0.65f,0.38f);
            Vector2 steering = _player.TouchInput.StickAim;
            Touch(20,swipeStart,true);
            Drag(20,swipeStart + new Vector2(90,-50)*u);
            Check(_player.TouchInput.StickAim==steering && _player.TouchInput.Aim.X>steering.X &&
                _player.TouchInput.Aim.Y<steering.Y && _player.TouchInput.Primary && _player.TouchInput.Boost,
                "Right swipe adds aircraft steering while left stick, fire and boost stay held");
            Drag(20,rocket);
            Check(!_player.TouchInput.ConsumeMissile(),"Swipe finger crossing rocket never fires a rocket");
            Drag(20,swipeStart-new Vector2(0,10000));
            Check(_player.TouchInput.Aim.Length()<=1.0001f,"Combined steering is bounded");
            Touch(20,swipeStart,false,true);
            Check(_player.TouchInput.SwipeAim==Vector2.Zero && _player.TouchInput.Aim==steering &&
                _player.TouchInput.Primary,"Cancel right swipe preserves left steering and fire");
            Touch(2,fire,false);
            Check(!_player.TouchInput.Primary && _player.TouchInput.Boost && _player.TouchInput.Aim.X>0,"Release one finger preserves other inputs");
            Touch(2,fire,true);
            _hud.GetViewport().PushInput(new InputEventScreenDrag { Index=2,Position=size/2 }, true);
            Input.FlushBufferedEvents();
            Check(!_player.TouchInput.Primary && _player.TouchInput.Boost,"Dragging off fire releases only fire");
            Touch(4,rocket,true);
            Check(_player.TouchInput.ConsumeMissile() && !_player.TouchInput.ConsumeMissile(),"Rocket is a one-shot press");
            Touch(5,shield,true);
            Check(_player.TouchInput.ConsumeAbility() && !_player.TouchInput.ConsumeAbility(),"Shield is a one-shot press");
            Touch(1,stick,false,true);
            Check(_player.TouchInput.Aim==Vector2.Zero,"Cancelled joystick touch returns to center");
            Touch(6,pause,true);
            Check(GetTree().Paused && !_player.TouchInput.Primary && !_player.TouchInput.Boost && _player.GameplayOverlayBlockingInput && _player.TouchInput.Aim==Vector2.Zero,"Pause clears all steering and pauses simulation");
            Touch(7,size/2-new Vector2(0,25)*u,true);
            Check(!GetTree().Paused && !_player.GameplayOverlayBlockingInput,"Touch resumes paused game");
            Touch(8,fire,true);
            _hud.Notification((int)NotificationApplicationFocusOut);
            Check(GetTree().Paused && !_player.TouchInput.Primary,"Backgrounding clears touches and pauses");
            Touch(9,size/2+new Vector2(0,80)*u,true);
            Check(!GetTree().Paused && director.SessionMode==GameSessionMode.TrainingActive && _player.State.Departure==null,"Restart starts clean airborne Training");
            Touch(10,pause,true);
            Touch(11,size/2+new Vector2(0,180)*u,true);
            Check(director.SessionMode==GameSessionMode.FreeFlight && !GetTree().Paused,"Free Flight is accessible from the touch menu");
            int shots = _player.CombatState.ShotsFired;
            Touch(12,fire,true);
            for(int i=0;i<8;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
            Touch(12,fire,false);
            Check(_player.CombatState.ShotsFired>shots,"Touch primary trigger fires the actual weapon");
            foreach (var (travel, expected) in new[] {
                (new Vector2(110,0),Vector2.Right), (new Vector2(-110,0),Vector2.Left),
                (new Vector2(0,-110),Vector2.Up), (new Vector2(0,110),Vector2.Down) })
            {
                _player.ResetToSpawn("Swipe heading QA");
                Touch(21,swipeStart,true);
                Drag(21,swipeStart+travel*u);
                var input=_player.SampleCurrentFlightInput(1f/60);
                Check(Mathf.Abs(travel.X)>0 ? input.YawInput*expected.X>0.1f : input.PitchInput*-expected.Y>0.1f,
                    $"Right swipe {expected} reaches aircraft pitch/yaw input");
                Vector3 before=-_player.GlobalBasis.Z;
                Vector3 cameraBefore=-camera.GlobalBasis.Z;
                for(int i=0;i<24;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
                Vector3 after=-_player.GlobalBasis.Z;
                Check(before.AngleTo(after)>0.025f && cameraBefore.AngleTo(-camera.GlobalBasis.Z)>0.01f,
                    $"Right swipe {expected} turns actual aircraft and follow camera");
                Check(travel.X!=0 ? (after.X-before.X)*expected.X>0.01f : (after.Y-before.Y)*-expected.Y>0.01f,
                    $"Aircraft moves in the requested {expected} direction");
                Basis releasedHeading=_player.GlobalBasis;
                Touch(21,swipeStart,false);
                Check(_player.TouchInput.Aim==Vector2.Zero && _player.GlobalBasis==releasedHeading,
                    "Release stops steering input without snapping flight heading back");
            }
            _player.ResetToSpawn("Dual steering QA");
            Touch(21,swipeStart,true); Drag(21,swipeStart+new Vector2(100,0)*u);
            Touch(22,stick+new Vector2(0,-50)*u,true);
            Touch(22,stick,false);
            Check(_player.TouchInput.SwipeAim.X>0 && _player.TouchInput.Aim.X>0 && _player.TouchInput.StickAim==Vector2.Zero,
                "Releasing left joystick preserves active right steering");
            _player.ResetToSpawn("Mobile steering QA reset");
            Check(_player.TouchInput.Aim==Vector2.Zero && !_player.TouchInput.Primary,"Respawn clears both steering sources");
            Touch(21,swipeStart,false);
            var catalog=RocketCatalog.Parse(Godot.FileAccess.GetFileAsString("res://assets/rockets/catalog.json"));
            Check(catalog is { Rockets.Length: >0 } && RocketCatalog.Parse(catalog.Serialize())!=null,"Rocket catalog uses generated JSON metadata");
            await Frame();
            GD.Print("MOBILE TOUCH QA PASS — multi-touch, axes, edge triggers, cancellation, pause, background and restart");
            GetTree().Quit();
        }
        catch(Exception ex) { GD.PushError(ex.ToString()); GetTree().Paused=false; GetTree().Quit(1); }
    }
    private void Touch(int id,Vector2 position,bool pressed,bool cancelled=false)
    {
        _hud.GetViewport().PushInput(new InputEventScreenTouch { Index=id,Position=position,Pressed=pressed,Canceled=cancelled }, true);
        Input.FlushBufferedEvents();
    }
    private async Task Frame()=>await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
    private void Drag(int id, Vector2 position)
    {
        _hud.GetViewport().PushInput(new InputEventScreenDrag { Index=id, Position=position }, true);
        Input.FlushBufferedEvents();
    }
    private static void Check(bool success,string message){if(!success)throw new Exception(message);GD.Print("MOBILE QA: "+message);}
}
