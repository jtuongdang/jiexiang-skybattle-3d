using Godot;

namespace SkyBattle3D.Network;

internal sealed partial class MatchSession
{
    private readonly SurvivalEcosystem? _survival;
    private System.Guid? _sentMapEvent;
    internal void EnableSurvivalMapControl(string directory) => _survival?.EnableMapControl(directory);

    private void StartOpenSurvival()
    {
        _domSim.StopMatch();
        _combatSim.ResetArena(clearActorStats: true);
        _combatSim.WeaponsEnabled = true;
        GD.Print($"[SURVIVAL] Azure Coast sector ready. Tiers: {_survival?.TierCount}/{SurvivalRules.SupportedTiers}.");
    }

    private void StepOpenSurvival(float dt)
    {
        if (_survival == null) return;
        _survival.Step(dt);
        bool changed = StepCarrierDefense(dt);
        foreach (RoomSlot slot in _slots)
        {
            if (slot.HumanAircraft is not { } pilot || !pilot.CombatState.IsAlive) continue;
            byte tier = _survival.TierFor(slot.ActorId);
            if (_survival.AppliedTierFor(slot.ActorId) == tier) continue;
            pilot.SetSurvivalLevel(tier);
            _survival.SetPilotTier(slot.ActorId, tier);
            changed = true;
            GD.Print($"[SURVIVAL] Actor {slot.ActorId} reached tier {tier}.");
        }
        bool sendWorld = changed || _serverTick % 15 == 0;
        bool sendScouts = _serverTick % 6 == 0;
        var raid = _survival.MapEvent;
        if (_sentMapEvent != raid?.Id)
        {
            _sentMapEvent = raid?.Id;
            BroadcastReliable(SurvivalProtocol.WriteHotspot(raid));
        }
        if (!sendWorld && !sendScouts) return;
        if (sendWorld) _survival.UpdateShipSnapshots(_dockedEscortMasks);
        foreach (RoomSlot slot in _slots)
        {
            if (slot.Peer is not { } peer || slot.HumanAircraft is not { } pilot) continue;
            if (sendWorld) SendSurvivalWorld(peer, slot, reliable: changed);
            if (sendScouts)
            {
                SendSurvivalPositions(peer, _survival.ScoutSnapshot(_serverTick, pilot.CombatPosition));
                SendSurvivalPositions(peer, _survival.BotSnapshot(_serverTick, pilot.CombatPosition));
            }
        }
    }

    private void SendSurvivalPositions(ENetPacketPeer peer, byte[] payload)
    {
        var flags = payload.Length > 1100 ? ENetPacketPeer.FlagUnreliableFragment : ENetPacketPeer.FlagUnsequenced;
        peer.Send(1, payload, (int)flags);
        TrackOutbound(payload.Length);
    }

    private void SendCurrentHotspot(ENetPacketPeer peer)
    {
        if (_survival?.MapEvent is not { } raid) return;
        byte[] payload = SurvivalProtocol.WriteHotspot(raid);
        peer.Send(0, payload, (int)ENetPacketPeer.FlagReliable);
        TrackOutbound(payload.Length);
    }

    private void SendSurvivalWorld(ENetPacketPeer peer, RoomSlot slot, bool reliable)
    {
        if (_survival == null || slot.HumanAircraft is not { } pilot) return;
        byte[] payload = SurvivalProtocol.Write(_survival.Snapshot(_serverTick, pilot, _network.PlayerCount));
        peer.Send(reliable ? 0 : 1, payload, (int)(reliable ? ENetPacketPeer.FlagReliable : ENetPacketPeer.FlagUnsequenced));
        TrackOutbound(payload.Length);
    }
}
