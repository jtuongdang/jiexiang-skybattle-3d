using Microsoft.Extensions.Configuration;
using SkyBattle3D.Api.Services;
using SkyBattle3D.Network;

internal static class PublicRoomDirectoryChecks
{
    internal static void Run()
    {
        var clock = new ManualClock();
        var rooms = new PublicRoomDirectory(clock, new ConfigurationBuilder().Build());
        for (int i = 0; i < 125; i++) Require(rooms.Report(Room(20000 + i)), "register Domination room");

        var endpoints = new RoomEndpoint?[1000];
        Parallel.For(0, endpoints.Length, i => endpoints[i] = rooms.Assign($"pilot-{i}", "Domination", false, null).Endpoint);
        Require(endpoints.All(endpoint => endpoint != null), "1,000 concurrent assignments fit across 125 rooms");
        Require(rooms.GetRooms().All(room => room.Reservations == 8), "parallel assignments respect room capacity");
        Require(rooms.Assign("overflow", "Domination", false, null) == (true, null), "overflow is rejected");
        Require(rooms.Assign("pilot-17", "Domination", false, null).Endpoint == endpoints[17], "retry keeps the same slot");

        var occupied = endpoints[17]!;
        Require(rooms.Report(Room(occupied.Port) with { Pilots = ["pilot-17"] }), "report arrival");
        Require(rooms.GetRooms().Single(room => room.RoomId == occupied.RoomId) is { Players: 1, Reservations: 7 },
            "arrival reconciles its reservation");
        Require(rooms.Assign("pilot-17", "Domination", false, "match").Endpoint == occupied, "resume keeps original room");
        Require(rooms.Assign("overflow", "Domination", false, "match") == (true, null), "resume requires an occupied slot");
        Require(rooms.Assign("pilot-17", "Elimination", false, null) == (false, null), "legacy mode continues direct routing");

        var tickets = new PlayerJoinTickets();
        var grant = new PlayerJoinTickets.Destination(occupied.RoomId, "pilot-17", false, false);
        string token = tickets.Issue("session", grant)!;
        Require(tickets.Redeem(token, Room(29999).RoomId, "falcon_x") == null, "ticket cannot be used at another room");
        Require(tickets.Redeem(token, occupied.RoomId, "cvn01_colossus") == null, "ticket cannot change role");
        Require(tickets.Redeem(token, occupied.RoomId, "falcon_x")?.Room == grant, "correct worker can redeem once");
        Require(tickets.Redeem(token, occupied.RoomId, "falcon_x") == null, "ticket cannot be reused");

        var carrier = Room(30000) with { Mode = "CarrierBattle" };
        Require(rooms.Report(carrier), "register Carrier Battle room");
        Require(rooms.Assign("captain1", carrier.Mode, true, null).Endpoint != null, "first captain");
        Require(rooms.Assign("captain2", carrier.Mode, true, null).Endpoint != null, "second captain");
        Require(rooms.Assign("captain3", carrier.Mode, true, null) == (true, null), "captain capacity respected");
        Require(rooms.Assign("wing", carrier.Mode, false, null).Endpoint != null, "captain reservations keep pilot slots available");

        for (int i = 0; i < 3; i++)
        {
            clock.Advance(9);
            Require(rooms.Report(carrier), "keep carrier worker registered while reservations age");
        }
        Require(rooms.GetRooms().Single().Reservations == 0, "expired reservations and stale rooms release capacity");
        Require(rooms.Assign("late", "Domination", false, null) == (true, null), "stale managed mode does not route to a dead host");
        Require(rooms.Assign("new-captain", carrier.Mode, true, null).Endpoint != null, "expired captain slot can be reused");
        Require(rooms.Report(carrier with { RoomId = Guid.NewGuid().ToString("N") }), "replacement worker on same address registers");
        Require(rooms.GetRooms().Single().RoomId != carrier.RoomId && !rooms.CanRedeem(grant), "endpoint replacement invalidates old holds");

        var survival = Room(30001) with { Mode = "OpenSurvival", Capacity = SurvivalRoomCapacity.Maximum };
        Require(!rooms.Report(survival with { Capacity = SurvivalRoomCapacity.Maximum + 1 }), "reject oversized Survival room");
        Require(rooms.Report(survival), "register Survival at its hard limit");
        var pilots = Enumerable.Range(0, SurvivalRoomCapacity.Maximum).Select(i => $"survival-{i}").ToArray();
        Parallel.ForEach(pilots, pilot =>
            Require(rooms.Assign(pilot, survival.Mode, false, null).Endpoint?.RoomId == survival.RoomId,
                "reserve Survival capacity in one room"));
        Require(rooms.Report(survival with { Pilots = pilots }), "allow all reserved pilots to arrive");
        Require(rooms.Assign("survival-overflow", survival.Mode, false, null) == (true, null), "reject new pilot at capacity");
        Require(rooms.Assign(pilots[0], survival.Mode, false, survival.MatchId).Endpoint?.RoomId == survival.RoomId,
            "reconnect can return to a full Survival room");
        Console.WriteLine("MATCHMAKING QA PASS — 1,000 parallel assignments, role capacity, expiry, ticket scope, resume");
    }

    private static RoomHeartbeat Room(int port) => new(port.ToString("x32"), "Domination", "127.0.0.1", port,
        8, "match", true, [], []);

    private static void Require(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }
}
