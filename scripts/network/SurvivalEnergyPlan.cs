using System;
using System.Collections.Generic;
using System.Linq;

namespace SkyBattle3D.Network;

public sealed record SurvivalEnergyModelInfo(
    string Id,
    string Name,
    string Category,
    string ResourcePath,
    float BaseSize,
    bool HasLoopAnimation,
    string AccentHex);

public static class SurvivalEnergyCatalog
{
    public const string MixedParticlesId = "mixed";
    public const string MixedAllId = "mixed_all";

    public static IReadOnlyList<SurvivalEnergyModelInfo> Models { get; } = Array.AsReadOnly<SurvivalEnergyModelInfo>([
        new("azure_plasma", "Azure Plasma", "Energy Particles (Animated)", "res://assets/energy/01_AZURE_PLASMA.glb", 2.1f, true, "#38BDF8"),
        new("solar_shard", "Solar Shard", "Energy Particles (Animated)", "res://assets/energy/02_SOLAR_SHARD.glb", 2.1f, true, "#FBBF24"),
        new("void_core", "Void Core", "Energy Particles (Animated)", "res://assets/energy/03_VOID_CORE.glb", 2.1f, true, "#A855F7"),
        new("verdant_life", "Verdant Life", "Energy Particles (Animated)", "res://assets/energy/04_VERDANT_LIFE.glb", 2.1f, true, "#34D399"),
        new("ion_spark", "Ion Spark", "Energy Particles (Animated)", "res://assets/energy/05_ION_SPARK.glb", 2.1f, true, "#22D3EE"),
        new("crimson_flux", "Crimson Flux", "Energy Particles (Animated)", "res://assets/energy/06_CRIMSON_FLUX.glb", 2.1f, true, "#F43F5E"),
        new("genesis", "Genesis Core", "Energy Cores", "res://assets/energy/Genesis.glb", 2.92f, false, "#38BDF8"),
        new("magma", "Magma Core", "Energy Cores", "res://assets/energy/Magma.glb", 3.4f, false, "#F97316"),
        new("quantum", "Quantum Core", "Energy Cores", "res://assets/energy/Quantum.glb", 3.13f, false, "#818CF8"),
        new("dark_matter", "Dark Matter Core", "Energy Cores", "res://assets/energy/DarkMatter.glb", 3.42f, false, "#C084FC"),
        new("solar", "Solar Core", "Energy Cores", "res://assets/energy/Solar.glb", 3.15f, false, "#FACC15"),
        new("origin", "Origin Core", "Energy Cores", "res://assets/energy/Origin.glb", 3.56f, false, "#2DD4BF"),
    ]);

    public static bool IsValidSelection(string? id) =>
        id == MixedParticlesId || id == MixedAllId || Models.Any(m => m.Id == id);

    public static byte ResolveVariant(string? id, int seed)
    {
        if (id == MixedParticlesId) return (byte)(Math.Abs(seed) % 6);
        if (id == MixedAllId) return (byte)(Math.Abs(seed) % Models.Count);
        for (int i = 0; i < Models.Count; i++)
            if (Models[i].Id == id) return (byte)i;
        return 0;
    }

    public static SurvivalEnergyModelInfo GetByVariant(byte variant) =>
        variant < Models.Count ? Models[variant] : Models[0];
}

public sealed record SurvivalEnergyPlan
{
    public const string FileName = "energy-cores.json";
    public const int MinPickupRadius = 20;
    public const int MaxPickupRadius = 300;
    public const int DefaultPickupRadius = 150;

    public string? Revision { get; init; }
    public long RecallSequence { get; init; }
    public bool Enabled { get; init; } = true;
    public string NaturalModelId { get; init; } = SurvivalEnergyCatalog.MixedParticlesId;
    public string DropModelId { get; init; } = "solar_shard";
    public float TargetDiameterMeters { get; init; } = 16.0f;
    public float SpinSpeed { get; init; } = 1.4f;
    public float BobAmplitude { get; init; } = 2.2f;
    public float GlowMultiplier { get; init; } = 1.6f;
    public int NaturalClusters { get; init; } = 46;
    public int NaturalClustersPerPilot { get; init; } = 3;
    public int NaturalEnergy { get; init; } = 20;
    public int NaturalIntervalSeconds { get; init; } = 6;
    public int PickupLifetimeSeconds { get; init; } = 120;
    public int PickupRadius { get; init; } = DefaultPickupRadius;

    public static SurvivalEnergyPlan Default { get; } = new();

    public string? Validate()
    {
        if (RecallSequence < 0) return "RecallSequence không hợp lệ.";
        if (!SurvivalEnergyCatalog.IsValidSelection(NaturalModelId))
            return "Mô hình lõi năng lượng tự nhiên không hợp lệ.";
        if (!SurvivalEnergyCatalog.IsValidSelection(DropModelId))
            return "Mô hình lõi năng lượng rơi ra không hợp lệ.";
        if (TargetDiameterMeters is < 4f or > 32f)
            return "Kích thước lõi năng lượng phải từ 4m đến 32m.";
        if (SpinSpeed is < 0f or > 6f)
            return "Tốc độ xoay phải từ 0 đến 6 rad/s.";
        if (BobAmplitude is < 0f or > 10f)
            return "Biên độ nhấp nhô phải từ 0 đến 10m.";
        if (GlowMultiplier is < 0.2f or > 5f)
            return "Cường độ phát sáng phải từ 0.2 đến 5.0.";
        if (NaturalClusters is < 0 or > 120)
            return "Số cụm năng lượng nền phải từ 0 đến 120.";
        if (NaturalClustersPerPilot is < 0 or > 12)
            return "Số cụm năng lượng thêm mỗi phi công phải từ 0 đến 12.";
        if (NaturalEnergy is < 5 or > 100)
            return "Giá trị mỗi lõi năng lượng phải từ 5 đến 100.";
        if (NaturalIntervalSeconds is < 2 or > 30)
            return "Chu kỳ tạo lõi năng lượng phải từ 2 đến 30 giây.";
        if (PickupLifetimeSeconds is < 15 or > 300)
            return "Thời gian tồn tại lõi năng lượng phải từ 15 đến 300 giây.";
        if (PickupRadius is < MinPickupRadius or > MaxPickupRadius)
            return $"Bán kính hút năng lượng phải từ {MinPickupRadius} đến {MaxPickupRadius} m.";
        return null;
    }
}

public sealed record SurvivalEnergyStatus(
    string? Revision,
    long RecallSequence,
    int ActivePickups,
    int NaturalPickups,
    int DropPickups,
    int? PickupRadius = null);

public sealed record SurvivalEnergyRecallRequest(bool DisableSpawning = false);
