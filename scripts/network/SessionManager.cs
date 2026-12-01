using System;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;

namespace SkyBattle3D.Network;

/// <summary>Owns the live session of this worker.</summary>
internal sealed class SessionManager : IDisposable
{
    internal MatchSession? Active { get; private set; }

    internal MatchSession Open(DedicatedServerNode node, NetworkGateway network, SharedResourceCache resources,
        CombatSimulation combat, DominationSimulation domination, EndlessAirspaceSimulation endless,
        AzureServerOperations? operations, bool titanclawEnabled, float? supplyDuration,
        float? supplyCooldown, bool duplicateResultTest, SurvivalTuning? survivalTuning)
    {
        if (Active != null) throw new InvalidOperationException("This worker already owns a match session.");
        Active = new MatchSession(node, network, resources, combat, domination, endless,
            operations, titanclawEnabled, supplyDuration, supplyCooldown, duplicateResultTest, survivalTuning);
        return Active;
    }

    public void Dispose()
    {
        Active?.Dispose();
        Active = null;
    }
}
