using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.World;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Flies and profiles a deterministic 65-second Archipelago Showcase Route:
/// 1) Starts low offshore over wave-rippled ocean (Y=24m, Z=+540m)
/// 2) Skims low down the Naval Airbase runway past coastal cliffs
/// 3) Engages Afterburner Boost exiting the headland
/// 4) Pulls up into a sweeping high-altitude panoramic arc overlooking the entire layered archipelago & volcano
/// 5) Dives with a second Boost surge across the Central Emerald Atoll toward the volcano landmark.
///
/// Press 'T' anytime in interactive F5 play to toggle the 65s Autopilot Tour,
/// or launch with "-- --benchmark-route" for automated M1 performance profiling & screenshot capture.
/// </summary>
public partial class ShowcaseRouteRunner : Node
{
    private readonly record struct RouteWaypoint(
        Vector3 Position,
        float ThrottleTarget,
        bool UseBoost,
        float ArrivalRadius);

    [Export] public float BenchmarkDurationSeconds { get; set; } = 65.0f;
    [Export] public float WarmupSeconds { get; set; } = 2.5f;

    private PlayerAircraft? _aircraft;
    private AtmosphereController? _atmosphere;

    private readonly List<RouteWaypoint> _waypoints = new()
    {
        // WP0: Runway threshold low over turquoise lagoon & approach beacons
        new RouteWaypoint(new Vector3(0.0f, 19.0f, 130.0f), 0.68f, false, 55.0f),
        // WP1: North end of runway skimming past tower & western cliff buttresses
        new RouteWaypoint(new Vector3(-6.0f, 22.0f, -350.0f), 0.90f, false, 65.0f),
        // WP2: Boost out over western turquoise channel past West Cliff Island
        new RouteWaypoint(new Vector3(-390.0f, 95.0f, -860.0f), 1.0f, true, 110.0f),
        // WP3: Climbing wide scenic arc south-west
        new RouteWaypoint(new Vector3(-760.0f, 250.0f, -240.0f), 0.95f, false, 140.0f),
        // WP4: High panoramic apex south-west of base island (frames runway + islands + volcano!)
        new RouteWaypoint(new Vector3(-480.0f, 305.0f, 360.0f), 0.88f, false, 140.0f),
        // WP5: Sweeping panorama leg across base island & central emerald atoll toward volcano
        new RouteWaypoint(new Vector3(95.0f, 205.0f, -1350.0f), 1.0f, true, 140.0f),
        // WP6: Mid-high cruise past twin peaks toward the smoking volcano vista
        new RouteWaypoint(new Vector3(70.0f, 215.0f, -3150.0f), 0.92f, false, 160.0f),
        // WP7: Final horizon sweep
        new RouteWaypoint(new Vector3(-280.0f, 240.0f, -3650.0f), 0.88f, false, 180.0f)
    };

    private bool _cliBenchmarkMode;
    private bool _benchmarkStdoutOnly;
    private bool _interactiveTourActive;
    private bool _inWarmup;
    private float _warmupTimer;
    private float _routeElapsed;
    private int _currentWaypointIndex;

    private bool _shotLowRunwayCaptured;
    private bool _shotHighPanoramaCaptured;
    private string _benchmarkTag = "default";

    private readonly List<double> _frameTimesMs = new(8192);
    private double _maxDrawCalls;
    private double _maxPrimitives;

    public bool IsTourActive => _interactiveTourActive || _cliBenchmarkMode;
    public float RouteElapsedSeconds => _routeElapsed;

