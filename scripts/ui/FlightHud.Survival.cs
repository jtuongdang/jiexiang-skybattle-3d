using System;
using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private Control? _survivalPanel;
    private Label? _survivalTierLabel;
    private Label? _survivalEnergyLabel;
    private Label? _survivalRiskLabel;
    private Label? _survivalObjectiveLabel;
    private HudMeter? _survivalEnergyBar;
    private int _announcedConvoys;
    private Guid? _announcedHotspot;
    private bool _boundaryWarningActive;
    private byte _lastSurvivalTier;
    private ushort _lastSurvivalEnergy;
    private bool _survivalTracked;

    private void EnsureSurvivalPanel()
    {
        if (_survivalPanel != null || _hudRoot == null) return;
        // Integrated compact Survival Tier & Energy module docked directly above FlightTelemetry (x=-254..-30, w=224).
        HudFrame frame = PlaceHud(_hudRoot, new HudFrame { Name = "SurvivalSlimStrip", Cut = 8, Visible = false },
            new Rect2(-254, -196, 224, 38), new Vector2(1, 1));
        _survivalPanel = frame;

        _survivalTierLabel = PlaceHud(frame, HudLabel("TIER 1/3", 11, HudCyan, HorizontalAlignment.Left),
            new Rect2(12, 4, 118, 16));
        _survivalTierLabel.AddThemeColorOverride("font_outline_color", new Color("#041420"));
        _survivalTierLabel.AddThemeConstantOverride("outline_size", 3);

        _survivalEnergyLabel = PlaceHud(frame, HudLabel("0/40 E", 11, Colors.White, HorizontalAlignment.Right),
            new Rect2(124, 4, 88, 16));
        _survivalEnergyLabel.AddThemeColorOverride("font_outline_color", new Color("#041420"));
        _survivalEnergyLabel.AddThemeConstantOverride("outline_size", 3);

        _survivalRiskLabel = PlaceHud(frame, HudLabel("", 10, new Color("ff6b6b"), HorizontalAlignment.Right),
            new Rect2(124, -14, 88, 14));
        _survivalRiskLabel.Visible = false;

        _survivalEnergyBar = PlaceHud(frame, new HudMeter { Flat = true }, new Rect2(12, 23, 200, 8));

        _survivalObjectiveLabel = PlaceHud(frame, HudLabel("", 10, new Color("ffb45f"), HorizontalAlignment.Left),
            new Rect2(12, -14, 120, 14));
        _survivalObjectiveLabel.Visible = false;
    }

    private void RefreshSurvivalStatus(bool mapOpen)
    {
        if (_onlineClient?.LatestSurvivalWorld is not { } world || _aircraft == null ||
            _onlineClient.State != OnlineConnectionState.InMatch || _settingsOpen || mapOpen || _minimalHud)
        {
            if (_survivalPanel != null) _survivalPanel.Visible = false;
            return;
        }

        EnsureSurvivalPanel();
        if (_survivalPanel != null) _survivalPanel.Visible = true;

        bool isBounty = world.Tier >= world.MaxTier;
        int hpBonus = (world.Tier - 1) * 15;
        int dmgBonus = (world.Tier - 1) * 10;

        if (_survivalTierLabel != null)
        {
            _survivalTierLabel.Text = world.Tier > 1
                ? $"TIER {world.Tier}/{world.MaxTier} (+{dmgBonus}% DMG)"
                : $"TIER {world.Tier}/{world.MaxTier}";
            _survivalTierLabel.AddThemeColorOverride("font_color", isBounty ? new Color("ffcc65") : HudCyan);
        }

        if (_survivalEnergyLabel != null)
        {
            _survivalEnergyLabel.Text = world.NextTierEnergy > 0
                ? $"{world.Energy}/{world.NextTierEnergy} E"
                : $"{world.Energy} E (MAX)";
        }

        if (_survivalRiskLabel != null)
        {
            _survivalRiskLabel.Visible = isBounty;
            if (isBounty)
            {
                _survivalRiskLabel.Text = "⚠ BOUNTY";
                _survivalRiskLabel.AddThemeColorOverride("font_color", new Color("ff6b6b"));
            }
        }

        if (_survivalEnergyBar != null)
        {
            float ratio = world.NextTierEnergy > 0
                ? Mathf.Clamp((float)world.Energy / world.NextTierEnergy, 0f, 1f)
                : 1f;
            _survivalEnergyBar.SetMeter(ratio, isBounty ? new Color("ffcc65") : new Color("4ee8ff"));
        }

        if (!_survivalTracked)
        {
            _survivalTracked = true;
            _lastSurvivalTier = world.Tier;
            _lastSurvivalEnergy = world.Energy;
        }
        else
        {
            if (world.Tier > _lastSurvivalTier)
            {
                string evolved = $"★ EVOLVED TIER {world.Tier}! +{hpBonus}% HP · +{dmgBonus}% DMG";
                PushNotification(isBounty ? $"{evolved} · ⚠ YOU ARE NOW A BOUNTY TARGET!" : evolved);
            }
            else if (world.Tier < _lastSurvivalTier)
            {
                PushNotification("ENERGY LOST · REBUILD FROM TIER 1");
            }
            else if (world.Energy > _lastSurvivalEnergy)
            {
                PushNotification($"+{world.Energy - _lastSurvivalEnergy}⚡ ENERGY ({world.Energy})");
            }
            _lastSurvivalTier = world.Tier;
            _lastSurvivalEnergy = world.Energy;
        }

        // Nearest high-value prey / convoy / hotspot objective
        Vector3 pos = _aircraft.GlobalPosition;
        string objectiveText = $"⚡ {world.Pickups.Length} LÕI NĂNG LƯỢNG GẦN BẠN · SĂN DRONE & LÕI ĐỂ LÊN TIER";
        Color objectiveColor = new("bfe8ff");

        if (world.Bounties.Length > 0)
        {
            var nearest = world.Bounties[0];
            float bestDist = pos.DistanceSquaredTo(nearest.Sector);
            for (int i = 1; i < world.Bounties.Length; i++)
            {
                float d = pos.DistanceSquaredTo(world.Bounties[i].Sector);
                if (d < bestDist) { bestDist = d; nearest = world.Bounties[i]; }
            }
            objectiveText = $"🎯 BOUNTY TIER {nearest.Tier} (+{nearest.Reward}⚡) · {ObjectiveVector(nearest.Sector - pos)}";
            objectiveColor = new("ff7b82");
        }
        else if (world.Ships.Length > 0)
        {
            var nearest = world.Ships[0];
            float bestDist = pos.DistanceSquaredTo(nearest.Position);
            for (int i = 1; i < world.Ships.Length; i++)
            {
                float d = pos.DistanceSquaredTo(world.Ships[i].Position);
                if (d < bestDist) { bestDist = d; nearest = world.Ships[i]; }
            }
            objectiveText = $"🚢 {nearest.Name.ToUpperInvariant()} (+{nearest.Reward}⚡) · {ObjectiveVector(nearest.Position - pos)}";
            objectiveColor = new("ffb45f");
        }
        else if (_onlineClient.LatestSurvivalHotspot is { } activeHotspot)
        {
            objectiveText = $"🔥 HOTSPOT {world.ConvoyName(activeHotspot.Convoy).ToUpperInvariant()} · {ObjectiveVector(activeHotspot.Position - pos)} · {activeHotspot.SecondsRemaining}s";
            objectiveColor = new("ff9366");
        }

        if (_survivalObjectiveLabel != null)
        {
            _survivalObjectiveLabel.Text = objectiveText;
            _survivalObjectiveLabel.AddThemeColorOverride("font_color", objectiveColor);
        }

        int visibleConvoys = 0;
        foreach (var ship in world.Ships)
        {
            string name = ship.Name;
            int bit = 1 << (int)ship.Kind;
            visibleConvoys |= bit;
            if ((_announcedConvoys & bit) == 0) PushNotification($"{name} spotted · {ship.Reward} energy");
        }
        _announcedConvoys = visibleConvoys;
        if (_onlineClient.LatestSurvivalHotspot is { } hotspot)
        {
            if (_announcedHotspot != hotspot.Id)
                PushNotification($"{world.ConvoyName(hotspot.Convoy)} is moving toward a new hotspot.");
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
