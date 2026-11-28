using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;

namespace SkyBattle3D.Diagnostics;

/// <summary>Authenticated, real ENet integration regression for carrier role limits and moving sorties.
/// Run in an isolated scene with --mode carrier --port 28892 --no-bots and a local test API.</summary>
public partial class CarrierBattleAutotestRunner : Node
{
    private sealed record Login(string IssuedPlayerToken);
    private sealed class Pilot(string code, string token, int index) : IDisposable
    {
        private readonly ENetConnection _enet = new();
        private ENetPacketPeer? _peer;
        private uint _sequence;
        internal int Actor = -1;
        internal WorldSnapshotPacket? Snapshot;
        internal bool Rejected;
        internal void Connect() => _peer = _enet.CreateHost(1, 2) == Error.Ok
            ? _enet.ConnectToHost("127.0.0.1", 28892, 2) : throw new Exception("Cannot bind test client");
        internal void Poll()
        {
            if (_peer == null) return;
            while (_enet.Service(0) is { Count: > 1 } ev)
            {
                var kind = (ENetConnection.EventType)(int)ev[0];
                if (kind == ENetConnection.EventType.None) break;
                if (ev[1].Obj is not ENetPacketPeer peer) continue;
                if (kind == ENetConnection.EventType.Connect)
                {
                    peer.Send(0, NetProtocol.WriteHello(NetProtocol.CarrierVersion, $"carrier-test-{index:D4}", $"Crew{index}",
                        playerAccountToken: token, requestedAircraftCode: code, supportsTitanclaw: true, supportsLaser: true),
                        (int)ENetPacketPeer.FlagReliable);
                    _enet.Flush();
                }
                if (kind != ENetConnection.EventType.Receive) continue;
                while (peer.GetAvailablePacketCount() > 0)
                {
                    byte[] bytes = peer.GetPacket();
                    using var reader = new BinaryReader(new MemoryStream(bytes[1..]));
                    switch ((NetMsgType)bytes[0])
                    {
                        case NetMsgType.S2C_Welcome:
                            var welcome = NetProtocol.ReadWelcome(reader);
                            Actor = welcome.ActorId; Snapshot = welcome.Snapshot;
                            break;
                        case NetMsgType.S2C_WorldSnapshot: Snapshot = NetProtocol.ReadSnapshot(reader); break;
                        case NetMsgType.S2C_JoinRejected: Rejected = true; break;
                    }
                }
            }
        }
        internal void Input(float throttle = 0, float pitch = 0, InputButtons buttons = InputButtons.None)
        {
            _peer?.Send(1, NetProtocol.WriteInput(new ClientInputPacket(++_sequence, _sequence, throttle, pitch, 0, 0, buttons)),
                (int)ENetPacketPeer.FlagUnsequenced);
            _enet.Flush();
        }
        internal void TakeOver() { _peer?.Send(0, [(byte)NetMsgType.C2S_RequestCarrierControl], (int)ENetPacketPeer.FlagReliable); _enet.Flush(); }
        public void Dispose() { if (!Rejected) _peer?.PeerDisconnectNow(); _enet.Destroy(); _peer = null; }
    }

