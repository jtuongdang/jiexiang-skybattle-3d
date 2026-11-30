using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Flight;

public enum TitanclawAbility
{
    Dominion,
    Crown,
    Singularity
}

public readonly record struct TitanclawAbilitySpec(float Cost, float Duration, float Cooldown, float Range, float Damage);

/// <summary>Flagship tuning and shared collision dimensions. The source GLBs remain at authoring scale.</summary>
public static class TitanclawDefinition
{
    public const string CodeId = "titanclaw_magma_crown";
    public const float ModelScale = 0.075f;
    public const float ReactorCapacity = 20000f;
    public const float ReactorDrain = 1500f;
    public const float ReactorRegen = 1800f;
    public const float DominionInterval = 0.65f;
    public const float CrownGunMultiplier = 2.5f;
    public const float SingularityRelease = 0.65f;
    public const string Motto = "BORN FROM DARKNESS. FORGED IN MAGMA.";

    public static bool UsesReactor(AircraftClassId classId) => HeavyAircraftTuning.UsesTitanclawProfile((int)classId);

    internal static AircraftClassSpec WithAirframe(AircraftClassSpec profile, AircraftClassSpec airframe) =>
        profile with
        {
            ClassId = airframe.ClassId,
            CodeId = airframe.CodeId,
            DisplayName = airframe.DisplayName,
            RoleSubtitle = airframe.RoleSubtitle,
            AccentColor = airframe.AccentColor,
            ImportedModelPath = airframe.ImportedModelPath,
            HangarModelPath = airframe.HangarModelPath,
            ImportedModelScale = airframe.ImportedModelScale,
            TrainingLaser = profile.TrainingLaser is { } laser && airframe.TrainingLaser is { } mount
                ? laser with { MuzzleOffset = mount.MuzzleOffset }
                : profile.TrainingLaser
        };

    public static TitanclawAbilitySpec Ability(TitanclawAbility ability) => ability switch
    {
        TitanclawAbility.Dominion => new(2500f, 6f, 10f, 250f, 350f),
        TitanclawAbility.Crown => new(2000f, 8f, 12f, 0f, 0f),
        TitanclawAbility.Singularity => new(6000f, 2.7f, 24f, 450f, 6000f),
        _ => throw new System.ArgumentOutOfRangeException(nameof(ability))
    };

    public static AircraftClassSpec CreateSpec() => new()
    {
        ClassId = AircraftClassId.Titanclaw,
        CodeId = TitanclawDefinition.CodeId,
        DisplayName = "TITANCLAW-X Ω",
        RoleSubtitle = "MAGMA DRAGON CROWN · OMEGA SUPREME CLASS",
        AccentColor = new Color("FF512D"),
        SpeedRating = 100,
        FirepowerRating = 100,
        DefenseRating = 100,
        AgilityRating = 78,
        AbilityKind = AircraftAbilityKind.MagmaDominion,
        AbilityName = "Magma Dominion",
        AbilityHudShortName = "DOMINION",
        AbilityDescription = "Trường magma gây sát thương theo nhịp ở cự ly gần. F đánh thức Dragon Crown, R tích tụ Omega Singularity.",
        AbilityDurationSeconds = Ability(TitanclawAbility.Dominion).Duration,
        AbilityCooldownSeconds = Ability(TitanclawAbility.Dominion).Cooldown,
        MaxHealth = 20000f,
        MaxShield = 12000f,
        GunDamage = 420f,
        GunFireInterval = 0.05f,
        MaxMissileCharges = 8,
        MissileLockAcquireSeconds = CombatConfig.DefaultMissileLockAcquireSeconds,
        MinSpeed = 46f,
        MaxThrottleSpeed = 1400f / 3.6f,
        BoostMaxSpeed = 2400f / 3.6f,
        Acceleration = 95f,
        Deceleration = 75f,
        BoostAcceleration = 220f,
        PitchSpeedDeg = 68f,
        YawSpeedDeg = 48f,
        RollSpeedDeg = 110f,
        AngularResponsiveness = 3.7f,
        RollResponsiveness = 4.2f,
        MouseTurnBankAngleDeg = 26f,
        UsesTemporaryProceduralModel = false,
        AssetReplacementNote = string.Empty,
        ImportedModelPath = "res://assets/aircraft/titanclaw/Titanclaw_Magma_Crown_Game_Runtime.glb",
        HangarModelPath = "res://assets/aircraft/titanclaw/Titanclaw_Magma_Crown_Runtime.glb",
        ImportedModelScale = ModelScale,
        TrainingLaser = new(new Vector3(0.0f, -0.11f, -11.80f), new Color(1.0f, 0.22f, 0.08f), Heavy: HeavyAircraftTuning.DefaultFor(10))
    };

    // Measured along the original GLB axes. Leave the open space between deck plates empty.
    public static void AddCollisionShapes(CharacterBody3D body)
    {
        AddBox(body, "TitanclawHull", new(0f, 0f, -1.5f), new(4.0f, 2.1f, 12.9f));
        AddBox(body, "TitanclawProw", new(0f, 0.2f, -9.5f), new(1.8f, 1.7f, 4.1f));
        AddBox(body, "TitanclawReactor", new(0f, -0.7f, 7.5f), new(2.6f, 2.0f, 7.5f));
        foreach (int side in new[] { -1, 1 })
        {
            AddBox(body, "TitanclawWing", new(side * 4.5f, 0f, 2.5f),
                new(5.1f, 0.63f, 7.0f), side * -24f);
            AddBox(body, "TitanclawEngine", new(side * 2.2f, 0.12f, 9f),
                new(1.45f, 1.6f, 4.7f));
        }
    }

    internal static void AddOverlordCollisionShapes(CharacterBody3D body)
    {
        AddBox(body, "OverlordHull", new(0f, -0.12f, 0.15f), new(2.0f, 1.28f, 7.1f));
        foreach (int side in new[] { -1, 1 })
            AddBox(body, "OverlordWing", new(side * 2.9f, -0.02f, 1.0f), new(5.2f, 0.38f, 2.65f), side * -21f);
    }

    private static void AddBox(CharacterBody3D body, string name, Vector3 position, Vector3 size, float sweep = 0f)
    {
        body.AddChild(new CollisionShape3D
        {
            Name = name,
            Position = position,
            RotationDegrees = new Vector3(0f, sweep, 0f),
            Shape = new BoxShape3D { Size = size }
        }, forceReadableName: true);
    }
}
