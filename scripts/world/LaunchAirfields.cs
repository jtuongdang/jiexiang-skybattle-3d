using Godot;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;

namespace SkyBattle3D.World;

/// <summary>Matched launch sites on either side of the combat area. Slot assignments are deterministic.</summary>
internal static class LaunchAirfields
{
    internal const int AirfieldCount = 8;
    internal const int LanesPerAirfield = 8;
    internal const float DeckLength = 520;
    internal const float StripWidth = 94;
    internal const float StripOffset = 54;
    internal const float DeckCenterY = 6.2f;

    internal readonly record struct Site(string Name, Vector3 Center, Basis Basis);

    // West/east partners are mirrored so both teams have the same initial flight distances.
    internal static readonly Site[] Sites =
    {
        Create("Tây", -1720, -1180),
        Create("Đông", 1720, -1180),
        Create("Tây Bắc", -1490, -2590),
        Create("Đông Bắc", 1490, -2590),
        Create("Tây Nam", -800, 580),
        Create("Đông Nam", 800, 580),
        Create("Tây Nam Ngoài", -1480, -180),
        Create("Đông Nam Ngoài", 1480, -180)
    };

    // Alternate across the map even when a private room has only two or three people.
    private static readonly byte[] IndividualOrder = { 0, 1, 2, 5, 3, 4, 6, 7 };
    private static readonly float[] LaneOffsets = { -43.5f, 43.5f, -64.5f, 64.5f, -22.5f, 22.5f, -85.5f, 85.5f };

    internal static RunwayDeparture ForTeam(int teamId, int teamSlot)
    {
        int side = teamId == DominationSimulation.TeamRed ? 1 : 0;
        return new RunwayDeparture((byte)(teamSlot * 2 + side), (byte)side, 0);
    }

    internal static RunwayDeparture ForPlayer(int roomSlot) =>
        new(IndividualOrder[roomSlot % AirfieldCount], (byte)(roomSlot / AirfieldCount), 0);

    internal static float LaneOffset(int lane) => LaneOffsets[lane];

    private static Site Create(string name, float x, float z)
    {
        Vector3 center = new(x, 0, z);
        return new Site(name, center, Basis.LookingAt((DominationSimulation.ZoneACenter - center).Normalized(), Vector3.Up));
    }
}
