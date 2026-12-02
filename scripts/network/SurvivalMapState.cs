using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SkyBattle3D.Network;

public static class SurvivalRoomCapacity
{
    public const int Default = 80;
    public const int Maximum = 140;
}

public readonly record struct SurvivalMapPoint(float X, float Z);
public sealed record SurvivalDispatchZone(string Id, string Name, SurvivalMapPoint Center, float Radius);
public sealed record SurvivalMapRequest(float X, float Z, int DurationMinutes, int ScoutFlocks, string? Revision,
    SurvivalConvoyKind Convoy = SurvivalConvoyKind.Colossus)
{
    public bool IsValid() =>
        DurationMinutes is >= 1 and <= 15 && ScoutFlocks is >= 0 and <= 2 &&
        Enum.IsDefined(Convoy) &&
        float.IsFinite(X) && float.IsFinite(Z) && SurvivalMapLayout.FindDispatchZone(new(X, Z)) != null;
}

public sealed record SurvivalMapEvent(Guid Id, SurvivalMapPoint Focus, int ScoutFlocks, DateTimeOffset EndsAtUtc,
    SurvivalConvoyKind Convoy = SurvivalConvoyKind.Colossus, int[]? FlockIds = null)
{
    internal bool HasValidFlockIds()
    {
        if (FlockIds == null) return true;
        if (FlockIds.Length != ScoutFlocks) return false;
        for (int i = 0; i < FlockIds.Length; i++)
            if (FlockIds[i] < 1 || FlockIds[i] > SurvivalTuning.MaxFlocks || Array.IndexOf(FlockIds, FlockIds[i]) != i)
                return false;
        return true;
    }
}
public sealed record SurvivalMapFleetRequest(string? Revision, SurvivalConvoyKind Kind, bool? Enabled);
public sealed record SurvivalMapFleetSetting(SurvivalConvoyKind Kind, bool Enabled, string Revision);
public sealed record SurvivalMapSectorRadiusRequest(string? Revision, int SectorRadiusMeters);
public sealed record SurvivalMapOrder(string Revision, SurvivalMapEvent? Event, SurvivalMapFleetSetting[]? Fleet = null,
    int? SectorRadiusMeters = null)
{
    internal bool HasValidFleet()
    {
        HashSet<SurvivalConvoyKind> seen = new();
        if (Fleet != null)
            foreach (var setting in Fleet)
                if (setting == null || !Enum.IsDefined(setting.Kind) || !seen.Add(setting.Kind)) return false;
        return true;
    }
}
public sealed record SurvivalMapFlock(int Id, SurvivalMapPoint Position, int Alive, SurvivalDroneKind Kind,
    int Capacity, SurvivalMapPoint Home, float TransitSpeed = 60);
public sealed record SurvivalMapDensity(SurvivalMapPoint Position, int Pilots);
public sealed record SurvivalMapConvoy(SurvivalConvoyKind Kind, bool Enabled, SurvivalMapPoint? Position,
    float Speed = 0, int PatrolRadius = 0, string? Name = null, string? Description = null,
    SurvivalMapPoint? PatrolCenter = null);
public sealed record SurvivalRoomLoad(int Capacity, int Reconnecting, int Connecting);
public sealed record SurvivalMapStatus(DateTimeOffset ReportedAtUtc, string? AppliedRevision, SurvivalMapEvent? Event,
    SurvivalMapPoint? Carrier, SurvivalMapFlock[] Flocks, SurvivalMapDensity[] Density, int Pilots,
    SurvivalMapConvoy[]? Convoys = null, int LayoutVersion = 1,
    SurvivalBotLayerStatus[]? BotLayers = null, string? BotRevision = null,
    SurvivalEnergyStatus? Energy = null, SurvivalRoomLoad? Room = null,
    int? SectorRadiusMeters = null);

public static class SurvivalMapLayout
{
    public const float CenterX = 24200f;
    public const float CenterZ = 43700f;
    public const int ExpandedVersion = 2;
    public const int CurrentVersion = 3;
    public const float CruiseAltitude = 4200f;
    public const float ScoutPatrolFloor = 3950f;
    public const float SectorRadius = 17000f;
    public const float MinSectorRadius = 4000f;
    public const float MaxSectorRadius = 64000f;
    public const float LegacySectorRadius = 6200f;
    public static float ClampSectorRadius(float meters) => Math.Clamp(meters, MinSectorRadius, MaxSectorRadius);
    public const float FocusRadius = 3900f;
    public const float CarrierOrbit = 2400f;
    public const float EventOrbit = 620f;
    public const float FlockOffset = 630f;
    public const float DensityGrid = 650f;
    public const string OrderName = "map-order.json";
    public const string StatusName = "map-status.json";
    public static readonly SurvivalMapPoint Lighthouse = new(CenterX, CenterZ);
    public static readonly SurvivalMapPoint PlayCenter = new(30000f, 52000f);
    public static IReadOnlyList<SurvivalDispatchZone> DispatchZones { get; } = Array.AsReadOnly<SurvivalDispatchZone>([
        new("lighthouse", "Lighthouse Reach", Lighthouse, FocusRadius),
        new("east-channel", "East Channel", new(34000f, 53300f), 1700f),
        new("outer-isles", "Outer Isles", new(35000f, 62300f), 1700f)
    ]);

    public static SurvivalMapPoint PatrolCenter(SurvivalConvoyKind convoy) => convoy switch
    {
        SurvivalConvoyKind.TitanFreighter => new(34700f, 59800f),
        SurvivalConvoyKind.HemoEc01 => new(38000f, 48500f),
        _ => Lighthouse
    };

    public static float Distance(SurvivalMapPoint a, SurvivalMapPoint b) =>
        MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    public static SurvivalDispatchZone? FindDispatchZone(SurvivalMapPoint point)
    {
        foreach (var zone in DispatchZones)
            if (Distance(point, zone.Center) <= zone.Radius) return zone;
        return null;
    }

    public static SurvivalMapPoint FlockHome(int index)
    {
        var center = index < 4 ? Lighthouse : DispatchZones[1 + index % 2].Center;
        float heading = index < 4 ? (index + 0.45f) * MathF.Tau / 4f : (index - 3.1f) * MathF.Tau / 8f;
        float radius = index < 4 ? ((index & 1) == 0 ? 3400f : 4400f) : 1500f + (index % 3) * 375f;
        return new(center.X + MathF.Cos(heading) * radius, center.Z + MathF.Sin(heading) * radius);
    }

    public static SurvivalMapPoint EventFlock(SurvivalMapPoint focus, int index) =>
        new(focus.X + (index == 0 ? -FlockOffset : FlockOffset), focus.Z + 310f);

    // Readers stay on their original file if the writer atomically replaces its name.
    public static async Task<T?> ReadAsync<T>(string path, CancellationToken ct) where T : class
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true);
        return await JsonSerializer.DeserializeAsync<T>(stream, SurvivalTuning.JsonOptions, ct);
    }
}