    public override async void _Ready()
    {
        Pilot[] pilots = [];
        try
        {
            using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri("http://127.0.0.1:28891") };
            string[] codes = [CarrierDefinition.Code, CarrierDefinition.Code, "astra_s7", "ravager_midnight",
                "vx97_lancer", "xerathon_mk2", "falcon_x", "falcon_x", CarrierDefinition.Code];
            pilots = new Pilot[codes.Length];
            for (int i = 0; i < pilots.Length; i++)
            {
                var response = await http.PostAsJsonAsync("/api/player/session", new { callsign = $"CarrierQA{Time.GetTicksMsec()}{i}" });
                response.EnsureSuccessStatusCode();
                var login = await response.Content.ReadFromJsonAsync<Login>() ?? throw new Exception("No local player session");
                pilots[i] = new Pilot(codes[i], login.IssuedPlayerToken, i);
            }
            Node serverScene = GD.Load<PackedScene>("res://scenes/network/DedicatedServerScene.tscn").Instantiate();
            AddChild(serverScene);
            foreach (var pilot in pilots.Take(8))
            {
                pilot.Connect();
                await Frames(pilots, 15);
            }
            await Frames(pilots, 45);
            Check(pilots.Take(8).All(p => p.Actor >= 10), "All eight authenticated crew joined");
            var sim = serverScene.GetNode<CombatSimulation>("CombatSimulation");
            var carrier = (ServerPlayerAircraft)sim.GetActor(pilots[0].Actor)!;
            var enemy = (ServerPlayerAircraft)sim.GetActor(pilots[1].Actor)!;
            Check(carrier.CombatState.AircraftClass == AircraftClassId.Colossus && enemy.TeamId != carrier.TeamId,
                "Exactly one mother per team");
            Check(pilots.Take(8).All(p => p.Snapshot!.Actors.Count(a => a.CarrierBoarding) == 6), "Six pilots share authoritative deck state");
            pilots[8].Connect();
            await Frames(pilots, 30);
            Check(pilots[8].Rejected, "Third captain rejected");
            var fighter = (ServerPlayerAircraft)sim.GetActor(pilots[2].Actor)!;
            Vector3 relative = carrier.ToLocal(fighter.GlobalPosition);
            float y = carrier.GlobalPosition.Y;
            for (int i = 0; i < 90; i++) { pilots[0].Input(1, 1); await Frames(pilots, 1); }
            GD.Print($"Carrier climb from {y} to {carrier.GlobalPosition.Y}; velocity {carrier.Velocity}; stale inputs {carrier.RejectedStaleOrInvalidPackets}");
            Check(carrier.GlobalPosition.Y > y + 10 && carrier.GlobalPosition.Y < CarrierDefinition.HoverMax + 2, "Mother flies upward");
            Check(carrier.ToLocal(fighter.GlobalPosition).DistanceTo(relative) < .1, "Parked fighter follows moving mother");
            for (int i = 0; i < 270; i++) { pilots[2].Input(buttons: InputButtons.Boost); await Frames(pilots, 1); }
            Check(!fighter.CarrierBoarding && fighter.GlobalPosition.DistanceTo(carrier.GlobalPosition) > 300, "Fighter launches from moving mother");
            fighter.CombatState.InvulnerableTimer = 0;
            sim.ApplyDamageToActor(enemy.ActorId, fighter, 100000, WeaponKind.Laser, fighter.GlobalPosition);
            Check(!fighter.CombatState.IsAlive, "Fighter can be destroyed");
            await Frames(pilots, 420);
            Check(fighter.CombatState.IsAlive && fighter.CarrierBoarding, "Respawn returns fighter to deck");
            enemy.GlobalPosition = carrier.GlobalPosition - carrier.GlobalBasis.Z * 1050;
            enemy.CombatState.InvulnerableTimer = 0;
            float beforeLaser = enemy.CombatState.Health + enemy.CombatState.Shield;
            for (int tick = 0; tick < 90; tick++)
            {
                pilots[0].Input(buttons: InputButtons.FireGun);
                await Frames(pilots, 1);
            }
            Check(enemy.CombatState.Health + enemy.CombatState.Shield < beforeLaser &&
                carrier.OnlineLaserSample.HasValue, "Held laser damages enemy mother");
            pilots[0].Input();
            await Frames(pilots, 5);
            Check(carrier.CombatState.HasFullLock, "Mother naturally locks the enemy mother");
            pilots[0].Input(buttons: InputButtons.FireMissile);
            await Frames(pilots, 5);
            Check(sim.ActiveMissiles.Any(missile => missile.OwnerId == carrier.ActorId &&
                missile.Damage == 2200), "Mother launches an anti-ship torpedo");
            await Frames(pilots, 240);
            Check(carrier.CombatState.MissilesHit > 0, "Anti-ship torpedo hits enemy mother");
            var server = serverScene.GetNode<DedicatedServerNode>("DedicatedServerNode");
            Vector3 motherBefore = carrier.GlobalPosition;
            pilots[0].Dispose();
            await Frames(pilots, 30, 0);
            int oldFighter = pilots[2].Actor;
            pilots[2].TakeOver();
            await Frames(pilots, 45, 0);
            Check(pilots[2].Actor == carrier.ActorId && sim.GetActor(oldFighter) == null, "Teammate takes over uncrewed mother");
            Check(carrier.GlobalPosition.DistanceTo(motherBefore) < 150, "Takeover preserves mother location");
            enemy.CombatState.InvulnerableTimer = 0;
            sim.ApplyDamageToActor(carrier.ActorId, enemy, 1000000, WeaponKind.Laser, enemy.GlobalPosition);
            await Frames(pilots, 5, 0);
            var match = serverScene.GetNode<DominationSimulation>("DominationSimulation");
            Check(match.Outcome == MatchOutcome.BlueVictory, "Destroyed enemy mother ends match");
            GD.Print("CARRIER QA PASSED: 8 ENet crew, roles, boarding sync, flight, launch, fighter damage/respawn, takeover, victory.");
            foreach (var pilot in pilots.Skip(1)) pilot.Dispose();
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private async Task Frames(Pilot[] pilots, int count, int skip = -1)
    {
        for (int i = 0; i < count; i++)
        {
            for (int index = 0; index < pilots.Length; index++) if (index != skip) pilots[index]?.Poll();
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
    }
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        GD.Print($"CARRIER QA: {message}");
    }
}
