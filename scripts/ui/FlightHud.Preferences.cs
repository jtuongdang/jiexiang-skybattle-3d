using Godot;
using SkyBattle3D.Settings;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private float _hudScale = 1;
    private float _hudOpacity = 1;
    private float _radarScale = 1;
    private float _minimapScale = 1;
    private bool _minimalHud;
    private Control? _hudRoot;
    private bool _hudPreferencesDirty;

    private void BuildHudPreferences(VBoxContainer box)
    {
        using ConfigFile config = new();
        if (config.Load(UserSettings.ActiveConfigPath + ".hud") == Error.Ok)
        {
            _hudScale = Mathf.Clamp((float)config.GetValue("hud", "scale", 1f), .8f, 1.1f);
            _hudOpacity = Mathf.Clamp((float)config.GetValue("hud", "opacity", 1f), .4f, 1f);
            _radarScale = Mathf.Clamp((float)config.GetValue("hud", "radar", 1f), .7f, 1.3f);
            _minimapScale = Mathf.Clamp((float)config.GetValue("hud", "minimap", 1f), .7f, 1.3f);
        }
        AddHudPreference(box, "HUD scale", .8, 1.1, _hudScale, value => _hudScale = value);
        AddHudPreference(box, "HUD opacity", .4, 1, _hudOpacity, value => _hudOpacity = value);
        AddHudPreference(box, "Radar size", .7, 1.3, _radarScale, value => _radarScale = value);
        AddHudPreference(box, "Minimap size", .7, 1.3, _minimapScale, value => _minimapScale = value);
        box.AddChild(CreateLabel("M Map · J History · F10 Minimal HUD", 13, HudCyan));
    }

    private void AddHudPreference(VBoxContainer box, string caption, double minimum, double maximum, float current, System.Action<float> changed)
    {
        HBoxContainer row = new();
        Label label = CreateLabel(caption, 13, Colors.White);
        label.CustomMinimumSize = new(190, 20);
        row.AddChild(label);
        HSlider slider = new() { MinValue = minimum, MaxValue = maximum, Step = .05, Value = current, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        slider.ValueChanged += value =>
        {
            changed((float)value);
            _hudPreferencesDirty = true;
            ApplyHudPreferences();
        };
        slider.DragEnded += changedValue =>
        {
            if (changedValue) SaveHudPreferences();
        };
        row.AddChild(slider);
        box.AddChild(row);
    }

    private void SaveHudPreferences()
    {
        if (!_hudPreferencesDirty) return;
        using ConfigFile config = new();
        config.SetValue("hud", "scale", _hudScale);
        config.SetValue("hud", "opacity", _hudOpacity);
        config.SetValue("hud", "radar", _radarScale);
        config.SetValue("hud", "minimap", _minimapScale);
        Error result = config.Save(UserSettings.ActiveConfigPath + ".hud");
        if (result == Error.Ok) _hudPreferencesDirty = false;
        else GD.PushWarning($"Could not save HUD preferences ({result}).");
    }

    private void ApplyHudPreferences()
    {
        if (_hudRoot == null) return;
        foreach (Node node in _hudRoot.GetChildren())
        {
            if (node is not Control control) continue;
            if (control.Name != "CombatDock" && control.Name != "AircraftStatus" && control.Name != "FlightTelemetry"
                && control.Name != "Altitude" && control.Name != "ThrottleGauge"
                && control != _radarControl && control != _radarSettingsBtn && control != _compass
                && control != _standardControls && control != _flagshipControls && control != _flagshipWeapons) continue;
            float scale = control == _radarControl ? _radarScale : _hudScale;
            control.PivotOffset = new(control.Size.X * control.AnchorLeft, control.Size.Y * control.AnchorTop);
            control.Scale = Vector2.One * scale;
            control.Modulate = new Color(1, 1, 1, _hudOpacity);
        }
        if (_worldNavigation != null) _worldNavigation.MinimapScale = _minimapScale;
    }
}
