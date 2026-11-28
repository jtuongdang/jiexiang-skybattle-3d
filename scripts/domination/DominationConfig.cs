using Godot;

namespace SkyBattle3D.Domination;

/// <summary>
/// Inspector-editable ruleset for Domination 4v4 matches.
/// Kept free of UI/scene dependencies so Milestone 05 dedicated server uses the exact same resource.
/// </summary>
[GlobalClass]
public partial class DominationConfig : Resource
{
    [ExportGroup("Match Timing & Scoring")]
    [Export(PropertyHint.Range, "30,900,10")] public float MatchDurationSeconds { get; set; } = 300.0f;
    [Export(PropertyHint.Range, "0.2,5.0,0.1")] public float ScorePerZonePerSecond { get; set; } = 1.0f;

    [ExportGroup("Capture Zone Geometry & Speed")]
    [Export(PropertyHint.Range, "100,450,10")] public float DefaultCaptureRadius { get; set; } = 230.0f;
    [Export(PropertyHint.Range, "5,80,1")] public float MinCaptureAltitudeY { get; set; } = 18.0f;
    [Export(PropertyHint.Range, "150,600,10")] public float MaxCaptureAltitudeY { get; set; } = 320.0f;
    [Export(PropertyHint.Range, "2.0,20.0,0.5")] public float CaptureSecondsSinglePlane { get; set; } = 8.0f;
    [Export(PropertyHint.Range, "0.0,1.0,0.05")] public float ExtraPlaneSpeedBonus { get; set; } = 0.28f;
    [Export(PropertyHint.Range, "0.05,1.0,0.05")] public float AbandonedDecayMultiplier { get; set; } = 0.25f;
}
