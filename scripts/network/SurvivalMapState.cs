using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SkyBattle3D.Network;

public readonly record struct SurvivalMapPoint(float X, float Z);
public sealed record SurvivalMapRequest(float X, float Z, int DurationMinutes, int ScoutFlocks, string? Revision)
{
    public bool IsValid() =>
        DurationMinutes is >= 1 and <= 15 && ScoutFlocks is >= 0 and <= 2 &&
        float.IsFinite(X) && float.IsFinite(Z) &&
        Math.Pow(X - SurvivalMapLayout.CenterX, 2) + Math.Pow(Z - SurvivalMapLayout.CenterZ, 2)
            <= Math.Pow(SurvivalMapLayout.FocusRadius, 2);
}

public sealed record SurvivalMapEvent(Guid Id, SurvivalMapPoint Focus, int ScoutFlocks, DateTimeOffset EndsAtUtc);
public sealed record SurvivalMapOrder(string Revision, SurvivalMapEvent? Event);
public sealed record SurvivalMapFlock(int Id, SurvivalMapPoint Position, int Alive);
public sealed record SurvivalMapDensity(SurvivalMapPoint Position, int Pilots);
public sealed record SurvivalMapStatus(DateTimeOffset ReportedAtUtc, string? AppliedRevision, SurvivalMapEvent? Event,
    SurvivalMapPoint? Carrier, SurvivalMapFlock[] Flocks, SurvivalMapDensity[] Density, int Pilots);

public static class SurvivalMapLayout
{
    public const float CenterX = 24200f;
    public const float CenterZ = 43700f;
    public const float SectorRadius = 6200f;
    public const float FocusRadius = 3900f;
    public const float CarrierOrbit = 2400f;
    public const float EventOrbit = 620f;
    public const float FlockOffset = 630f;
    public const float DensityGrid = 650f;
    public const string OrderName = "map-order.json";
    public const string StatusName = "map-status.json";

    public static SurvivalMapPoint FlockHome(int index)
    {
        float heading = (index + 0.45f) * MathF.Tau / 4f;
        float radius = (index & 1) == 0 ? 3400f : 4400f;
        return new(CenterX + MathF.Cos(heading) * radius, CenterZ + MathF.Sin(heading) * radius);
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
