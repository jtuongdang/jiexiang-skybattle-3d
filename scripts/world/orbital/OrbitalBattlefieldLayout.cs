using System.Collections.Generic;
using Godot;
using SkyBattle3D.Domination;

namespace SkyBattle3D.World;

/// <summary>Landmark anchors, capture volumes and team arrivals for Vành Đai Hắc Thạch.</summary>
internal static class OrbitalBattlefieldLayout
{
    public static readonly Vector3 Station = new(0, 280, -1080);
    public static readonly Vector3 CentralPass = new(0, 270, 0);
    public static readonly Vector3 AmberPass = new(0, 225, 1080);
    public static readonly Vector3 BlueArrival = new(-1570, 286, 0);
    public static readonly Vector3 RedArrival = new(1570, 286, 0);

    public static void AddCaptureZones(List<CaptureZoneState> zones)
    {
        zones.Add(CreateZone("A", "Trạm Quỹ Đạo Vỡ", Station, 242, 100, 460));
        zones.Add(CreateZone("B", "Cổng Hắc Thạch", CentralPass, 240, 90, 450));
        zones.Add(CreateZone("C", "Khe Hổ Phách", AmberPass, 235, 25, 400));
    }

    public static Transform3D GetSpawn(int team, int slot)
    {
        bool blue = team == DominationSimulation.TeamBlue;
        float side = blue ? 1f : -1f;
        Vector3 center = blue ? BlueArrival : RedArrival;
        Vector3 position = center + new Vector3(-side * slot * 23f, (slot % 2) * 31f, (slot - 1f) * 70f);
        return new Transform3D(Basis.LookingAt(Vector3.Right * side), position);
    }

    private static CaptureZoneState CreateZone(string id, string title, Vector3 position, float radius, float low, float high) =>
        new() { Id = id, Title = title, WorldPosition = position, Radius = radius, MinAltitudeY = low, MaxAltitudeY = high };
}
