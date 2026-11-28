using Godot;

namespace SkyBattle3D.Flight;

/// <summary>
/// Inspector-editable arcade flight configuration for an aircraft class.
/// Kept independent of scene/UI nodes so simulation parameters can be shared across offline and server modes.
/// </summary>
[GlobalClass]
public partial class FlightConfig : Resource
{
    [ExportGroup("Identity")]
    [Export] public string AircraftId { get; set; } = "falcon_x";
    [Export] public string DisplayName { get; set; } = "Falcon X";

    [ExportGroup("Speed & Throttle")]
    [Export(PropertyHint.Range, "20,120,1")] public float MinSpeed { get; set; } = 48.0f;
    [Export(PropertyHint.Range, "80,260,1")] public float MaxThrottleSpeed { get; set; } = 168.0f;
    [Export(PropertyHint.Range, "120,340,1")] public float BoostMaxSpeed { get; set; } = 228.0f;
    [Export(PropertyHint.Range, "0.0,1.0,0.01")] public float InitialThrottle { get; set; } = 0.62f;
    [Export(PropertyHint.Range, "0.1,2.5,0.05")] public float ThrottleChangeRate { get; set; } = 0.65f;
    [Export(PropertyHint.Range, "10,160,1")] public float Acceleration { get; set; } = 58.0f;
    [Export(PropertyHint.Range, "10,160,1")] public float Deceleration { get; set; } = 42.0f;
    [Export(PropertyHint.Range, "20,220,1")] public float BoostAcceleration { get; set; } = 96.0f;
    [Export(PropertyHint.Range, "1.0,6.0,0.1")] public float HudSpeedMultiplier { get; set; } = 3.6f;

    [ExportGroup("Rotation & Arcade Assist")]
    [Export(PropertyHint.Range, "20,160,1")] public float PitchSpeedDeg { get; set; } = 78.0f;
    [Export(PropertyHint.Range, "15,120,1")] public float YawSpeedDeg { get; set; } = 48.0f;
    [Export(PropertyHint.Range, "45,260,1")] public float RollSpeedDeg { get; set; } = 138.0f;
    [Export(PropertyHint.Range, "0,55,1")] public float MouseTurnBankAngleDeg { get; set; } = 30.0f;
    [Export(PropertyHint.Range, "0.0,1.5,0.05")] public float BankToTurnFactor { get; set; } = 0.52f;
    [Export(PropertyHint.Range, "2.0,20.0,0.5")] public float AngularResponsiveness { get; set; } = 8.5f;
    [Export(PropertyHint.Range, "2.0,20.0,0.5")] public float RollResponsiveness { get; set; } = 9.5f;
    [Export(PropertyHint.Range, "0.0,6.0,0.1")] public float AutoLevelStrength { get; set; } = 2.1f;

    [ExportGroup("Mouse Aim & Input")]
    [Export(PropertyHint.Range, "0.1,3.0,0.05")] public float MouseSensitivity { get; set; } = 1.0f;
    [Export] public bool InvertPitch { get; set; } = false;
    [Export(PropertyHint.Range, "80,450,5")] public float MouseVirtualRadiusPx { get; set; } = 210.0f;
    [Export(PropertyHint.Range, "0.0,0.25,0.005")] public float MouseDeadzone { get; set; } = 0.035f;
    [Export(PropertyHint.Range, "0.0,5.0,0.05")] public float MouseReturnToCenterRate { get; set; } = 1.35f;

    // Zero preserves immediate velocity alignment for the existing aircraft.
    public float VelocityResponse { get; set; }

    [ExportGroup("Boost Energy")]
    [Export(PropertyHint.Range, "25,200,5")] public float MaxBoostEnergy { get; set; } = 100.0f;
    [Export(PropertyHint.Range, "5,80,1")] public float BoostDrainPerSecond { get; set; } = 28.0f;
    [Export(PropertyHint.Range, "5,80,1")] public float BoostRegenPerSecond { get; set; } = 20.0f;
    [Export(PropertyHint.Range, "0.0,3.0,0.05")] public float BoostRegenDelaySeconds { get; set; } = 0.65f;
    [Export(PropertyHint.Range, "1,50,1")] public float MinBoostEnergyToActivate { get; set; } = 12.0f;

    [ExportGroup("Environment Safety")]
    [Export] public float SeaLevelY { get; set; } = 0.0f;
    [Export(PropertyHint.Range, "0.2,5.0,0.1")] public float WaterCrashMargin { get; set; } = 1.1f;
}
