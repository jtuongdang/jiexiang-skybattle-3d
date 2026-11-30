using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Flight;

public enum AircraftClassId
{
    FalconX = 0,
    ViperR = 1,
    TitanG = 2,
    PhantomV = 3,
    RavenX9MkII = 4,
    RavenX9MkIII = 5,
    ObsidianLeviathan = 6,
    VelyxInfinity = 7,
    VelyxApex = 8,
    KittyNeon = 9,
    Titanclaw = 10,
    AstraS7 = 11,
    RavagerMidnight = 12,
    Vx97Lancer = 13,
    XerathonMkII = 14,
    Colossus = 15,
    RavagerReaperOverlord = 16
}

public enum AircraftAbilityKind
{
    EnergyShield = 0,
    HyperDash = 1,
    HeavyBarrage = 2,
    RadarStealth = 3,
    MagmaDominion = 4
}

// Muzzle positions are measured in flight units after applying ImportedModelScale.
public readonly record struct TrainingLaserSpec(
    Vector3 MuzzleOffset,
    Color Color,
    float ChargeSeconds = 0.6f,
    float MaxDurationSeconds = 3f,
    float DamagePerSecond = 250f,
    float MaxRangeMeters = 1000f,
    HeavyAircraftTuning? Heavy = null);

/// <summary>
/// Complete unified specification for an aircraft class:
/// identity, Hangar UI ratings, flight physics parameters, combat durability/weapons, and active [Q] skill.
/// </summary>
public sealed record AircraftClassSpec
{
    public required AircraftClassId ClassId { get; init; }
    public required string CodeId { get; init; }
    public required string DisplayName { get; init; }
    public required string RoleSubtitle { get; init; }
    public required Color AccentColor { get; init; }

    // Hangar UI 0..100 display bars
    public required int SpeedRating { get; init; }
    public required int FirepowerRating { get; init; }
    public required int DefenseRating { get; init; }
    public required int AgilityRating { get; init; }

    // Active [Q] Ability
    public required AircraftAbilityKind AbilityKind { get; init; }
    public required string AbilityName { get; init; }
    public required string AbilityHudShortName { get; init; }
    public required string AbilityDescription { get; init; }
    public required float AbilityDurationSeconds { get; init; }
    public required float AbilityCooldownSeconds { get; init; }

    // Combat stats
    public required float MaxHealth { get; init; }
    public required float MaxShield { get; init; }
    public required float GunDamage { get; init; }
    public required float GunFireInterval { get; init; }
    public required int MaxMissileCharges { get; init; }
    public required float MissileLockAcquireSeconds { get; init; }

    // Flight stats
    public required float MinSpeed { get; init; }
    public required float MaxThrottleSpeed { get; init; }
    public required float BoostMaxSpeed { get; init; }
    public required float Acceleration { get; init; }
    public required float Deceleration { get; init; }
    public required float BoostAcceleration { get; init; }
    public required float PitchSpeedDeg { get; init; }
    public required float YawSpeedDeg { get; init; }
    public required float RollSpeedDeg { get; init; }
    public required float AngularResponsiveness { get; init; }
    public required float RollResponsiveness { get; init; }
    public required float MouseTurnBankAngleDeg { get; init; }

    // Asset status note
    public required bool UsesTemporaryProceduralModel { get; init; }
    public required string AssetReplacementNote { get; init; }
    public string? ImportedModelPath { get; init; }
    public string? HangarModelPath { get; init; }
    public float ImportedModelScale { get; init; } = 1.0f;
    public TrainingLaserSpec? TrainingLaser { get; init; }

