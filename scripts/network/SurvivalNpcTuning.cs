using System.Linq;

namespace SkyBattle3D.Network;

public enum SurvivalDroneKind : byte { ScoutX1, A, B, C }
public enum SurvivalConvoyKind : byte { Colossus, TitanFreighter, HemoEc01 }
public enum SurvivalEscortModel : byte { DeckFighter, ScoutX1, DroneA, DroneB, DroneC, RavagerMidnight }

public sealed record SurvivalDroneTuning
{
    public int Flocks { get; init; } = 4;
    public int DronesPerFlock { get; init; } = 3;
    public int Health { get; init; } = 120;
    public int Damage { get; init; } = 12;
    public float FireInterval { get; init; } = .65f;
    public int Speed { get; init; } = 155;
    public int PatrolRadius { get; init; } = 365;
    public int DefenseRadius { get; init; } = 1050;
    public int AttackRange { get; init; } = 590;
    public int AlertSeconds { get; init; } = 12;
    public int Reward { get; init; } = 20;
    public int RespawnSeconds { get; init; } = 45;

    internal bool IsValid() => Flocks is >= 0 and <= 8 && DronesPerFlock is >= 1 and <= 4 &&
        Health is >= 20 and <= 1600 && Damage is >= 0 and <= 200 && FireInterval is >= .25f and <= 5f &&
        Speed is >= 90 and <= 260 && PatrolRadius is >= 180 and <= 520 &&
        DefenseRadius >= PatrolRadius + 150 && DefenseRadius <= 1250 && AttackRange is >= 150 and <= 800 &&
        AttackRange <= DefenseRadius && AlertSeconds is >= 3 and <= 45 && Reward is >= 1 and <= 120 &&
        RespawnSeconds is >= 10 and <= 300;
}

public sealed record SurvivalEscortTuning
{
    public int Count { get; init; } = 3;
    public SurvivalEscortModel Model { get; init; }
    public int Health { get; init; } = 1000;
    public int Shield { get; init; } = 300;
    public int Speed { get; init; } = 300;
    public int DefenseRadius { get; init; } = 1600;
    public int AlertSeconds { get; init; } = 22;
    public int GunDamage { get; init; } = 52;
    public int GunRange { get; init; } = 650;
    public float GunInterval { get; init; } = .12f;
    public int MissileCount { get; init; } = 2;
    public int MissileDamage { get; init; } = 440;
    public float MissileLockSeconds { get; init; } = .6f;
    public int MissileCooldown { get; init; } = 4;

    internal bool IsValid() => Count is >= 0 and <= SurvivalTuning.MaxEscortsPerConvoy &&
        Model is >= SurvivalEscortModel.DeckFighter and <= SurvivalEscortModel.RavagerMidnight &&
        Health is >= 40 and <= 5000 && Shield is >= 0 and <= 2000 && Speed is >= 170 and <= 400 &&
        DefenseRadius is >= 650 and <= 1600 && AlertSeconds is >= 5 and <= 60 &&
        GunDamage is >= 0 and <= 300 && GunRange is >= 100 and <= 850 && GunRange <= DefenseRadius &&
        GunInterval is >= .08f and <= 3f && MissileCount is >= 0 and <= 4 &&
        MissileDamage is >= 0 and <= 1000 && MissileLockSeconds is >= .15f and <= 4f && MissileCooldown is >= 1 and <= 20;
}

public sealed record SurvivalConvoyTuning
{
    public string? Name { get; init; }
    public string? Description { get; init; }
    public SurvivalMapPoint? PatrolCenter { get; init; }
    public bool Enabled { get; init; } = true;
    public int Health { get; init; } = 1600;
    public int Shield { get; init; }
    public int Speed { get; init; } = 82;
    public int Reward { get; init; } = 240;
    public int InitialDelaySeconds { get; init; } = 20;
    public int RespawnSeconds { get; init; } = 95;
    public int PatrolRadius { get; init; } = 2400;
    public SurvivalEscortTuning Escort { get; init; } = new();

    public static string DefaultName(SurvivalConvoyKind kind) => kind switch
    {
        SurvivalConvoyKind.TitanFreighter => "CT789 Titan Freighter",
        SurvivalConvoyKind.HemoEc01 => "HEMO EC-01",
        _ => "Colossus"
    };

    internal string DisplayName(SurvivalConvoyKind kind) => Name?.Trim() ?? DefaultName(kind);

    internal bool IsValid() => (Name == null || Name.Length <= 40 && Name.Trim().Length > 0 && !Name.Any(char.IsControl)) &&
        (Description == null || Description.Length <= 300) &&
        (PatrolCenter is not { } center || SurvivalMapLayout.Distance(center, SurvivalMapLayout.PlayCenter) +
            PatrolRadius <= SurvivalMapLayout.SectorRadius) &&
        Health is >= 300 and <= 10000 && Shield is >= 0 and <= 5000 &&
        Speed is >= 25 and <= 130 && Reward is >= 20 and <= 2000 && InitialDelaySeconds is >= 5 and <= 180 &&
        RespawnSeconds is >= 25 and <= 600 && PatrolRadius is >= 1000 and <= 3600 && Escort is { } escort && escort.IsValid();
}
