using System;
using System.Linq;
using System.Collections.Generic;
using SkyBattle3D.Modes;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.World;

namespace SkyBattle3D.Settings;

/// <summary>
/// Shared persistent settings stored locally at user://settings.cfg (or custom CLI --settings-file).
/// Synchronizes Master Volume, Camera Shake, Comfort Mode, Mouse Sensitivity, Invert Vertical Axis,
/// Graphics Preset (Performance / High), and Online Lobby defaults across Hangar and Match scenes.
/// </summary>
public static class UserSettings
{
    public const string DefaultConfigPath = "user://settings.cfg";
    private const string SectionAudio = "audio";
    private const string SectionControls = "controls";
    private const string SectionCamera = "camera";
    private const string SectionGraphics = "graphics";
    private const string SectionOnline = "online";
    private const string SectionAircraft = "aircraft";

    private static readonly Dictionary<PendingLaunchMode, BattleMapId> _maps = new();
    public static BattleMapId MapFor(PendingLaunchMode mode)
    {
        EnsureLoaded();
        return BattleMaps.AvailableMap(mode, _maps.GetValueOrDefault(mode));
    }
    public static void SetMap(PendingLaunchMode mode, BattleMapId map)
    {
        EnsureLoaded();
        _maps[mode] = BattleMaps.AvailableMap(mode, map);
        SaveToDiskOnly();
    }

    public static event Action? Changed;

    private static bool _loaded;
    private static string _activeConfigPath = DefaultConfigPath;

    public static float MasterVolume { get; private set; } = 0.75f;
    public static float CameraShakeScale { get; private set; } = 0.75f;
    public static bool ReduceCameraEffects { get; private set; } = false;
    public static float MouseSensitivity { get; private set; } = 1.0f;
    public static bool InvertPitch { get; private set; } = false;
    public static GraphicsQualityPreset GraphicsPreset { get; private set; } = GraphicsQualityPreset.Performance;
    public static AircraftClassId SelectedAircraft { get; private set; } = AircraftClassId.FalconX;

    public static string OnlineHost { get; private set; } = NetProtocol.DefaultHost;
    public static int OnlinePort { get; private set; } = NetProtocol.DefaultPort;
    public static string EndlessHost { get; private set; } = NetProtocol.DefaultHost;
    public static int EndlessPort { get; private set; } = NetProtocol.DefaultEndlessPort;
    public static string PilotCallsign { get; private set; } = "FalconVN";

    public static string ActiveConfigPath
    {
        get
        {
            ResolveCliConfigPath();
            return _activeConfigPath;
        }
    }

