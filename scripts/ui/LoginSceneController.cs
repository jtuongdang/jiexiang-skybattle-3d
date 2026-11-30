using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.World;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.UI;

/// <summary>
/// Main entry Login Screen for SkyBattle 3D:
/// - Renders the clean TITANCLAW-X Ω + Obsidian-Red Stealth Delta + DÈNG JIÉ XIÁNG logo backdrop.
/// - Hosts the right-side dark frosted-glass login panel:
///   * In production/standard mode (BackendEconomyClient.RequiresGoogleSignIn): handles full Google OAuth sign-in,
///     session restore, first-time callsign setup, and account switching directly on this screen.
///   * In local dev mode (--dev-player-session): provides Pilot ID / Password / Quick Offline login.
/// - Preserves CLI / dedicated-server / autotest bypass routing so automated runs are unaffected.
/// </summary>
public partial class LoginSceneController : Control
{
    private const string BackdropPath = "res://assets/ui/login_bg.jpg";
    private static readonly System.Net.Http.HttpClient HealthHttp = new() { Timeout = TimeSpan.FromSeconds(3) };

    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _browserLogin;

    // Shared card elements
    private Label? _panelHeading;
    private Label? _panelDesc;
    private Label? _feedbackLabel;
    private Label? _serverStatusLabel;
    private ColorRect? _serverStatusDot;

    // Google Sign-In mode controls
    private Button? _googleSignInButton;
    private Button? _cancelGoogleButton;
    private Label? _callsignFieldLabel;
    private LineEdit? _firstCallsignInput;
    private Button? _saveCallsignButton;
    private Button? _switchGoogleButton;
    private Button? _checkDeviceButton;
    private Label? _deviceLabel;
    private SignedInPilot? _googleProfile;
    private double _nextDeviceCheck = 15.0;
    private bool _enteringHangar;

    // Local dev mode controls
    private LineEdit? _pilotInput;
    private LineEdit? _passwordInput;
    private Button? _loginButton;
    private Button? _offlineButton;

    private bool _busy;

    public override void _Ready()
    {
        if (TryBypassLoginForCli())
        {
            return;
        }

        UserSettings.EnsureLoaded();
        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }

        BuildLoginUi();
        _ = CheckServerHealthAsync(_lifetime.Token);

