using System.Collections.Generic;
using System.IO;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

internal sealed partial class MatchSession
{
    // These per-observer limits also apply when everyone gathers around one ship.
    private const int SurvivalNearestActors = 7;
    private const int SurvivalRotatedActors = 5;
    private const int SurvivalVisibleMissiles = 8;
    private const int SurvivalVisibleLasers = 3;
    private const float SurvivalRangeSquared = SurvivalProtocol.CombatInterestRadius * SurvivalProtocol.CombatInterestRadius;
    private readonly SpatialBuckets<MissileNetState> _survivalMissiles = new(1024f);
    private readonly List<(int Index, float Priority)> _survivalRanked = new();
    private readonly WorldSnapshotPacket _survivalPeerSnapshot = new();
    private readonly MemoryStream _survivalSnapshotStream = new(2048);

    private void BroadcastSurvivalSnapshots(WorldSnapshotPacket full)
    {
        _replicatedActors.Reset();
        _survivalMissiles.Reset();
        foreach (ActorNetState actor in full.Actors) _replicatedActors.Add(actor, actor.Position);
        foreach (MissileNetState missile in full.Missiles) _survivalMissiles.Add(missile, missile.Position);

        WorldSnapshotPacket snapshot = _survivalPeerSnapshot;
        snapshot.ServerTick = full.ServerTick;
        snapshot.Outcome = full.Outcome;
        snapshot.RocketCatalogVersion = full.RocketCatalogVersion;
        Vector3 range = Vector3.One * SurvivalProtocol.CombatInterestRadius;

        foreach (var (peer, slotIndex) in _network.Routes)
        {
            if (_slots[slotIndex].HumanAircraft is not { } pilot) continue;
            Vector3 origin = pilot.CombatPosition;
            Vector3 min = origin - range, max = origin + range;
            snapshot.Actors.Clear();
            _replicatedActors.Collect(min, max, _replicationCandidates);
            _survivalRanked.Clear();
            foreach (int index in _replicationCandidates)
            {
                ActorNetState actor = _replicatedActors[index];
                float distance = origin.DistanceSquaredTo(actor.Position);
                if (actor.ActorId == pilot.ActorId || (actor.ActorId == pilot.CombatState.CandidateTargetId && distance <= SurvivalRangeSquared))
                    snapshot.Actors.Add(actor);
                else if (distance <= SurvivalRangeSquared)
                    _survivalRanked.Add((index, distance));
            }
            SortSurvivalCandidates();
            int closest = System.Math.Min(SurvivalNearestActors, _survivalRanked.Count);
            for (int n = 0; n < closest; n++)
                snapshot.Actors.Add(_replicatedActors[_survivalRanked[n].Index]);

            // Cycle through the rest of the nearby contacts to keep a dense fight visible.
            int remaining = _survivalRanked.Count - closest;
            if (remaining > 0)
            {
                int start = (int)((_snapshotSeq * SurvivalRotatedActors + (uint)slotIndex) % (uint)remaining);
                for (int n = 0; n < System.Math.Min(SurvivalRotatedActors, remaining); n++)
                    snapshot.Actors.Add(_replicatedActors[_survivalRanked[closest + (start + n) % remaining].Index]);
            }

            snapshot.Missiles.Clear();
            _survivalMissiles.Collect(min, max, _replicationCandidates);
            _survivalRanked.Clear();
            foreach (int index in _replicationCandidates)
            {
                MissileNetState missile = _survivalMissiles[index];
                float distance = origin.DistanceSquaredTo(missile.Position);
                if (distance <= SurvivalRangeSquared)
                    _survivalRanked.Add((index, missile.TargetActorId == pilot.ActorId ? distance - SurvivalRangeSquared : distance));
            }
            SortSurvivalCandidates();
            for (int n = 0; n < System.Math.Min(SurvivalVisibleMissiles, _survivalRanked.Count); n++)
                snapshot.Missiles.Add(_survivalMissiles[_survivalRanked[n].Index]);

            snapshot.Lasers.Clear();
            _survivalRanked.Clear();
            for (int index = 0; index < full.Lasers.Count; index++)
            {
                LaserBeamSample beam = full.Lasers[index];
                Vector3 span = beam.Endpoint - beam.Origin;
                float along = Mathf.Clamp((origin - beam.Origin).Dot(span) / Mathf.Max(1f, span.LengthSquared()), 0f, 1f);
                float distance = (beam.Origin + span * along).DistanceSquaredTo(origin);
                if (beam.ActorId == pilot.ActorId || distance <= SurvivalRangeSquared)
                    _survivalRanked.Add((index, beam.ActorId == pilot.ActorId ? -1f : distance));
            }
            SortSurvivalCandidates();
            for (int n = 0; n < System.Math.Min(SurvivalVisibleLasers, _survivalRanked.Count); n++)
                snapshot.Lasers.Add(full.Lasers[_survivalRanked[n].Index]);

            byte[] bytes = NetProtocol.WriteSnapshot(_survivalSnapshotStream, snapshot, survival: true);
            peer.Send(1, bytes, (int)SnapshotFlags(bytes.Length));
            TrackOutbound(bytes.Length, snapshotPackets: 1);
        }
        _network.Flush();
    }

    private void SortSurvivalCandidates() => _survivalRanked.Sort(static (a, b) =>
    {
        int priority = a.Priority.CompareTo(b.Priority);
        return priority != 0 ? priority : a.Index.CompareTo(b.Index);
    });
}
