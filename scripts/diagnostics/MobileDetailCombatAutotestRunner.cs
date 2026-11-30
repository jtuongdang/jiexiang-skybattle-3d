using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Mobile;
using SkyBattle3D.Modes;

namespace SkyBattle3D.Diagnostics;

public partial class MobileDetailCombatAutotestRunner : Node
{
    public override async void _Ready()
    {
        try
        {
            LaunchContext.QueueOfflineMode(PendingLaunchMode.DominationOffline);
            var scene=GD.Load<PackedScene>("res://scenes/modes/OrbitalDominationScene.tscn").Instantiate();
            AddChild(scene);
            await Frame(); await Frame();
            var player=scene.GetNode<PlayerAircraft>("FalconX");
            var director=scene.GetNode<TrainingDirector>("TrainingDirector");
            var combat=scene.GetNode<CombatSimulation>("CombatSimulation");
            Check(director.ActiveBotCount==7,"4v4 session contains seven AI aircraft");
            var omega = AircraftCatalog.Get(AircraftClassId.Titanclaw);
            foreach(var id in new[]{AircraftClassId.Titanclaw,AircraftClassId.RavagerMidnight,AircraftClassId.RavagerReaperOverlord})
            {
                player.ApplyAircraftClass(id);
                player.ResetToSpawn("Detail combat QA");
                Check(player.CombatState.Titanclaw != null &&
                    player.CombatState.MaxHealth == omega.MaxHealth &&
                    player.CombatState.MaxShield == omega.MaxShield &&
                    player.CombatState.MaxMissileCharges == omega.MaxMissileCharges &&
                    player.Config!.MaxThrottleSpeed == omega.MaxThrottleSpeed &&
                    player.TrainingLaser?.Heavy == omega.TrainingLaser?.Heavy, "Omega flight and combat profile: "+id);
                for(int i=0;i<40;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
                var detail=player.GetNode<MobileFlightDetail>("MobileFlightDetail");
                Check(detail.UsingMaster,"Master active during 4v4 flight: "+id);
                player.SetPhysicsProcess(false);
                player.GlobalTransform=new Transform3D(Basis.Identity,new Vector3(0,1500,0));
                var target=director.SpawnedBots.First(b=>b.TeamId!=player.TeamId && b.CombatState.IsAlive);
                target.SetPhysicsProcess(false);
                target.Velocity=Vector3.Zero;
                target.GlobalTransform=new Transform3D(Basis.Identity,new Vector3(0,1500,-250));
                target.CombatState.Health=target.CombatState.MaxHealth=10000;
                target.CombatState.Shield=0;
                target.CombatState.InvulnerableTimer=0;
                await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
                float health=target.CombatState.Health;
                int shots=player.CombatState.ShotsFired;
                for(int i=0;i<30;i++)
                {
                    player.StepPrimaryWeapon(true,1f/60);
                    await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
                }
                player.StepPrimaryWeapon(false,1f/60);
                Check(target.CombatState.Health<health && player.CombatState.ShotsFired==shots+1,"Laser fires and damages enemy with Master hull: "+id);
                for (int i=0; i<90 && !player.CombatState.HasFullLock; i++)
                    await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
                Check(player.CombatState.HasFullLock && player.CombatState.CandidateTargetId==target.ActorId,
                    "Rocket acquires a real lock: "+id);
                int missiles=player.CombatState.MissilesFired;
                int hits=player.CombatState.MissilesHit;
                Check(combat.TryFireMissile(player.ActorId) && player.CombatState.MissilesFired==missiles+1,
                    "Rocket still launches independently with Master hull: "+id);
                Check(combat.ActiveMissiles.Any(m=>m.OwnerId==player.ActorId),"Live rocket exists in simulation");
                for(int i=0;i<120;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame);
                Check(player.CombatState.MissilesHit>hits,"Rocket reaches its target with Master hull: "+id);
                player.TryActivateReactorAbility(TitanclawAbility.Dominion);
                Check(player.CombatState.Titanclaw?.Timers.Dominion>0,"Q activates the Omega reactor: "+id);
                player.SetPhysicsProcess(true);
                target.SetPhysicsProcess(true);
            }
            player.ApplyAircraftClass(AircraftClassId.ViperR);
            await Frame(); await Frame();
            Check(player.GetNode<MobileFlightDetail>("MobileFlightDetail").MasterRoot==null,
                "Switching to a placeholder aircraft releases the previous Master");
            GD.Print("MOBILE DETAIL COMBAT QA PASS — three Omega hulls, laser damage, rocket lock and hits");
            GetTree().Quit();
        }
        catch(Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
    }
    private async Task Frame()=>await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
    private static void Check(bool ok,string message){if(!ok)throw new Exception(message);GD.Print("MOBILE DETAIL QA: "+message);}
}