    public static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        ReloadFromDisk();
    }

    public static void ReloadFromDisk()
    {
        ResolveCliConfigPath();

        // Reset to baseline defaults before reading file
        MasterVolume = 0.75f;
        CameraShakeScale = 0.75f;
        ReduceCameraEffects = false;
        MouseSensitivity = 1.0f;
        InvertPitch = false;
        GraphicsPreset = GraphicsQualityPreset.Performance;
        OnlineHost = NetProtocol.DefaultHost;
        OnlinePort = NetProtocol.DefaultPort;
        EndlessHost = NetProtocol.DefaultHost;
        EndlessPort = NetProtocol.DefaultEndlessPort;
        PilotCallsign = "FalconVN";
        SelectedAircraft = AircraftClassId.FalconX;
        _maps.Clear();

        ConfigFile cfg = new();
        Error err = cfg.Load(_activeConfigPath);
        if (err == Error.Ok)
        {
            foreach (PendingLaunchMode mode in Enum.GetValues<PendingLaunchMode>())
            {
                int value = (int)cfg.GetValue("battlefields", mode.ToString(), 0);
                _maps[mode] = value switch
                {
                    2 => BattleMapId.AzureCoast,
                    _ => BattleMapId.Archipelago
                };
            }
            MasterVolume = Mathf.Clamp((float)cfg.GetValue(SectionAudio, "master_volume", 0.75f), 0.0f, 1.0f);
            CameraShakeScale = Mathf.Clamp((float)cfg.GetValue(SectionCamera, "camera_shake", 0.75f), 0.0f, 1.0f);
            ReduceCameraEffects = (bool)cfg.GetValue(SectionCamera, "reduce_effects", false);
            MouseSensitivity = Mathf.Clamp((float)cfg.GetValue(SectionControls, "mouse_sensitivity", 1.0f), 0.20f, 2.50f);
            InvertPitch = (bool)cfg.GetValue(SectionControls, "invert_pitch", false);

            string presetName = (string)cfg.GetValue(SectionGraphics, "preset", GraphicsQualityPreset.Performance.ToString());
            if (Enum.TryParse(presetName, ignoreCase: true, out GraphicsQualityPreset parsedPreset))
            {
                GraphicsPreset = parsedPreset;
            }

            string aircraftCode = (string)cfg.GetValue(SectionAircraft, "selected", "falcon_x");
            SelectedAircraft = AircraftCatalog.GetByCode(aircraftCode).ClassId;

            OnlineHost = SanitizeHost((string)cfg.GetValue(SectionOnline, "host", NetProtocol.DefaultHost));
            OnlinePort = Mathf.Clamp((int)cfg.GetValue(SectionOnline, "port", NetProtocol.DefaultPort), 1024, 65535);
            EndlessHost = SanitizeHost((string)cfg.GetValue(SectionOnline, "endless_host", NetProtocol.DefaultHost));
            EndlessPort = Mathf.Clamp((int)cfg.GetValue(SectionOnline, "endless_port", NetProtocol.DefaultEndlessPort), 1024, 65535);
            PilotCallsign = SanitizeCallsign((string)cfg.GetValue(SectionOnline, "callsign", "FalconVN"));
        }

        // Allow benchmark/autotest CLI flags to override runtime preset/aircraft without clobbering disk
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        if (args.Any(a => a == "--quality-high"))
        {
            GraphicsPreset = GraphicsQualityPreset.High;
        }
        else if (args.Any(a => a == "--quality-performance"))
        {
            GraphicsPreset = GraphicsQualityPreset.Performance;
        }

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--aircraft")
            {
                SelectedAircraft = AircraftCatalog.GetByCode(args[i + 1]).ClassId;
            }
        }

        _loaded = true;
        ApplyGlobalAudioBus();
    }

    public static void SetAll(
        float masterVolume,
        float cameraShakeScale,
        bool reduceCameraEffects,
        float mouseSensitivity,
        bool invertPitch,
        GraphicsQualityPreset graphicsPreset,
        bool saveToDisk = true)
    {
        EnsureLoaded();
        MasterVolume = Mathf.Clamp(masterVolume, 0.0f, 1.0f);
        CameraShakeScale = Mathf.Clamp(cameraShakeScale, 0.0f, 1.0f);
        ReduceCameraEffects = reduceCameraEffects;
        MouseSensitivity = Mathf.Clamp(mouseSensitivity, 0.20f, 2.50f);
        InvertPitch = invertPitch;
        GraphicsPreset = graphicsPreset;

        ApplyGlobalAudioBus();
        if (saveToDisk)
        {
            SaveToDiskOnly();
        }
        Changed?.Invoke();
    }

    public static void SetMasterVolume(float value, bool save = true)
    {
        EnsureLoaded();
        MasterVolume = Mathf.Clamp(value, 0.0f, 1.0f);
        ApplyGlobalAudioBus();
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetCameraShakeScale(float value, bool save = true)
    {
        EnsureLoaded();
        CameraShakeScale = Mathf.Clamp(value, 0.0f, 1.0f);
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetReduceCameraEffects(bool value, bool save = true)
    {
        EnsureLoaded();
        ReduceCameraEffects = value;
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetMouseSensitivity(float value, bool save = true)
    {
        EnsureLoaded();
        MouseSensitivity = Mathf.Clamp(value, 0.20f, 2.50f);
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetInvertPitch(bool value, bool save = true)
    {
        EnsureLoaded();
        InvertPitch = value;
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetGraphicsPreset(GraphicsQualityPreset preset, bool save = true)
    {
        EnsureLoaded();
        GraphicsPreset = preset;
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetSelectedAircraft(AircraftClassId classId, bool save = true)
    {
        EnsureLoaded();
        SelectedAircraft = classId;
        if (save) SaveToDiskOnly();
        Changed?.Invoke();
    }

    public static void SetOnlinePreferences(string host, int port, string callsign, bool save = true)
    {
        EnsureLoaded();
        OnlineHost = SanitizeHost(host);
        OnlinePort = Mathf.Clamp(port, 1024, 65535);
        PilotCallsign = SanitizeCallsign(callsign);
        if (save) SaveToDiskOnly();
    }

    public static void SetPilotCallsign(string callsign)
    {
        EnsureLoaded();
        string sanitized = SanitizeCallsign(callsign);
        if (PilotCallsign == sanitized) return;
        PilotCallsign = sanitized;
        SaveToDiskOnly();
    }

    public static void SetEndlessOnlinePreferences(string host, int port, string callsign, bool save = true)
    {
        EnsureLoaded();
        EndlessHost = SanitizeHost(host);
        EndlessPort = Mathf.Clamp(port, 1024, 65535);
        PilotCallsign = SanitizeCallsign(callsign);
        if (save) SaveToDiskOnly();
    }

    public static void ResetToDefaults(bool save = true)
    {
        SetAll(
            masterVolume: 0.75f,
            cameraShakeScale: 0.75f,
            reduceCameraEffects: false,
            mouseSensitivity: 1.0f,
            invertPitch: false,
            graphicsPreset: GraphicsQualityPreset.Performance,
            saveToDisk: save);
    }

    public static Error SaveToDiskOnly()
    {
        ResolveCliConfigPath();
        ConfigFile cfg = new();
        foreach (var (mode, map) in _maps) cfg.SetValue("battlefields", mode.ToString(), (int)map);
        cfg.SetValue(SectionAudio, "master_volume", MasterVolume);
        cfg.SetValue(SectionCamera, "camera_shake", CameraShakeScale);
        cfg.SetValue(SectionCamera, "reduce_effects", ReduceCameraEffects);
        cfg.SetValue(SectionControls, "mouse_sensitivity", MouseSensitivity);
        cfg.SetValue(SectionControls, "invert_pitch", InvertPitch);
        cfg.SetValue(SectionGraphics, "preset", GraphicsPreset.ToString());
        cfg.SetValue(SectionAircraft, "selected", AircraftCatalog.Get(SelectedAircraft).CodeId);
        cfg.SetValue(SectionOnline, "host", OnlineHost);
        cfg.SetValue(SectionOnline, "port", OnlinePort);
        cfg.SetValue(SectionOnline, "endless_host", EndlessHost);
        cfg.SetValue(SectionOnline, "endless_port", EndlessPort);
        cfg.SetValue(SectionOnline, "callsign", PilotCallsign);

        Error err = cfg.Save(_activeConfigPath);
        if (err != Error.Ok)
        {
            GD.PrintErr($"[SETTINGS] Failed saving settings to {_activeConfigPath}: {err}");
        }
        return err;
    }

    public static void ApplyGlobalAudioBus()
    {
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }

        float clamped = Mathf.Clamp(MasterVolume, 0.0f, 1.0f);
        float db = clamped <= 0.001f ? -80.0f : Mathf.LinearToDb(clamped);
        AudioServer.SetBusVolumeDb(0, db);
        AudioServer.SetBusMute(0, clamped <= 0.001f);
    }

    private static void ResolveCliConfigPath()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--settings-file" && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                _activeConfigPath = args[i + 1].Trim();
                return;
            }
        }
    }

    private static string SanitizeHost(string raw)
    {
        return string.IsNullOrWhiteSpace(raw) ? NetProtocol.DefaultHost : raw.Trim();
    }

    private static string SanitizeCallsign(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "FalconVN";
        }
        string t = raw.Trim();
        return t.Length > 18 ? t[..18] : t;
    }
}
