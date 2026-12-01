using System;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Mobile;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.UI;

/// <summary>
/// Fullscreen threaded Loading Screen for SkyBattle 3D:
/// - Displays the clean TITANCLAW-X Ω + Obsidian-Red Stealth Delta + SKYBATTLE 3D + DÈNG JIÉ XIÁNG backdrop.
/// - Streams target scenes asynchronously via ResourceLoader.LoadThreadedRequest with a smooth crimson-gold HUD bar and tips.
/// </summary>
public partial class LoadingSceneController : Control
{
    private const string BackdropPath = "res://assets/ui/loading_bg.jpg";
    private const float MinDisplaySeconds = 0.85f;

    private static readonly string[] TacticalTips =
    {
        "TIP: Kích hoạt Omega Reactor để áp đảo không phận.",
        "TIP: Giữ phím Shift để bật Boost siêu thanh và cắt đuôi tên lửa địch.",
        "TIP: Nhấn Q để kích hoạt kỹ năng đặc biệt của từng dòng tiêm kích.",
        "TIP: Giữ mục tiêu trong vòng ngắm để khóa tên lửa tầm nhiệt chính xác.",
        "TIP: Trong chế độ Domination, chiếm giữ 2/3 cứ điểm sẽ áp đảo điểm số nhanh chóng."
    };

    private string _targetScenePath = LaunchContext.HangarScenePath;
    private ProgressBar? _progressBar;
    private Label? _statusLabel;
    private Label? _percentLabel;
    private Label? _tipLabel;
    private float _displayedProgress;
    private float _elapsedSeconds;
    private bool _threadedLoadStarted;
    private bool _completed;
    private Godot.Collections.Array? _threadedProgress;
    private int _displayedPercent = -1;
    private System.Threading.Tasks.Task<AircraftClassSpec?>? _offlineWarship;

    public override void _Ready()
    {
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        _targetScenePath = string.IsNullOrWhiteSpace(LaunchContext.PendingLoadTargetScene)
            ? LaunchContext.HangarScenePath
            : LaunchContext.PendingLoadTargetScene;

        BuildLoadingUi();

        if (UserSettings.SelectedAircraft == AircraftClassId.Colossus &&
            LaunchContext.PendingMode is PendingLaunchMode.TrainingOffline or PendingLaunchMode.FreeFlight or
                PendingLaunchMode.DominationOffline or PendingLaunchMode.FreeForAll or PendingLaunchMode.TeamDeathmatch or PendingLaunchMode.Survival)
            _offlineWarship = BackendEconomyClient.LoadOfflineWarshipAsync();

        Error reqErr = ResourceLoader.LoadThreadedRequest(_targetScenePath, useSubThreads: true);
        if (reqErr == Error.Ok)
        {
            _threadedLoadStarted = true;
            _threadedProgress = new Godot.Collections.Array();
        }
        else
        {
            GD.PrintErr($"[LOADING] Threaded request failed ({reqErr}) for '{_targetScenePath}', falling back to direct load.");
        }
    }

    public override void _ExitTree()
    {
        _threadedProgress?.Dispose();
        _threadedProgress = null;
    }

