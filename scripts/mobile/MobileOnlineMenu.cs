using System;
using System.Linq;
using System.Threading;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Mobile;

/// <summary>Mobile matchmaking entry. The server still verifies identity, ownership and room rules.</summary>
public partial class MobileOnlineMenu : Control
{
    private static ServerSessionMode _selectedMode = ServerSessionMode.Domination;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ServerSessionMode[] _modes = [ServerSessionMode.Domination, ServerSessionMode.EndlessAirspace,
        ServerSessionMode.Elimination, ServerSessionMode.CarrierBattle];
    private readonly Button[] _modeButtons = new Button[4];
    private Button _map = null!, _role = null!, _join = null!;
    private Button _rejoin = null!;
    private MobileMatchResume? _savedMatch;
    private Label _notice = null!, _pilot = null!;
    private LineEdit _room = null!;
    private MarginContainer _margin = null!;
    private bool _busy, _captain, _previousMouseEmulation, _departing;
    internal event Action? LoginRequired;

    public static string ModeName(ServerSessionMode mode) => mode switch
    {
        ServerSessionMode.EndlessAirspace => "KHÔNG PHẬN TỰ DO",
        ServerSessionMode.Elimination => "PHÒNG RIÊNG · SINH TỒN",
        ServerSessionMode.CarrierBattle => "CHIẾN HẠM 4v4",
        _ => "CHIẾM CỨ ĐIỂM 4v4"
    };

