using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private Label? _survivalStatus;
    private int _announcedConvoys;
    private System.Guid? _announcedHotspot;
    private bool _boundaryWarningActive;

    private void RefreshSurvivalStatus(bool mapOpen)
    {
        _survivalStatus?.Hide();
        if (_onlineClient?.LatestSurvivalWorld is not { } world || _aircraft == null ||
            _onlineClient.State != OnlineConnectionState.InMatch || _settingsOpen || mapOpen)
        {
            return;
        }

        int visibleConvoys = 0;
        foreach (var ship in world.Ships)
        {
            string name = SurvivalNpcModels.ConvoyName(ship.Kind);
            int bit = 1 << (int)ship.Kind;
            visibleConvoys |= bit;
            if ((_announcedConvoys & bit) == 0) PushNotification($"{name} spotted · {ship.Reward} energy");
        }
        _announcedConvoys = visibleConvoys;
        if (_onlineClient.LatestSurvivalHotspot is { } hotspot)
        {
            if (_announcedHotspot != hotspot.Id)
                PushNotification($"{SurvivalNpcModels.ConvoyName(hotspot.Convoy)} is moving toward a new hotspot.");
            _announcedHotspot = hotspot.Id;
        }
        else _announcedHotspot = null;

        float boundary = SurvivalProtocol.DistanceToBoundary(_aircraft.GlobalPosition);
        bool nearBoundary = boundary <= SurvivalProtocol.BoundaryWarningDistance;
        if (nearBoundary && !_boundaryWarningActive)
            PushNotification("TURN BACK · APPROACHING SECTOR EDGE");
        _boundaryWarningActive = nearBoundary;
    }

    private static string ObjectiveVector(Vector3 offset)
    {
        float bearing = Mathf.PosMod(Mathf.RadToDeg(Mathf.Atan2(offset.X, -offset.Z)), 360f);
        float distance = offset.Length();
        string formatted = distance >= 1000 ? $"{distance / 1000f:F1} km" : $"{distance:F0} m";
        return $"{Mathf.RoundToInt(bearing) % 360:000}° · {formatted}";
    }
}
