using Godot;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

/// <summary>Builds the flight scene's terrain collision without adding rendering nodes on the server.</summary>
public partial class ServerTerrainBuilder : Node3D
{
    public override void _Ready()
    {
        StaticBody3D worldBody = new()
        {
            Name = "ServerTerrainStaticBody",
            CollisionLayer = 1,
            CollisionMask = 0
        };
        AddChild(worldBody);
        worldBody.AddChild(new CollisionShape3D
        {
            Position = new Vector3(0, -2, -1400),
            Shape = new BoxShape3D { Size = new Vector3(16000, 4, 16000) }
        });
        worldBody.AddChild(new CollisionShape3D
        {
            Position = ArchipelagoTerrain.RunwayCenter + Vector3.Up * 6.2f,
            Shape = new BoxShape3D { Size = new Vector3(34, 0.5f, 520) }
        });

        ArchipelagoTerrain.Build(this, surfaceShader: null);
        ArchipelagoTerrain.BuildRunwayStructures(this, render: false);
        ArchipelagoTerrain.BuildCaptureIslands(this, surfaceShader: null);
        CoastalFoliage.AddAircraftObstacles(this, CoastalFoliage.CreateTransforms());
    }
}
