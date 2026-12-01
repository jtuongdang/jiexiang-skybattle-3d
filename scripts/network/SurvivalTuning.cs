using System;
using System.Text.Json;

namespace SkyBattle3D.Network;

public sealed record SurvivalTuning
{
    public const string EnvironmentKey = "SKYBATTLE_SURVIVAL_CONFIG_FILE";
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    public int Tier2Energy { get; init; } = 80;
    public int Tier3Energy { get; init; } = 240;
    public int Tier3Bounty { get; init; } = 60;
    public int DeathDropPercent { get; init; } = 30;
    public int NaturalClusters { get; init; } = 46;
    public int NaturalClustersPerPilot { get; init; } = 3;
    public int NaturalEnergy { get; init; } = 20;
    public int NaturalIntervalSeconds { get; init; } = 6;
    public int ScoutDroneDamage { get; init; } = 12;
    public int SupplyHealth { get; init; } = 1600;
    public int SupplyEnergy { get; init; } = 240;
    public int SupplySpeed { get; init; } = 82;
    public int InitialSupplyDelaySeconds { get; init; } = 20;
    public int SupplyCooldownSeconds { get; init; } = 95;

    public string? Validate()
    {
        if (Tier2Energy is < 10 or > 2000 || Tier3Energy <= Tier2Energy || Tier3Energy > 10000)
            return "Tier 2 must require 10–2,000 energy; tier 3 must require more, up to 10,000.";
        if (Tier3Bounty is < 1 or > 2000 || DeathDropPercent is < 1 or > 60)
            return "Bounty must be 1–2,000 energy and the death drop must be 1–60%.";
        if (NaturalClusters is < 12 or > 96 || NaturalClustersPerPilot is < 0 or > 4 ||
            NaturalEnergy is < 5 or > 100 || NaturalIntervalSeconds is < 2 or > 30)
            return "Natural farm: 12–96 base clusters, 0–4 per pilot, 5–100 energy and an interval of 2–30 seconds.";
        if (ScoutDroneDamage is < 0 or > 200)
            return "Scout Drone X1 damage must be between 0 and 200 per hit.";
        if (SupplyHealth is < 300 or > 10000 || SupplyEnergy is < 20 or > 2000 || SupplySpeed is < 25 or > 130 ||
            InitialSupplyDelaySeconds is < 5 or > 180 || SupplyCooldownSeconds is < 25 or > 600)
            return "Supply ship: 300–10,000 HP, 20–2,000 energy, 25–130 m/s, first spawn 5–180 seconds and cooldown 25–600 seconds.";
        return null;
    }

    public static SurvivalTuning Parse(string json)
    {
        var value = JsonSerializer.Deserialize<SurvivalTuning>(json, JsonOptions)
            ?? throw new JsonException("Survival settings must be a JSON object.");
        if (value.Validate() is { } message) throw new JsonException(message);
        return value;
    }
}
