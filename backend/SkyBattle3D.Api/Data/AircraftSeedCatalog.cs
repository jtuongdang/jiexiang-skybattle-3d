using SkyBattle3D.Api.Models;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Api.Data;

/// <summary>
/// Authoritative default aircraft seed data mirrored directly from scripts/flight/AircraftCatalog.cs.
/// Preserves stable CodeId & ClassId values for DB foreign keys and online wire sync.
/// </summary>
public static class AircraftSeedCatalog
{
    private const float DefaultMissileLockAcquireSeconds = 0.60f;

    public sealed record SeedAircraftDefinition(
        AircraftCatalogRow Catalog,
        AircraftSimulationStatsDto Stats);

    public static bool SupportsTrainingLaser(string aircraftCode) => aircraftCode is
        "raven_x9_mk2" or "raven_x9_mk3" or "obsidian_leviathan" or "velyx_infinity"
        or "velyx_apex" or "kitty_neon" or "titanclaw_magma_crown"
        or "cvn01_colossus" or "astra_s7" or "ravager_midnight" or "vx97_lancer" or "xerathon_mk2"
        or "ravager_reaper_overlord";

    private static bool UsesTitanclawProfile(AircraftSimulationStatsDto stats) =>
        (stats.AircraftCode, stats.ClassId) is ("titanclaw_magma_crown", 10) or ("ravager_midnight", 12)
            or ("ravager_reaper_overlord", 16);

