using Godot;

namespace SkyBattle3D.Endless;

/// <summary>
/// Renders 3D sector beacons (Launch Safe, Combat, Supply) and the live animated 3D Supply Drop Crate
/// inside Archipelago Frontier when playing Endless Airspace.
/// </summary>
public partial class EndlessWorldVisuals : Node3D
{
    private EndlessAirspaceSimulation? _endlessSim;
    private Node3D? _zonesRoot;
    private Node3D? _supplyCrateRoot;
    private MeshInstance3D? _crateCoreMesh;
    private MeshInstance3D? _crateHaloMesh;
    private float _animClock;

    public override void _Ready()
    {
        _endlessSim = GetNodeOrNull<EndlessAirspaceSimulation>("../EndlessAirspaceSimulation");
        if (DisplayServer.GetName() == "headless")
        {
            SetProcess(false);
            return;
        }

        BuildZoneMarkers();
        BuildSupplyCrateVisual();
    }

    public override void _Process(double delta)
    {
        if (_endlessSim == null || _zonesRoot == null || _supplyCrateRoot == null)
        {
            return;
        }

        bool active = _endlessSim.IsSessionActive;
        _zonesRoot.Visible = active;
        if (!active)
        {
            _supplyCrateRoot.Visible = false;
            return;
        }

        _animClock += (float)delta;
        SupplyDropState drop = _endlessSim.SupplyDrop;
        bool showCrate = drop.EventId > 0 && drop.Status == SupplyDropStatus.Active;
        _supplyCrateRoot.Visible = showCrate;

        if (showCrate)
        {
            float bob = Mathf.Sin(_animClock * 2.4f) * 3.5f;
            _supplyCrateRoot.Position = drop.Position + new Vector3(0.0f, bob, 0.0f);
            if (_crateCoreMesh != null)
            {
                _crateCoreMesh.RotationDegrees = new Vector3(14.0f, _animClock * 42.0f, 10.0f);
            }
            if (_crateHaloMesh != null)
            {
                float s = 1.0f + 0.08f * Mathf.Sin(_animClock * 4.0f);
                _crateHaloMesh.Scale = new Vector3(s, 1.0f, s);
            }
        }
    }

    private void BuildZoneMarkers()
    {
        _zonesRoot = new Node3D { Name = "EndlessZoneBeacons", Visible = false };
        AddChild(_zonesRoot);

        foreach (EndlessZoneDefinition z in EndlessAirspaceSimulation.AllZones)
        {
            Node3D zNode = new() { Name = $"EndlessSector_{z.ShortCode}", Position = z.WorldCenter };
            _zonesRoot.AddChild(zNode);

            StandardMaterial3D ringMat = new()
            {
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                AlbedoColor = new Color(z.ThemeColor.R, z.ThemeColor.G, z.ThemeColor.B, 0.24f)
            };

            zNode.AddChild(new MeshInstance3D
            {
                Name = "SectorBoundaryRing",
                Position = new Vector3(0.0f, 12.0f, 0.0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Mesh = new CylinderMesh
                {
                    TopRadius = z.Radius,
                    BottomRadius = z.Radius,
                    Height = 14.0f,
                    RadialSegments = 48,
                    CapTop = false,
                    CapBottom = false,
                    Material = ringMat
                }
            });
        }
    }

    private void BuildSupplyCrateVisual()
    {
        _supplyCrateRoot = new Node3D { Name = "LiveSupplyDropCrate", Visible = false };
        AddChild(_supplyCrateRoot);

        StandardMaterial3D crateMat = new()
        {
            AlbedoColor = new Color(1.0f, 0.80f, 0.22f),
            Metallic = 0.45f,
            Roughness = 0.28f,
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.72f, 0.16f),
            EmissionEnergyMultiplier = 2.6f
        };

        StandardMaterial3D beamMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(1.0f, 0.84f, 0.26f, 0.24f)
        };

        StandardMaterial3D haloMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(0.28f, 0.94f, 1.0f, 0.42f)
        };

        _crateCoreMesh = new MeshInstance3D
        {
            Name = "SupplyCrateCore",
            Mesh = new BoxMesh { Size = new Vector3(14.0f, 14.0f, 14.0f), Material = crateMat }
        };
        _supplyCrateRoot.AddChild(_crateCoreMesh);

        // Tall vertical golden sky pillar visible from across Archipelago Frontier
        _supplyCrateRoot.AddChild(new MeshInstance3D
        {
            Name = "SupplySkyBeam",
            Position = new Vector3(0.0f, 220.0f, 0.0f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Mesh = new CylinderMesh
            {
                TopRadius = 6.5f,
                BottomRadius = 11.5f,
                Height = 680.0f,
                RadialSegments = 16,
                CapTop = false,
                CapBottom = false,
                Material = beamMat
            }
        });

        // Fly-through claim sphere ring indicator (~72m radius)
        _crateHaloMesh = new MeshInstance3D
        {
            Name = "SupplyClaimHalo",
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Mesh = new CylinderMesh
            {
                TopRadius = 70.0f,
                BottomRadius = 70.0f,
                Height = 8.0f,
                RadialSegments = 36,
                CapTop = false,
                CapBottom = false,
                Material = haloMat
            }
        };
        _supplyCrateRoot.AddChild(_crateHaloMesh);
    }
}