    public override void _Process(double delta)
    {
        if (_completed) return;

        float dt = (float)delta;
        _elapsedSeconds += dt;

        float rawProgress = 0.0f;
        bool resourceReady = false;

        if (_threadedProgress is { } progressArr)
        {
            ResourceLoader.ThreadLoadStatus status = ResourceLoader.LoadThreadedGetStatus(_targetScenePath, progressArr);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                rawProgress = progressArr.Count > 0 ? (float)progressArr[0] : 0.1f;
            }
            else if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                rawProgress = 1.0f;
                resourceReady = true;
            }
            else
            {
                // Fallback if threaded load errored
                _completed = true;
                GetTree().ChangeSceneToFile(_targetScenePath);
                return;
            }
        }
        else
        {
            rawProgress = Mathf.Clamp(_elapsedSeconds / MinDisplaySeconds, 0f, 1f);
            resourceReady = _elapsedSeconds >= MinDisplaySeconds;
        }

        float timeGate = Mathf.Clamp(_elapsedSeconds / MinDisplaySeconds, 0f, 1f);
        float targetVisual = resourceReady ? Mathf.Min(1.0f, timeGate) : Mathf.Min(0.92f, Mathf.Max(rawProgress, timeGate * 0.72f));
        _displayedProgress = Mathf.MoveToward(_displayedProgress, targetVisual, dt * 1.65f);

        UpdateProgressUi(_displayedProgress);

        if (resourceReady && _elapsedSeconds >= MinDisplaySeconds && _displayedProgress >= 0.995f &&
            (_offlineWarship == null || _offlineWarship.IsCompleted))
        {
            if (_offlineWarship?.IsCompletedSuccessfully == true) LaunchContext.OfflineWarshipSpec = _offlineWarship.Result;
            _completed = true;
            UpdateProgressUi(1.0f);

            if (_threadedLoadStarted && ResourceLoader.LoadThreadedGet(_targetScenePath) is PackedScene packed)
            {
                GetTree().ChangeSceneToPacked(packed);
            }
            else
            {
                GetTree().ChangeSceneToFile(_targetScenePath);
            }
        }
    }

    private void BuildLoadingUi()
    {
        TextureRect bg = new()
        {
            Name = "LoadingBackdrop",
            Texture = LoginSceneController.LoadUiTexture(BackdropPath),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            MouseFilter = MouseFilterEnum.Ignore
        };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        // Bottom HUD overlay strip
        PanelContainer bottomBar = new()
        {
            Name = "BottomLoadingHud",
            AnchorLeft = 0f,
            AnchorRight = 1f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetTop = -148,
            OffsetBottom = 0
        };
        StyleBoxFlat barPanelStyle = new()
        {
            BgColor = new Color(0.04f, 0.06f, 0.10f, 0.84f),
            BorderColor = new Color(0.86f, 0.66f, 0.34f, 0.45f),
            BorderWidthTop = 1,
            ContentMarginLeft = 72,
            ContentMarginRight = 72,
            ContentMarginTop = 22,
            ContentMarginBottom = 22
        };
        bottomBar.AddThemeStyleboxOverride("panel", barPanelStyle);
        AddChild(bottomBar);

        VBoxContainer vbox = new();
        vbox.AddThemeConstantOverride("separation", 10);
        bottomBar.AddChild(vbox);

        HBoxContainer headerRow = new();
        vbox.AddChild(headerRow);

        _statusLabel = new Label
        {
            Text = string.IsNullOrWhiteSpace(LaunchContext.PendingLoadLabel)
                ? "ĐANG TẢI CHIẾN TRƯỜNG..."
                : LaunchContext.PendingLoadLabel,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _statusLabel.AddThemeFontSizeOverride("font_size", 22);
        _statusLabel.AddThemeColorOverride("font_color", new Color(0.95f, 0.96f, 0.98f));
        headerRow.AddChild(_statusLabel);

        _percentLabel = new Label
        {
            Text = "0%",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _percentLabel.AddThemeFontSizeOverride("font_size", 22);
        _percentLabel.AddThemeColorOverride("font_color", new Color(0.98f, 0.82f, 0.46f));
        headerRow.AddChild(_percentLabel);

        _progressBar = new ProgressBar
        {
            Name = "LoadingProgressBar",
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 14)
        };
        StyleBoxFlat trackStyle = new()
        {
            BgColor = new Color(0.10f, 0.13f, 0.19f, 0.95f),
            BorderColor = new Color(0.82f, 0.54f, 0.28f, 0.65f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 7,
            CornerRadiusTopRight = 7,
            CornerRadiusBottomLeft = 7,
            CornerRadiusBottomRight = 7
        };
        StyleBoxFlat fillStyle = new()
        {
            BgColor = new Color(0.92f, 0.24f, 0.20f, 0.98f),
            BorderColor = new Color(1.0f, 0.82f, 0.44f, 0.95f),
            BorderWidthRight = 3,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ShadowColor = new Color(1.0f, 0.45f, 0.22f, 0.55f),
            ShadowSize = 8
        };
        _progressBar.AddThemeStyleboxOverride("background", trackStyle);
        _progressBar.AddThemeStyleboxOverride("fill", fillStyle);
        vbox.AddChild(_progressBar);

        int tipIndex = Math.Abs(System.Environment.TickCount) % TacticalTips.Length;
        _tipLabel = new Label
        {
            Text = MobilePlatform.IsPlaytest
                ? "VUỐT PHẢI để lái và ngắm · BOOST để tăng tốc · DỪNG để về sảnh"
                : TacticalTips[tipIndex],
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _tipLabel.AddThemeFontSizeOverride("font_size", 15);
        _tipLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.80f, 0.56f, 0.92f));
        vbox.AddChild(_tipLabel);
    }

    private void UpdateProgressUi(float normalized)
    {
        float pct = Mathf.Clamp(normalized * 100f, 0f, 100f);
        if (_progressBar != null) _progressBar.Value = pct;
        int percent = Mathf.RoundToInt(pct);
        if (_percentLabel == null || _displayedPercent == percent) return;
        _displayedPercent = percent;
        _percentLabel.Text = $"{percent}%";
    }
}
