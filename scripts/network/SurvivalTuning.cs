using System;
using System.Text.Json;

namespace SkyBattle3D.Network;

public sealed record SurvivalTuning
{
    public const string EnvironmentKey = "SKYBATTLE_SURVIVAL_CONFIG_FILE";
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);
    public const int MaxFlocks = 12;
    public const int MaxDrones = 36;
    public const int MaxEscortsPerConvoy = 3;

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
    public SurvivalDroneTuning? ScoutX1 { get; init; }
    public SurvivalDroneTuning DroneA { get; init; } = new() { Flocks = 1, Health = 95, Damage = 9, Speed = 175, Reward = 16, RespawnSeconds = 35 };
    public SurvivalDroneTuning DroneB { get; init; } = new() { Flocks = 1, DronesPerFlock = 2, Health = 240, Damage = 24, Speed = 145, Reward = 35, RespawnSeconds = 70 };
    public SurvivalDroneTuning DroneC { get; init; } = new() { Flocks = 1, Health = 145, Damage = 16, Speed = 185, Reward = 24, RespawnSeconds = 50 };
    public SurvivalConvoyTuning? Colossus { get; init; }
    public SurvivalConvoyTuning TitanFreighter { get; init; } = new()
    {
        Health = 2600, Shield = 450, Speed = 62, Reward = 320, InitialDelaySeconds = 55, RespawnSeconds = 125,
        PatrolRadius = 3300, Escort = new() { Count = 2, Model = SurvivalEscortModel.DroneB, Health = 720, Shield = 180, GunDamage = 37, MissileCount = 1 }
    };
    public SurvivalConvoyTuning HemoEc01 { get; init; } = new()
    {
        Description = "Tàu mẹ hộ tống EC-01.",
        Health = 3900, Shield = 750, Speed = 56, Reward = 420, InitialDelaySeconds = 75, RespawnSeconds = 160,
        PatrolRadius = 3000, Escort = new() { Count = 3, Model = SurvivalEscortModel.DeckFighter }
    };

    public SurvivalDroneTuning Drone(SurvivalDroneKind kind) => kind switch
    {
        SurvivalDroneKind.A => DroneA,
        SurvivalDroneKind.B => DroneB,
        SurvivalDroneKind.C => DroneC,
        _ => ScoutX1 ?? new() { Damage = ScoutDroneDamage }
    };

    public SurvivalConvoyTuning Convoy(SurvivalConvoyKind kind) => kind switch
    {
        SurvivalConvoyKind.TitanFreighter => TitanFreighter,
        SurvivalConvoyKind.HemoEc01 => HemoEc01,
        _ => Colossus ?? new()
        {
            Health = SupplyHealth, Reward = SupplyEnergy, Speed = SupplySpeed,
            InitialDelaySeconds = InitialSupplyDelaySeconds, RespawnSeconds = SupplyCooldownSeconds
        }
    };

    public SurvivalTuning WithNpcDefaults() => this with { ScoutX1 = Drone(SurvivalDroneKind.ScoutX1), Colossus = Convoy(SurvivalConvoyKind.Colossus) };

    public string? Validate()
    {
        if (Tier2Energy is < 10 or > 2000 || Tier3Energy <= Tier2Energy || Tier3Energy > 10000)
            return "Tier 2 must require 10–2,000 energy; tier 3 must require more, up to 10,000.";
        if (Tier3Bounty is < 1 or > 2000 || DeathDropPercent is < 1 or > 60)
            return "Bounty must be 1–2,000 energy and the death drop must be 1–60%.";
        if (NaturalClusters is < 12 or > 96 || NaturalClustersPerPilot is < 0 or > 4 ||
            NaturalEnergy is < 5 or > 100 || NaturalIntervalSeconds is < 2 or > 30)
            return "Natural farm: 12–96 base clusters, 0–4 per pilot, 5–100 energy and an interval of 2–30 seconds.";
        int flocks = 0, drones = 0;
        foreach (var kind in Enum.GetValues<SurvivalDroneKind>())
        {
            var type = Drone(kind);
            if (type == null || !type.IsValid()) return $"Thông số drone {kind} ngoài giới hạn. Tầm phản kích phải bao quát đủ vòng tuần tra và tầm bắn.";
            flocks += type.Flocks;
            drones += type.Flocks * type.DronesPerFlock;
        }
        if (flocks > MaxFlocks || drones > MaxDrones)
            return $"Mật độ tối đa là {MaxFlocks} đàn và {MaxDrones} drone cho một worker Survival.";
        foreach (var kind in Enum.GetValues<SurvivalConvoyKind>())
            if (Convoy(kind) is not { } convoy || !convoy.IsValid()) return $"Thông số đoàn tàu {kind} hoặc hộ tống ngoài giới hạn.";
        return null;
    }

    public static SurvivalTuning Parse(string json)
    {
        var value = JsonSerializer.Deserialize<SurvivalTuning>(json, JsonOptions)
            ?? throw new JsonException("Survival settings must be a JSON object.");
        if (value.Validate() is { } message) throw new JsonException(message);
        return value.WithNpcDefaults();
    }
}
