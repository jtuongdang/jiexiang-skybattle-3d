using System;
using System.Collections.Generic;
using System.Linq;

namespace SkyBattle3D.Network;

public enum SurvivalBotSkin : byte { Falcon, Viper, Phantom, RavenII, RavenIII, Astra, Lancer, Ravager }
public enum SurvivalBotAbility : byte { Shield, Boost, Stealth, Barrage }

public sealed record SurvivalBotLayer
{
    public int Id { get; init; }
    public string Name { get; init; } = "Patrol";
    public string Zone { get; init; } = "lighthouse";
    public bool Enabled { get; init; } = true;
    public int Count { get; init; } = 4;
    public int Level { get; init; } = 1;
    public int Skill { get; init; } = 3;
    public SurvivalBotSkin Skin { get; init; }
    public SurvivalBotAbility Ability { get; init; }
    public int Health { get; init; } = 600;
    public int Shield { get; init; } = 120;
    public int Damage { get; init; } = 28;
    public float FireInterval { get; init; } = .18f;
    public int Speed { get; init; } = 150;
    public int EngagementRadius { get; init; } = 1700;
    public int Missiles { get; init; } = 1;
    public int MissileDamage { get; init; } = 170;
    public int Reward { get; init; } = 14;
    public int RespawnSeconds { get; init; } = 50;

    internal int EffectiveHealth => (int)MathF.Round(Health * (1f + (Level - 1) * .10f));
    internal int EffectiveShield => (int)MathF.Round(Shield * (1f + (Level - 1) * .08f));
    internal int EffectiveDamage => (int)MathF.Round(Damage * (1f + (Level - 1) * .065f));

    internal bool IsValid() => Id is >= 1 and <= SurvivalBotPlan.MaxLayers &&
        Name is { Length: >= 1 and <= 32 } && !string.IsNullOrWhiteSpace(Name) && !Name.Any(char.IsControl) &&
        SurvivalMapLayout.DispatchZones.Any(zone => zone.Id == Zone) &&
        Count is >= 1 and <= SurvivalBotPlan.MaxPerLayer && Level is >= 1 and <= 20 && Skill is >= 1 and <= 5 &&
        Enum.IsDefined(Skin) && Enum.IsDefined(Ability) &&
        Health is >= 180 and <= 1500 && Shield is >= 0 and <= 600 && Damage is >= 5 and <= 90 &&
        FireInterval is >= .08f and <= 1f && Speed is >= 105 and <= 245 && EngagementRadius is >= 850 and <= 2200 &&
        Missiles is >= 0 and <= 3 && MissileDamage is >= 40 and <= 480 && Reward is >= 0 and <= 60 &&
        RespawnSeconds is >= 20 and <= 240;
}

public sealed record SurvivalBotPlan(string? Revision, SurvivalBotLayer[] Layers)
{
    public const int MaxLayers = 8;
    public const int MaxPerLayer = 8;
    public const int MaxActiveBots = 32;
    public const string FileName = "bot-layers.json";

    public static SurvivalBotPlan Default { get; } = new(null, [
        new() { Id = 1, Name = "Harbor Scouts", Level = 1, Skill = 2, Missiles = 0 },
        new() { Id = 2, Name = "Beacon Wing", Level = 2, Skill = 3, Skin = SurvivalBotSkin.Viper, Ability = SurvivalBotAbility.Boost },
        new() { Id = 3, Name = "Channel Hunters", Zone = "east-channel", Level = 3, Skill = 3, Skin = SurvivalBotSkin.Phantom, Ability = SurvivalBotAbility.Stealth },
        new() { Id = 4, Name = "Tide Patrol", Zone = "east-channel", Level = 4, Skill = 4, Skin = SurvivalBotSkin.RavenII, Ability = SurvivalBotAbility.Barrage, Reward = 18 },
        new() { Id = 5, Name = "Outer Isles Aces", Zone = "outer-isles", Level = 5, Skill = 5, Skin = SurvivalBotSkin.Astra, Missiles = 2, Reward = 22 },
    ]);

    public string? Validate()
    {
        if (Layers == null || Layers.Length > MaxLayers) return $"Tối đa {MaxLayers} layer bot.";
        var ids = new HashSet<int>();
        int count = 0;
        foreach (var layer in Layers)
        {
            if (layer == null || !layer.IsValid()) return "Thông số layer hoặc khu vực tuần tra không hợp lệ.";
            if (!ids.Add(layer.Id)) return "ID layer bị trùng.";
            if (layer.Enabled) count += layer.Count;
        }
        return count > MaxActiveBots ? $"Tối đa {MaxActiveBots} bot đang bật trên một worker Survival." : null;
    }
}

public sealed record SurvivalBotLayerStatus(int Id, int Alive, SurvivalMapPoint Center);
