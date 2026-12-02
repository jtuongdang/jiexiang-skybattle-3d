using System;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal readonly record struct SurvivalTier(ushort Energy, ushort Bounty);

internal sealed class SurvivalRules
{
    internal const int SupportedTiers = 20;
    internal const int EnergyCap = ushort.MaxValue;
    internal static SurvivalRules P0(SurvivalTuning tuning) => new(
        new(0, 0),
        new((ushort)tuning.Tier2Energy, 0),
        new((ushort)tuning.Tier3Energy, (ushort)tuning.Tier3Bounty));

    private readonly SurvivalTier[] _tiers;
    internal byte TierCount => (byte)_tiers.Length;

    internal SurvivalRules(params SurvivalTier[] tiers)
    {
        if (tiers.Length is < 1 or > SupportedTiers || tiers[0] != new SurvivalTier(0, 0))
            throw new ArgumentException("Survival must start at zero energy and with no bounty.", nameof(tiers));
        for (int i = 1; i < tiers.Length; i++)
            if (tiers[i].Energy <= tiers[i - 1].Energy)
                throw new ArgumentException("Evolution thresholds must be strictly increasing.", nameof(tiers));
        _tiers = (SurvivalTier[])tiers.Clone();
    }

    internal byte TierAtEnergy(int energy)
    {
        int tier = 0;
        while (tier + 1 < _tiers.Length && energy >= _tiers[tier + 1].Energy) tier++;
        return (byte)(tier + 1);
    }

    internal SurvivalTier Get(byte tier) => _tiers[tier - 1];
    internal ushort NextThreshold(byte tier) => tier < TierCount ? _tiers[tier].Energy : (ushort)0;

    internal static bool SupportsSkin(AircraftClassId appearance) =>
        Enum.IsDefined(appearance) && appearance != AircraftClassId.Colossus;

    internal static float WeaponMultiplier(byte tier) => 1f + (tier - 1) * 0.1f;

    internal static void ApplyCombatLevel(CombatantState state, byte tier)
    {
        AircraftClassSpec airframe = AircraftCatalog.DefaultSnapshot.Get(AircraftClassId.FalconX);
        state.MaxHealth = airframe.MaxHealth * (1f + (tier - 1) * 0.15f);
        state.MaxShield = airframe.MaxShield * (1f + (tier - 1) * 0.1f);
        state.GunDamage = airframe.GunDamage * WeaponMultiplier(tier);
    }

    // The first entry into the pickup sphere decides contested cores, independent of slot order.
    internal static float ContactFraction(Vector3 from, Vector3 to, Vector3 center, float radius)
    {
        Vector3 offset = from - center;
        float c = offset.LengthSquared() - radius * radius;
        if (c <= 0) return 0;
        Vector3 movement = to - from;
        float a = movement.LengthSquared();
        float b = offset.Dot(movement);
        float discriminant = b * b - a * c;
        if (a <= 0 || b >= 0 || discriminant < 0) return float.PositiveInfinity;
        float t = (-b - MathF.Sqrt(discriminant)) / a;
        return t <= 1 ? t : float.PositiveInfinity;
    }
}
