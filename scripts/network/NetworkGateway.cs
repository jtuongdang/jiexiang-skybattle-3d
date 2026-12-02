using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace SkyBattle3D.Network;

internal sealed record PendingJoin(string SessionToken, string Callsign, string PlayerAccountToken,
    string RoomCode, bool SupportsLaser, string? ResumeMatchId, bool AllowGuest,
    Task<ServerJoinVerification> Verification);

/// <summary>Owns the worker's ENet listener and connection-to-slot routes.</summary>
internal sealed class NetworkGateway : IDisposable
{
    private const int MaxEventsPerTick = 512;
    private const int MaxPacketsPerTick = 512;
    private const int SurvivalPendingJoins = 32;
    private const int SurvivalResumeReserve = 8;
    private ENetConnection? _host;
    private readonly Dictionary<ENetPacketPeer, int> _routes = new();
    private readonly Dictionary<ENetPacketPeer, ulong> _deadlines = new();
    private readonly Dictionary<ENetPacketPeer, PendingJoin> _joins = new();
    private readonly Queue<ENetPacketPeer> _readablePeers = new();
    private readonly HashSet<ENetPacketPeer> _readableSet = new();

    internal int PlayerCount => _routes.Count;
    internal int PendingCount => _deadlines.Count;
    internal IEnumerable<ENetPacketPeer> Peers => _routes.Keys;
    internal IEnumerable<KeyValuePair<ENetPacketPeer, int>> Routes => _routes;
    internal bool IsBound => _host != null;

    internal Error Bind(string address, int port, int capacity)
    {
        var host = new ENetConnection();
        Error error = host.CreateHostBound(address, port, maxPeers: capacity, maxChannels: 2);
        if (error == Error.Ok) _host = host;
        else host.Dispose();
        return error;
    }

    internal void BindPeer(ENetPacketPeer peer, int slot) => _routes[peer] = slot;
    internal void Unbind(ENetPacketPeer peer) => _routes.Remove(peer);
    internal bool HasRoute(ENetPacketPeer peer) => _routes.ContainsKey(peer);
    internal bool TryGetSlot(ENetPacketPeer peer, out int slot) => _routes.TryGetValue(peer, out slot);

    internal bool IsJoining(ENetPacketPeer peer) => _joins.ContainsKey(peer);
    internal bool CanQueueSurvivalJoin(bool resume) =>
        _joins.Count < SurvivalPendingJoins - (resume ? 0 : SurvivalResumeReserve);

    internal void ClearHandshake(ENetPacketPeer peer)
    {
        _deadlines.Remove(peer);
        _joins.Remove(peer);
    }

    internal void QueueJoin(ENetPacketPeer peer, PendingJoin join, ulong now)
    {
        _deadlines[peer] = now + 10_000;
        _joins.Add(peer, join);
    }

    internal void Poll(AzureServerOperations? operations, bool trackHandshakes,
        Action<ENetPacketPeer, byte[]> onPacket, Action<ENetPacketPeer, string, bool> onDisconnect)
    {
        if (_host is not { } host) return;
        for (int i = 0; i < MaxEventsPerTick; i++)
        {
            Godot.Collections.Array received = host.Service(0);
            if (received.Count == 0) break;
            var type = (ENetConnection.EventType)(int)received[0];
            if (type == ENetConnection.EventType.None) break;
            if (received[1].Obj is not ENetPacketPeer peer) continue;

            switch (type)
            {
                case ENetConnection.EventType.Connect:
                    if (operations != null || trackHandshakes)
                    {
                        ulong now = Time.GetTicksMsec();
                        _deadlines[peer] = now + 10_000;
                        operations?.NoteConnection(now);
                    }
                    peer.SetTimeout(16, 4000, 10000);
                    peer.PingInterval(500);
                    break;
                case ENetConnection.EventType.Disconnect:
                    _readableSet.Remove(peer);
                    bool intentional = received[2].AsInt32() == NetProtocol.IntentionalLeave;
                    onDisconnect(peer, intentional ? "explicit leave" : "peer disconnected", !intentional);
                    break;
                case ENetConnection.EventType.Receive:
                    if (_readableSet.Add(peer)) _readablePeers.Enqueue(peer);
                    break;
            }
        }

        // Take one packet per peer per turn, retaining overflow for the next simulation tick.
        int processed = 0;
        while (processed < MaxPacketsPerTick && _readablePeers.TryDequeue(out var ready))
        {
            if (!_readableSet.Remove(ready) || ready.GetAvailablePacketCount() == 0) continue;
            byte[] raw = ready.GetPacket();
            processed++;
            if (raw.Length > 0) onPacket(ready, raw);
            if (ready.GetAvailablePacketCount() > 0 && _readableSet.Add(ready)) _readablePeers.Enqueue(ready);
        }
    }

    internal void CompletePendingJoins(Func<PendingJoin, bool> canAdmit,
        Action<ENetPacketPeer, PendingJoin, ServerJoinVerification> admit, bool survival)
    {
        if (_joins.Count == 0) return;
        var ready = _joins.Where(entry => entry.Value.Verification.IsCompleted);
        if (survival) ready = ready.OrderByDescending(entry => !string.IsNullOrEmpty(entry.Value.ResumeMatchId));
        foreach (var (peer, join) in ready.Take(survival ? 2 : 4).ToArray())
        {
            ClearHandshake(peer);
            if (peer.GetState() != ENetPacketPeer.PeerState.Connected) continue;
            if (!join.Verification.IsCompletedSuccessfully || !canAdmit(join))
            {
                peer.Send(0, NetProtocol.WriteJoinRejected("Không thể xác nhận phòng. Hãy thử lại."),
                    (int)ENetPacketPeer.FlagReliable);
                peer.PeerDisconnectLater(1);
                continue;
            }
            admit(peer, join, join.Verification.Result);
        }
    }

    internal void ExpireHandshakes(ulong now)
    {
        List<ENetPacketPeer>? expired = null;
        foreach (var (peer, deadline) in _deadlines)
            if (now >= deadline) (expired ??= new()).Add(peer);
        if (expired == null) return;
        foreach (var peer in expired)
        {
            ClearHandshake(peer);
            // Keep peer removal on the normal ENet disconnect event path.
            peer.PeerDisconnect(0);
        }
    }

    internal void Flush() => _host?.Flush();

    internal void Broadcast(int channel, byte[] payload, ulong flags, bool admittedOnly)
    {
        if (_host is not { } host) return;
        if (admittedOnly)
        {
            foreach (var peer in _routes.Keys) peer.Send(channel, payload, (int)flags);
        }
        else host.Broadcast(channel, payload, (int)flags);
        host.Flush();
    }

    public void Dispose()
    {
        _host?.Destroy();
        _host?.Dispose();
        _host = null;
        _routes.Clear();
        _deadlines.Clear();
        _joins.Clear();
        _readablePeers.Clear();
        _readableSet.Clear();
    }
}
