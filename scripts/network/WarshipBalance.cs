using System;

namespace SkyBattle3D.Network;

public sealed record WarshipHullBalance(float Health, float Shield, float Speed);

public sealed record WarshipStatRule(float Scale = 1, float? Fixed = null)
{
    internal bool IsValid() => Scale is >= 0 and <= 6 &&
        (Fixed is null || Fixed is >= 0 and <= 50000);

    internal int Resolve(float baseline) => (int)MathF.Round(Fixed ?? baseline * Scale, MidpointRounding.AwayFromZero);
}

public sealed record WarshipSurvivalProfile(
    WarshipStatRule Health, WarshipStatRule Shield, WarshipStatRule Speed,
    bool Enabled, int Reward, int InitialDelaySeconds, int RespawnSeconds, int PatrolRadius,
    SurvivalEscortTuning Escort)
{
    internal bool IsValid() => Health is { } health && health.IsValid() &&
        Shield is { } shield && shield.IsValid() && Speed is { } speed && speed.IsValid();

    internal SurvivalConvoyTuning Resolve(WarshipHullBalance hull) => new()
    {
        Health = Health.Resolve(hull.Health), Shield = Shield.Resolve(hull.Shield), Speed = Speed.Resolve(hull.Speed),
        Enabled = Enabled, Reward = Reward, InitialDelaySeconds = InitialDelaySeconds, RespawnSeconds = RespawnSeconds,
        PatrolRadius = PatrolRadius, Escort = Escort
    };
}

public sealed record WarshipBalance(WarshipHullBalance TitanFreighter,
    WarshipSurvivalProfile ColossusSurvival, WarshipSurvivalProfile TitanFreighterSurvival)
{
    public string? Validate(WarshipHullBalance colossus)
    {
        if (TitanFreighter is not { Health: >= 300 and <= 10000, Shield: >= 0 and <= 5000, Speed: >= 25 and <= 130 })
            return "Thông số gốc CT789 ngoài giới hạn của tàu hàng.";
        if (ColossusSurvival is not { } c || !c.IsValid() || !c.Resolve(colossus).IsValid())
            return "Giá trị áp dụng của Colossus Survival ngoài giới hạn. Kiểm tra hệ số và thông số đoàn tàu.";
        if (TitanFreighterSurvival is not { } t || !t.IsValid() || !t.Resolve(TitanFreighter).IsValid())
            return "Giá trị áp dụng của CT789 Survival ngoài giới hạn. Kiểm tra hệ số và thông số đoàn tàu.";
        return null;
    }

    public PublishedWarshipConvoys Resolve(int version, WarshipHullBalance colossus) =>
        new(version, ColossusSurvival.Resolve(colossus), TitanFreighterSurvival.Resolve(TitanFreighter));
}

// A version without a convoy profile uses the worker's existing local Survival settings.
public sealed record PublishedWarshipConvoys(int Version, SurvivalConvoyTuning? Colossus, SurvivalConvoyTuning? TitanFreighter)
{
    internal bool IsValid() => Version > 0 &&
        (Colossus == null && TitanFreighter == null || Colossus?.IsValid() == true && TitanFreighter?.IsValid() == true);

    internal SurvivalConvoyTuning? Get(SurvivalConvoyKind kind) =>
        kind == SurvivalConvoyKind.Colossus ? Colossus : TitanFreighter;
}
