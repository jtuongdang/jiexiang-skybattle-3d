using System;
using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private PanelContainer? _survivalPanel;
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
        _survivalPanel = CreateHudPanel();
        _survivalPanel.AnchorLeft = 0.5f;
        _survivalPanel.AnchorRight = 0.5f;
        _survivalPanel.GrowHorizontal = Control.GrowDirection.Both;
        _survivalPanel.OffsetTop = 94;
        _survivalPanel.CustomMinimumSize = new Vector2(600, 76);
        _survivalPanel.Visible = false;
        _hudRoot.AddChild(_survivalPanel);

        VBoxContainer box = new();
        box.AddThemeConstantOverride("separation", 5);
        _survivalPanel.AddChild(box);

        HBoxContainer topRow = new() { Alignment = BoxContainer.AlignmentMode.Center };
        topRow.AddThemeConstantOverride("separation", 20);
        box.AddChild(topRow);

        _survivalTierLabel = CreateLabel("TIER 1/3", 16, HudCyan);
        topRow.AddChild(_survivalTierLabel);

        _survivalEnergyLabel = CreateLabel("0 / 40 ⚡", 16, Colors.White);
        topRow.AddChild(_survivalEnergyLabel);

        _survivalRiskLabel = CreateLabel("1 PILOT", 14, new Color("8ee6ff"));
        topRow.AddChild(_survivalRiskLabel);

        _survivalEnergyBar = new HudMeter { CustomMinimumSize = new Vector2(560, 8), Flat = true };
        box.AddChild(_survivalEnergyBar);

        _survivalObjectiveLabel = CreateLabel("", 12, new Color("d6efff"));
        _survivalObjectiveLabel.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(_survivalObjectiveLabel);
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
                ? $"★ TIER {world.Tier}/{world.MaxTier} (+{hpBonus}% HP · +{dmgBonus}% DMG)"
                : $"★ TIER {world.Tier}/{world.MaxTier}";
            _survivalTierLabel.AddThemeColorOverride("font_color", isBounty ? new Color("ffcc65") : HudCyan);
        }

        if (_survivalEnergyLabel != null)
        {
            _survivalEnergyLabel.Text = world.NextTierEnergy > 0
                ? $"⚡ {world.Energy} / {world.NextTierEnergy}"
                : $"⚡ {world.Energy} (MAX)";
        }

        if (_survivalRiskLabel != null)
        {
            if (isBounty)
            {
                _survivalRiskLabel.Text = "⚠ BOUNTY TARGET · TRÙM KHU VỰC";
                _survivalRiskLabel.AddThemeColorOverride("font_color", new Color("ff6b6b"));
            }
            else
            {
                _survivalRiskLabel.Text = $"{world.PilotCount} PILOTS · SĂN LÕI TIẾN HÓA";
                _survivalRiskLabel.AddThemeColorOverride("font_color", new Color("9adcf7"));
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
