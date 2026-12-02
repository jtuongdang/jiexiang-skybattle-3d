using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private readonly CancellationTokenSource _accountLifetime = new();
    private CancellationTokenSource? _browserLogin;
    private SignedInPilot? _pilotProfile;
    private bool _accountBusy;
    private Control? _accountGate;
    private Label? _gateTitle;
    private Label? _gateDescription;
    private Label? _gateStatus;
    private Button? _signInButton;
    private Button? _cancelSignInButton;
    private LineEdit? _firstCallsign;
    private Button? _saveFirstCallsign;
    private Button? _switchAccountButton;

    private VBoxContainer? _profilePanel;
    private Button? _navProfileButton;
    private Label? _profileIdentity;
    private Label? _profileWallet;
    private Label? _profileNextRename;
    private Label? _profileStatus;
    private LineEdit? _profileCallsign;
    private Button? _profileSave;
    private Button? _profileLogout;

    private bool CanEnterGame => !BackendEconomyClient.RequiresGoogleSignIn ||
        _pilotProfile is { DeviceApproved: true, NeedsCallsign: false };

    private void BuildAccountGate()
    {
        if (!BackendEconomyClient.RequiresGoogleSignIn) return;
        var layer = new CanvasLayer { Name = "PilotAccountLayer", Layer = 6 };
        AddChild(layer);
        var gate = new ColorRect
        {
            Name = "PilotAccountGate",
            Color = new Color(0.018f, 0.035f, 0.050f, 0.91f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        layer.AddChild(gate);
        gate.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _accountGate = gate;

        var center = new CenterContainer();
        gate.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(480, 0) };
        card.AddThemeStyleboxOverride("panel", CreateSurface(new Color("111E2A"), new Color("438BAD"), 12, 24));
        center.AddChild(card);
        var content = new VBoxContainer { CustomMinimumSize = new Vector2(425, 0) };
        content.AddThemeConstantOverride("separation", 12);
        card.AddChild(content);
        content.AddChild(CreateHeading("SKYBATTLE 3D", 19, Accent));
        _gateTitle = CreateHeading("Đăng nhập phi công", 31, Foreground);
        content.AddChild(_gateTitle);
        _gateDescription = CreateTextLabel("Dùng tài khoản Google để đăng nhập hoặc đăng ký.", 16, Muted);
        _gateDescription.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(_gateDescription);

        _signInButton = CreateStyledButton("Tiếp tục với Google", primary: true, minHeight: 48);
        _signInButton.Name = "BtnGoogleSignIn";
        _signInButton.Pressed += () => _ = BeginGoogleSignInAsync();
        content.AddChild(_signInButton);
        _cancelSignInButton = CreateStyledButton("Hủy đăng nhập", primary: false, minHeight: 40);
        _cancelSignInButton.Pressed += () => _browserLogin?.Cancel();
        content.AddChild(_cancelSignInButton);
        _firstCallsign = CreateFocusableLineEdit("", "Tên phi công · 3–18 ký tự", maxLength: 18);
        _firstCallsign.TextSubmitted += text => { _ = SaveCallsignInGameAsync(initial: true); };
        content.AddChild(_firstCallsign);
        _saveFirstCallsign = CreateStyledButton("Lưu và vào sảnh", primary: true, minHeight: 48);
        _saveFirstCallsign.Pressed += () => _ = SaveCallsignInGameAsync(initial: true);
        content.AddChild(_saveFirstCallsign);
        _switchAccountButton = CreateStyledButton("Dùng tài khoản Google khác", primary: false, minHeight: 40);
        _switchAccountButton.Pressed += () => _ = SignOutPilotAsync();
        content.AddChild(_switchAccountButton);

        _gateStatus = CreateTextLabel("", 14, Muted);
        _gateStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(_gateStatus);
        UpdatePilotGate();
    }

    private void BuildPilotProfilePanel(Control parent)
    {
        _profilePanel = new VBoxContainer { Name = "PilotProfilePanel", Visible = false };
        _profilePanel.AddThemeConstantOverride("separation", 9);
        parent.AddChild(_profilePanel);
        _profilePanel.AddChild(CreateHeading("Hồ sơ phi công", 28, Foreground));
        _profileIdentity = CreateTextLabel("", 15, Muted);
        _profileIdentity.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _profilePanel.AddChild(_profileIdentity);
        _profileWallet = CreateHeading("", 16, new Color("E5C677"));
        _profilePanel.AddChild(_profileWallet);
        _profilePanel.AddChild(CreateTextLabel("Tên phi công", 15, Foreground));
        _profileCallsign = CreateFocusableLineEdit("", "Tên phi công", maxLength: 18);
        _profileCallsign.Name = "ProfileCallsignInput";
        _profileCallsign.TextSubmitted += text => { _ = SaveCallsignInGameAsync(initial: false); };
        _profilePanel.AddChild(_profileCallsign);
        _profileNextRename = CreateTextLabel("", 14, Muted);
        _profileNextRename.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _profilePanel.AddChild(_profileNextRename);
        _profileSave = CreateStyledButton("Lưu tên mới", primary: true, minHeight: 41);
        _profileSave.Name = "BtnSavePilotCallsign";
        _profileSave.Pressed += () => _ = SaveCallsignInGameAsync(initial: false);
        _profilePanel.AddChild(_profileSave);
        _profileStatus = CreateTextLabel("", 14, Muted);
        _profileStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _profilePanel.AddChild(_profileStatus);
        _profileLogout = CreateStyledButton("Đăng xuất", primary: false, minHeight: 41);
        _profileLogout.Pressed += () => _ = SignOutPilotAsync();
        _profilePanel.AddChild(_profileLogout);
    }

    private async Task RestorePilotAsync()
    {
        SetAccountStatus("Đang kiểm tra phiên đăng nhập…");
        _accountBusy = true;
        UpdatePilotGate();
        try
        {
            var result = await BackendEconomyClient.ReadSignedInProfileAsync(_accountLifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (result.Unauthorized)
            {
                BackendEconomyClient.ForgetGoogleSession();
                GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, LaunchContext.LoginScenePath);
                return;
            }
            ApplyPilotProfile(result);
        }
        catch (OperationCanceledException) { }
        finally { FinishAccountAction(); }
    }

    private async Task BeginGoogleSignInAsync()
    {
        if (_accountBusy) return;
        _accountBusy = true;
        using var login = CancellationTokenSource.CreateLinkedTokenSource(_accountLifetime.Token);
        _browserLogin = login;
        SetAccountStatus("Hoàn tất đăng nhập trong trình duyệt. Game sẽ tự nhận khi xong.");
        UpdatePilotGate();
        try
        {
            var result = await BackendEconomyClient.SignInWithGoogleAsync(login.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            ApplyPilotProfile(result);
            if (DisplayServer.GetName() != "headless") GetWindow().GrabFocus();
        }
        catch (OperationCanceledException)
        {
            if (IsInstanceValid(this) && IsInsideTree()) SetAccountStatus("Đã hủy đăng nhập.");
        }
        finally
        {
            _browserLogin = null;
            FinishAccountAction();
        }
    }

    private async Task OpenPilotProfileAsync()
    {
        if (!CanEnterGame || _accountBusy) return;
        ShowTab(HangarPanelTab.Profile);
        if (!BackendEconomyClient.RequiresGoogleSignIn) return;
        SetAccountStatus("Đang cập nhật hồ sơ…");
        _accountBusy = true;
        UpdatePilotGate();
        try
        {
            var result = await BackendEconomyClient.ReadSignedInProfileAsync(_accountLifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            ApplyPilotProfile(result);
        }
        catch (OperationCanceledException) { }
        finally { FinishAccountAction(); }
    }

    private async Task SaveCallsignInGameAsync(bool initial)
    {
        if (!BackendEconomyClient.RequiresGoogleSignIn && !initial && _profileCallsign != null)
        {
            if (string.IsNullOrWhiteSpace(_profileCallsign.Text))
            {
                SetAccountStatus("Hãy nhập tên phi công.");
                return;
            }

            UserSettings.SetPilotCallsign(_profileCallsign.Text);
            RefreshProfileDisplay(resetName: true);
            SetAccountStatus("Đã lưu tên phi công.");
            return;
        }

        if (_accountBusy || _pilotProfile == null || initial != _pilotProfile.NeedsCallsign) return;
        var input = initial ? _firstCallsign : _profileCallsign;
        string callsign = input?.Text.Trim() ?? "";
        if (callsign.Length is < 3 or > 18)
        {
            SetAccountStatus("Tên phi công cần từ 3 đến 18 ký tự.");
            return;
        }

        _accountBusy = true;
        SetAccountStatus("Đang lưu tên phi công…");
        UpdatePilotGate();
        try
        {
            var result = await BackendEconomyClient.SavePilotCallsignAsync(callsign, _accountLifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            ApplyPilotProfile(result);
        }
        catch (OperationCanceledException) { }
        finally { FinishAccountAction(); }
    }

    private async Task SignOutPilotAsync()
    {
        if (_accountBusy) return;
        _accountBusy = true;
        SetAccountStatus("Đang đăng xuất…");
        UpdatePilotGate();
        try
        {
            bool ok = await BackendEconomyClient.SignOutGoogleAsync(_accountLifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (ok) ResetPilotSession();
            else SetAccountStatus("Chưa đăng xuất được. Hãy thử lại.");
        }
        catch (OperationCanceledException) { }
        finally { FinishAccountAction(); }
    }

    private void ApplyPilotProfile(ProfileReply reply)
    {
        if (reply.Unauthorized)
        {
            ResetPilotSession();
            return;
        }
        SetAccountStatus(reply.Message);
        if (reply.Profile == null) return;
        if (!reply.Profile.DeviceApproved)
        {
            _pilotProfile = null;
            UpdatePilotGate();
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, LaunchContext.LoginScenePath);
            return;
        }

        bool entering = !CanEnterGame && !reply.Profile.NeedsCallsign;
        _pilotProfile = reply.Profile;
        if (!_pilotProfile.NeedsCallsign)
            UserSettings.SetPilotCallsign(_pilotProfile.Player.Callsign);

        UpdatePilotGate();
        if (entering)
        {
            UserSettings.SetSelectedAircraft(AircraftCatalog.GetByCode(_pilotProfile.Player.SelectedAircraftCode).ClassId, save: true);
            ShowTab(CurrentTab == HangarPanelTab.OnlineConnect ? HangarPanelTab.OnlineConnect : HangarPanelTab.ModeSelect);
            _ = RefreshBackendEconomyAsync();
        }
        else if (_pilotProfile.NeedsCallsign)
        {
            DeferSafeGrabFocus(_firstCallsign);
        }
        RefreshProfileDisplay(resetName: true);
    }

    private void ResetPilotSession()
    {
        BackendEconomyClient.ForgetGoogleSession();
        _pilotProfile = null;
        _economySnapshot = null;
        _shopCatalogReady = false;
        _shopPending.Clear();
        _shopConfirmation = null;
        if (_walletCoinLabel != null) _walletCoinLabel.Text = "Xu  ·  —";
        if (IsInsideTree())
        {
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, LaunchContext.LoginScenePath);
        }
    }

    private void FinishAccountAction()
    {
        _accountBusy = false;
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        UpdatePilotGate();
        RefreshProfileDisplay();
        if (!CanEnterGame) DeferSafeGrabFocus(_pilotProfile?.NeedsCallsign == true ? _firstCallsign : _signInButton);
    }

    private void UpdatePilotGate()
    {
        if (_accountGate == null) return;
        bool naming = _pilotProfile?.NeedsCallsign == true;
        _accountGate.Visible = !CanEnterGame;
        if (_gameUiRoot != null) _gameUiRoot.Visible = CanEnterGame;
        _gateTitle!.Text = naming ? "Đặt tên phi công" : "Đăng nhập phi công";
        _gateDescription!.Text = naming
            ? "Tên này sẽ hiển thị trong trận đấu. Bạn có thể đổi tên sau mỗi 7 ngày."
            : "Dùng tài khoản Google để đăng nhập hoặc đăng ký.";
        _signInButton!.Visible = !naming;
        _signInButton.Disabled = _accountBusy;
        _cancelSignInButton!.Visible = _browserLogin != null;
        _firstCallsign!.Visible = naming;
        _firstCallsign.Editable = !_accountBusy;
        _saveFirstCallsign!.Visible = naming;
        _saveFirstCallsign.Disabled = _accountBusy;
        _switchAccountButton!.Visible = naming;
        _switchAccountButton.Disabled = _accountBusy;
    }

    private void RefreshProfileDisplay(bool resetName = false)
    {
        if (_profilePanel == null) return;
        if (!BackendEconomyClient.RequiresGoogleSignIn)
        {
            _profileIdentity!.Text = $"Hồ sơ cục bộ  ·  ID: {BackendEconomyClient.PlayerId}";
            _profileWallet!.Visible = IsBackendSynced;
            _profileWallet.Text = $"Ví: {CoinBalance:N0} xu  ·  💎 {DiamondBalance:N0} KC";
            _profileNextRename!.Visible = false;
            _profileLogout!.Visible = false;
            if (resetName) _profileCallsign!.Text = UserSettings.PilotCallsign;
            return;
        }
        if (_pilotProfile is not { } profile) return;
        string shortCode = profile.Device?.DeviceCode is { Length: >= 12 } code ? code[..12] : "—";
        _profileIdentity!.Text = $"{profile.Google.GoogleName} ({profile.Player.PlayerId})\n{profile.Google.Email}\nThiết bị đã duyệt · {shortCode}";
        int coins = IsBackendSynced ? CoinBalance : profile.Player.CoinBalance;
        int diamonds = IsBackendSynced ? DiamondBalance : profile.Player.DiamondBalance;
        _profileWallet!.Text = $"Ví: {coins:N0} xu  ·  💎 {diamonds:N0} KC";
        bool locked = DateTimeOffset.TryParse(profile.Google.NextCallsignChangeAtUtc, out var next) &&
            next > DateTimeOffset.UtcNow;
        _profileNextRename!.Text = locked
            ? $"Đổi tên tiếp từ {next.LocalDateTime:dd/MM/yyyy HH:mm}."
            : "Bạn có thể đổi tên một lần mỗi 7 ngày.";
        if (resetName) _profileCallsign!.Text = profile.Player.Callsign;
        _profileCallsign!.Editable = !locked && !_accountBusy;
        _profileSave!.Disabled = locked || _accountBusy;
        _profileLogout!.Disabled = _accountBusy || _unlockInFlight;
    }

    private void SetAccountStatus(string message)
    {
        foreach (Label? label in new[] { _gateStatus, _profileStatus })
        {
            if (label == null) continue;
            label.Text = message;
            label.Visible = message.Length > 0;
        }
    }
}