    public FlightConfig BuildFlightConfig(bool invertPitch = false)
    {
        return new FlightConfig
        {
            AircraftId = CodeId,
            DisplayName = DisplayName,
            MinSpeed = MinSpeed,
            MaxThrottleSpeed = MaxThrottleSpeed,
            BoostMaxSpeed = BoostMaxSpeed,
            InitialThrottle = 0.62f,
            ThrottleChangeRate = 0.65f,
            Acceleration = Acceleration,
            Deceleration = Deceleration,
            BoostAcceleration = BoostAcceleration,
            MaxBoostEnergy = TitanclawDefinition.UsesReactor(ClassId) ? TitanclawDefinition.ReactorCapacity : 100f,
            BoostDrainPerSecond = TitanclawDefinition.UsesReactor(ClassId) ? TitanclawDefinition.ReactorDrain : 28f,
            BoostRegenPerSecond = TitanclawDefinition.UsesReactor(ClassId) ? TitanclawDefinition.ReactorRegen : 20f,
            VelocityResponse = TitanclawDefinition.UsesReactor(ClassId) ? 2.45f : 0f,
            MinBoostEnergyToActivate = TitanclawDefinition.UsesReactor(ClassId) ? 520f : 12f,
            HudSpeedMultiplier = 3.6f,
            PitchSpeedDeg = PitchSpeedDeg,
            YawSpeedDeg = YawSpeedDeg,
            RollSpeedDeg = RollSpeedDeg,
            MouseTurnBankAngleDeg = MouseTurnBankAngleDeg,
            BankToTurnFactor = 0.52f,
            AngularResponsiveness = AngularResponsiveness,
            RollResponsiveness = RollResponsiveness,
            AutoLevelStrength = 2.1f,
            InvertPitch = invertPitch
        };
    }

    public FlightConfig BuildBotFlightConfig(float cruiseThrottleCap)
    {
        FlightConfig cfg = BuildFlightConfig();
        cfg.MaxThrottleSpeed *= 0.90f;
        cfg.BoostMaxSpeed *= 0.88f;
        cfg.InitialThrottle = cruiseThrottleCap;
        return cfg;
    }

    public void ApplyToFlightConfig(FlightConfig target, bool invertPitch = false)
    {
        target.AircraftId = CodeId;
        target.DisplayName = DisplayName;
        target.MinSpeed = MinSpeed;
        target.MaxThrottleSpeed = MaxThrottleSpeed;
        target.BoostMaxSpeed = BoostMaxSpeed;
        target.InitialThrottle = 0.62f;
        target.ThrottleChangeRate = 0.65f;
        target.Acceleration = Acceleration;
        target.Deceleration = Deceleration;
        target.BoostAcceleration = BoostAcceleration;
        target.MaxBoostEnergy = TitanclawDefinition.UsesReactor(ClassId) ? TitanclawDefinition.ReactorCapacity : 100f;
        target.BoostDrainPerSecond = TitanclawDefinition.UsesReactor(ClassId) ? TitanclawDefinition.ReactorDrain : 28f;
        target.BoostRegenPerSecond = TitanclawDefinition.UsesReactor(ClassId) ? TitanclawDefinition.ReactorRegen : 20f;
        target.VelocityResponse = TitanclawDefinition.UsesReactor(ClassId) ? 2.45f : 0f;
        target.MinBoostEnergyToActivate = TitanclawDefinition.UsesReactor(ClassId) ? 520f : 12f;
        target.HudSpeedMultiplier = 3.6f;
        target.PitchSpeedDeg = PitchSpeedDeg;
        target.YawSpeedDeg = YawSpeedDeg;
        target.RollSpeedDeg = RollSpeedDeg;
        target.MouseTurnBankAngleDeg = MouseTurnBankAngleDeg;
        target.BankToTurnFactor = 0.52f;
        target.AngularResponsiveness = AngularResponsiveness;
        target.RollResponsiveness = RollResponsiveness;
        target.AutoLevelStrength = 2.1f;
        target.InvertPitch = invertPitch;
    }
}

public sealed class AircraftConfigSnapshot
{
    public int VersionNumber { get; }
    public IReadOnlyList<AircraftClassSpec> Specs { get; }

    public AircraftConfigSnapshot(int versionNumber, IReadOnlyList<AircraftClassSpec> specs)
    {
        VersionNumber = versionNumber <= 0 ? 1 : versionNumber;
        var resolved = new AircraftClassSpec[specs.Count];
        for (int i = 0; i < resolved.Length; i++)
        {
            AircraftClassSpec spec = specs[i];
            resolved[i] = TitanclawDefinition.UsesReactor(spec.ClassId) && spec.ClassId != AircraftClassId.Titanclaw
                ? TitanclawDefinition.WithAirframe(GetTitanclawProfile(specs), spec)
                : spec;
        }
        Specs = resolved;
    }

    private static AircraftClassSpec GetTitanclawProfile(IReadOnlyList<AircraftClassSpec> specs) =>
        (int)AircraftClassId.Titanclaw < specs.Count
            ? specs[(int)AircraftClassId.Titanclaw]
            : AircraftCatalog.Get(AircraftClassId.Titanclaw);

