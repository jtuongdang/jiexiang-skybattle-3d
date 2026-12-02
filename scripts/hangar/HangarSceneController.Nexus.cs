using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.UI;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private static readonly Color NexusGold = new("FFD47D");
    private readonly HashSet<Button> _nexusModeCards = new();
    private readonly Dictionary<Button, Control> _nexusModeRims = new();
    private readonly Dictionary<HangarPanelTab, Button> _nexusNavigation = new();
    private MeshInstance3D? _nexusBackdrop;
    private Control? _nexusHome;
    private PanelContainer? _offlineModesDrawer;
    private Button? _offlineToggleBtn;
    private PanelContainer? _shopHeaderPlaque;
    private VBoxContainer? _nexusServerPanel;
    private VBoxContainer? _nexusAircraftPanel;
    private Label? _nexusAircraftName;
    private Label? _nexusSubModeBanner;
    private Control? _nexusWordmark;

    private bool UsesOrbitalDeck => CurrentTab is not (HangarPanelTab.AircraftHangar or HangarPanelTab.AircraftShop);

    private void BuildNexusBackdrop()
    {
        if (_camera == null) return;
        Shader shader = GD.Load<Shader>("res://shaders/NexusBackdrop.gdshader");
        Texture2D deck = LoginSceneController.LoadUiTexture("res://assets/ui/bg_lobby_orbital.jpg")
            ?? LoadNexusTexture("res://assets/ui/nexus-orbital-deck.png");
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("orbital_deck", deck);
        material.SetShaderParameter("artwork_aspect", deck.GetWidth() / (float)deck.GetHeight());
        _nexusBackdrop = new MeshInstance3D
        {
            Name = "NexusOrbitalDeck",
            Position = new Vector3(0, 0, -28),
            Mesh = new QuadMesh { Size = new Vector2(2, 2) },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 64
        };
        _camera.AddChild(_nexusBackdrop);
    }

    private static Texture2D LoadNexusTexture(string path) =>
        LoginSceneController.LoadUiTexture(path)
        ?? throw new InvalidOperationException($"Missing Nexus texture: {path}");

    private void BuildNexusHeader(Control root)
    {
        Control chrome = new() { Name = "NexusFrame", MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(chrome);
        chrome.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        chrome.Draw += () => DrawNexusFrame(chrome);
        chrome.Resized += chrome.QueueRedraw;

        // Official 6K-extracted DJX / 邓杰祥 / DÈNG JIÉ XIÁNG personal logo lockup
        TextureRect brandLogo = new()
        {
            Name = "DjxOfficialLogo",
            Texture = NexusUiKit.Tex("djx_header_logo.png"),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.AddChild(brandLogo);
        PlaceNexus(brandLogo, 0.010f, 0.014f, 0.215f, 0.138f);

        // Official SKYBATTLE NEXUS game wordmark
        TextureRect logo = new()
        {
            Name = "NexusWordmark",
            Texture = LoadNexusTexture("res://assets/ui/nexus-wordmark.png"),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.AddChild(logo);
        PlaceNexus(logo, 0.315f, 0.010f, 0.685f, 0.178f);
        _nexusWordmark = logo;

        // "CỬA HÀNG MÁY BAY" gold plaque under SKYBATTLE NEXUS when AircraftShop is open
        PanelContainer shopPlaque = new()
        {
            Name = "ShopHeaderPlaque",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        shopPlaque.AddThemeStyleboxOverride("panel", NexusUiKit.BannerGoldPlaque(28, 8));
        Label shopPlaqueLabel = CreateHeading("CỬA HÀNG MÁY BAY", 26, new Color("FFF6DF"));
        shopPlaqueLabel.HorizontalAlignment = HorizontalAlignment.Center;
        shopPlaqueLabel.VerticalAlignment = VerticalAlignment.Center;
        shopPlaque.AddChild(shopPlaqueLabel);
        NexusUiKit.AttachShimmerSweep(shopPlaque, cycleSeconds: 4.8f);
        root.AddChild(shopPlaque);
        PlaceNexus(shopPlaque, 0.345f, 0.184f, 0.655f, 0.250f);
        _shopHeaderPlaque = shopPlaque;

        // Top-right unified utility bar: Coin Wallet + Diamond Wallet [+] + Settings + Pilot Profile
        HBoxContainer actions = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 8);
        root.AddChild(actions);
        PlaceNexus(actions, 0.520f, 0.024f, 0.985f, 0.078f);

        PanelContainer walletPill = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        walletPill.AddThemeStyleboxOverride("panel", NexusUiKit.NinePatch("nav_idle.png", 28, 24, 28, 24, 12, 6, 14, 6));
        HBoxContainer walletRow = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        walletRow.AddThemeConstantOverride("separation", 7);
        walletPill.AddChild(walletRow);
        TextureRect coinIcon = new()
        {
            Texture = NexusUiKit.Tex("icon_coin.png"),
            CustomMinimumSize = new Vector2(20, 20),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        walletRow.AddChild(coinIcon);
        _walletCoinLabel = CreateHeading("—", 16, NexusGold);
        _walletCoinLabel.Name = "WalletCoinLabel";
        _walletCoinLabel.VerticalAlignment = VerticalAlignment.Center;
        walletRow.AddChild(_walletCoinLabel);
        actions.AddChild(walletPill);

        Button diamondBtn = new()
        {
            Name = "BtnDiamondWalletTopUp",
            CustomMinimumSize = new Vector2(142, 44),
            TooltipText = "Ví Kim Cương & Gói Nạp Ưu Đãi"
        };
        diamondBtn.AddThemeStyleboxOverride("normal", CreateSurface(new Color("0B2036"), new Color("38BDF8"), 8, 12));
        diamondBtn.AddThemeStyleboxOverride("hover", CreateSurface(new Color("123152"), new Color("7DD3FC"), 8, 12));
        diamondBtn.AddThemeStyleboxOverride("pressed", CreateSurface(new Color("091829"), new Color("38BDF8"), 8, 12));
        ApplyControlFocusTheme(diamondBtn);
        HBoxContainer dRow = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        dRow.AddThemeConstantOverride("separation", 8);
        diamondBtn.AddChild(dRow);
        dRow.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        dRow.OffsetLeft = 10;
        dRow.OffsetRight = -10;
        _walletDiamondLabel = CreateHeading("💎 —", 16, new Color("56E3FF"));
        _walletDiamondLabel.Name = "WalletDiamondLabel";
        _walletDiamondLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _walletDiamondLabel.VerticalAlignment = VerticalAlignment.Center;
        dRow.AddChild(_walletDiamondLabel);
        Label plusBadge = CreateHeading("+", 18, new Color("FFD978"));
        plusBadge.VerticalAlignment = VerticalAlignment.Center;
        dRow.AddChild(plusBadge);
        diamondBtn.Pressed += () => _ = OpenDiamondTopUpModalAsync();
        actions.AddChild(diamondBtn);

        _paymentUnreadButton = CreateNexusButton("Hỗ trợ nạp", "BtnPaymentSupport", 44,
            () => _ = OpenPaymentHistory());
        actions.AddChild(_paymentUnreadButton);

        _navSettingsBtn = CreateNexusButton("⚙  CÀI ĐẶT", "BtnOpenSettings", 44, ToggleNexusSettings);
        _navSettingsBtn.ToggleMode = true;
        actions.AddChild(_navSettingsBtn);

        _navProfileButton = CreateNexusButton(UserSettings.PilotCallsign, "BtnPilotProfile", 44, () => _ = OpenPilotProfileAsync());
        _navProfileButton.TooltipText = "Hồ sơ phi công";
        _navProfileButton.AccessibilityName = _navProfileButton.TooltipText;
        _navProfileButton.ToggleMode = true;
        actions.AddChild(_navProfileButton);
    }

    private void ToggleNexusSettings() => ShowTab(CurrentTab == HangarPanelTab.Settings
        ? HangarPanelTab.ModeSelect : HangarPanelTab.Settings);

    private void BuildNexusSidebar(Control root)
    {
        VBoxContainer navigation = new() { Name = "NexusNavigation", MouseFilter = Control.MouseFilterEnum.Ignore };
        navigation.AddThemeConstantOverride("separation", 12);
        root.AddChild(navigation);
        PlaceNexus(navigation, 0.012f, 0.236f, 0.148f, 0.658f);

        AddNexusNavigation(navigation, "⌂", "SẢNH CHÍNH", "BtnNexusHome", HangarPanelTab.ModeSelect,
            () => { CloseFreeFlightMapShowcase(); ShowTab(HangarPanelTab.ModeSelect); });
        AddNexusNavigation(navigation, "✦", "HANGAR", "BtnShowModes", HangarPanelTab.AircraftHangar,
            () => { CloseFreeFlightMapShowcase(); ShowTab(HangarPanelTab.AircraftHangar); });
        navigation.AddChild(CreateNexusButton("◎  HUẤN LUYỆN", "BtnNexusTraining", 62,
            () => { CloseFreeFlightMapShowcase(); LaunchOfflineMode(PendingLaunchMode.TrainingOffline); }));
        navigation.AddChild(CreateFreeFlightShortcut());
        _navShopButton = AddNexusNavigation(navigation, "▣", "CỬA HÀNG", "BtnOpenAircraftShop", HangarPanelTab.AircraftShop,
            () => { CloseFreeFlightMapShowcase(); OpenAircraftShop(); });
    }

    private Button AddNexusNavigation(VBoxContainer parent, string icon, string title, string name, HangarPanelTab tab, Action activate)
    {
        Button button = CreateNexusButton($"{icon}   {title}", name, 62, activate);
        button.ToggleMode = true;
        parent.AddChild(button);
        _nexusNavigation[tab] = button;
        return button;
    }

    private void BuildNexusHome(Control root)
    {
        Control home = new() { Name = "NexusHome", MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(home);
        home.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _nexusHome = home;

        var updateBanner = new ReleaseUpdateBanner();
        home.AddChild(updateBanner);
        PlaceNexus(updateBanner, 0.74f, 0.095f, 0.980f, 0.175f);

        // Aircraft Nameplate + Quick Left/Right Chevron Switchers (< [ VELYX APEX CHROME ] >)
        Button prevJet = CreateChevronIconButton("chevron_left.png", "BtnLobbyPrevAircraft", "Máy bay trước", () => StepAircraftSelection(-1));
        home.AddChild(prevJet);
        PlaceNexus(prevJet, 0.352f, 0.625f, 0.382f, 0.675f);

        PanelContainer plate = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        plate.AddThemeStyleboxOverride("panel", NexusUiKit.BannerGoldPlaque(22, 6));
        home.AddChild(plate);
        PlaceNexus(plate, 0.386f, 0.624f, 0.674f, 0.676f);
        _nexusAircraftName = CreateHeading("", 24, new Color("FFF6DF"));
        _nexusAircraftName.HorizontalAlignment = HorizontalAlignment.Center;
        _nexusAircraftName.VerticalAlignment = VerticalAlignment.Center;
        _nexusAircraftName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        plate.AddChild(_nexusAircraftName);

        Button nextJet = CreateChevronIconButton("chevron_right.png", "BtnLobbyNextAircraft", "Máy bay tiếp theo", () => StepAircraftSelection(1));
        home.AddChild(nextJet);
        PlaceNexus(nextJet, 0.678f, 0.625f, 0.708f, 0.675f);

        // Subtle golden decorative subtitle line under the aircraft nameplate
        _nexusSubModeBanner = CreateHeading("───   CHIẾM CỨ ĐIỂM · 4v4   ───", 15, NexusGold);
        _nexusSubModeBanner.HorizontalAlignment = HorizontalAlignment.Center;
        _nexusSubModeBanner.VerticalAlignment = VerticalAlignment.Center;
        home.AddChild(_nexusSubModeBanner);
        PlaceNexus(_nexusSubModeBanner, 0.365f, 0.680f, 0.695f, 0.710f);

        // 5 Illustrated Online Mode Cards brought out to the main Lobby front!
        HBoxContainer cards = new() { Name = "NexusModeCards", MouseFilter = Control.MouseFilterEnum.Ignore };
        cards.AddThemeConstantOverride("separation", 12);
        home.AddChild(cards);
        PlaceNexus(cards, 0.168f, 0.720f, 0.912f, 0.818f);
        AddNexusMode(cards, "⚑", "CHIẾM CỨ ĐIỂM", "4v4 Online", "mode_online_dom.png", "BtnNexusDominationOnline",
            () => OpenOnlineMode(ServerSessionMode.Domination), selected: true);
        if (BattleMaps.AzureCoastAvailable)
            AddNexusMode(cards, "◈", "OPEN SURVIVAL", "Azure Coast", "mode_online_survival.png", "BtnNexusOpenSurvival",
                () => OpenOnlineMode(ServerSessionMode.OpenSurvival));
        AddNexusMode(cards, "∞", "ENDLESS AIRSPACE", "Phiên mở", "mode_online_endless.png", "BtnNexusEndless",
            () => OpenOnlineMode(ServerSessionMode.EndlessAirspace));
        AddNexusMode(cards, "▲", "CHIẾN HẠM 4v4", "Colossus", "mode_online_carrier.png", "BtnNexusCarrier",
            () => { LaunchContext.CarrierCaptainRequested = false; OpenOnlineMode(ServerSessionMode.CarrierBattle); });
        AddNexusMode(cards, "❖", "PHÒNG RIÊNG", "Mã mời", "mode_online_private.png", "BtnNexusPrivate",
            () => OpenOnlineMode(ServerSessionMode.Elimination));

        OptionButton mapPicker = CreateMapPicker("NexusMapPicker");
        home.AddChild(mapPicker);
        PlaceNexus(mapPicker, 0.395f, 0.680f, 0.665f, 0.712f);

        // Expandable Offline Modes Drawer (hidden until "CHẾ ĐỘ OFFLINE ⌄" is clicked)
        BuildOfflineModesDrawer(home);

        // Bottom CTA row: [ CHẾ ĐỘ OFFLINE ⌄ ]   [ » VÀO TRẬN ]   [ MỌI CHẾ ĐỘ › ]
        _offlineToggleBtn = CreateNexusButton("◈  CHẾ ĐỘ OFFLINE  ⌄", "BtnOfflineModesToggle", 44, ToggleOfflineModesDrawer);
        _offlineToggleBtn.ToggleMode = true;
        _offlineToggleBtn.AddThemeFontSizeOverride("font_size", 15);
        home.AddChild(_offlineToggleBtn);
        PlaceNexus(_offlineToggleBtn, 0.194f, 0.854f, 0.358f, 0.908f);

        _startButton = CreateNexusButton("❯❯   VÀO TRẬN", "BtnStartSelectedMode", 76,
            () => _startSelectedMode?.Invoke(), primary: true);
        _startButton.AccessibilityName = "Vào trận";
        home.AddChild(_startButton);
        PlaceNexus(_startButton, 0.372f, 0.834f, 0.706f, 0.934f);

        Button more = CreateNexusButton("MỌI CHẾ ĐỘ  ›", "BtnNexusModeBrowser", 44,
            () => { SetOfflineDrawerOpen(false); ShowTab(HangarPanelTab.ModeBrowser); });
        more.AddThemeFontSizeOverride("font_size", 15);
        home.AddChild(more);
        PlaceNexus(more, 0.720f, 0.854f, 0.884f, 0.908f);

        _selectedModeLabel = CreateHeading("", 16, NexusGold);
        _selectedModeLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _selectedModeLabel.VerticalAlignment = VerticalAlignment.Center;
        _selectedModeLabel.Visible = false;
        home.AddChild(_selectedModeLabel);
        PlaceNexus(_selectedModeLabel, 0.387f, 0.938f, 0.675f, 0.968f);

        _economyStatusLabel = CreateTextLabel("", 15, NexusGold);
        _economyStatusLabel.Name = "EconomyStatusLabel";
        _economyStatusLabel.Visible = false;
        _economyStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _economyStatusLabel.HorizontalAlignment = HorizontalAlignment.Center;
        root.AddChild(_economyStatusLabel);
        PlaceNexus(_economyStatusLabel, 0.17f, 0.936f, 0.88f, 0.988f);

        BuildFreeFlightMapShowcase(root);
    }

    internal static Button CreateChevronIconButton(string kitFile, string name, string tooltip, Action onPressed)
    {
        Button btn = new()
        {
            Name = name,
            TooltipText = tooltip,
            AccessibilityName = tooltip,
            Flat = true,
            FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        TextureRect icon = new()
        {
            Texture = NexusUiKit.Tex(kitFile),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        icon.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        btn.AddChild(icon);
        NexusUiKit.AttachHoverMicroTween(btn, hoverScale: 1.14f);
        btn.Pressed += onPressed;
        return btn;
    }

    private void AddNexusMode(HBoxContainer cards, string icon, string title, string description, string artFile, string name, Action start, bool selected = false)
    {
        Button? button = null;
        button = new Button
        {
            Name = name,
            ToggleMode = true,
            Flat = true,
            CustomMinimumSize = new Vector2(0, 74),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AccessibilityName = title,
            AccessibilityDescription = description,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        button.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8);
            SelectMode(button!, title, start);
            UpdateNexusModeCardRims(button!, $"{title} · {description}");
        };
        cards.AddChild(button);
        _nexusModeCards.Add(button);
        NexusUiKit.AttachHoverMicroTween(button, hoverScale: 1.025f);

        // Layer 1: Illustrated chamfered combat artwork card
        TextureRect art = new()
        {
            Texture = NexusUiKit.Tex(artFile),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        art.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        button.AddChild(art);

        // Layer 2: Golden active rim highlight when selected
        TextureRect activeRim = new()
        {
            Texture = NexusUiKit.Tex("mode_selected_rim.png"),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            Visible = selected,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        activeRim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        button.AddChild(activeRim);
        _nexusModeRims[button] = activeRim;

        // Layer 3: Crisp left-aligned icon + title + subtitle
        HBoxContainer content = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        content.AddThemeConstantOverride("separation", 12);
        button.AddChild(content);
        content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        content.OffsetLeft = 18;
        content.OffsetRight = -14;

        Label glyph = CreateHeading(icon, 26, NexusGold);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        content.AddChild(glyph);

        VBoxContainer copy = new() { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        copy.AddThemeConstantOverride("separation", 1);
        content.AddChild(copy);

        Label titleLbl = CreateHeading(title, 18, Colors.White);
        titleLbl.AddThemeColorOverride("font_outline_color", new Color("050D18"));
        titleLbl.AddThemeConstantOverride("outline_size", 3);
        copy.AddChild(titleLbl);

        Label subLbl = CreateTextLabel(description, 14, new Color("D0DFEE"));
        subLbl.AddThemeColorOverride("font_outline_color", new Color("050D18"));
        subLbl.AddThemeConstantOverride("outline_size", 2);
        copy.AddChild(subLbl);

        if (selected)
        {
            SelectMode(button, title, start);
            UpdateNexusModeCardRims(button, $"{title} · {description}");
        }
    }

    private void BuildOfflineModesDrawer(Control home)
    {
        PanelContainer drawer = new()
        {
            Name = "OfflineModesDrawer",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        var drawerBg = NexusUiKit.PanelGlassGold(24, 18);
        drawerBg.ModulateColor = new Color(1.0f, 1.0f, 1.0f, 1.0f);
        drawer.AddThemeStyleboxOverride("panel", drawerBg);
        home.AddChild(drawer);
        PlaceNexus(drawer, 0.194f, 0.492f, 0.884f, 0.836f);
        _offlineModesDrawer = drawer;

        VBoxContainer box = new();
        box.AddThemeConstantOverride("separation", 10);
        drawer.AddChild(box);

        HBoxContainer headerRow = new();
        headerRow.AddThemeConstantOverride("separation", 10);
        box.AddChild(headerRow);

        Label title = CreateHeading("CHẾ ĐỘ CHƠI OFFLINE · BOT & TỰ DO", 18, NexusGold);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        headerRow.AddChild(title);

        Button closeBtn = CreateNexusButton("✕", "BtnCloseOfflineDrawer", 32, () => SetOfflineDrawerOpen(false));
        closeBtn.CustomMinimumSize = new Vector2(38, 32);
        headerRow.AddChild(closeBtn);

        GridContainer grid = new() { Columns = 3, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        box.AddChild(grid);

        AddOfflineDrawerOption(grid, "⚑  CHIẾM CỨ ĐIỂM 4v4", "Đấu cùng Bot AI", "BtnNexusDomination",
            () => LaunchOfflineMode(PendingLaunchMode.DominationOffline));
        AddOfflineDrawerOption(grid, "✦  ĐẤU THƯỜNG 4v4", "Team Deathmatch cùng Bot", "BtnNexusTeamDeathmatch",
            () => LaunchOfflineMode(PendingLaunchMode.TeamDeathmatch));
        AddOfflineDrawerOption(grid, "❖  SINH TỒN THEO ĐỢT", "Sinh tồn trước các đợt địch", "BtnNexusSurvival",
            () => LaunchOfflineMode(PendingLaunchMode.Survival));
        AddOfflineDrawerOption(grid, "⚔  ĐẤU TỰ DO (FFA)", "Không chiến tự do nhiều phe", "BtnOfflineFreeForAll",
            () => LaunchOfflineMode(PendingLaunchMode.FreeForAll));
        AddOfflineDrawerOption(grid, "◎  HUẤN LUYỆN", "Tập ngắm bắn, tên lửa & bay thử", "BtnOfflineTraining",
            () => LaunchOfflineMode(PendingLaunchMode.TrainingOffline));
        AddOfflineDrawerOption(grid, "↗  BAY TỰ DO", "Chọn bản đồ khám phá tự do", "BtnOfflineFreeFlight",
            () =>
            {
                if (BattleMaps.AzureCoastAvailable && DisplayServer.GetName() != "headless")
                    OpenFreeFlightMapShowcase();
                else
                {
                    UserSettings.SetMap(PendingLaunchMode.FreeFlight, BattleMapId.Archipelago);
                    LaunchOfflineMode(PendingLaunchMode.FreeFlight);
                }
            });
    }

    private void AddOfflineDrawerOption(GridContainer grid, string title, string desc, string name, Action action)
    {
        Button? btn = null;
        btn = CreateNexusButton("", name, 60, () =>
        {
            SelectMode(btn!, title, action);
            UpdateNexusModeCardRims(btn!, $"OFFLINE · {title}");
            SetOfflineDrawerOpen(false);
        });
        btn.ToggleMode = true;
        btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        btn.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        grid.AddChild(btn);
        _nexusModeCards.Add(btn);

        VBoxContainer copy = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        copy.AddThemeConstantOverride("separation", 2);
        btn.AddChild(copy);
        copy.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        copy.OffsetLeft = 16;
        copy.OffsetRight = -12;
        copy.AddChild(CreateHeading(title, 15, Colors.White));
        copy.AddChild(CreateTextLabel(desc, 12, NexusUiKit.MutedSlate));
    }

    private void ToggleOfflineModesDrawer() => SetOfflineDrawerOpen(!(_offlineModesDrawer?.Visible == true));

    internal void SetOfflineDrawerOpen(bool open)
    {
        if (_offlineModesDrawer == null) return;
        _offlineModesDrawer.Visible = open;
        _offlineToggleBtn?.SetPressedNoSignal(open);
        if (open)
        {
            _offlineModesDrawer.Modulate = new Color(1, 1, 1, 0);
            _offlineModesDrawer.PivotOffset = new Vector2(_offlineModesDrawer.Size.X * 0.25f, _offlineModesDrawer.Size.Y);
            _offlineModesDrawer.Scale = new Vector2(0.97f, 0.97f);
            Tween tw = _offlineModesDrawer.CreateTween().SetParallel(true).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
            tw.TweenProperty(_offlineModesDrawer, "modulate:a", 1.0f, 0.16);
            tw.TweenProperty(_offlineModesDrawer, "scale", Vector2.One, 0.16);
        }
    }

    private void UpdateNexusModeCardRims(Button activeBtn, string bannerSummary)
    {
        foreach ((Button btn, Control rim) in _nexusModeRims)
            rim.Visible = btn == activeBtn;
        if (_nexusSubModeBanner != null)
            _nexusSubModeBanner.Text = $"───   {bannerSummary.ToUpperInvariant()}   ───";
    }

    private void BuildNexusServerPanel(Control parent)
    {
        VBoxContainer panel = new() { Name = "NexusServerPanel", Visible = false };
        panel.AddThemeConstantOverride("separation", 10);
        parent.AddChild(panel);
        _nexusServerPanel = panel;
        panel.AddChild(CreateHeading("Chọn máy chủ", 31, Foreground));
        panel.AddChild(CreateTextLabel(SkyBattleNetwork.DisplayName, 17, Muted));
        panel.AddChild(CreateNexusButton("CHIẾM CỨ ĐIỂM 4v4 ONLINE", "BtnNexusServerDomination", 56,
            () => OpenOnlineMode(ServerSessionMode.Domination)));
        panel.AddChild(CreateNexusButton("ENDLESS AIRSPACE", "BtnNexusServerEndless", 56,
            () => OpenOnlineMode(ServerSessionMode.EndlessAirspace)));
        if (BattleMaps.AzureCoastAvailable)
            panel.AddChild(CreateNexusButton("OPEN WORLD SURVIVAL", "BtnNexusServerSurvival", 56,
                () => OpenOnlineMode(ServerSessionMode.OpenSurvival)));
        panel.AddChild(CreateNexusButton("PHÒNG RIÊNG", "BtnNexusServerPrivate", 56,
            () => OpenOnlineMode(ServerSessionMode.Elimination)));
    }

    private Button CreateNexusButton(string title, string name, float minHeight, Action press, bool primary = false)
    {
        Button button = CreateStyledButton(title, primary: false, minHeight);
        button.Name = name;
        button.AddThemeFontOverride("font", CreateHeadingFont());
        if (primary)
        {
            NexusUiKit.StylePrimaryCtaButton(button, fontSize: 34, attachShimmer: true);
        }
        else
        {
            NexusUiKit.StyleNavButton(button, fontSize: 17);
        }
        button.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8);
            press();
        };
        return button;
    }

    private static StyleBoxFlat NexusSurface(Color fill, Color line, int cut, int padding, int glow = 0)
    {
        StyleBoxFlat box = CreateSurface(fill, line, cut, padding);
        box.CornerDetail = 1;
        box.SetBorderWidthAll(glow > 0 ? 2 : 1);
        box.ShadowColor = new Color("FFAC4D68");
        box.ShadowSize = glow;
        return box;
    }

    private static void PlaceNexus(Control control, float left, float top, float right, float bottom)
    {
        control.AnchorLeft = left;
        control.AnchorTop = top;
        control.AnchorRight = right;
        control.AnchorBottom = bottom;
        control.OffsetLeft = control.OffsetRight = control.OffsetTop = control.OffsetBottom = 0;
    }

    private static void DrawNexusFrame(Control frame)
    {
        Vector2 size = frame.Size;
        Vector2 At(float x, float y) => new(x * size.X, y * size.Y);
        Color panel = new(0.024f, 0.045f, 0.078f, 0.93f);
        Color trim = new("FBC16D");
        Color trimGlow = new(1.0f, 0.74f, 0.36f, 0.22f);

        Vector2[] port = [At(0, 0), At(0.258f, 0), At(0.194f, 0.154f), At(0.152f, 0.176f),
            At(0.152f, 0.672f), At(0.108f, 0.764f), At(0, 0.925f)];
        frame.DrawColoredPolygon(port, panel);
        frame.DrawPolyline([port[1], port[2], port[3], port[4], port[5], port[6]], trimGlow, 6.0f, true);
        frame.DrawPolyline([port[1], port[2], port[3], port[4], port[5], port[6]], trim, 1.8f, true);

        frame.DrawColoredPolygon([At(0, 0.879f), At(0.041f, 0.929f), At(0.162f, 1), At(0, 1)], panel);
        frame.DrawPolyline([At(0, 0.879f), At(0.041f, 0.929f), At(0.162f, 1)], trim, 1.8f, true);

        frame.DrawColoredPolygon([At(1, 0.765f), At(1, 1), At(0.845f, 1), At(0.957f, 0.90f)], panel);
        frame.DrawPolyline([At(0.845f, 1), At(0.957f, 0.90f), At(1, 0.765f)], trim, 1.8f, true);

        // Subtle AAA golden warning tick stripes at bottom corners
        for (int i = 0; i < 4; i++)
        {
            float lx = 0.046f + i * 0.012f;
            frame.DrawLine(At(lx, 0.985f), At(lx + 0.006f, 0.972f), trim, 3.0f, true);
            float rx = 0.916f + i * 0.012f;
            frame.DrawLine(At(rx, 0.972f), At(rx + 0.006f, 0.985f), trim, 3.0f, true);
        }
    }

    private void FrameNexusAircraft()
    {
        if (_camera == null || _aircraftVisuals == null || !UsesOrbitalDeck) return;
        Aabb bounds = _aircraftVisuals.LocalVisualBounds;
        if (!bounds.HasVolume()) return;

        Vector2 vp = GetViewport().GetVisibleRect().Size;
        float aspect = vp.X / Mathf.Max(vp.Y, 1);
        bool panelOpen = CurrentTab != HangarPanelTab.ModeSelect;
        float width = panelOpen ? 0.48f : 0.64f;
        float height = panelOpen ? 0.43f : 0.42f;
        Basis basis = Basis.LookingAt(new Vector3(0, -0.26f, -1), Vector3.Up);
        Vector3 center = _aircraftVisuals.ToGlobal(bounds.GetCenter());
        Basis inverse = basis.Inverse();
        const float fov = 40;
        float tan = Mathf.Tan(Mathf.DegToRad(fov * 0.5f));
        float distance = 1.0f;
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = inverse * (_aircraftVisuals.ToGlobal(bounds.GetEndpoint(corner)) - center);
            distance = Mathf.Max(distance, point.Z + Mathf.Max(
                Mathf.Abs(point.X) / (width * aspect * tan),
                Mathf.Abs(point.Y) / (height * tan)));
        }
        float horizontal = (panelOpen ? 0.04f : -0.068f) * distance * aspect * tan;
        float vertical = -0.095f * distance * tan;
        _camera.GlobalBasis = basis;
        _camera.GlobalPosition = center + basis * new Vector3(horizontal, vertical, distance);
        _camera.Fov = fov;
    }

    private void UpdateNexusShowcase(AircraftClassSpec spec)
    {
        if (_nexusBackdrop != null) _nexusBackdrop.Visible = UsesOrbitalDeck && !IsFreeFlightMapShowcaseOpen;
        if (UsesOrbitalDeck && GetNodeOrNull<Node3D>("HangarBayGeometry") is { } bay)
        {
            bay.Visible = false;
        }
        if (_turntablePivot != null && UsesOrbitalDeck)
        {
            _turntablePivot.Visible = !IsFreeFlightMapShowcaseOpen;
        }
        if (_nexusBackdrop != null && UsesOrbitalDeck)
        {
            _nexusBackdrop.Visible = true;
        }
        if (_nexusAircraftName != null) _nexusAircraftName.Text = spec.DisplayName.ToUpperInvariant();
        if (_navProfileButton != null) _navProfileButton.Text = UserSettings.PilotCallsign;
        FrameNexusAircraft();
    }

    private void UpdateNexusNavigation()
    {
        foreach ((HangarPanelTab tab, Button button) in _nexusNavigation)
        {
            button.SetPressedNoSignal(CurrentTab == tab && !IsFreeFlightMapShowcaseOpen);
        }
        if (_freeFlightNavBtn != null)
            _freeFlightNavBtn.SetPressedNoSignal(IsFreeFlightMapShowcaseOpen);
        if (_nexusHome != null) _nexusHome.Visible = CurrentTab == HangarPanelTab.ModeSelect && !IsFreeFlightMapShowcaseOpen;
        if (_nexusWordmark != null) _nexusWordmark.Visible = true;
        if (_shopHeaderPlaque != null) _shopHeaderPlaque.Visible = CurrentTab == HangarPanelTab.AircraftShop;
        if (_shopCarouselDock != null) _shopCarouselDock.Visible = CurrentTab == HangarPanelTab.AircraftShop;
    }
}