        if (BackendEconomyClient.RequiresGoogleSignIn)
        {
            _ = RestoreGoogleSessionAsync();
        }
    }

    public override void _ExitTree()
    {
        _browserLogin?.Cancel();
        _lifetime.Cancel();
    }

    public override void _Process(double delta)
    {
        if (_busy || _enteringHangar || _googleProfile?.Device?.Status != "Pending") return;
        _nextDeviceCheck -= delta;
        if (_nextDeviceCheck > 0) return;
        _nextDeviceCheck = 15.0;
        _ = RestoreGoogleSessionAsync();
    }

    private bool TryBypassLoginForCli()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        if (OS.HasFeature("dedicated_server") || (OS.HasFeature("editor") && args.Any(a => a == "--server")))
        {
            string serverScene = BattleMaps.OrbitalRequested(args) ? LaunchContext.OrbitalServerScenePath : LaunchContext.DedicatedServerScenePath;
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, serverScene);
            return true;
        }

        if (LaunchContext.ShouldBypassLoginForCli(args))
        {
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, LaunchContext.HangarScenePath);
            return true;
        }

        return false;
    }

    private void BuildLoginUi()
    {
        TextureRect bg = new()
        {
            Name = "Backdrop",
            Texture = LoadUiTexture(BackdropPath),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            MouseFilter = MouseFilterEnum.Ignore
        };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        ColorRect scrim = new()
        {
            Name = "RightScrim",
            Color = new Color(0.03f, 0.05f, 0.09f, 0.28f),
            MouseFilter = MouseFilterEnum.Ignore
        };
        scrim.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(scrim);

        MarginContainer layout = new()
        {
            Name = "LoginLayout",
            MouseFilter = MouseFilterEnum.Pass
        };
        layout.SetAnchorsPreset(LayoutPreset.FullRect);
        layout.AddThemeConstantOverride("margin_left", 64);
        layout.AddThemeConstantOverride("margin_right", 84);
        layout.AddThemeConstantOverride("margin_top", 48);
        layout.AddThemeConstantOverride("margin_bottom", 48);
        AddChild(layout);

        HBoxContainer row = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        layout.AddChild(row);

        Control leftSpacer = new()
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        row.AddChild(leftSpacer);

        CenterContainer cardCenter = new()
        {
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        row.AddChild(cardCenter);

        PanelContainer card = new()
        {
            Name = "LoginCard",
            CustomMinimumSize = new Vector2(468, 0)
        };
        StyleBoxFlat cardStyle = new()
        {
            BgColor = new Color(0.055f, 0.082f, 0.133f, 0.88f),
            BorderColor = new Color(0.86f, 0.68f, 0.36f, 0.78f),
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 18,
            CornerRadiusTopRight = 18,
            CornerRadiusBottomLeft = 18,
            CornerRadiusBottomRight = 18,
            ShadowColor = new Color(0f, 0f, 0f, 0.58f),
            ShadowSize = 24,
            ContentMarginLeft = 36,
            ContentMarginRight = 36,
            ContentMarginTop = 34,
            ContentMarginBottom = 28
        };
        card.AddThemeStyleboxOverride("panel", cardStyle);
        cardCenter.AddChild(card);

        VBoxContainer vbox = new();
        vbox.AddThemeConstantOverride("separation", 14);
        card.AddChild(vbox);

        ColorRect accentLine = new()
        {
            CustomMinimumSize = new Vector2(0, 3),
            Color = new Color(0.92f, 0.24f, 0.24f, 0.95f)
        };
        vbox.AddChild(accentLine);

        Label title = new()
        {
            Text = "SKYBATTLE 3D",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        title.AddThemeFontSizeOverride("font_size", 40);
        title.AddThemeColorOverride("font_color", new Color(0.96f, 0.97f, 0.99f));
        vbox.AddChild(title);

        Label subtitle = new()
        {
            Text = "ENDLESS AIRSPACE",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        subtitle.AddThemeFontSizeOverride("font_size", 15);
        subtitle.AddThemeColorOverride("font_color", new Color(0.76f, 0.83f, 0.92f, 0.9f));
        vbox.AddChild(subtitle);

        vbox.AddChild(new ReleaseUpdateBanner());

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });

        if (BackendEconomyClient.RequiresGoogleSignIn)
        {
            BuildGoogleAuthControls(vbox);
        }
        else
        {
            BuildDevLoginControls(vbox);
        }

        _feedbackLabel = new()
        {
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visible = false
        };
        _feedbackLabel.AddThemeFontSizeOverride("font_size", 14);
        _feedbackLabel.AddThemeColorOverride("font_color", new Color(0.96f, 0.78f, 0.48f));
        vbox.AddChild(_feedbackLabel);

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 2) });

        // Footer server status row
        HBoxContainer statusRow = new()
        {
            Alignment = BoxContainer.AlignmentMode.Center
        };
        statusRow.AddThemeConstantOverride("separation", 8);
        vbox.AddChild(statusRow);

        _serverStatusLabel = new Label
        {
            Text = "Server: Đang kiểm tra..."
        };
        _serverStatusLabel.AddThemeFontSizeOverride("font_size", 14);
        _serverStatusLabel.AddThemeColorOverride("font_color", new Color(0.75f, 0.82f, 0.90f));
        statusRow.AddChild(_serverStatusLabel);

        CenterContainer dotWrap = new();
        _serverStatusDot = new ColorRect
        {
            CustomMinimumSize = new Vector2(10, 10),
            Color = new Color(0.95f, 0.75f, 0.25f)
        };
        dotWrap.AddChild(_serverStatusDot);
        statusRow.AddChild(dotWrap);
    }

    private void BuildGoogleAuthControls(VBoxContainer vbox)
    {
        _panelHeading = new Label
        {
            Text = "ĐĂNG NHẬP PHI CÔNG",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _panelHeading.AddThemeFontSizeOverride("font_size", 22);
        _panelHeading.AddThemeColorOverride("font_color", new Color(0.98f, 0.88f, 0.64f));
        vbox.AddChild(_panelHeading);

        _panelDesc = new Label
        {
            Text = "Dùng tài khoản Google để đăng nhập hoặc đăng ký.",
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _panelDesc.AddThemeFontSizeOverride("font_size", 15);
        _panelDesc.AddThemeColorOverride("font_color", new Color(0.76f, 0.83f, 0.92f));
        vbox.AddChild(_panelDesc);

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });

        _googleSignInButton = CreatePrimaryActionButton("BtnGoogleSignIn", "TIẾP TỤC VỚI GOOGLE");
        _googleSignInButton.Pressed += () => _ = BeginGoogleSignInAsync();
        vbox.AddChild(_googleSignInButton);

        _cancelGoogleButton = CreateSecondaryActionButton("BtnCancelGoogleSignIn", "Hủy đăng nhập");
        _cancelGoogleButton.Visible = false;
        _cancelGoogleButton.Pressed += () => _browserLogin?.Cancel();
        vbox.AddChild(_cancelGoogleButton);

        _deviceLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false
        };
        _deviceLabel.AddThemeFontSizeOverride("font_size", 14);
        vbox.AddChild(_deviceLabel);
        _checkDeviceButton = CreatePrimaryActionButton("BtnCheckDeviceApproval", "KIỂM TRA QUYỀN THIẾT BỊ");
        _checkDeviceButton.Visible = false;
        _checkDeviceButton.Pressed += () => { if (!_busy) _ = RestoreGoogleSessionAsync(); };
        vbox.AddChild(_checkDeviceButton);

        // First-time callsign setup controls (shown when NeedsCallsign == true)
        _callsignFieldLabel = new Label
        {
            Text = "Tên phi công (3–18 ký tự)",
            Visible = false
        };
        _callsignFieldLabel.AddThemeFontSizeOverride("font_size", 14);
        _callsignFieldLabel.AddThemeColorOverride("font_color", new Color(0.78f, 0.84f, 0.92f));
        vbox.AddChild(_callsignFieldLabel);

        _firstCallsignInput = CreateStyledInput("Nhập tên phi công · 3–18 ký tự", string.Empty, secret: false);
        _firstCallsignInput.MaxLength = 18;
        _firstCallsignInput.Visible = false;
        _firstCallsignInput.TextSubmitted += text => { _ = SaveFirstCallsignAsync(); };
        vbox.AddChild(_firstCallsignInput);

        _saveCallsignButton = CreatePrimaryActionButton("BtnSaveFirstCallsign", "LƯU VÀ VÀO SẢNH");
        _saveCallsignButton.Visible = false;
        _saveCallsignButton.Pressed += () => _ = SaveFirstCallsignAsync();
        vbox.AddChild(_saveCallsignButton);

        _switchGoogleButton = CreateSecondaryActionButton("BtnSwitchGoogleAccount", "Dùng tài khoản Google khác");
        _switchGoogleButton.Visible = false;
        _switchGoogleButton.Pressed += () => _ = SwitchGoogleAccountAsync();
        vbox.AddChild(_switchGoogleButton);

        UpdateGoogleUiState();
    }

    private void BuildDevLoginControls(VBoxContainer vbox)
    {
        Label pilotLabel = new() { Text = "Tài khoản / Pilot ID" };
        pilotLabel.AddThemeFontSizeOverride("font_size", 14);
        pilotLabel.AddThemeColorOverride("font_color", new Color(0.78f, 0.84f, 0.92f));
        vbox.AddChild(pilotLabel);

        _pilotInput = CreateStyledInput("Nhập tên phi công (Callsign)...", UserSettings.PilotCallsign, secret: false);
        _pilotInput.TextSubmitted += _ => OnDevLoginPressed();
        vbox.AddChild(_pilotInput);

        Label passLabel = new() { Text = "Mật khẩu / Password" };
        passLabel.AddThemeFontSizeOverride("font_size", 14);
        passLabel.AddThemeColorOverride("font_color", new Color(0.78f, 0.84f, 0.92f));
        vbox.AddChild(passLabel);

        _passwordInput = CreateStyledInput("Nhập mật khẩu (tùy chọn khi chơi cục bộ)...", string.Empty, secret: true);
        _passwordInput.TextSubmitted += _ => OnDevLoginPressed();
        vbox.AddChild(_passwordInput);

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });

        _loginButton = CreatePrimaryActionButton("LoginButton", "ĐĂNG NHẬP");
        _loginButton.Pressed += OnDevLoginPressed;
        vbox.AddChild(_loginButton);

        _offlineButton = CreateSecondaryActionButton("QuickGuestButton", "Vào nhanh Hangar (Chế độ Offline)");
        _offlineButton.Pressed += OnQuickOfflinePressed;
        vbox.AddChild(_offlineButton);

        _pilotInput.GrabFocus();
    }

    // =========================================================================
    // GOOGLE SIGN-IN FLOW
    // =========================================================================

    private async Task RestoreGoogleSessionAsync()
    {
        _busy = true;
        ShowFeedback("Đang kiểm tra phiên đăng nhập Google...", isError: false);
        UpdateGoogleUiState();
        try
        {
            ProfileReply result = await BackendEconomyClient.ReadSignedInProfileAsync(_lifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (result.Unauthorized)
            {
                BackendEconomyClient.ForgetGoogleSession();
                _googleProfile = null;
                ShowFeedback(string.Empty, isError: false);
                return;
            }

            HandleGoogleProfileReply(result);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                UpdateGoogleUiState();
            }
        }
    }

    private async Task BeginGoogleSignInAsync()
    {
        if (_busy) return;
        _busy = true;
        using CancellationTokenSource loginCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _browserLogin = loginCts;
        ShowFeedback("Hoàn tất đăng nhập trong trình duyệt. Game sẽ tự nhận khi xong.", isError: false);
        UpdateGoogleUiState();
        try
        {
            ProfileReply result = await BackendEconomyClient.SignInWithGoogleAsync(loginCts.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (DisplayServer.GetName() != "headless") GetWindow().GrabFocus();
            HandleGoogleProfileReply(result);
        }
        catch (OperationCanceledException)
        {
            if (IsInstanceValid(this) && IsInsideTree())
            {
                ShowFeedback("Đã hủy đăng nhập.", isError: false);
            }
        }
        finally
        {
            _browserLogin = null;
            _busy = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                UpdateGoogleUiState();
            }
        }
    }

    private async Task SaveFirstCallsignAsync()
    {
        if (_busy || _googleProfile is not { DeviceApproved: true, NeedsCallsign: true }) return;
        string callsign = (_firstCallsignInput?.Text ?? string.Empty).Trim();
        if (callsign.Length is < 3 or > 18)
        {
            ShowFeedback("Tên phi công cần từ 3 đến 18 ký tự.", isError: true);
            _firstCallsignInput?.GrabFocus();
            return;
        }

        _busy = true;
        ShowFeedback("Đang lưu tên phi công...", isError: false);
        UpdateGoogleUiState();
        try
        {
            ProfileReply result = await BackendEconomyClient.SavePilotCallsignAsync(callsign, _lifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            HandleGoogleProfileReply(result);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                UpdateGoogleUiState();
            }
        }
    }

    private async Task SwitchGoogleAccountAsync()
    {
        if (_busy) return;
        _busy = true;
        ShowFeedback("Đang đăng xuất tài khoản Google...", isError: false);
        UpdateGoogleUiState();
        try
        {
            bool ok = await BackendEconomyClient.SignOutGoogleAsync(_lifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (ok)
            {
                _googleProfile = null;
                ShowFeedback(string.Empty, isError: false);
            }
            else
            {
                ShowFeedback("Chưa đăng xuất được. Hãy thử lại.", isError: true);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            if (IsInstanceValid(this) && IsInsideTree())
            {
                UpdateGoogleUiState();
            }
        }
    }

    private void HandleGoogleProfileReply(ProfileReply reply)
    {
        if (reply.Unauthorized)
        {
            BackendEconomyClient.ForgetGoogleSession();
            _googleProfile = null;
        }

        if (!string.IsNullOrWhiteSpace(reply.Message))
        {
            ShowFeedback(reply.Message, isError: reply.Profile == null);
        }
        else
        {
            ShowFeedback(string.Empty, isError: false);
        }

        if (reply.Profile == null)
        {
            UpdateGoogleUiState();
            return;
        }

        _googleProfile = reply.Profile;
        if (_googleProfile is { DeviceApproved: true, NeedsCallsign: false } && !_enteringHangar)
        {
            _enteringHangar = true;
            UserSettings.SetPilotCallsign(_googleProfile.Player.Callsign);
            UserSettings.SetSelectedAircraft(
                AircraftCatalog.GetByCode(_googleProfile.Player.SelectedAircraftCode).ClassId,
                save: true);

            LaunchContext.TransitionViaLoading(
                GetTree(),
                LaunchContext.HangarScenePath,
                "ĐANG TẢI HANGAR CHỈ HUY...");
            return;
        }

        UpdateGoogleUiState();
        if (_googleProfile.DeviceApproved) _firstCallsignInput?.GrabFocus();
    }

    private void UpdateGoogleUiState()
    {
        if (!BackendEconomyClient.RequiresGoogleSignIn) return;
        bool reviewing = _googleProfile is { DeviceApproved: false };
        bool naming = _googleProfile is { DeviceApproved: true, NeedsCallsign: true };
        string? status = _googleProfile?.Device?.Status;

        if (_panelHeading != null)
        {
            _panelHeading.Text = reviewing ? status switch
            {
                "Pending" => "CHỜ DUYỆT THIẾT BỊ",
                "Rejected" => "THIẾT BỊ BỊ TỪ CHỐI",
                "Revoked" => "ĐÃ THU HỒI QUYỀN",
                _ => "CHƯA XÁC NHẬN THIẾT BỊ"
            } : naming ? "ĐẶT TÊN PHI CÔNG" : "ĐĂNG NHẬP PHI CÔNG";
        }
        if (_panelDesc != null)
        {
            _panelDesc.Text = reviewing
                ? "Gửi email và mã yêu cầu cho admin để kiểm tra quyền chơi trên máy này."
                : naming
                ? "Tên này sẽ hiển thị trong trận đấu. Bạn có thể đổi tên sau mỗi 7 ngày."
                : "Đăng nhập Google bằng email đã xác minh để kiểm tra quyền chơi trên thiết bị này.";
        }

        if (_deviceLabel != null)
        {
            _deviceLabel.Visible = reviewing;
            var device = _googleProfile?.Device;
            string code = device?.DeviceCode is { Length: >= 12 } hardware ? hardware[..12] : "—";
            string request = device?.AccessId is { Length: >= 14 } id ? id[..14] : "—";
            _deviceLabel.Text = reviewing ? $"{_googleProfile!.Google.Email}\nThiết bị: {code} · Yêu cầu: {request}" : "";
        }
        if (_checkDeviceButton != null)
        {
            _checkDeviceButton.Visible = reviewing;
            _checkDeviceButton.Disabled = _busy;
        }

        if (_googleSignInButton != null)
        {
            _googleSignInButton.Visible = !naming && !reviewing;
            _googleSignInButton.Disabled = _busy;
            _googleSignInButton.Text = _browserLogin != null
                ? "ĐANG CHỜ TRÌNH DUYỆT..."
                : (_busy ? "ĐANG XỬ LÝ..." : "TIẾP TỤC VỚI GOOGLE");
        }
        if (_cancelGoogleButton != null)
        {
            _cancelGoogleButton.Visible = _browserLogin != null;
        }
        if (_callsignFieldLabel != null)
        {
            _callsignFieldLabel.Visible = naming;
        }
        if (_firstCallsignInput != null)
        {
            _firstCallsignInput.Visible = naming;
            _firstCallsignInput.Editable = !_busy;
        }
        if (_saveCallsignButton != null)
        {
            _saveCallsignButton.Visible = naming;
            _saveCallsignButton.Disabled = _busy;
            _saveCallsignButton.Text = _busy ? "ĐANG LƯU..." : "LƯU VÀ VÀO SẢNH";
        }
        if (_switchGoogleButton != null)
        {
            _switchGoogleButton.Visible = naming || reviewing;
            _switchGoogleButton.Disabled = _busy;
        }
    }

    // =========================================================================
    // LOCAL DEV LOGIN FLOW (--dev-player-session)
    // =========================================================================

    private void OnDevLoginPressed()
    {
        if (_busy) return;
        string callsign = (_pilotInput?.Text ?? string.Empty).Trim();
        if (callsign.Length < 2)
        {
            ShowFeedback("Vui lòng nhập Tài khoản / Pilot ID (tối thiểu 2 ký tự).", isError: true);
            _pilotInput?.GrabFocus();
            return;
        }

        _ = SignInDevAndEnterHangarAsync(callsign, skipBackendSync: false);
    }

    private void OnQuickOfflinePressed()
    {
        if (_busy) return;
        string callsign = (_pilotInput?.Text ?? string.Empty).Trim();
        if (callsign.Length < 2) callsign = UserSettings.PilotCallsign;
        _ = SignInDevAndEnterHangarAsync(callsign, skipBackendSync: true);
    }

    private async Task SignInDevAndEnterHangarAsync(string callsign, bool skipBackendSync)
    {
        _busy = true;
        SetDevBusy(true, skipBackendSync ? "Đang vào Hangar..." : "Đang xác thực phi công...");
        ShowFeedback(string.Empty, isError: false);

        UserSettings.SetPilotCallsign(callsign);

        if (!skipBackendSync)
        {
            try
            {
                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                await BackendEconomyClient.SyncHangarStateAsync(UserSettings.PilotCallsign, cts.Token);
            }
            catch (Exception ex)
            {
                GD.Print($"[LOGIN] Backend sync skipped/offline: {ex.Message}");
            }
        }

        if (!IsInsideTree() || _lifetime.IsCancellationRequested) return;

        LaunchContext.TransitionViaLoading(
            GetTree(),
            LaunchContext.HangarScenePath,
            "ĐANG TẢI HANGAR CHỈ HUY...");
    }

    private void SetDevBusy(bool busy, string buttonText)
    {
        if (_loginButton != null)
        {
            _loginButton.Disabled = busy;
            _loginButton.Text = busy ? buttonText : "ĐĂNG NHẬP";
        }
        if (_offlineButton != null) _offlineButton.Disabled = busy;
        if (_pilotInput != null) _pilotInput.Editable = !busy;
        if (_passwordInput != null) _passwordInput.Editable = !busy;
    }

    // =========================================================================
    // HEALTH CHECK & STYLING HELPERS
    // =========================================================================

    private async Task CheckServerHealthAsync(CancellationToken ct)
    {
        if (BackendEconomyClient.IsBackendDisabledByCli())
        {
            CallDeferred(MethodName.ApplyServerStatus, false, "Server: Offline");
            return;
        }

        try
        {
            string url = $"{BackendEconomyClient.ResolveApiBaseUrl()}/health";
            using HttpResponseMessage resp = await HealthHttp.GetAsync(url, ct);
            bool online = resp.IsSuccessStatusCode;
            CallDeferred(MethodName.ApplyServerStatus, online, online ? "Server: Online" : "Server: Offline");
        }
        catch
        {
            if (!ct.IsCancellationRequested)
            {
                CallDeferred(MethodName.ApplyServerStatus, false, "Server: Offline (Chế độ Cục bộ)");
            }
        }
    }

    private void ApplyServerStatus(bool online, string text)
    {
        if (_serverStatusLabel != null)
        {
            _serverStatusLabel.Text = text;
            _serverStatusLabel.AddThemeColorOverride("font_color", online
                ? new Color(0.55f, 0.94f, 0.68f)
                : new Color(0.84f, 0.78f, 0.62f));
        }

        if (_serverStatusDot != null)
        {
            _serverStatusDot.Color = online
                ? new Color(0.24f, 0.92f, 0.52f)
                : new Color(0.95f, 0.68f, 0.25f);
        }
    }

    private void ShowFeedback(string message, bool isError)
    {
        if (_feedbackLabel == null) return;
        _feedbackLabel.Text = message;
        _feedbackLabel.Visible = !string.IsNullOrWhiteSpace(message);
        _feedbackLabel.AddThemeColorOverride("font_color", isError
            ? new Color(1.0f, 0.52f, 0.44f)
            : new Color(0.95f, 0.82f, 0.52f));
    }

    private static Button CreatePrimaryActionButton(string name, string text)
    {
        Button btn = new()
        {
            Name = name,
            Text = text,
            CustomMinimumSize = new Vector2(0, 56),
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 19);
        btn.AddThemeColorOverride("font_color", Colors.White);
        btn.AddThemeStyleboxOverride("normal", CreatePrimaryButtonStyle(new Color(0.84f, 0.19f, 0.24f), new Color(0.95f, 0.72f, 0.36f)));
        btn.AddThemeStyleboxOverride("hover", CreatePrimaryButtonStyle(new Color(0.93f, 0.25f, 0.28f), new Color(1.0f, 0.82f, 0.48f)));
        btn.AddThemeStyleboxOverride("pressed", CreatePrimaryButtonStyle(new Color(0.68f, 0.14f, 0.18f), new Color(0.82f, 0.58f, 0.28f)));
        btn.AddThemeStyleboxOverride("disabled", CreatePrimaryButtonStyle(new Color(0.32f, 0.35f, 0.40f), new Color(0.42f, 0.45f, 0.50f)));
        return btn;
    }

    private static Button CreateSecondaryActionButton(string name, string text)
    {
        Button btn = new()
        {
            Name = name,
            Text = text,
            CustomMinimumSize = new Vector2(0, 42),
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        btn.AddThemeFontSizeOverride("font_size", 14);
        btn.AddThemeColorOverride("font_color", new Color(0.82f, 0.88f, 0.95f));
        btn.AddThemeStyleboxOverride("normal", CreateSecondaryButtonStyle(new Color(0.11f, 0.16f, 0.24f, 0.72f)));
        btn.AddThemeStyleboxOverride("hover", CreateSecondaryButtonStyle(new Color(0.16f, 0.23f, 0.34f, 0.88f)));
        btn.AddThemeStyleboxOverride("pressed", CreateSecondaryButtonStyle(new Color(0.08f, 0.12f, 0.18f, 0.90f)));
        return btn;
    }

    private static LineEdit CreateStyledInput(string placeholder, string initialValue, bool secret)
    {
        LineEdit input = new()
        {
            PlaceholderText = placeholder,
            Text = initialValue,
            Secret = secret,
            CustomMinimumSize = new Vector2(0, 48)
        };
        input.AddThemeFontSizeOverride("font_size", 16);
        input.AddThemeColorOverride("font_color", new Color(0.95f, 0.97f, 1.0f));
        input.AddThemeColorOverride("font_placeholder_color", new Color(0.56f, 0.64f, 0.75f));

        StyleBoxFlat normal = new()
        {
            BgColor = new Color(0.11f, 0.14f, 0.20f, 0.92f),
            BorderColor = new Color(0.32f, 0.40f, 0.52f, 0.75f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomLeft = 10,
            CornerRadiusBottomRight = 10,
            ContentMarginLeft = 14,
            ContentMarginRight = 14
        };
        StyleBoxFlat focused = (StyleBoxFlat)normal.Duplicate();
        focused.BorderColor = new Color(0.95f, 0.70f, 0.34f, 0.95f);
        focused.BorderWidthLeft = 2;
        focused.BorderWidthRight = 2;
        focused.BorderWidthTop = 2;
        focused.BorderWidthBottom = 2;

        input.AddThemeStyleboxOverride("normal", normal);
        input.AddThemeStyleboxOverride("focus", focused);
        return input;
    }

    private static StyleBoxFlat CreatePrimaryButtonStyle(Color fill, Color border) => new()
    {
        BgColor = fill,
        BorderColor = border,
        BorderWidthLeft = 2,
        BorderWidthRight = 2,
        BorderWidthTop = 2,
        BorderWidthBottom = 2,
        CornerRadiusTopLeft = 12,
        CornerRadiusTopRight = 12,
        CornerRadiusBottomLeft = 12,
        CornerRadiusBottomRight = 12,
        ShadowColor = new Color(0.92f, 0.20f, 0.22f, 0.35f),
        ShadowSize = 12
    };

    private static StyleBoxFlat CreateSecondaryButtonStyle(Color fill) => new()
    {
        BgColor = fill,
        BorderColor = new Color(0.38f, 0.48f, 0.62f, 0.60f),
        BorderWidthLeft = 1,
        BorderWidthRight = 1,
        BorderWidthTop = 1,
        BorderWidthBottom = 1,
        CornerRadiusTopLeft = 10,
        CornerRadiusTopRight = 10,
        CornerRadiusBottomLeft = 10,
        CornerRadiusBottomRight = 10
    };

    internal static Texture2D? LoadUiTexture(string resPath)
    {
        if (ResourceLoader.Exists(resPath))
        {
            Texture2D? loaded = ResourceLoader.Load<Texture2D>(resPath);
            if (loaded != null) return loaded;
        }

        string globalPath = ProjectSettings.GlobalizePath(resPath);
        if (System.IO.File.Exists(globalPath))
        {
            Image img = new();
            if (img.Load(globalPath) == Error.Ok)
            {
                return ImageTexture.CreateFromImage(img);
            }
        }

        return null;
    }
}
