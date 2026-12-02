using Godot;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal static class SurvivalNpcModels
{
    internal const string TitanFreighterPath = "res://assets/ships/titan_freighter/CT789.glb";
    internal const string HemoEc01Path = "res://assets/ships/hemo_ec01/HEMO_EC01.glb";

    internal static string ConvoyPath(SurvivalConvoyKind kind) => kind switch
    {
        SurvivalConvoyKind.TitanFreighter => TitanFreighterPath,
        SurvivalConvoyKind.HemoEc01 => HemoEc01Path,
        _ => CarrierDefinition.ModelPath
    };

    internal static string DroneName(SurvivalDroneKind kind) =>
        kind == SurvivalDroneKind.ScoutX1 ? "Scout Drone X1" : $"Drone {kind}";

    internal static string DronePath(SurvivalDroneKind kind) => kind == SurvivalDroneKind.ScoutX1
        ? "res://assets/aircraft/scout_drone_x1/Scout_Drone_X1.glb"
        : $"res://assets/aircraft/survival_drones/Drone_{kind}.glb";

    internal static (string Path, float Scale) EscortVisual(SurvivalEscortModel model) => model switch
    {
        SurvivalEscortModel.ScoutX1 => (DronePath(SurvivalDroneKind.ScoutX1), .8f),
        SurvivalEscortModel.DroneA => (DronePath(SurvivalDroneKind.A), .8f),
        SurvivalEscortModel.DroneB => (DronePath(SurvivalDroneKind.B), .8f),
        SurvivalEscortModel.DroneC => (DronePath(SurvivalDroneKind.C), .8f),
        SurvivalEscortModel.RavagerMidnight => (
            AircraftCatalog.Get(AircraftClassId.RavagerMidnight).ImportedModelPath ?? CarrierDefinition.DeckFighterPath,
            AircraftCatalog.Get(AircraftClassId.RavagerMidnight).ImportedModelScale),
        _ => (CarrierDefinition.DeckFighterPath, CarrierDefinition.DeckFighterScale)
    };

    internal static Transform3D Berth(SurvivalConvoyKind kind, int lane)
    {
        if (kind == SurvivalConvoyKind.Colossus) return CarrierDefinition.StarboardBayPose(lane);
        var position = kind == SurvivalConvoyKind.HemoEc01
            ? new Vector3(106f, -40f, 9f + (lane - 1) * 118f)
            : new Vector3(115f, -22f, (lane - 1) * 130f);
        return new(new Basis(Vector3.Up, -Mathf.Pi / 2), position);
    }
}