    public override void _Ready()
    {
        _aircraft = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _atmosphere = GetNodeOrNull<AtmosphereController>("../AtmosphereController");

        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        _cliBenchmarkMode = args.Contains("--benchmark-route");
        _benchmarkStdoutOnly = args.Contains("--benchmark-stdout-only");

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--benchmark-tag")
            {
                _benchmarkTag = args[i + 1];
            }
            else if (args[i] == "--route-duration" && float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float customDur))
            {
                BenchmarkDurationSeconds = customDur;
            }
        }

        if (_cliBenchmarkMode && _aircraft != null)
        {
            _inWarmup = true;
            _warmupTimer = 0.0f;
            _aircraft.CaptureMouseOnStart = false;
            Input.MouseMode = Input.MouseModeEnum.Visible;
            StartTourInternal(resetAircraft: true, announce: false);
            GD.Print($"[BENCHMARK] Starting warmup ({WarmupSeconds:F1}s) + {BenchmarkDurationSeconds:F1}s Archipelago Showcase Route (tag={_benchmarkTag})...");
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_cliBenchmarkMode || _aircraft == null)
        {
            return;
        }

        if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            if (key.PhysicalKeycode == Key.T)
            {
                if (_interactiveTourActive)
                {
                    StopInteractiveTour("ĐÃ TẮT BAY MẪU — Chuyển về điều khiển tay");
                }
                else
                {
                    StartTourInternal(resetAircraft: true, announce: true);
                }
                return;
            }

            // Allow instant manual takeover if player presses flight keys during interactive tour
            if (_interactiveTourActive && (
                key.PhysicalKeycode == Key.W ||
                key.PhysicalKeycode == Key.S ||
                key.PhysicalKeycode == Key.A ||
                key.PhysicalKeycode == Key.D ||
                key.PhysicalKeycode == Key.R))
            {
                StopInteractiveTour("NGƯỜI CHƠI TIẾP QUYỀN ĐIỀU KHIỂN");
            }
        }
    }

    public override void _Process(double delta)
    {
        if (!_cliBenchmarkMode || _inWarmup)
        {
            return;
        }

        if (delta > 0.0001 && delta < 2.0)
        {
            _frameTimesMs.Add(delta * 1000.0);
        }

        double dc = Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
        double prims = Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame);
        if (dc > _maxDrawCalls) _maxDrawCalls = dc;
        if (prims > _maxPrimitives) _maxPrimitives = prims;
    }

    public override void _PhysicsProcess(double delta)
    {
        if ((!_cliBenchmarkMode && !_interactiveTourActive) || _aircraft == null)
        {
            return;
        }

        float dt = (float)delta;

        if (_cliBenchmarkMode && _inWarmup)
        {
            _warmupTimer += dt;
            DriveAutopilot();
            if (_warmupTimer >= WarmupSeconds)
            {
                _inWarmup = false;
                _frameTimesMs.Clear();
                StartTourInternal(resetAircraft: true, announce: false);
                GD.Print("[BENCHMARK] Warmup finished. Recording 65s showcase route metrics...");
            }
            return;
        }

        _routeElapsed += dt;
        DriveAutopilot();

        if (_cliBenchmarkMode)
        {
            if (!_benchmarkStdoutOnly)
            {
                CaptureBenchmarkScreenshots();
            }

            if (_routeElapsed >= BenchmarkDurationSeconds)
            {
                FinishCliBenchmark();
            }
        }
        else if (_routeElapsed >= BenchmarkDurationSeconds)
        {
            StopInteractiveTour("HOÀN THÀNH TUYẾN BAY MẪU 65 GIÂY");
        }
    }

    private void CaptureBenchmarkScreenshots()
    {
        if (_aircraft == null)
        {
            return;
        }

        // Capture Screenshot 1: Low-altitude runway flyby behind Raven X9 (~4.4s into flight at Z ~ +15..-60m)
        if (!_shotLowRunwayCaptured && _aircraft.GlobalPosition.Z <= 25.0f && _aircraft.GlobalPosition.Z >= -90.0f)
        {
            _shotLowRunwayCaptured = true;
            string suffix = _atmosphere?.CurrentMood == LightingMood.GoldenSunset ? "_sunset" : "";
            SaveScreenshot($"docs/screenshots/m02_low_runway{suffix}_{_benchmarkTag}.png");
        }

        // Capture Screenshot 2: High-altitude archipelago panorama when nose points across Runway Island + Atolls + Volcano
        if (!_shotHighPanoramaCaptured && _currentWaypointIndex >= 5)
        {
            Vector3 toVolcano = (new Vector3(40.0f, 120.0f, -1600.0f) - _aircraft.GlobalPosition).Normalized();
            Vector3 nose = (-_aircraft.GlobalBasis.Z).Normalized();
            if (nose.Dot(toVolcano) > 0.92f || _routeElapsed >= 29.0f)
            {
                _shotHighPanoramaCaptured = true;
                string suffix = _atmosphere?.CurrentMood == LightingMood.GoldenSunset ? "_sunset" : "";
                SaveScreenshot($"docs/screenshots/m02_panorama{suffix}_{_benchmarkTag}.png");
            }
        }
    }

    private void StartTourInternal(bool resetAircraft, bool announce)
    {
        if (_aircraft == null)
        {
            return;
        }

        if (resetAircraft)
        {
            _aircraft.ResetToSpawn(announce ? "BẮT ĐẦU TUYẾN BAY MẪU 65 GIÂY (Nhấn T để tắt)" : "BENCHMARK START");
        }

        _interactiveTourActive = !_cliBenchmarkMode;
        _routeElapsed = 0.0f;
        _currentWaypointIndex = 0;
        _shotLowRunwayCaptured = false;
        _shotHighPanoramaCaptured = false;
        _aircraft.ExternalInputOverrideActive = true;
    }

    private void StopInteractiveTour(string reason)
    {
        _interactiveTourActive = false;
        if (_aircraft != null)
        {
            _aircraft.ExternalInputOverrideActive = false;
            _aircraft.ShowStatusMessage(reason);
        }
    }

    private void DriveAutopilot()
    {
        if (_aircraft == null)
        {
            return;
        }

        RouteWaypoint wp = _waypoints[Mathf.Clamp(_currentWaypointIndex, 0, _waypoints.Count - 1)];
        Vector3 toTarget = wp.Position - _aircraft.GlobalPosition;
        if (toTarget.Length() <= wp.ArrivalRadius && _currentWaypointIndex < _waypoints.Count - 1)
        {
            _currentWaypointIndex++;
            wp = _waypoints[_currentWaypointIndex];
            toTarget = wp.Position - _aircraft.GlobalPosition;
        }

        Vector3 desiredDir = toTarget.Normalized();
        Basis b = _aircraft.GlobalBasis.Orthonormalized();
        Vector3 forward = (-b.Z).Normalized();
        Vector3 right = b.X.Normalized();
        Vector3 up = b.Y.Normalized();

        // Project desired direction into aircraft local frame to compute smooth pitch, yaw, and coordinated roll
        float yawErr = desiredDir.Dot(right);
        float pitchErr = desiredDir.Dot(up);

        // World horizontal heading error so aircraft banks smoothly into wide turns instead of pitching inverted
        Vector3 flatForward = new Vector3(forward.X, 0.0f, forward.Z).Normalized();
        Vector3 flatDesired = new Vector3(desiredDir.X, 0.0f, desiredDir.Z).Normalized();
        float signedHorizontalTurn = flatForward.Cross(flatDesired).Y; // >0 means target is to the Left, <0 means Right
        float turnRightCmd = Mathf.Clamp(-signedHorizontalTurn * 2.1f, -1.0f, 1.0f);

        // Target bank up to 34 deg into the turn
        float currentBankRight = Mathf.Clamp(-b.X.Y, -1.0f, 1.0f);
        float desiredBankRight = turnRightCmd * 0.56f;
        float rollCmd = Mathf.Clamp((desiredBankRight - currentBankRight) * 2.2f, -0.75f, 0.75f);

        float pitchCmd = Mathf.Clamp(pitchErr * 2.4f, -0.75f, 0.85f);
        float yawCmd = Mathf.Clamp(yawErr * 1.8f, -0.85f, 0.85f);

        float throttleError = wp.ThrottleTarget - _aircraft.State.Throttle;
        float throttleCmd = Mathf.Clamp(throttleError * 3.0f, -1.0f, 1.0f);

        bool boostCmd = wp.UseBoost && _aircraft.State.BoostEnergy > 18.0f;

        _aircraft.ExternalInputSample = new FlightInputSample(
            ThrottleAxis: throttleCmd,
            PitchInput: pitchCmd,
            YawInput: yawCmd,
            ManualRollInput: rollCmd,
            BoostHeld: boostCmd);
    }

    private void FinishCliBenchmark()
    {
        SetPhysicsProcess(false);
        SetProcess(false);

        if (_frameTimesMs.Count == 0)
        {
            GD.PrintErr("[BENCHMARK] No frame samples collected.");
            GetTree().Quit(1);
            return;
        }

        List<double> sorted = _frameTimesMs.OrderBy(x => x).ToList();
        double avgMs = sorted.Average();
        double avgFps = 1000.0 / Math.Max(0.001, avgMs);
        double p50Ms = Percentile(sorted, 0.50);
        double p95Ms = Percentile(sorted, 0.95);
        double p99Ms = Percentile(sorted, 0.99);
        double maxMs = sorted[^1];

        Viewport vp = GetViewport();
        Vector2I windowSize = DisplayServer.WindowGetSize();
        Vector2 texSizeF = vp.GetTexture()?.GetSize() ?? new Vector2(windowSize.X, windowSize.Y);
        Vector2I renderTexSize = new(Mathf.RoundToInt(texSizeF.X), Mathf.RoundToInt(texSizeF.Y));
        float scale3d = vp.Scaling3DScale;
        Vector2I render3dSize = new(
            Mathf.RoundToInt(renderTexSize.X * scale3d),
            Mathf.RoundToInt(renderTexSize.Y * scale3d));

        string renderer = RenderingServer.GetCurrentRenderingMethod();
        string adapter = RenderingServer.GetVideoAdapterName();
        string apiVer = RenderingServer.GetVideoAdapterApiVersion();
        string vsync = DisplayServer.WindowGetVsyncMode().ToString();
        string preset = _atmosphere?.CurrentPreset.ToString() ?? "Performance";
        string mood = _atmosphere?.CurrentMood.ToString() ?? "DaylightGameplay";

        string summary = string.Format(
            CultureInfo.InvariantCulture,
            "[BENCHMARK RESULT] tag={0} | device={1} ({2}) | renderer={3} | preset={4} | mood={5} | vsync={6} | window={7}x{8} | viewport={9}x{10} | render3d={11}x{12} (scale={13:F2}) | frames={14} | avg_fps={15:F2} | avg_ms={16:F2} | p50_ms={17:F2} | p95_ms={18:F2} | p99_ms={19:F2} | max_ms={20:F2} | max_draw_calls={21:F0} | max_prims={22:F0}",
            _benchmarkTag,
            adapter,
            apiVer,
            renderer,
            preset,
            mood,
            vsync,
            windowSize.X, windowSize.Y,
            renderTexSize.X, renderTexSize.Y,
            render3dSize.X, render3dSize.Y,
            scale3d,
            sorted.Count,
            avgFps,
            avgMs,
            p50Ms,
            p95Ms,
            p99Ms,
            maxMs,
            _maxDrawCalls,
            _maxPrimitives);

        GD.Print(summary);

        if (!_benchmarkStdoutOnly)
        {
            string reportDir = ProjectSettings.GlobalizePath("res://docs/benchmarks");
            Directory.CreateDirectory(reportDir);
            File.WriteAllText(Path.Combine(reportDir, $"benchmark_{_benchmarkTag}.txt"), summary + "\n");
        }

        GetTree().Quit(0);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0.0;
        double idx = p * (sorted.Count - 1);
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        double frac = idx - lo;
        return sorted[lo] * (1.0 - frac) + sorted[hi] * frac;
    }

    private void SaveScreenshot(string relativePath)
    {
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }

        Image? img = GetViewport()?.GetTexture()?.GetImage();
        if (img == null || img.IsEmpty())
        {
            return;
        }

        string absPath = ProjectSettings.GlobalizePath($"res://{relativePath}");
        string? dir = Path.GetDirectoryName(absPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        Error err = img.SavePng(absPath);
        GD.Print($"[BENCHMARK] Saved screenshot '{absPath}' ({img.GetWidth()}x{img.GetHeight()}, err={err})");
    }
}
