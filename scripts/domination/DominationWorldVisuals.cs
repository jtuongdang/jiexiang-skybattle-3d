using System.Collections.Generic;
using Godot;
using SkyBattle3D.World;

namespace SkyBattle3D.Domination;

/// <summary>
/// Builds the distinctive 3D landmarks for Capture Points A, B, C, Fleet Carrier Spawn Markers,
/// and live color-reactive 3D Capture Airspace Beacons & Altitude-Limit Rings.
/// </summary>
public partial class DominationWorldVisuals : Node3D
{
    private sealed class ZoneBeaconVisual
    {
        public required CaptureZoneState State;
        public required Node3D Root;
        public StandardMaterial3D? BeamMaterial;
        public required StandardMaterial3D RingMaterial;
    }

    private DominationSimulation? _domSim;
    private readonly List<ZoneBeaconVisual> _beacons = new(3);
    private Node3D? _beaconsContainer;

    public override void _Ready()
    {
        _domSim = GetNodeOrNull<DominationSimulation>("../DominationSimulation");
        if (_domSim?.OrbitalBattlefield == true)
        {
            if (DisplayServer.GetName() != "headless") CallDeferred(MethodName.BuildCaptureBeacons);
            return;
        }

        Shader? terrain = DisplayServer.GetName() != "headless" ? GD.Load<Shader>("res://shaders/CoastalTerrain.gdshader") : null;
        ArchipelagoTerrain.BuildCaptureIslands(this, terrain);
        BuildTeamCarrierMarkers();
        CallDeferred(MethodName.BuildCaptureBeacons);
    }

    public override void _Process(double _delta)
    {
        if (_domSim == null || _beaconsContainer == null)
        {
            return;
        }

        // Show 3D capture airspace rings & sky beams only while a Domination match is active or completed
        bool show = !_domSim.CarrierBattleEnabled && (_domSim.IsMatchActive || _domSim.Outcome != MatchOutcome.InProgress);
        _beaconsContainer.Visible = show;
        if (!show)
        {
            return;
        }

        float pulse = 0.65f + 0.35f * Mathf.Sin(Time.GetTicksMsec() * 0.012f);

        foreach (ZoneBeaconVisual bv in _beacons)
        {
            Color col = GetZoneVisualColor(bv.State, pulse);
            if (bv.BeamMaterial != null) bv.BeamMaterial.AlbedoColor = new Color(col.R, col.G, col.B, 0.20f);
            bv.RingMaterial.AlbedoColor = new Color(col.R, col.G, col.B, 0.42f);
        }
    }

    private static Color GetZoneVisualColor(CaptureZoneState z, float pulse)
    {
        if (z.IsContested)
        {
            return new Color(1.0f, 0.72f, 0.16f).Lerp(new Color(1.0f, 0.35f, 0.15f), pulse);
        }

        if (z.OwnerTeam == DominationSimulation.TeamBlue)
        {
            return new Color(0.16f, 0.68f, 1.0f);
        }

        if (z.OwnerTeam == DominationSimulation.TeamRed)
        {
            return new Color(1.0f, 0.24f, 0.24f);
        }

        if (z.CapturingTeam == DominationSimulation.TeamBlue)
        {
            return new Color(0.75f, 0.85f, 0.95f).Lerp(new Color(0.16f, 0.68f, 1.0f), z.CaptureProgress01);
        }

        if (z.CapturingTeam == DominationSimulation.TeamRed)
        {
            return new Color(0.85f, 0.78f, 0.78f).Lerp(new Color(1.0f, 0.24f, 0.24f), z.CaptureProgress01);
        }

        return new Color(0.86f, 0.92f, 0.98f);
    }

    private void BuildCaptureBeacons()
    {
        if (_domSim == null)
        {
            return;
        }

        _domSim.EnsureZonesInitialized();
        _beaconsContainer = new Node3D { Name = "CaptureZoneBeacons", Visible = false };
        AddChild(_beaconsContainer);

        foreach (CaptureZoneState z in _domSim.Zones)
        {
            if (_domSim.OrbitalBattlefield) CreateOrbitalBeacon(z);
            else CreateZoneAirspaceBeacon(z);
        }
    }

