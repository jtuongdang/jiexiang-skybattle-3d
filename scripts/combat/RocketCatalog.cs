using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Rockets;

public sealed record RocketVector(float X, float Y, float Z);
public sealed record RocketEffects(string Color, float Glow, bool Smoke);
public sealed record RocketModel(string Id, string Name, string AssetHash, string? BuiltInFile, bool Enabled,
    float Scale, RocketVector Rotation, RocketVector Offset, RocketEffects Effects);
public sealed record AircraftWeapon(int ClassId, string DefaultRocketId, string[] AllowedRocketIds,
    RocketVector Mount, float Scale, RocketEffects? Effects);
public sealed record RocketCatalog(int Version, RocketModel[] Rockets, AircraftWeapon[] Weapons)
{
    public const string CatalogPath = "/api/rockets/catalog";
    public const string AssetsPath = "/api/rockets/assets";
    public const int MaxModelBytes = 4 * 1024 * 1024;
    public const int MaxCatalogBytes = 128 * 1024;
    public const int MaxModels = 24;


    public static RocketCatalog Empty { get; } = new(0, [], []);

    public static RocketCatalog? Parse(string json) => JsonSerializer.Deserialize(json, RocketJsonContext.Default.RocketCatalog);

    public string Serialize() => JsonSerializer.Serialize(this, RocketJsonContext.Default.RocketCatalog);

    public (RocketModel Model, AircraftWeapon Weapon)? Resolve(int classId)
    {
        if (HeavyAircraftTuning.UsesTitanclawProfile(classId)) classId = HeavyAircraftTuning.TitanclawClassId;
        var weapon = Weapons.FirstOrDefault(item => item.ClassId == classId);
        if (weapon == null) return null;
        var model = Rockets.FirstOrDefault(item => item.Enabled && item.Id == weapon.DefaultRocketId);
        return model == null ? null : (model, weapon);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(RocketCatalog))]
internal partial class RocketJsonContext : JsonSerializerContext { }
