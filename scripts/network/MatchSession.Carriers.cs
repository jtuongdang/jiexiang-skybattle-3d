using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

internal sealed partial class MatchSession
{
    private sealed class CarrierSortie
    {
        internal bool Docked = true;
        internal float LaunchAge = -1;
    }

    private readonly Dictionary<int, CarrierSortie> _carrierSorties = new();

    private int ChooseCarrierSlot(bool captain)
    {
        var teams = new[] { 0, 4 }.OrderBy(start => _slots.Skip(start).Take(4).Count(slot => slot.HasHuman));
        foreach (int start in teams)
            for (int index = captain ? start : start + 1; index < (captain ? start + 1 : start + 4); index++)
                if (!_slots[index].HasHuman) return index;
        return -1;
    }

    private void ResetCarriers()
    {
        _carrierSorties.Clear();
        foreach (int index in new[] { 0, 4 })
        {
            RoomSlot slot = _slots[index];
            if (slot.HumanAircraft == null)
            {
                var carrier = new ServerPlayerAircraft { Name = $"CarrierTeam{slot.TeamId}", SupportsOnlineLaser = true };
                carrier.CustomSpawnLocator = body => CarrierSpawn(body.TeamId);
                _node.AddChild(carrier);
                carrier.Initialize(_combatSim!, index, slot.ActorId, slot.TeamId, "Colossus · chờ chỉ huy", "",
                    AircraftClassId.Colossus);
                slot.HumanAircraft = carrier;
            }
            slot.ApprovedClass = AircraftClassId.Colossus;
            slot.Callsign = slot.HasHuman ? slot.Callsign : "Colossus · chờ chỉ huy";
            slot.HumanAircraft.ApplyAircraftSpec(_lockedMatchConfig.Get(AircraftClassId.Colossus));
            slot.HumanAircraft.CombatState.AllowAutoRespawn = false;
            slot.HumanAircraft.ResetToTeamSpawn();
        }
    }

    private Transform3D CarrierSpawn(int team) => new(
        Basis.LookingAt(team == 1 ? Vector3.Right : Vector3.Left, Vector3.Up),
        IsOrbital ? new Vector3(team == 1 ? -2400 : 2400, 560, 0)
            : new Vector3(team == 1 ? -2400 : 2400, 90, -1700));

    private void ConfigureCarrierPilot(ServerPlayerAircraft pilot)
    {
        pilot.AllowManualReset = false;
        pilot.CarrierFlightStep = StepCarrierPilot;
        pilot.CustomSpawnLocator = body =>
        {
            BoardCarrierPilot(body);
            return body.GlobalTransform;
        };
    }

    private void BoardCarrierPilot(ServerPlayerAircraft pilot)
    {
        if (pilot.SlotIndex % 4 == 0) return;
        _carrierSorties[pilot.ActorId] = new CarrierSortie();
        pilot.CarrierBoarding = true;
        pilot.Flight.Departure = null;
        StepCarrierPilot(pilot, 1f / 60, InputButtons.None);
    }

