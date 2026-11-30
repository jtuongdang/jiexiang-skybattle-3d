using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SkyBattle3D.Combat;

/// <summary>Versioned weapon and engine tuning shared by Admin, clients and dedicated servers.</summary>
public sealed record HeavyAircraftTuning(
    float LockSeconds = 0.1f,
    float RocketDamageMultiplier = 2f,
    float CooldownSeconds = 1.8f,
    float PulseSeconds = 0.32f,
    float RangeMeters = 1400f,
    float BeamScale = 5f,
    float Electricity = 1f,
    string Color = "#FF5522",
    float NozzleScale = 1.7f,
    float PlumeScale = 3f,
    float BoostMultiplier = 1.8f)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public const int TitanclawClassId = 10;
    public static bool UsesTitanclawProfile(int classId) => classId is TitanclawClassId or 12 or 16;
    public static HeavyAircraftTuning? DefaultFor(int classId) => UsesTitanclawProfile(classId) ? new() : null;

    public bool IsValid() => InRange(LockSeconds, .01f, 2f)
        && InRange(RocketDamageMultiplier, .1f, 10f) && InRange(CooldownSeconds, .2f, 30f)
        && InRange(PulseSeconds, .12f, 2f) && InRange(RangeMeters, 50f, 5000f)
        && InRange(BeamScale, 1f, 12f) && InRange(Electricity, 0f, 2f)
        && Color != null && Regex.IsMatch(Color, @"\A#[0-9a-fA-F]{6}\z")
        && InRange(NozzleScale, 1f, 3f) && InRange(PlumeScale, 1f, 6f)
        && InRange(BoostMultiplier, 1f, 3f);

    private static bool InRange(float value, float min, float max) => float.IsFinite(value) && value >= min && value <= max;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(HeavyAircraftTuning))]
internal partial class HeavyTuningJsonContext : JsonSerializerContext { }
