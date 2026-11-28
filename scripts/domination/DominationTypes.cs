using Godot;

namespace SkyBattle3D.Domination;

public enum MatchOutcome
{
    InProgress = 0,
    BlueVictory = 1,
    RedVictory = 2,
    Draw = 3
}

public sealed class CaptureZoneState
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required Vector3 WorldPosition { get; init; }
    public float Radius { get; init; } = 230.0f;
    public float MinAltitudeY { get; init; } = 18.0f;
    public float MaxAltitudeY { get; init; } = 320.0f;

    /// <summary>0 = Neutral, 1 = Blue Team, 2 = Red Team</summary>
    public int OwnerTeam { get; set; }

    /// <summary>Team currently driving the capture progress bar (0, 1, or 2)</summary>
    public int CapturingTeam { get; set; }

    /// <summary>0..1 capture progress toward CapturingTeam</summary>
    public float CaptureProgress01 { get; set; }

    public bool IsContested { get; set; }
    public int BluePlanesInZone { get; set; }
    public int RedPlanesInZone { get; set; }

    public void Reset()
    {
        OwnerTeam = 0;
        CapturingTeam = 0;
        CaptureProgress01 = 0.0f;
        IsContested = false;
        BluePlanesInZone = 0;
        RedPlanesInZone = 0;
    }

    public bool ContainsPosition(Vector3 pos)
    {
        if (pos.Y < MinAltitudeY || pos.Y > MaxAltitudeY)
        {
            return false;
        }

        float dx = pos.X - WorldPosition.X;
        float dz = pos.Z - WorldPosition.Z;
        return (dx * dx + dz * dz) <= (Radius * Radius);
    }

    public bool IsAboveCeiling(Vector3 pos)
    {
        if (pos.Y <= MaxAltitudeY)
        {
            return false;
        }

        float dx = pos.X - WorldPosition.X;
        float dz = pos.Z - WorldPosition.Z;
        return (dx * dx + dz * dz) <= (Radius * Radius);
    }
}
