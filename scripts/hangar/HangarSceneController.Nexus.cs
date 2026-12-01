using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.World;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private static readonly Color NexusGold = new("FFD47D");
    private readonly HashSet<Button> _nexusModeCards = new();
    private readonly Dictionary<HangarPanelTab, Button> _nexusNavigation = new();
    private MeshInstance3D? _nexusBackdrop;
    private Control? _nexusHome;
    private VBoxContainer? _nexusServerPanel;
    private VBoxContainer? _nexusAircraftPanel;
    private Label? _nexusAircraftName;
    private Control? _nexusWordmark;

    private bool UsesOrbitalDeck => CurrentTab is not (HangarPanelTab.AircraftHangar or HangarPanelTab.AircraftShop);

    private void BuildNexusBackdrop()
    {
        if (_camera == null) return;
        Shader shader = GD.Load<Shader>("res://shaders/NexusBackdrop.gdshader");
        Texture2D deck = LoadNexusTexture("res://assets/ui/nexus-orbital-deck.png");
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
        SkyBattle3D.UI.LoginSceneController.LoadUiTexture(path)
        ?? throw new InvalidOperationException($"Missing Nexus texture: {path}");

    private void BuildNexusHeader(Control root)
    {
        Control chrome = new() { Name = "NexusFrame", MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(chrome);
        chrome.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        chrome.Draw += () => DrawNexusFrame(chrome);
        chrome.Resized += chrome.QueueRedraw;

        VBoxContainer brand = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        brand.AddThemeConstantOverride("separation", -2);
        root.AddChild(brand);
        PlaceNexus(brand, 0.022f, 0.029f, 0.153f, 0.126f);
        brand.AddChild(CreateHeading("DJX", 47, Foreground));
        brand.AddChild(CreateHeading("DÈNG JIÉ XIÁNG", 15, NexusGold));

        TextureRect logo = new()
        {
            Name = "NexusWordmark",
            Texture = LoadNexusTexture("res://assets/ui/nexus-wordmark.png"),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.AddChild(logo);
        PlaceNexus(logo, 0.302f, 0.015f, 0.698f, 0.188f);
        _nexusWordmark = logo;

        HBoxContainer actions = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 10);
        root.AddChild(actions);
        PlaceNexus(actions, 0.715f, 0.026f, 0.975f, 0.083f);

        _walletCoinLabel = CreateHeading("Xu · —", 17, NexusGold);
        _walletCoinLabel.Name = "WalletCoinLabel";
        _walletCoinLabel.VerticalAlignment = VerticalAlignment.Center;
        actions.AddChild(_walletCoinLabel);
        _navSettingsBtn = CreateNexusButton("⚙  CÀI ĐẶT", "BtnOpenSettings", 46, ToggleNexusSettings);
        _navSettingsBtn.ToggleMode = true;
        actions.AddChild(_navSettingsBtn);
        _navProfileButton = CreateNexusButton(UserSettings.PilotCallsign, "BtnPilotProfile", 46, () => _ = OpenPilotProfileAsync());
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
        PlaceNexus(navigation, 0.012f, 0.246f, 0.149f, 0.66f);

        AddNexusNavigation(navigation, "⌂", "SẢNH CHÍNH", "BtnNexusHome", HangarPanelTab.ModeSelect,
            () => ShowTab(HangarPanelTab.ModeSelect));
        AddNexusNavigation(navigation, "✦", "HANGAR", "BtnShowModes", HangarPanelTab.AircraftHangar,
            () => ShowTab(HangarPanelTab.AircraftHangar));
        navigation.AddChild(CreateNexusButton("◇  HUẤN LUYỆN", "BtnNexusTraining", 64,
            () => LaunchOfflineMode(PendingLaunchMode.TrainingOffline)));
        navigation.AddChild(CreateFreeFlightShortcut());
        _navShopButton = AddNexusNavigation(navigation, "▣", "CỬA HÀNG", "BtnOpenAircraftShop", HangarPanelTab.AircraftShop,
            OpenAircraftShop);
    }

    private Button AddNexusNavigation(VBoxContainer parent, string icon, string title, string name, HangarPanelTab tab, Action activate)
    {
        Button button = CreateNexusButton($"{icon}  {title}", name, 64, activate);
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

        var updateBanner = new SkyBattle3D.UI.ReleaseUpdateBanner();
        home.AddChild(updateBanner);
        PlaceNexus(updateBanner, 0.75f, 0.11f, 0.975f, 0.19f);

        PanelContainer plate = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        plate.AddThemeStyleboxOverride("panel", NexusSurface(new Color("151C27"), new Color("B38137"), 14, 6));
        home.AddChild(plate);
        PlaceNexus(plate, 0.39f, 0.634f, 0.67f, 0.677f);
        _nexusAircraftName = CreateHeading("", 25, new Color("FFF5DD"));
        _nexusAircraftName.HorizontalAlignment = HorizontalAlignment.Center;
        _nexusAircraftName.VerticalAlignment = VerticalAlignment.Center;
        _nexusAircraftName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        plate.AddChild(_nexusAircraftName);

        HBoxContainer cards = new() { Name = "NexusModeCards", MouseFilter = Control.MouseFilterEnum.Ignore };
        cards.AddThemeConstantOverride("separation", 15);
        home.AddChild(cards);
        PlaceNexus(cards, 0.194f, 0.722f, 0.876f, 0.806f);
        AddNexusMode(cards, "✦", "ĐẤU THƯỜNG", "4v4", "BtnNexusTeamDeathmatch", () => LaunchOfflineMode(PendingLaunchMode.TeamDeathmatch));
        AddNexusMode(cards, "⚑", "CHIẾM CỨ ĐIỂM", "4v4", "BtnNexusDomination", () => LaunchOfflineMode(PendingLaunchMode.DominationOffline), selected: true);
        AddNexusMode(cards, "◇", "SINH TỒN", "Theo đợt", "BtnNexusSurvival", () => LaunchOfflineMode(PendingLaunchMode.Survival));
        AddNexusMode(cards, "∞", "ENDLESS AIRSPACE", "Phiên mở", "BtnNexusEndless", () => OpenOnlineMode(ServerSessionMode.EndlessAirspace));

        OptionButton mapPicker = CreateMapPicker("NexusMapPicker");
        home.AddChild(mapPicker);
        PlaceNexus(mapPicker, 0.365f, 0.676f, 0.697f, 0.713f);

        _startButton = CreateNexusButton("❯❯   VÀO TRẬN", "BtnStartSelectedMode", 70,
            () => _startSelectedMode?.Invoke(), primary: true);
        _startButton.AccessibilityName = "Vào trận";
        _startButton.AddThemeFontSizeOverride("font_size", 39);
        home.AddChild(_startButton);
        PlaceNexus(_startButton, 0.365f, 0.818f, 0.697f, 0.914f);

        Button servers = CreateNexusButton("●  CHỌN MÁY CHỦ  ⌄", "BtnNexusServers", 37,
            () => ShowTab(HangarPanelTab.ServerSelect));
        servers.AddThemeFontSizeOverride("font_size", 15);
        home.AddChild(servers);
        PlaceNexus(servers, 0.437f, 0.928f, 0.623f, 0.967f);

        Button more = CreateNexusButton("MỌI CHẾ ĐỘ  ›", "BtnNexusModeBrowser", 38,
            () => ShowTab(HangarPanelTab.ModeBrowser));
        more.AddThemeFontSizeOverride("font_size", 15);
        home.AddChild(more);
        PlaceNexus(more, 0.72f, 0.848f, 0.876f, 0.889f);

        _selectedModeLabel = CreateHeading("", 17, NexusGold);
        _selectedModeLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _selectedModeLabel.VerticalAlignment = VerticalAlignment.Center;
        _selectedModeLabel.Visible = false;
        home.AddChild(_selectedModeLabel);
        PlaceNexus(_selectedModeLabel, 0.387f, 0.682f, 0.675f, 0.709f);

        _economyStatusLabel = CreateTextLabel("", 15, NexusGold);
        _economyStatusLabel.Name = "EconomyStatusLabel";
        _economyStatusLabel.Visible = false;
        _economyStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _economyStatusLabel.HorizontalAlignment = HorizontalAlignment.Center;
        root.AddChild(_economyStatusLabel);
        PlaceNexus(_economyStatusLabel, 0.17f, 0.913f, 0.42f, 0.982f);
    }

    private void AddNexusMode(HBoxContainer cards, string icon, string title, string description, string name, Action start, bool selected = false)
    {
        Button? button = null;
        button = CreateNexusButton("", name, 66, () => SelectMode(button!, title, start));
        button.ToggleMode = true;
        button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        button.AccessibilityName = title;
        button.AccessibilityDescription = description;
        cards.AddChild(button);
        _nexusModeCards.Add(button);

        HBoxContainer content = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        content.AddThemeConstantOverride("separation", 10);
        button.AddChild(content);
        content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Label glyph = CreateHeading(icon, 29, Foreground);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        content.AddChild(glyph);
        VBoxContainer copy = new() { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        copy.AddThemeConstantOverride("separation", 1);
        content.AddChild(copy);
        copy.AddChild(CreateHeading(title, 19, Foreground));
        copy.AddChild(CreateTextLabel(description, 16, Muted));
        if (selected) SelectMode(button, title, start);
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
        button.AddThemeFontSizeOverride("font_size", 18);
        button.AddThemeColorOverride("font_color", Foreground);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_hover_pressed_color", Colors.White);
        button.AddThemeStyleboxOverride("normal", primary
            ? NexusSurface(new Color("B46A14"), NexusGold, 26, 13, 16)
            : NexusSurface(new Color(0.046f, 0.072f, 0.106f, 0.95f), new Color("526071"), 15, 10));
        button.AddThemeStyleboxOverride("hover", NexusSurface(new Color(primary ? "D18427" : "304257"), NexusGold, primary ? 26 : 15, 10, 8));
        StyleBoxFlat active = NexusSurface(new Color("815019"), NexusGold, primary ? 26 : 15, 10, 13);
        button.AddThemeStyleboxOverride("pressed", active);
        button.AddThemeStyleboxOverride("hover_pressed", active);
        button.AddThemeStyleboxOverride("focus", NexusSurface(Colors.Transparent, new Color("FFF3CB"), primary ? 26 : 15, 0));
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
        Color panel = new(0.027f, 0.049f, 0.083f, 0.94f);
        Color trim = new("FBC16D");
        Vector2[] port = [At(0, 0), At(0.265f, 0), At(0.196f, 0.156f), At(0.147f, 0.178f),
            At(0.147f, 0.67f), At(0.108f, 0.764f), At(0, 0.925f)];
        frame.DrawColoredPolygon(port, panel);
        frame.DrawPolyline([port[1], port[2], port[3], port[4], port[5], port[6]], trim, 1.6f, true);
        frame.DrawColoredPolygon([At(0, 0.879f), At(0.041f, 0.929f), At(0.162f, 1), At(0, 1)], panel);
        frame.DrawPolyline([At(0, 0.879f), At(0.041f, 0.929f), At(0.162f, 1)], trim, 1.6f, true);
        frame.DrawColoredPolygon([At(1, 0.765f), At(1, 1), At(0.845f, 1), At(0.957f, 0.90f)], panel);
        frame.DrawPolyline([At(0.845f, 1), At(0.957f, 0.90f), At(1, 0.765f)], trim, 1.6f, true);
    }

    private void FrameNexusAircraft()
    {
        if (_camera == null || _aircraftVisuals == null || !UsesOrbitalDeck) return;
        Aabb bounds = _aircraftVisuals.LocalVisualBounds;
        if (!bounds.HasVolume()) return;

        Vector2 vp = GetViewport().GetVisibleRect().Size;
        float aspect = vp.X / Mathf.Max(vp.Y, 1);
        bool panelOpen = CurrentTab != HangarPanelTab.ModeSelect;
        float width = panelOpen ? 0.48f : 0.66f;
        float height = panelOpen ? 0.43f : 0.44f;
        Basis basis = Basis.LookingAt(new Vector3(0, -0.30f, -1), Vector3.Up);
        Vector3 center = _aircraftVisuals.ToGlobal(bounds.GetCenter());
        Basis inverse = basis.Inverse();
        const float fov = 41;
        float tan = Mathf.Tan(Mathf.DegToRad(fov * 0.5f));
        float distance = 1.0f;
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = inverse * (_aircraftVisuals.ToGlobal(bounds.GetEndpoint(corner)) - center);
            distance = Mathf.Max(distance, point.Z + Mathf.Max(
                Mathf.Abs(point.X) / (width * aspect * tan),
                Mathf.Abs(point.Y) / (height * tan)));
        }
        float horizontal = (panelOpen ? 0.04f : -0.083f) * distance * aspect * tan;
        float vertical = -0.117f * distance * tan;
        _camera.GlobalBasis = basis;
        _camera.GlobalPosition = center + basis * new Vector3(horizontal, vertical, distance);
        _camera.Fov = fov;
    }

    private void UpdateNexusShowcase(AircraftClassSpec spec)
    {
        if (_nexusBackdrop != null) _nexusBackdrop.Visible = UsesOrbitalDeck;
        if (UsesOrbitalDeck && GetNodeOrNull<Node3D>("HangarBayGeometry") is { } bay)
        {
            bay.Visible = false;
        }
        if (_nexusAircraftName != null) _nexusAircraftName.Text = spec.DisplayName.ToUpperInvariant();
        if (_navProfileButton != null) _navProfileButton.Text = UserSettings.PilotCallsign;
        FrameNexusAircraft();
    }

    private void UpdateNexusNavigation()
    {
        foreach ((HangarPanelTab tab, Button button) in _nexusNavigation)
        {
            button.SetPressedNoSignal(CurrentTab == tab);
        }
        if (_nexusHome != null) _nexusHome.Visible = CurrentTab == HangarPanelTab.ModeSelect;
        if (_nexusWordmark != null) _nexusWordmark.Visible = UsesOrbitalDeck;
    }
}
