using System.Threading.Tasks;
using SkyBattle3D.Flight;
using SkyBattle3D.Rockets;

namespace SkyBattle3D.Network;

/// <summary>Loads and retains the most recent published configuration for this worker.</summary>
internal sealed class SharedResourceCache
{
    internal readonly record struct Snapshot(AircraftConfigSnapshot Aircraft, int RocketVersion);

    internal Snapshot Current { get; private set; } = new(AircraftCatalog.DefaultSnapshot, 0);

    internal async Task<(AircraftConfigSnapshot? Aircraft, int? Rockets)> Load(bool useDefaultAircraft = false)
    {
        Task<SkyBattle3D.Rockets.RocketCatalog?> rocketsTask = RocketSources.FetchCatalogAsync(null);
        Task<AircraftConfigSnapshot?>? aircraftTask = useDefaultAircraft ? null : BackendEconomyClient.FetchPublishedConfigAsync();
        var rockets = await rocketsTask.ConfigureAwait(false);
        var aircraft = aircraftTask == null ? null : await aircraftTask.ConfigureAwait(false);
        return (aircraft, rockets?.Version);
    }

    internal Snapshot Publish((AircraftConfigSnapshot? Aircraft, int? Rockets) fetched)
    {
        Current = new(fetched.Aircraft ?? Current.Aircraft, fetched.Rockets ?? Current.RocketVersion);
        return Current;
    }
}