    private void CreateOrbitalBeacon(CaptureZoneState zone)
    {
        var root = new Node3D { Name = $"Beacon_{zone.Id}", Position = zone.WorldPosition };
        _beaconsContainer!.AddChild(root);
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            AlbedoColor = new Color(0.74f, 0.88f, 1f, 0.33f)
        };
        const int ticks = 24;
        var perimeter = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh { Size = new Vector3(20, 1.3f, 2.6f), Material = material },
            InstanceCount = ticks * 2
        };
        for (int i = 0; i < perimeter.InstanceCount; i++)
        {
            float angle = i % ticks * Mathf.Tau / ticks;
            float altitude = i < ticks ? zone.MinAltitudeY : zone.MaxAltitudeY;
            var position = new Vector3(Mathf.Cos(angle) * zone.Radius, altitude - zone.WorldPosition.Y, Mathf.Sin(angle) * zone.Radius);
            perimeter.SetInstanceTransform(i, new Transform3D(new Basis(Vector3.Up, -angle - Mathf.Pi * 0.5f), position));
        }
        root.AddChild(new MultiMeshInstance3D
        {
            Name = "CaptureBoundary", Multimesh = perimeter, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _beacons.Add(new ZoneBeaconVisual { State = zone, Root = root, RingMaterial = material });
    }

    private void BuildTeamCarrierMarkers()
    {
        // Stylized Allied Blue & Enemy Red Sea-Carrier decks below each team's air-spawn zone for visual orientation
        BuildCarrierDeck("BlueFleetCarrier", new Vector3(-1120.0f, 4.0f, -1180.0f), new Color(0.16f, 0.62f, 1.0f));
        BuildCarrierDeck("RedFleetCarrier", new Vector3(1120.0f, 4.0f, -1180.0f), new Color(1.0f, 0.24f, 0.22f));
    }

    private void BuildCarrierDeck(string name, Vector3 pos, Color teamColor)
    {
        Node3D ship = new() { Name = name, Position = pos };
        AddChild(ship);

        StandardMaterial3D hullMat = new() { AlbedoColor = new Color(0.18f, 0.21f, 0.26f), Metallic = 0.5f, Roughness = 0.45f };
        StandardMaterial3D stripeMat = new()
        {
            AlbedoColor = teamColor,
            EmissionEnabled = true,
            Emission = teamColor,
            EmissionEnergyMultiplier = 2.0f
        };

        AddMeshChild(ship, new BoxMesh { Size = new Vector3(210.0f, 9.0f, 46.0f), Material = hullMat }, Vector3.Zero);
        AddMeshChild(ship, new BoxMesh { Size = new Vector3(190.0f, 0.4f, 3.0f), Material = stripeMat }, new Vector3(0.0f, 4.6f, 0.0f));
        AddMeshChild(ship, new BoxMesh { Size = new Vector3(26.0f, 18.0f, 10.0f), Material = hullMat }, new Vector3(-25.0f, 13.0f, -16.0f));
    }

    private void CreateZoneAirspaceBeacon(CaptureZoneState z)
    {
        if (_beaconsContainer == null)
        {
            return;
        }

        Node3D root = new()
        {
            Name = $"Beacon_{z.Id}",
            Position = z.WorldPosition
        };
        _beaconsContainer.AddChild(root);

        StandardMaterial3D beamMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(0.86f, 0.92f, 0.98f, 0.20f)
        };

        StandardMaterial3D ringMat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(0.86f, 0.92f, 0.98f, 0.42f)
        };

        // Central vertical sky beam reaching exact MaxAltitudeY (320m) so pilots see both center and ceiling!
        MeshInstance3D beam = new()
        {
            Mesh = new CylinderMesh
            {
                TopRadius = 3.2f,
                BottomRadius = 5.5f,
                Height = z.MaxAltitudeY,
                RadialSegments = 14,
                CapTop = false,
                CapBottom = false
            },
            MaterialOverride = beamMat,
            Position = new Vector3(0.0f, z.MaxAltitudeY * 0.5f, 0.0f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        root.AddChild(beam);

        // Open-ended cylindrical boundary bands at low altitude (Y=35m) and ceiling (Y=MaxAltitudeY - 6m)
        foreach (float ringY in new[] { 34.0f, z.MaxAltitudeY - 6.0f })
        {
            MeshInstance3D band = new()
            {
                Mesh = new CylinderMesh
                {
                    TopRadius = z.Radius,
                    BottomRadius = z.Radius,
                    Height = 8.0f,
                    RadialSegments = 40,
                    CapTop = false,
                    CapBottom = false
                },
                MaterialOverride = ringMat,
                Position = new Vector3(0.0f, ringY, 0.0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            root.AddChild(band);
        }

        _beacons.Add(new ZoneBeaconVisual
        {
            State = z,
            Root = root,
            BeamMaterial = beamMat,
            RingMaterial = ringMat
        });
    }

    private static void AddMeshChild(Node3D parent, Mesh mesh, Vector3 localPos)
    {
        MeshInstance3D inst = new()
        {
            Mesh = mesh,
            Position = localPos,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        parent.AddChild(inst);
    }
}
