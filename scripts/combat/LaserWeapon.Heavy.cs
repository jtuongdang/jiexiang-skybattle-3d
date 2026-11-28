using Godot;

namespace SkyBattle3D.Combat;

public partial class LaserWeapon
{
    private MeshInstance3D? _heavyGlow;
    private MeshInstance3D? _heavyElectric;

    private void ConfigureHeavyLayers()
    {
        if (_heavy != null && _heavyGlow == null)
        {
            _heavyGlow = new MeshInstance3D
            {
                Name = "PlasmaEnvelope", Mesh = _aura.Mesh, Position = _aura.Position,
                Rotation = _aura.Rotation, Scale = new Vector3(2.3f, 1, 2.3f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _beam.AddChild(_heavyGlow);
            _heavyElectric = new MeshInstance3D
            {
                Name = "ElectricArcs", Mesh = _aura.Mesh, Position = _aura.Position,
                Rotation = _aura.Rotation, Scale = new Vector3(3.1f, 1, 3.1f),
                MaterialOverride = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/heavy_laser_electric.gdshader") },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _beam.AddChild(_heavyElectric);
        }
        if (_heavyGlow != null)
        {
            _heavyGlow.Visible = _heavy != null;
            if (_heavy != null)
            {
                Color tint = new(_heavy.Color);
                var sheath = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/heavy_laser_sheath.gdshader") };
                sheath.SetShaderParameter("sheath_color", tint);
                _heavyGlow.MaterialOverride = sheath;
            }
        }
        if (_heavyElectric != null)
        {
            _heavyElectric.Visible = _heavy is { Electricity: > 0 };
            _heavyElectric.SetInstanceShaderParameter("primary_color", _heavy != null ? new Color(_heavy.Color) : Colors.White);
            _heavyElectric.SetInstanceShaderParameter("strength", _heavy?.Electricity ?? 0);
        }
    }

    private void UpdateHeavyElectricity(float elapsed)
    {
        if (_heavyGlow?.MaterialOverride is ShaderMaterial sheath)
            sheath.SetShaderParameter("beam_length", _beamLength);
        _heavyElectric?.SetInstanceShaderParameter("beam_length", _beamLength);
        if (_heavy == null) return;
        foreach (Node3D ring in _rings)
        {
            ring.Show();
            ring.Scale = Vector3.One * (_heavy.BeamScale * .45f);
            ring.RotateZ(.12f);
        }
    }
}
