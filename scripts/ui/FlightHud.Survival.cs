using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private Label? _survivalStatus;
    private int _announcedConvoys;
    private System.Guid? _announcedHotspot;

    private void RefreshSurvivalStatus(bool mapOpen)
    {
        if (_onlineClient?.LatestSurvivalWorld is not { } world || _aircraft == null ||
            _onlineClient.State != OnlineConnectionState.InMatch || _settingsOpen || mapOpen)
        {
            _survivalStatus?.Hide();
            return;
        }

        if (_survivalStatus == null)
        {
            _survivalStatus = new Label { HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore };
            _survivalStatus.AddThemeFontSizeOverride("font_size", 17);
            _survivalStatus.AddThemeColorOverride("font_color", new Color("b8f3ff"));
            _survivalStatus.AddThemeColorOverride("font_outline_color", new Color("071a28"));
            _survivalStatus.AddThemeConstantOverride("outline_size", 7);
            AddChild(_survivalStatus);
            _survivalStatus.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
            _survivalStatus.OffsetLeft = -295f;
            _survivalStatus.OffsetRight = 295f;
            _survivalStatus.OffsetTop = 62f;
        }

        Vector3 own = _aircraft.GlobalPosition;
        string progress = world.NextTierEnergy == 0 ? $"{world.Energy:N0} ENERGY · MAX TIER"
            : $"{world.Energy:N0}/{world.NextTierEnergy:N0} ENERGY";
        string objective = "Collect energy clusters";
        int visibleConvoys = 0;
        foreach (var ship in world.Ships)
        {
            string name = SurvivalNpcModels.ConvoyName(ship.Kind);
            int bit = 1 << (int)ship.Kind;
            visibleConvoys |= bit;
            if ((_announcedConvoys & bit) == 0) PushNotification($"{name} spotted · {ship.Reward} energy");
            int docked = System.Numerics.BitOperations.PopCount((uint)ship.DockedEscorts);
            string status = $"{name.ToUpperInvariant()} · {ObjectiveVector(ship.Position - own)} · {ship.Health} HP";
            if (ship.Shield > 0) status += $" + {ship.Shield} SHIELD";
            status += $" · {ship.Reward} ENERGY · {docked} DOCKED";
            objective = visibleConvoys == bit ? status : objective + "\n" + status;
        }
        _announcedConvoys = visibleConvoys;
        if (_onlineClient.LatestSurvivalHotspot is { } hotspot)
        {
            if (_announcedHotspot != hotspot.Id)
                PushNotification($"{SurvivalNpcModels.ConvoyName(hotspot.Convoy)} is moving toward a new hotspot.");
            _announcedHotspot = hotspot.Id;
            int seconds = hotspot.SecondsRemaining;
            objective += $"\nCONVOY HOTSPOT · {ObjectiveVector(hotspot.Position - own)} · {seconds / 60:00}:{seconds % 60:00}";
        }
        else _announcedHotspot = null;
        if (_onlineClient.LatestSurvivalScouts is { } scouts)
        {
            ScoutFlockMarker nearest = default;
            float distance = float.PositiveInfinity;
            foreach (var flock in scouts.Flocks)
            {
                float distanceToFlock = own.DistanceSquaredTo(flock.Center);
                if (distanceToFlock >= distance) continue;
                nearest = flock;
                distance = distanceToFlock;
            }
            objective += nearest.Alive > 0
                ? $"\nMISSION 2 · {SurvivalNpcModels.DroneName(nearest.Kind).ToUpperInvariant()} · {ObjectiveVector(nearest.Center - own)} · {nearest.Alive} ACTIVE · {nearest.Reward} ENERGY EACH"
                : "\nMISSION 2 · NO ACTIVE DRONE FLOCKS";
        }
        if (world.Pickups.Length > 0)
            objective += $"\nNEAREST ENERGY · {ObjectiveVector(world.Pickups[0].Position - own)}";
        if (world.Bounties.Length > 0)
        {
            SurvivalBountySnapshot nearest = world.Bounties[0];
            foreach (var candidate in world.Bounties)
                if (candidate.Sector.DistanceSquaredTo(own) < nearest.Sector.DistanceSquaredTo(own)) nearest = candidate;
            objective += $"\nBOUNTY SECTOR · TIER {nearest.Tier} · {ObjectiveVector(nearest.Sector - own)} · {nearest.Reward} ENERGY";
        }

        float boundary = SurvivalProtocol.DistanceToBoundary(own);
        if (boundary <= SurvivalProtocol.BoundaryWarningDistance)
            objective = $"TURN BACK · SECTOR EDGE {Mathf.Max(0, boundary):0} m\n{objective}";
        if (!_aircraft.CombatState.IsAlive)
            objective = $"RESPAWNING AT LEVEL 1\n{objective}";
        _survivalStatus.Text = $"LEVEL {world.Tier}/{world.MaxTier} · {progress} · {world.PilotCount} PILOTS\n{objective}";
        _survivalStatus.Show();
    }

    private static string ObjectiveVector(Vector3 offset)
    {
        float bearing = Mathf.PosMod(Mathf.RadToDeg(Mathf.Atan2(offset.X, -offset.Z)), 360f);
        float distance = offset.Length();
        string formatted = distance >= 1000 ? $"{distance / 1000f:F1} km" : $"{distance:F0} m";
        return $"{Mathf.RoundToInt(bearing) % 360:000}° · {formatted}";
    }
}