    private bool StepCarrierPilot(ServerPlayerAircraft pilot, float dt, InputButtons buttons)
    {
        if (!_carrierSorties.TryGetValue(pilot.ActorId, out var sortie)) return false;
        var mother = _slots[pilot.TeamId == 1 ? 0 : 4].HumanAircraft;
        if (mother == null || !mother.CombatState.IsAlive)
        {
            pilot.CarrierBoarding = false;
            pilot.CollisionMask = CombatSimulation.FlightCollisionMask;
            pilot.CombatState.AllowAutoRespawn = false;
            _carrierSorties.Remove(pilot.ActorId);
            if (sortie.Docked) _combatSim!.ApplyDamageToActor(mother?.ActorId ?? -1, pilot,
                pilot.CombatState.MaxHealth + pilot.CombatState.MaxShield, WeaponKind.Environment, pilot.GlobalPosition);
            return true;
        }
        // Three starboard bays match the GLB Bay_1_*_Dock_1 anchors. Launch exits the side opening.
        int lane = pilot.SlotIndex % 4 - 1;
        float bayZ = lane switch { 0 => -347, 1 => -87, _ => 223 };
        var local = new Vector3(141, -34, bayZ) * CarrierDefinition.Scale;
        Basis launchBasis = new(Vector3.Up, -Mathf.Pi / 2);
        if (sortie.Docked && (buttons & InputButtons.Boost) != 0)
        {
            sortie.Docked = false;
            sortie.LaunchAge = 0;
            pilot.CombatState.InvulnerableTimer = Math.Max(pilot.CombatState.InvulnerableTimer, 4.3f);
        }
        if (sortie.Docked || sortie.LaunchAge < 4)
        {
            if (!sortie.Docked)
            {
                sortie.LaunchAge += dt;
                local.X += 45 * sortie.LaunchAge * sortie.LaunchAge;
                local.Y += 14 * sortie.LaunchAge * sortie.LaunchAge;
            }
            pilot.GlobalTransform = mother.GlobalTransform * new Transform3D(launchBasis, local);
            pilot.Velocity = mother.Velocity + mother.GlobalBasis.X * (sortie.Docked ? 0 : 90 * sortie.LaunchAge)
                + Vector3.Up * (sortie.Docked ? 0 : 28 * sortie.LaunchAge);
            pilot.Flight.Velocity = pilot.Velocity;
            pilot.Flight.CurrentSpeed = pilot.Velocity.Length();
            pilot.CarrierBoarding = true;
            // The parent carrier hull encloses the deck, so deck passengers use authoritative positioning.
            pilot.CollisionMask = 0;
            return true;
        }
        pilot.CollisionMask = CombatSimulation.FlightCollisionMask;
        pilot.CarrierBoarding = false;
        _carrierSorties.Remove(pilot.ActorId);
        return false;
    }

    private void AttachCarrierCaptain(RoomSlot slot, ENetPacketPeer peer, string callsign, string session,
        string account, ServerJoinVerification verification)
    {
        slot.Peer = peer;
        slot.Callsign = callsign;
        slot.SessionToken = session;
        slot.PlayerAccountToken = account;
        slot.VerifiedPlayerId = verification.PlayerId;
        slot.HumanAircraft!.DisplayName = callsign;
        slot.HumanAircraft.PlayerAccountToken = account;
        slot.HumanAircraft.VerifiedPlayerId = verification.PlayerId;
        slot.HumanAircraft.ResetInputSequence();
        _network.BindPeer(peer, slot.SlotIndex);
        _tokenLastSlot[session] = slot.SlotIndex;
        _humanActorIds.Add(slot.ActorId);
        _peakHumans = Math.Max(_peakHumans, _network.PlayerCount);
        SendWelcomeToSlot(peer, slot);
        BroadcastRoster();
        BroadcastReliable(NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, BuildSlotClassPairs()));
    }

    private void ReleaseCarrierCaptain(RoomSlot slot)
    {
        _humanActorIds.Remove(slot.ActorId);
        slot.Peer = null;
        slot.HumanAircraft!.PlayerAccountToken = "";
        slot.HumanAircraft.VerifiedPlayerId = null;
        slot.HumanAircraft.DisplayName = "Colossus · chờ chỉ huy";
        slot.VerifiedPlayerId = null;
        slot.PlayerAccountToken = "";
        slot.Callsign = "Colossus · chờ chỉ huy";
        slot.HumanAircraft!.ResetInputSequence();
        BroadcastRoster();
    }

    private void TryTransferCarrierControl(ENetPacketPeer peer)
    {
        if (!_network.TryGetSlot(peer, out int from) || from % 4 == 0) return;
        RoomSlot pilot = _slots[from];
        RoomSlot captain = _slots[pilot.TeamId == 1 ? 0 : 4];
        if (captain.HasHuman || captain.HumanAircraft?.CombatState.IsAlive != true) return;
        var verification = new ServerJoinVerification(pilot.VerifiedPlayerId, AircraftClassId.Colossus,
            CarrierDefinition.Code, false, "Team carrier takeover", LockedConfigVersion);
        string callsign = pilot.Callsign, session = pilot.SessionToken, account = pilot.PlayerAccountToken;
        _carrierSorties.Remove(pilot.ActorId);
        HandlePeerDisconnected(peer, "tiếp quản chiến hạm");
        AttachCarrierCaptain(captain, peer, callsign, session, account, verification);
    }
}