    public override void _Ready()
    {
        Name = "MobileOnlineMenu";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        _previousMouseEmulation = Input.EmulateMouseFromTouch;
        Input.EmulateMouseFromTouch = true;
        var dim = new ColorRect { Color = new Color(0.01f, 0.025f, 0.05f, 0.98f), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(dim); dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _margin = new MarginContainer(); AddChild(_margin); _margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
            _margin.AddThemeConstantOverride("margin_" + side, side is "left" or "right" ? 80 : 24);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        _margin.AddChild(scroll);
        var center = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        scroll.AddChild(center);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(1040, 0) };
        box.AddThemeConstantOverride("separation", 12); center.AddChild(box);
        box.AddChild(Label("CHỌN TRẬN ONLINE", 34));
        _pilot = Label(AircraftCatalog.Get(UserSettings.SelectedAircraft).DisplayName, 25); box.AddChild(_pilot);
        var grid = new GridContainer { Columns = 2 }; grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 12); box.AddChild(grid);
        for (int i = 0; i < _modes.Length; i++)
        {
            ServerSessionMode mode = _modes[i];
            _modeButtons[i] = Button(ModeName(mode), () => { _selectedMode = mode; Refresh(); });
            _modeButtons[i].ToggleMode = true; grid.AddChild(_modeButtons[i]);
        }
        _map = Button("", () =>
        {
            var mode = BattleMaps.Mode(_selectedMode);
            UserSettings.SetMap(mode, UserSettings.MapFor(mode) == BattleMapId.Orbital ? BattleMapId.Archipelago : BattleMapId.Orbital);
            Refresh();
        }); box.AddChild(_map);
        _room = new LineEdit { PlaceholderText = "Mã phòng 8 ký tự", MaxLength = 8,
            VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Default, CustomMinimumSize = new Vector2(0, 70) };
        _room.AddThemeFontSizeOverride("font_size", 28); box.AddChild(_room);
        _role = Button("", () => { _captain = !_captain; Refresh(); }); box.AddChild(_role);
        _notice = Label("Đang kiểm tra tài khoản…", 25); _notice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _notice.CustomMinimumSize = new Vector2(1040, 88); box.AddChild(_notice);
        _join = Button("VÀO TRẬN ONLINE", Join); box.AddChild(_join);
        _rejoin = Button("VÀO LẠI TRẬN ĐANG CHƠI", () => JoinMatch(rejoin: true));
        BackendEconomyClient.EnsureAccountLoaded();
        _savedMatch = MobileMatchResume.Load(BackendEconomyClient.PlayerId);
        _rejoin.Visible = _savedMatch != null;
        box.AddChild(_rejoin);
        box.AddChild(Button("VỀ SẢNH", QueueFree));
        Refresh();
    }

    private static Label Label(string text, int size)
    {
        var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", size); return label;
    }
    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 70), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        button.AddThemeFontSizeOverride("font_size", 27); button.Pressed += action; return button;
    }
    private void Refresh()
    {
        for (int i = 0; i < _modeButtons.Length; i++) _modeButtons[i].SetPressedNoSignal(_modes[i] == _selectedMode);
        _map.Text = "BẢN ĐỒ · " + BattleMaps.Name(UserSettings.MapFor(BattleMaps.Mode(_selectedMode))).ToUpperInvariant() + "  ↔";
        _room.Visible = _selectedMode == ServerSessionMode.Elimination;
        _role.Visible = _selectedMode == ServerSessionMode.CarrierBattle;
        _role.Text = _captain ? "VAI TRÒ · THUYỀN TRƯỞNG  ↔" : "VAI TRÒ · PHI CÔNG  ↔";
        _notice.Text = _selectedMode == ServerSessionMode.Elimination
            ? "Nhập mã phòng do admin tạo. Trận bắt đầu khi admin mở phòng."
            : "Chọn chiến cơ ở sảnh. Máy chủ xác nhận quyền sở hữu và thông số khi vào trận.";
    }
    public override void _Process(double delta)
    {
        _join.Disabled = _busy;
        _rejoin.Disabled = _busy;
        _join.Text = _busy ? "ĐANG XÁC NHẬN…" : "VÀO TRẬN ONLINE";
        _map.Disabled = _role.Disabled = _busy; _room.Editable = !_busy;
        foreach (var button in _modeButtons) button.Disabled = _busy;
        if (OS.HasFeature("ios"))
        {
            Vector2 screen = DisplayServer.ScreenGetSize();
            _margin.OffsetBottom = screen.Y > 0 ? -DisplayServer.VirtualKeyboardGetHeight() * Size.Y / screen.Y : 0;
        }
    }
    private void Join() => JoinMatch(rejoin: false);

    private async void JoinMatch(bool rejoin)
    {
        if (_busy || _departing) return;
        var saved = rejoin ? _savedMatch : null;
        if (rejoin && saved == null) return;
        string room = saved?.RoomCode ?? _room.Text.Trim().ToUpperInvariant();
        if ((saved?.Mode ?? _selectedMode) == ServerSessionMode.Elimination &&
            (room.Length != 8 || !room.All(char.IsAsciiLetterOrDigit)))
        { _notice.Text = "Nhập mã phòng gồm 8 chữ cái hoặc chữ số."; _room.GrabFocus(); return; }
        _busy = true;
        try
        {
            var reply = await BackendEconomyClient.ReadSignedInProfileAsync(_lifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (reply.Unauthorized)
            {
                BackendEconomyClient.ForgetGoogleSession();
                LoginRequired?.Invoke(); QueueFree(); return;
            }
            if (reply.Profile is not { DeviceApproved: true, NeedsCallsign: false } profile)
            { _notice.Text = reply.Message.Length > 0 ? reply.Message : "Tài khoản hoặc thiết bị chưa được phép vào trận."; return; }
            if (saved != null)
            {
                if (saved.PlayerId != profile.Player.PlayerId) return;
                BeginLaunch(profile.Player.Callsign, room, saved);
                return;
            }
            _pilot.Text = profile.Player.Callsign + " · " + AircraftCatalog.Get(UserSettings.SelectedAircraft).DisplayName;
            var inventory = await BackendEconomyClient.SyncHangarStateAsync(profile.Player.Callsign, _lifetime.Token);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (inventory == null) { _notice.Text = "Chưa đọc được kho chiến cơ. Hãy thử lại."; return; }
            if (!(_selectedMode == ServerSessionMode.CarrierBattle && _captain) &&
                (!inventory.ByClass.TryGetValue(UserSettings.SelectedAircraft, out var aircraft) || !aircraft.IsOwned))
            { _notice.Text = "Bạn chưa sở hữu chiến cơ này. Về sảnh chọn Falcon X hoặc chiến cơ đã mở khóa."; return; }
            BeginLaunch(profile.Player.Callsign, room);
        }
        catch (OperationCanceledException) { }
        catch { if (IsInstanceValid(this) && IsInsideTree()) _notice.Text = "Chưa kết nối được máy chủ. Hãy thử lại."; }
        finally { _busy = false; }
    }
    private void BeginLaunch(string callsign, string room, MobileMatchResume? resume = null)
    {
        _departing = true;
        var mode = resume?.Mode ?? _selectedMode;
        PrepareLaunch(mode, resume?.Map ?? UserSettings.MapFor(BattleMaps.Mode(mode)), callsign, room,
            resume?.Captain ?? _captain, resume?.Session, resume?.MatchId ?? "");
        Callable.From(() => LaunchContext.TransitionViaLoading(GetTree(), BattleMaps.ClientScene(LaunchContext.SelectedMap),
            "ĐANG KẾT NỐI CHIẾN TRƯỜNG ONLINE…")).CallDeferred();
    }
    internal static void PrepareLaunch(ServerSessionMode mode, BattleMapId map, string callsign, string room,
        bool captain, string? resumeSession = null, string resumeMatchId = "")
    {
        UserSettings.SetPilotCallsign(callsign);
        LaunchContext.SelectedMap = map;
        LaunchContext.CarrierCaptainRequested = mode == ServerSessionMode.CarrierBattle && captain;
        var endpoint = SkyBattleNetwork.Resolve(mode, map);
        if (mode == ServerSessionMode.Elimination)
            LaunchContext.QueueEliminationRoom(endpoint.Host, endpoint.Port, callsign, room, resumeSession, resumeMatchId);
        else LaunchContext.QueueOnlineMode(endpoint.Host, endpoint.Port, callsign, resumeSession ?? Guid.NewGuid().ToString("N"),
            BattleMaps.Protocol(mode, map), BattleMaps.Mode(mode), resumeMatchId);
    }
    public override void _ExitTree()
    {
        _lifetime.Cancel(); _lifetime.Dispose();
        Input.EmulateMouseFromTouch = _previousMouseEmulation;
        if (OS.HasFeature("ios")) DisplayServer.VirtualKeyboardHide();
    }
}
