using System.Diagnostics;
using Godot;

namespace SkyBattle3D.Network;

internal sealed partial class MatchSession
{
    private readonly SurvivalEcosystem? _survival;
    private System.Guid? _sentMapEvent;
    private bool _survivalRosterDirty;
    private byte[]? _survivalJoinConfig;
    internal void EnableSurvivalMapControl(string directory) => _survival?.EnableMapControl(directory);

    private void StartOpenSurvival()
    {
        _domSim.StopMatch();
        _combatSim.ResetArena(clearActorStats: true);
        _combatSim.WeaponsEnabled = true;
        GD.Print($"[SURVIVAL] Azure Coast sector ready. Tiers: {_survival?.TierCount}/{SurvivalRules.SupportedTiers}.");
    }

    private void FlushSurvivalRoster()
    {
        if (!_survivalRosterDirty || _serverTick % 6 != 0) return;
        _survivalRosterDirty = false;
        BroadcastReliable(NetProtocol.WriteRoster(BuildRosterArray(), survival: true));
    }

    private bool AllowSurvivalCombatVisual(RoomSlot slot, ServerPlayerAircraft pilot, Vector3 position)
    {
        const float visualRange = 2200f;
        if (pilot.CombatPosition.DistanceSquaredTo(position) > visualRange * visualRange) return false;
        uint window = _serverTick / 6;
        if (slot.CombatVisualWindow != window)
        {
            slot.CombatVisualWindow = window;
            slot.CombatVisualsSent = 0;
        }
        if (slot.CombatVisualsSent >= 12) return false;
        slot.CombatVisualsSent++;
        return true;
    }

    private void LogSlowSurvivalTick(long start, long received, long admitted, long flown, long snapshots, long end)
    {
        GD.Print($"[SURVIVAL SLOW TICK] tick={_serverTick} players={_network.PlayerCount} pending={_network.PendingCount} " +
            $"receive={Stopwatch.GetElapsedTime(start, received).TotalMilliseconds:F1}ms " +
            $"admit={Stopwatch.GetElapsedTime(received, admitted).TotalMilliseconds:F1}ms " +
            $"flight={Stopwatch.GetElapsedTime(admitted, flown).TotalMilliseconds:F1}ms " +
            $"ecosystem={Stopwatch.GetElapsedTime(flown, snapshots).TotalMilliseconds:F1}ms " +
            $"snapshots={Stopwatch.GetElapsedTime(snapshots, end).TotalMilliseconds:F1}ms");
    }

    private void StepOpenSurvival(float dt, int reconnecting)
    {
        if (_survival == null) return;
        _survival.Step(dt, MaxHumanSlots, reconnecting, _network.PendingCount);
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
        peer.Send(1, payload, (int)SnapshotFlags(payload.Length));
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
        if (reliable)
            peer.Send(0, payload, (int)ENetPacketPeer.FlagReliable);
        else
        {
            SendSurvivalPositions(peer, payload);
            return;
        }
        TrackOutbound(payload.Length);
    }
}