    public static void ApplyTitanclawProfile(List<AircraftSimulationStatsDto> items)
    {
        var profile = items.Find(item => item.ClassId == HeavyAircraftTuning.TitanclawClassId);
        if (profile == null) return;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.ClassId != profile.ClassId && UsesTitanclawProfile(item))
                items[i] = profile with { AircraftCode = item.AircraftCode, ClassId = item.ClassId };
        }
    }

    public static IReadOnlyList<SeedAircraftDefinition> BuildAll(string nowUtc)
    {
        var falconStats = new AircraftSimulationStatsDto(
            AircraftCode: "falcon_x",
            ClassId: 0,
            AbilityKind: 0,
            AbilityName: "Lá chắn Năng lượng",
            AbilityHudShortName: "KHIÊN",
            AbilityDescription: "Hồi tức thì 160 Khiên và giảm 50% sát thương nhận vào trong 3,5 giây (Hồi chiêu 14s).",
            AbilityDurationSeconds: 3.5f,
            AbilityCooldownSeconds: 14.0f,
            MaxHealth: 1000.0f,
            MaxShield: 300.0f,
            GunDamage: 52.0f,
            GunFireInterval: 0.095f,
            MaxMissileCharges: 2,
            MissileLockAcquireSeconds: DefaultMissileLockAcquireSeconds,
            MinSpeed: 48.0f,
            MaxThrottleSpeed: 168.0f,
            BoostMaxSpeed: 228.0f,
            Acceleration: 58.0f,
            Deceleration: 42.0f,
            BoostAcceleration: 96.0f,
            PitchSpeedDeg: 78.0f,
            YawSpeedDeg: 48.0f,
            RollSpeedDeg: 138.0f,
            AngularResponsiveness: 8.5f,
            RollResponsiveness: 9.5f,
            MouseTurnBankAngleDeg: 30.0f);

        var viperStats = new AircraftSimulationStatsDto(
            AircraftCode: "viper_r",
            ClassId: 1,
            AbilityKind: 1,
            AbilityName: "Xung kích Siêu thanh",
            AbilityHudShortName: "XUNG KÍCH",
            AbilityDescription: "Bứt tốc cực mạnh lên ~1.130 km/h trong 2,2 giây, hồi 35 Boost & cắt đuôi khóa tên lửa (Hồi chiêu 11s).",
            AbilityDurationSeconds: 2.2f,
            AbilityCooldownSeconds: 11.0f,
            MaxHealth: 820.0f,
            MaxShield: 240.0f,
            GunDamage: 48.0f,
            GunFireInterval: 0.080f,
            MaxMissileCharges: 2,
            MissileLockAcquireSeconds: DefaultMissileLockAcquireSeconds,
            MinSpeed: 56.0f,
            MaxThrottleSpeed: 196.0f,
            BoostMaxSpeed: 258.0f,
            Acceleration: 74.0f,
            Deceleration: 48.0f,
            BoostAcceleration: 118.0f,
            PitchSpeedDeg: 82.0f,
            YawSpeedDeg: 50.0f,
            RollSpeedDeg: 164.0f,
            AngularResponsiveness: 9.4f,
            RollResponsiveness: 11.0f,
            MouseTurnBankAngleDeg: 33.0f);

        var titanStats = new AircraftSimulationStatsDto(
            AircraftCode: "titan_g",
            ClassId: 2,
            AbilityKind: 2,
            AbilityName: "Loạt Đạn Hạng Nặng",
            AbilityHudShortName: "LOẠT ĐẠN",
            AbilityDescription: "Khai hỏa liên tiếp 6 loạt pháo đôi công phá mạnh (12 viên × 92 sát thương) trong 1,1 giây (Hồi chiêu 12,5s).",
            AbilityDurationSeconds: 1.1f,
            AbilityCooldownSeconds: 12.5f,
            MaxHealth: 1450.0f,
            MaxShield: 450.0f,
            GunDamage: 68.0f,
            GunFireInterval: 0.115f,
            MaxMissileCharges: 3,
            MissileLockAcquireSeconds: DefaultMissileLockAcquireSeconds,
            MinSpeed: 44.0f,
            MaxThrottleSpeed: 146.0f,
            BoostMaxSpeed: 198.0f,
            Acceleration: 46.0f,
            Deceleration: 38.0f,
            BoostAcceleration: 78.0f,
            PitchSpeedDeg: 55.0f,
            YawSpeedDeg: 35.0f,
            RollSpeedDeg: 94.0f,
            AngularResponsiveness: 6.0f,
            RollResponsiveness: 6.8f,
            MouseTurnBankAngleDeg: 24.0f);

        var phantomStats = new AircraftSimulationStatsDto(
            AircraftCode: "phantom_v",
            ClassId: 3,
            AbilityKind: 3,
            AbilityName: "Tàng hình Radar",
            AbilityHudShortName: "TÀNG HÌNH",
            AbilityDescription: "Ẩn tín hiệu trên radar địch, cắt khóa tên lửa và giảm tầm bị phát hiện xuống < 160m trong 4,5 giây (Hồi chiêu 14s).",
            AbilityDurationSeconds: 4.5f,
            AbilityCooldownSeconds: 14.0f,
            MaxHealth: 860.0f,
            MaxShield: 280.0f,
            GunDamage: 52.0f,
            GunFireInterval: 0.090f,
            MaxMissileCharges: 2,
            MissileLockAcquireSeconds: DefaultMissileLockAcquireSeconds,
            MinSpeed: 46.0f,
            MaxThrottleSpeed: 176.0f,
            BoostMaxSpeed: 236.0f,
            Acceleration: 66.0f,
            Deceleration: 48.0f,
            BoostAcceleration: 104.0f,
            PitchSpeedDeg: 104.0f,
            YawSpeedDeg: 66.0f,
            RollSpeedDeg: 186.0f,
            AngularResponsiveness: 11.5f,
            RollResponsiveness: 12.5f,
            MouseTurnBankAngleDeg: 38.0f);

        var omegaStats = falconStats with
        {
            AircraftCode = "titanclaw_magma_crown",
            ClassId = 10,
            AbilityKind = 4,
            AbilityName = "Magma Dominion",
            AbilityHudShortName = "DOMINION",
            AbilityDescription = "Trường magma ở cự ly gần. F đánh thức Dragon Crown, R tích tụ Omega Singularity.",
            AbilityDurationSeconds = 6f, AbilityCooldownSeconds = 10f,
            MaxHealth = 20000f, MaxShield = 12000f, GunDamage = 420f, GunFireInterval = 0.05f, MaxMissileCharges = 8,
            MissileLockAcquireSeconds = DefaultMissileLockAcquireSeconds, MinSpeed = 46f,
            MaxThrottleSpeed = 1400f / 3.6f, BoostMaxSpeed = 2400f / 3.6f,
            Acceleration = 95f, Deceleration = 75f, BoostAcceleration = 220f,
            PitchSpeedDeg = 68f, YawSpeedDeg = 48f, RollSpeedDeg = 110f,
            AngularResponsiveness = 3.7f, RollResponsiveness = 4.2f, MouseTurnBankAngleDeg = 26f
        };

        return
        [
            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "falcon_x", 0, "Falcon X", "Tiêm kích Đa năng Cân bằng", "#F58024",
                    false, "Đang dùng mẫu tạm res://assets/aircraft/SkyBattle_Raven_X9.glb (chờ thay bằng Falcon_X.glb bản cuối).",
                    null, null, 1.0f, AcquisitionModes.Free, 0, 78, 75, 76, 77, nowUtc),
                falconStats),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "viper_r", 1, "Viper R", "Tiêm kích Đánh chặn Tốc độ cao", "#FF3847",
                    true, "Đang dùng mesh tạm cánh xuôi trước (Forward-Swept Canard) dựng bằng mã nguồn; cần thay bằng res://assets/aircraft/Viper_R.glb.",
                    null, null, 1.0f, AcquisitionModes.Coins, 300, 95, 79, 62, 84, nowUtc),
                viperStats),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "titan_g", 2, "Titan G", "Cường kích Hạng nặng Bọc thép", "#F2B833",
                    true, "Đang dùng mesh tạm thân đôi đuôi chữ H & pod pháo cánh dựng bằng mã nguồn; cần thay bằng res://assets/aircraft/Titan_G.glb.",
                    null, null, 1.0f, AcquisitionModes.Coins, 450, 60, 95, 96, 54, nowUtc),
                titanStats),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "phantom_v", 3, "Phantom V", "Tiêm kích Tàng hình Siêu cơ động", "#AD5CFF",
                    true, "Đang dùng mesh tạm cánh bay kim cương không đuôi đứng dựng bằng mã nguồn; cần thay bằng res://assets/aircraft/Phantom_V.glb.",
                    null, null, 1.0f, AcquisitionModes.Coins, 500, 83, 76, 66, 97, nowUtc),
                phantomStats),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "raven_x9_mk2", 4, "Raven X9 Mk II", "Tiêm kích đa năng", "#FA8F3D",
                    false, "", "res://assets/aircraft/Raven_X9_MkII_Game.glb", null, 0.74f,
                    AcquisitionModes.Coins, 650, 78, 75, 76, 77, nowUtc),
                falconStats with { AircraftCode = "raven_x9_mk2", ClassId = 4 }),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "raven_x9_mk3", 5, "Raven X9 Mk III", "Tiêm kích đánh chặn", "#73D4FF",
                    false, "", "res://assets/aircraft/Raven_X9_MkIII_Game.glb", null, 0.63f,
                    AcquisitionModes.Coins, 800, 95, 79, 62, 84, nowUtc),
                viperStats with { AircraftCode = "raven_x9_mk3", ClassId = 5 }),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "obsidian_leviathan", 6, "Obsidian Leviathan", "Cường kích hạng nặng", "#A880FF",
                    false, "", "res://assets/aircraft/Obsidian_Leviathan_Game.glb", null, 0.29f,
                    AcquisitionModes.Coins, 1000, 60, 95, 96, 54, nowUtc),
                titanStats with { AircraftCode = "obsidian_leviathan", ClassId = 6 }),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "velyx_infinity", 7, "VELYX Infinity", "Tiêm kích tàng hình", "#B394FF",
                    false, "", "res://assets/aircraft/VELYX_Infinity_Game.glb", null, 0.19f,
                    AcquisitionModes.Coins, 1200, 83, 76, 66, 97, nowUtc),
                phantomStats with { AircraftCode = "velyx_infinity", ClassId = 7 }),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "velyx_apex", 8, "VELYX Apex Chrome", "EX — INFINITY CLASS", "#A352FF",
                    false, "", "res://assets/aircraft/VELYX_Apex_Game.glb", "res://assets/aircraft/VELYX_Apex.glb", 0.19f,
                    AcquisitionModes.Coins, 2500, 78, 75, 76, 77, nowUtc),
                falconStats with { AircraftCode = "velyx_apex", ClassId = 8 }),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "kitty_neon", 9, "Pink Phantom", "EXCLUSIVE EDITION · KITTY NEON", "#FF47AB",
                    false, "", "res://assets/aircraft/Kitty_Neon_Game.glb", "res://assets/aircraft/Kitty_Neon.glb", 0.24f,
                    AcquisitionModes.Diamonds, 0, 78, 75, 76, 77, nowUtc, DiamondPrice: 680),
                falconStats with
                {
                    AircraftCode = "kitty_neon",
                    ClassId = 9,
                    AbilityName = "Lá chắn Pink Phantom",
                    AbilityHudShortName = "KHIÊN HỒNG"
                }),

            new SeedAircraftDefinition(
                new AircraftCatalogRow(
                    "titanclaw_magma_crown", 10, "TITANCLAW-X Ω", "MAGMA DRAGON CROWN · OMEGA SUPREME CLASS", "#FF512D",
                    false, "", "res://assets/aircraft/titanclaw/Titanclaw_Magma_Crown_Game_Runtime.glb",
                    "res://assets/aircraft/titanclaw/Titanclaw_Magma_Crown_Runtime.glb", 0.075f,
                    AcquisitionModes.Diamonds, 0, 100, 100, 100, 78, nowUtc, DiamondPrice: 1280),
                omegaStats),
            new SeedAircraftDefinition(
                new AircraftCatalogRow("astra_s7", 11, "Astra S-7", "Tiêm kích ion đa năng", "#74DFFF",
                    false, "", "res://assets/aircraft/astra_s7/Astra_S7_Game.glb",
                    "res://assets/aircraft/astra_s7/Astra_S7_Master.glb", 0.28f,
                    AcquisitionModes.Free, 0, 78, 75, 76, 77, nowUtc),
                falconStats with { AircraftCode = "astra_s7", ClassId = 11 }),
            new SeedAircraftDefinition(
                new AircraftCatalogRow("ravager_midnight", 12, "Ravager Midnight", "Cường kích Midnight", "#EF344A",
                    false, "", "res://assets/aircraft/ravager_midnight/Ravager_Midnight_Game.glb",
                    "res://assets/aircraft/ravager_midnight/Ravager_Midnight.glb", 0.2f,
                    AcquisitionModes.Free, 0, 100, 100, 100, 78, nowUtc),
                omegaStats with { AircraftCode = "ravager_midnight", ClassId = 12 }),
            new SeedAircraftDefinition(
                new AircraftCatalogRow("vx97_lancer", 13, "VX-97 Lancer", "Tiêm kích đánh chặn Auric Storm", "#FFD46A",
                    false, "", "res://assets/aircraft/vx97_lancer/VX97_Lancer_Game.glb",
                    "res://assets/aircraft/vx97_lancer/VX97_Lancer_Master.glb", 0.42f,
                    AcquisitionModes.Free, 0, 95, 79, 62, 84, nowUtc),
                viperStats with { AircraftCode = "vx97_lancer", ClassId = 13 }),
            new SeedAircraftDefinition(
                new AircraftCatalogRow("xerathon_mk2", 14, "Xerathon H-9 Mk II", "Cường kích Abyssal Forge", "#6EC7FF",
                    false, "", "res://assets/aircraft/xerathon_mk2/Xerathon_MkII_Game.glb",
                    "res://assets/aircraft/xerathon_mk2/Xerathon_MkII_Master.glb", 0.19f,
                    AcquisitionModes.Free, 0, 60, 95, 96, 54, nowUtc),
                titanStats with { AircraftCode = "xerathon_mk2", ClassId = 14 }),
            new SeedAircraftDefinition(
                new AircraftCatalogRow("cvn01_colossus", 15, "CVN-01 Colossus", "CHỈ HUY CHIẾN HẠM · 4v4", "#69DFFF",
                    false, "", "res://assets/ships/colossus/CVN01_Gameplay.glb",
                    "res://assets/ships/colossus/CVN01_Gameplay.glb", .6f,
                    AcquisitionModes.Free, 0, 25, 95, 100, 12, nowUtc),
                falconStats with { AircraftCode = "cvn01_colossus", ClassId = 15,
                    MinSpeed = 0, MaxThrottleSpeed = 80, BoostMaxSpeed = 110,
                    Acceleration = 10, Deceleration = 10, BoostAcceleration = 12,
                    PitchSpeedDeg = 20, YawSpeedDeg = 6, RollSpeedDeg = 45,
                    AngularResponsiveness = 2, RollResponsiveness = 2,
                    MaxHealth = 40000, MaxShield = 12000, MaxMissileCharges = 4,
                    GunDamage = 100, GunFireInterval = .12f,
                    Laser = new AircraftLaserStatsDto(.25f, 5, 180, 1600) }),
            new SeedAircraftDefinition(
                new AircraftCatalogRow("ravager_reaper_overlord", 16, "Ravager Reaper Overlord", "Cường kích Overlord", "#C484FF",
                    false, "", "res://assets/aircraft/ravager_reaper_overlord/Ravager_Overlord_Game.glb",
                    "res://assets/aircraft/ravager_reaper_overlord/Ravager_Overlord.glb", .14f,
                    AcquisitionModes.Free, 0, 100, 100, 100, 78, nowUtc),
                omegaStats with { AircraftCode = "ravager_reaper_overlord", ClassId = 16 })
        ];
    }

    public static string? ValidateSimulationStats(AircraftSimulationStatsDto s)
    {
        bool flagship = UsesTitanclawProfile(s);
        if (s.Heavy is { } heavy && (!flagship || !heavy.IsValid()))
            return $"[{s.AircraftCode}] Thông số laser hạng nặng hoặc động cơ không hợp lệ.";
        if (s.Laser is { } laser)
        {
            if (!SupportsTrainingLaser(s.AircraftCode)) return $"[{s.AircraftCode}] Máy bay này chưa được trang bị laser.";
            if (!float.IsFinite(laser.ChargeSeconds) || laser.ChargeSeconds is < 0.01f or > 5f)
                return $"[{s.AircraftCode}] Thời gian nạp laser phải nằm trong khoảng 0,01–5 giây.";
            if (!float.IsFinite(laser.MaxDurationSeconds) || laser.MaxDurationSeconds is < 0.1f or > 10f)
                return $"[{s.AircraftCode}] Thời lượng chiếu laser phải nằm trong khoảng 0,1–10 giây.";
            if (!float.IsFinite(laser.DamagePerSecond) || laser.DamagePerSecond is < 1f or > 1000f)
                return $"[{s.AircraftCode}] Sát thương laser phải nằm trong khoảng 1–1.000 mỗi giây.";
            if (!float.IsFinite(laser.MaxRangeMeters) || laser.MaxRangeMeters is < 1f or > 5000f)
                return $"[{s.AircraftCode}] Tầm laser phải nằm trong khoảng 1–5.000 m.";
        }

        bool carrier = s.AircraftCode == "cvn01_colossus" && s.ClassId == 15;
        float healthLimit = flagship || carrier ? 50000f : 5000f;
        float shieldLimit = flagship || carrier ? 30000f : 3000f;
        float cruiseLimit = flagship ? 500f : 320f;
        float boostLimit = flagship ? 800f : 420f;
        if (!float.IsFinite(s.MaxHealth) || s.MaxHealth < 200f || s.MaxHealth > healthLimit)
            return $"[{s.AircraftCode}] MaxHealth phải nằm trong khoảng 200..{healthLimit}.";
        if (!float.IsFinite(s.MaxShield) || s.MaxShield < 0f || s.MaxShield > shieldLimit)
            return $"[{s.AircraftCode}] MaxShield phải nằm trong khoảng 0..{shieldLimit}.";
        if (s.GunDamage is < 5f or > 500f) return $"[{s.AircraftCode}] GunDamage phải nằm trong khoảng 5..500.";
        if (s.GunFireInterval is < 0.03f or > 1.50f) return $"[{s.AircraftCode}] GunFireInterval phải nằm trong khoảng 0.03..1.50s.";
        if (s.MaxMissileCharges is < 0 or > 8) return $"[{s.AircraftCode}] MaxMissileCharges phải nằm trong khoảng 0..8.";
        if (s.MissileLockAcquireSeconds is < 0.25f or > 5.0f) return $"[{s.AircraftCode}] MissileLockAcquireSeconds phải nằm trong khoảng 0.25..5.0s.";
        if (s.AbilityDurationSeconds is < 0.2f or > 15.0f) return $"[{s.AircraftCode}] AbilityDurationSeconds phải nằm trong khoảng 0.2..15.0s.";
        if (s.AbilityCooldownSeconds is < 2.0f or > 60.0f) return $"[{s.AircraftCode}] AbilityCooldownSeconds phải nằm trong khoảng 2.0..60.0s.";
        if (!float.IsFinite(s.MinSpeed) || s.MinSpeed < (carrier ? 0 : 20) || s.MinSpeed > 120) return $"[{s.AircraftCode}] MinSpeed phải nằm trong khoảng 20..120.";
        if (!float.IsFinite(s.MaxThrottleSpeed) || s.MaxThrottleSpeed < 80f || s.MaxThrottleSpeed > cruiseLimit || s.MaxThrottleSpeed <= s.MinSpeed)
            return $"[{s.AircraftCode}] MaxThrottleSpeed phải trong 80..{cruiseLimit} và lớn hơn MinSpeed.";
        if (!float.IsFinite(s.BoostMaxSpeed) || s.BoostMaxSpeed < 110f || s.BoostMaxSpeed > boostLimit || s.BoostMaxSpeed < s.MaxThrottleSpeed)
            return $"[{s.AircraftCode}] BoostMaxSpeed phải trong 110..{boostLimit} và >= MaxThrottleSpeed.";
        if (s.Acceleration is < 10f or > 260f || s.Deceleration is < 10f or > 260f || s.BoostAcceleration is < 10f or > 260f)
            return $"[{s.AircraftCode}] Gia tốc bay phải nằm trong khoảng 10..260.";
        if (s.PitchSpeedDeg is < 20f or > 180f) return $"[{s.AircraftCode}] PitchSpeedDeg phải nằm trong khoảng 20..180.";
        if (!float.IsFinite(s.YawSpeedDeg) || s.YawSpeedDeg < (carrier ? 2 : 15) || s.YawSpeedDeg > 140) return $"[{s.AircraftCode}] YawSpeedDeg phải nằm trong khoảng 15..140.";
        if (s.RollSpeedDeg is < 40f or > 300f) return $"[{s.AircraftCode}] RollSpeedDeg phải nằm trong khoảng 40..300.";
        if (s.AngularResponsiveness is < 2f or > 25f || s.RollResponsiveness is < 2f or > 25f)
            return $"[{s.AircraftCode}] Độ nhạy góc (Responsiveness) phải nằm trong khoảng 2..25.";
        if (s.MouseTurnBankAngleDeg is < 5f or > 65f) return $"[{s.AircraftCode}] MouseTurnBankAngleDeg phải nằm trong khoảng 5..65.";
        return null;
    }
}