    public AircraftClassSpec Get(AircraftClassId id)
    {
        int idx = (int)id;
        return idx >= 0 && idx < Specs.Count ? Specs[idx] : AircraftCatalog.Get(id);
    }

    public AircraftClassSpec GetByCode(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            string normalized = code.Trim().ToLowerInvariant();
            foreach (AircraftClassSpec s in Specs)
            {
                if (s.CodeId == normalized || s.ClassId.ToString().Equals(normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
        }
        return Specs.Count > 0 ? Specs[0] : AircraftCatalog.Get(AircraftClassId.FalconX);
    }
}

public static class AircraftCatalog
{
    private static readonly AircraftClassSpec[] OriginalSpecs =
    {
        // 1. FALCON X — Balanced Fighter (Preserves exact V1 feel & Raven X9 GLB)
        new AircraftClassSpec
        {
            ClassId = AircraftClassId.FalconX,
            CodeId = "falcon_x",
            DisplayName = "Falcon X",
            RoleSubtitle = "Tiêm kích Đa năng Cân bằng",
            AccentColor = new Color(0.96f, 0.50f, 0.14f),
            SpeedRating = 78,
            FirepowerRating = 75,
            DefenseRating = 76,
            AgilityRating = 77,
            AbilityKind = AircraftAbilityKind.EnergyShield,
            AbilityName = "Lá chắn Năng lượng",
            AbilityHudShortName = "KHIÊN",
            AbilityDescription = "Hồi tức thì 160 Khiên và giảm 50% sát thương nhận vào trong 3,5 giây (Hồi chiêu 14s).",
            AbilityDurationSeconds = 3.5f,
            AbilityCooldownSeconds = 14.0f,
            MaxHealth = 1000.0f,
            MaxShield = 300.0f,
            GunDamage = 52.0f,
            GunFireInterval = 0.095f,
            MaxMissileCharges = 2,
            MissileLockAcquireSeconds = CombatConfig.DefaultMissileLockAcquireSeconds,
            MinSpeed = 48.0f,
            MaxThrottleSpeed = 168.0f,
            BoostMaxSpeed = 228.0f,
            Acceleration = 58.0f,
            Deceleration = 42.0f,
            BoostAcceleration = 96.0f,
            PitchSpeedDeg = 78.0f,
            YawSpeedDeg = 48.0f,
            RollSpeedDeg = 138.0f,
            AngularResponsiveness = 8.5f,
            RollResponsiveness = 9.5f,
            MouseTurnBankAngleDeg = 30.0f,
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = "Đang dùng mẫu tạm res://assets/aircraft/SkyBattle_Raven_X9.glb (chờ thay bằng Falcon_X.glb bản cuối)."
        },

        // 2. VIPER R — High-Speed Interceptor (Forward-swept wings + Hyper Dash burst)
        new AircraftClassSpec
        {
            ClassId = AircraftClassId.ViperR,
            CodeId = "viper_r",
            DisplayName = "Viper R",
            RoleSubtitle = "Tiêm kích Đánh chặn Tốc độ cao",
            AccentColor = new Color(1.0f, 0.22f, 0.28f),
            SpeedRating = 95,
            FirepowerRating = 79,
            DefenseRating = 62,
            AgilityRating = 84,
            AbilityKind = AircraftAbilityKind.HyperDash,
            AbilityName = "Xung kích Siêu thanh",
            AbilityHudShortName = "XUNG KÍCH",
            AbilityDescription = "Bứt tốc cực mạnh lên ~1.130 km/h trong 2,2 giây, hồi 35 Boost & cắt đuôi khóa tên lửa (Hồi chiêu 11s).",
            AbilityDurationSeconds = 2.2f,
            AbilityCooldownSeconds = 11.0f,
            MaxHealth = 820.0f,
            MaxShield = 240.0f,
            GunDamage = 48.0f,
            GunFireInterval = 0.080f,
            MaxMissileCharges = 2,
            MissileLockAcquireSeconds = CombatConfig.DefaultMissileLockAcquireSeconds,
            MinSpeed = 56.0f,
            MaxThrottleSpeed = 196.0f,
            BoostMaxSpeed = 258.0f,
            Acceleration = 74.0f,
            Deceleration = 48.0f,
            BoostAcceleration = 118.0f,
            PitchSpeedDeg = 82.0f,
            YawSpeedDeg = 50.0f,
            RollSpeedDeg = 164.0f,
            AngularResponsiveness = 9.4f,
            RollResponsiveness = 11.0f,
            MouseTurnBankAngleDeg = 33.0f,
            UsesTemporaryProceduralModel = true,
            AssetReplacementNote = "Đang dùng mesh tạm cánh xuôi trước (Forward-Swept Canard) dựng bằng mã nguồn; cần thay bằng res://assets/aircraft/Viper_R.glb."
        },

        // 3. TITAN G — Heavy Armored Gunship (Twin-boom H-tail + Heavy Salvo Barrage)
        new AircraftClassSpec
        {
            ClassId = AircraftClassId.TitanG,
            CodeId = "titan_g",
            DisplayName = "Titan G",
            RoleSubtitle = "Cường kích Hạng nặng Bọc thép",
            AccentColor = new Color(0.95f, 0.72f, 0.20f),
            SpeedRating = 60,
            FirepowerRating = 95,
            DefenseRating = 96,
            AgilityRating = 54,
            AbilityKind = AircraftAbilityKind.HeavyBarrage,
            AbilityName = "Loạt Đạn Hạng Nặng",
            AbilityHudShortName = "LOẠT ĐẠN",
            AbilityDescription = "Khai hỏa liên tiếp 6 loạt pháo đôi công phá mạnh (12 viên × 92 sát thương) trong 1,1 giây (Hồi chiêu 12,5s).",
            AbilityDurationSeconds = 1.1f,
            AbilityCooldownSeconds = 12.5f,
            MaxHealth = 1450.0f,
            MaxShield = 450.0f,
            GunDamage = 68.0f,
            GunFireInterval = 0.115f,
            MaxMissileCharges = 3,
            MissileLockAcquireSeconds = CombatConfig.DefaultMissileLockAcquireSeconds,
            MinSpeed = 44.0f,
            MaxThrottleSpeed = 146.0f,
            BoostMaxSpeed = 198.0f,
            Acceleration = 46.0f,
            Deceleration = 38.0f,
            BoostAcceleration = 78.0f,
            PitchSpeedDeg = 55.0f,
            YawSpeedDeg = 35.0f,
            RollSpeedDeg = 94.0f,
            AngularResponsiveness = 6.0f,
            RollResponsiveness = 6.8f,
            MouseTurnBankAngleDeg = 24.0f,
            UsesTemporaryProceduralModel = true,
            AssetReplacementNote = "Đang dùng mesh tạm thân đôi đuôi chữ H & pod pháo cánh dựng bằng mã nguồn; cần thay bằng res://assets/aircraft/Titan_G.glb."
        },

        // 4. PHANTOM V — Stealth Agile Fighter (Tailless W-diamond flying wing + Radar Stealth)
        new AircraftClassSpec
        {
            ClassId = AircraftClassId.PhantomV,
            CodeId = "phantom_v",
            DisplayName = "Phantom V",
            RoleSubtitle = "Tiêm kích Tàng hình Siêu cơ động",
            AccentColor = new Color(0.68f, 0.36f, 1.0f),
            SpeedRating = 83,
            FirepowerRating = 76,
            DefenseRating = 66,
            AgilityRating = 97,
            AbilityKind = AircraftAbilityKind.RadarStealth,
            AbilityName = "Tàng hình Radar",
            AbilityHudShortName = "TÀNG HÌNH",
            AbilityDescription = "Ẩn tín hiệu trên radar địch, cắt khóa tên lửa và giảm tầm bị phát hiện xuống < 160m trong 4,5 giây (Hồi chiêu 14s).",
            AbilityDurationSeconds = 4.5f,
            AbilityCooldownSeconds = 14.0f,
            MaxHealth = 860.0f,
            MaxShield = 280.0f,
            GunDamage = 52.0f,
            GunFireInterval = 0.090f,
            MaxMissileCharges = 2,
            MissileLockAcquireSeconds = CombatConfig.DefaultMissileLockAcquireSeconds,
            MinSpeed = 46.0f,
            MaxThrottleSpeed = 176.0f,
            BoostMaxSpeed = 236.0f,
            Acceleration = 66.0f,
            Deceleration = 48.0f,
            BoostAcceleration = 104.0f,
            PitchSpeedDeg = 104.0f,
            YawSpeedDeg = 66.0f,
            RollSpeedDeg = 186.0f,
            AngularResponsiveness = 11.5f,
            RollResponsiveness = 12.5f,
            MouseTurnBankAngleDeg = 38.0f,
            UsesTemporaryProceduralModel = true,
            AssetReplacementNote = "Đang dùng mesh tạm cánh bay kim cương không đuôi đứng dựng bằng mã nguồn; cần thay bằng res://assets/aircraft/Phantom_V.glb."
        }
    };

    private static readonly AircraftClassSpec TitanclawSpec = TitanclawDefinition.CreateSpec();

    private static readonly AircraftClassSpec[] AllSpecs =
    [
        .. OriginalSpecs,
        OriginalSpecs[(int)AircraftClassId.FalconX] with
        {
            ClassId = AircraftClassId.RavenX9MkII,
            CodeId = "raven_x9_mk2",
            DisplayName = "Raven X9 Mk II",
            RoleSubtitle = "Tiêm kích đa năng",
            AccentColor = new Color(0.98f, 0.56f, 0.24f),
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/Raven_X9_MkII_Game.glb",
            ImportedModelScale = 0.74f,
            TrainingLaser = new(new Vector3(0.026f, 0.015f, -4.10f), new Color(1.0f, 0.46f, 0.08f))
        },
        OriginalSpecs[(int)AircraftClassId.ViperR] with
        {
            ClassId = AircraftClassId.RavenX9MkIII,
            CodeId = "raven_x9_mk3",
            DisplayName = "Raven X9 Mk III",
            RoleSubtitle = "Tiêm kích đánh chặn",
            AccentColor = new Color(0.45f, 0.83f, 1.0f),
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/Raven_X9_MkIII_Game.glb",
            ImportedModelScale = 0.63f,
            TrainingLaser = new(new Vector3(0.005f, 0.009f, -4.22f), new Color(0.12f, 0.74f, 1.0f))
        },
        OriginalSpecs[(int)AircraftClassId.TitanG] with
        {
            ClassId = AircraftClassId.ObsidianLeviathan,
            CodeId = "obsidian_leviathan",
            DisplayName = "Obsidian Leviathan",
            RoleSubtitle = "Cường kích hạng nặng",
            AccentColor = new Color(0.66f, 0.50f, 1.0f),
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/Obsidian_Leviathan_Game.glb",
            ImportedModelScale = 0.29f,
            TrainingLaser = new(new Vector3(0.004f, 0.0f, -3.42f), new Color(0.34f, 0.18f, 1.0f))
        },
        OriginalSpecs[(int)AircraftClassId.PhantomV] with
        {
            ClassId = AircraftClassId.VelyxInfinity,
            CodeId = "velyx_infinity",
            DisplayName = "VELYX Infinity",
            RoleSubtitle = "Tiêm kích tàng hình",
            AccentColor = new Color(0.70f, 0.58f, 1.0f),
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/VELYX_Infinity_Game.glb",
            ImportedModelScale = 0.19f,
            TrainingLaser = new(new Vector3(0.006f, 0.0f, -4.34f), new Color(0.52f, 0.47f, 1.0f))
        },
        OriginalSpecs[(int)AircraftClassId.FalconX] with
        {
            ClassId = AircraftClassId.VelyxApex,
            CodeId = "velyx_apex",
            DisplayName = "VELYX Apex Chrome",
            RoleSubtitle = "EX — INFINITY CLASS",
            AccentColor = new Color(0.64f, 0.32f, 1.0f),
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/VELYX_Apex_Game.glb",
            HangarModelPath = "res://assets/aircraft/VELYX_Apex.glb",
            ImportedModelScale = 0.19f,
            TrainingLaser = new(new Vector3(0.005f, 0.0f, -4.34f), new Color(0.49f, 0.20f, 1.0f))
        },
        OriginalSpecs[(int)AircraftClassId.FalconX] with
        {
            ClassId = AircraftClassId.KittyNeon,
            CodeId = "kitty_neon",
            DisplayName = "Pink Phantom",
            AbilityName = "Lá chắn Pink Phantom",
            AbilityHudShortName = "KHIÊN HỒNG",
            RoleSubtitle = "EXCLUSIVE EDITION · KITTY NEON",
            AccentColor = new Color(1.0f, 0.28f, 0.67f),
            UsesTemporaryProceduralModel = false,
            AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/Kitty_Neon_Game.glb",
            HangarModelPath = "res://assets/aircraft/Kitty_Neon.glb",
            ImportedModelScale = 0.24f,
            TrainingLaser = new(new Vector3(0.005f, -0.028f, -3.78f), new Color(1.0f, 0.18f, 0.55f))
        },
        TitanclawSpec,
        OriginalSpecs[(int)AircraftClassId.FalconX] with
        {
            ClassId = AircraftClassId.AstraS7,
            CodeId = "astra_s7", DisplayName = "Astra S-7",
            RoleSubtitle = "Tiêm kích ion đa năng", AccentColor = new Color("74DFFF"),
            UsesTemporaryProceduralModel = false, AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/astra_s7/Astra_S7_Game.glb",
            HangarModelPath = "res://assets/aircraft/astra_s7/Astra_S7_Master.glb",
            ImportedModelScale = 0.28f,
            TrainingLaser = new(new Vector3(0, 0, -3.8f), new Color("74DFFF"))
        },
        TitanclawSpec with
        {
            ClassId = AircraftClassId.RavagerMidnight,
            CodeId = "ravager_midnight", DisplayName = "Ravager Midnight",
            RoleSubtitle = "Cường kích Midnight", AccentColor = new Color("EF344A"),
            UsesTemporaryProceduralModel = false, AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/ravager_midnight/Ravager_Midnight_Game.glb",
            HangarModelPath = "res://assets/aircraft/ravager_midnight/Ravager_Midnight.glb",
            ImportedModelScale = 0.2f,
            TrainingLaser = TitanclawSpec.TrainingLaser!.Value with { MuzzleOffset = new(0, 0, -3.8f) }
        },
        OriginalSpecs[(int)AircraftClassId.ViperR] with
        {
            ClassId = AircraftClassId.Vx97Lancer,
            CodeId = "vx97_lancer", DisplayName = "VX-97 Lancer",
            RoleSubtitle = "Tiêm kích đánh chặn Auric Storm", AccentColor = new Color("FFD46A"),
            UsesTemporaryProceduralModel = false, AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/vx97_lancer/VX97_Lancer_Game.glb",
            HangarModelPath = "res://assets/aircraft/vx97_lancer/VX97_Lancer_Master.glb",
            ImportedModelScale = 0.42f,
            TrainingLaser = new(new Vector3(0, 0, -3.8f), new Color("FFD46A"))
        },
        OriginalSpecs[(int)AircraftClassId.TitanG] with
        {
            ClassId = AircraftClassId.XerathonMkII,
            CodeId = "xerathon_mk2", DisplayName = "Xerathon H-9 Mk II",
            RoleSubtitle = "Cường kích Abyssal Forge", AccentColor = new Color("6EC7FF"),
            UsesTemporaryProceduralModel = false, AssetReplacementNote = string.Empty,
            ImportedModelPath = "res://assets/aircraft/xerathon_mk2/Xerathon_MkII_Game.glb",
            HangarModelPath = "res://assets/aircraft/xerathon_mk2/Xerathon_MkII_Master.glb",
            ImportedModelScale = 0.19f,
            TrainingLaser = new(new Vector3(0, 0, -3.8f), new Color("6EC7FF"))
        },
        CarrierDefinition.CreateSpec(OriginalSpecs[0]),
        TitanclawSpec with
        {
            ClassId = AircraftClassId.RavagerReaperOverlord,
            CodeId = "ravager_reaper_overlord", DisplayName = "Ravager Reaper Overlord",
            RoleSubtitle = "Cường kích Overlord", AccentColor = new Color("C484FF"),
            ImportedModelPath = "res://assets/aircraft/ravager_reaper_overlord/Ravager_Overlord_Game.glb",
            HangarModelPath = "res://assets/aircraft/ravager_reaper_overlord/Ravager_Overlord.glb",
            ImportedModelScale = 0.14f,
            TrainingLaser = TitanclawSpec.TrainingLaser!.Value with { MuzzleOffset = new(0, 0, -3.42f) }
        }
    ];

    public static IReadOnlyList<AircraftClassSpec> All => AllSpecs;

    public static AircraftConfigSnapshot DefaultSnapshot { get; } = new(1, AllSpecs);

    public static AircraftClassSpec Get(AircraftClassId id)
    {
        int idx = (int)id;
        if (idx >= 0 && idx < AllSpecs.Length)
        {
            return AllSpecs[idx];
        }
        return AllSpecs[0];
    }

    public static AircraftClassSpec GetByCode(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            string normalized = code.Trim().ToLowerInvariant();
            foreach (AircraftClassSpec s in AllSpecs)
            {
                if (s.CodeId == normalized || s.ClassId.ToString().Equals(normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
        }
        return AllSpecs[0];
    }
}
