using System.Collections.Generic;
using Godot;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.UI;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private const int SnowCanyonMenuId = 100;
    private const int OffshoreMenuId = 101;
    private const int BadlandsMenuId = 102;
    private const int VolcanicMenuId = 103;

    private sealed record FreeFlightDestination(
        int MenuId,
        BattleMapId Map,
        AzureCoastDeparture Departure,
        string Title,
        string Description,
        string PreviewArt);

    private static readonly FreeFlightDestination[] FreeFlightDestinations =
    {
        new((int)BattleMapId.Archipelago, BattleMapId.Archipelago, AzureCoastDeparture.Lighthouse,
            "Archipelago Frontier",
            "Quần đảo tiền tiêu với đường băng hải đảo, hẻm đá ven biển và bầu trời rộng mở lý tưởng để luyện bay cơ động.",
            "map_archipelago.jpg"),
        new((int)BattleMapId.AzureCoast, BattleMapId.AzureCoast, AzureCoastDeparture.Lighthouse,
            "Azure Coast - Hải đăng",
            "Vịnh biển xanh ngọc quanh ngọn hải đăng cổ, tầm nhìn thoáng đãng và địa hình bờ biển hiền hòa.",
            "map_lighthouse.jpg"),
        new(SnowCanyonMenuId, BattleMapId.AzureCoast, AzureCoastDeparture.SnowCanyon,
            "Azure Coast - Hẻm núi tuyết",
            "Hẻm núi băng giá Silverfrost với vách đá dựng đứng và sông băng uốn lượn cho các pha luồn lách tốc độ cao.",
            "map_snow.jpg"),
        new(OffshoreMenuId, BattleMapId.AzureCoast, AzureCoastDeparture.Offshore,
            "Azure Coast - Quần đảo ngoài khơi",
            "Cụm đảo xa bờ giữa đại dương mênh mông, không phận mở rộng để thử nghiệm tốc độ tối đa và kỹ năng Hover.",
            "map_offshore.jpg"),
        new(BadlandsMenuId, BattleMapId.AzureCoast, AzureCoastDeparture.Badlands,
            "Azure Coast - Cao nguyên khô",
            "Cao nguyên đá đỏ Redstone với các tầng địa chất sừng sững, hố sụt sâu và luồng gió nhiệt đối lưu mạnh.",
            "map_badlands.jpg"),
        new(VolcanicMenuId, BattleMapId.AzureCoast, AzureCoastDeparture.Volcanic,
            "Azure Coast - Quần đảo núi lửa",
            "Quần đảo núi lửa với địa hình hiểm trở, nhiều khe núi và dòng dung nham rực lửa thích hợp cho các trận chiến cường độ cao.",
            "map_volcanic.jpg")
    };

    private readonly List<OptionButton> _mapPickers = new();
    private PendingLaunchMode _mapMode = PendingLaunchMode.DominationOffline;

    private Control? _freeFlightShowcase;
    private Button? _freeFlightNavBtn;
    private TextureRect? _mapShowcaseArt;
    private Label? _mapShowcaseTitle;
    private Label? _mapShowcaseDesc;
    private int _freeFlightIndex = 5; // Default showcase highlight: Volcanic Archipelago (matching reference!)

    internal bool IsFreeFlightMapShowcaseOpen => _freeFlightShowcase?.Visible == true;

    private OptionButton CreateMapPicker(string name)
    {
        var picker = new OptionButton
        {
            Name = name, CustomMinimumSize = new Vector2(240, 34),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AccessibilityName = "Bản đồ cho chế độ đang chọn"
        };
        PopulateMapPicker(picker);
        picker.ItemSelected += index =>
        {
            CancelOnlinePreflight(silent: true);
            UserSettings.SetMap(_mapMode, (BattleMapId)picker.GetItemId((int)index));
            RefreshMapPickers();
        };
        _mapPickers.Add(picker);
        return picker;
    }

    private void SelectMapMode(PendingLaunchMode mode)
    {
        _mapMode = mode;
        RefreshMapPickers();
    }

    private void RefreshMapPickers()
    {
        foreach (OptionButton picker in _mapPickers)
            PopulateMapPicker(picker);
    }

    private void PopulateMapPicker(OptionButton picker)
    {
        picker.Clear();
        foreach (BattleMapId map in MapsFor(_mapMode))
            picker.AddItem("Bản đồ · " + BattleMaps.Name(map), (int)map);
        picker.Select(picker.GetItemIndex((int)UserSettings.MapFor(_mapMode)));
        picker.Visible = picker.ItemCount > 1;
    }

    private static IEnumerable<BattleMapId> MapsFor(PendingLaunchMode mode)
    {
        yield return BattleMapId.Archipelago;
        if (mode == PendingLaunchMode.FreeFlight && BattleMaps.AzureCoastAvailable)
            yield return BattleMapId.AzureCoast;
    }

    private Button CreateFreeFlightShortcut()
    {
        var maps = new PopupMenu { Name = "FreeFlightMaps" };
        var button = CreateNexusButton("↗   BAY TỰ DO", "BtnNexusFreeFlight", 62, () =>
        {
            if (!BattleMaps.AzureCoastAvailable || DisplayServer.GetName() == "headless")
            {
                UserSettings.SetMap(PendingLaunchMode.FreeFlight, BattleMapId.Archipelago);
                LaunchOfflineMode(PendingLaunchMode.FreeFlight);
                return;
            }
            if (IsFreeFlightMapShowcaseOpen)
            {
                CloseFreeFlightMapShowcase();
                return;
            }
            OpenFreeFlightMapShowcase();
        });
        button.ToggleMode = true;
        _freeFlightNavBtn = button;

        // Keep PopupMenu populated for programmatic/autotest compatibility
        maps.Clear();
        foreach (var dest in FreeFlightDestinations)
        {
            if (dest.Map == BattleMapId.AzureCoast && !BattleMaps.AzureCoastAvailable) continue;
            maps.AddItem(dest.Title, dest.MenuId);
        }
        button.AddChild(maps);
        maps.IdPressed += LaunchFreeFlightByMenuId;
        return button;
    }

    private void LaunchFreeFlightByMenuId(long id)
    {
        CloseFreeFlightMapShowcase();
        var departure = (int)id switch
        {
            OffshoreMenuId => AzureCoastDeparture.Offshore,
            SnowCanyonMenuId => AzureCoastDeparture.SnowCanyon,
            BadlandsMenuId => AzureCoastDeparture.Badlands,
            VolcanicMenuId => AzureCoastDeparture.Volcanic,
            _ => AzureCoastDeparture.Lighthouse
        };
        var map = (int)id is OffshoreMenuId or SnowCanyonMenuId or BadlandsMenuId or VolcanicMenuId
            ? BattleMapId.AzureCoast : (BattleMapId)id;
        UserSettings.SetMap(PendingLaunchMode.FreeFlight, map);
        RequestOfflineLaunch(PendingLaunchMode.FreeFlight, departure);
    }

    private void BuildFreeFlightMapShowcase(Control root)
    {
        Control view = new()
        {
            Name = "FreeFlightMapShowcase",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.AddChild(view);
        view.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _freeFlightShowcase = view;

        // Metallic Gold Title Banner: ── CHỌN BẢN ĐỒ ──
        Label header = CreateHeading("───   CHỌN BẢN ĐỒ   ───", 36, new Color("FFD984"));
        header.HorizontalAlignment = HorizontalAlignment.Center;
        header.VerticalAlignment = VerticalAlignment.Center;
        header.AddThemeColorOverride("font_outline_color", new Color("1E1004"));
        header.AddThemeConstantOverride("outline_size", 5);
        view.AddChild(header);
        PlaceNexus(header, 0.28f, 0.215f, 0.78f, 0.285f);

        // Left / Right glowing gold chevrons
        Button prevBtn = CreateChevronIconButton("chevron_left.png", "BtnPrevMapShowcase", "Bản đồ trước", () => StepFreeFlightMap(-1));
        view.AddChild(prevBtn);
        PlaceNexus(prevBtn, 0.192f, 0.445f, 0.238f, 0.565f);

        Button nextBtn = CreateChevronIconButton("chevron_right.png", "BtnNextMapShowcase", "Bản đồ tiếp theo", () => StepFreeFlightMap(1));
        view.AddChild(nextBtn);
        PlaceNexus(nextBtn, 0.812f, 0.445f, 0.858f, 0.565f);

        // Center Chamfered Gold Showcase Card (matching SkyBattle Nexus_ Chọn bản đồ-2.png)
        PanelContainer card = new() { Name = "MapShowcaseCard", MouseFilter = Control.MouseFilterEnum.Pass };
        card.AddThemeStyleboxOverride("panel", NexusUiKit.PanelGlassGold(20, 20));
        view.AddChild(card);
        PlaceNexus(card, 0.246f, 0.302f, 0.804f, 0.758f);

        VBoxContainer cardBox = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        cardBox.AddThemeConstantOverride("separation", 0);
        card.AddChild(cardBox);

        _mapShowcaseArt = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        cardBox.AddChild(_mapShowcaseArt);

        PanelContainer captionBar = new() { CustomMinimumSize = new Vector2(0, 118), MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat capStyle = new()
        {
            BgColor = new Color(0.035f, 0.062f, 0.105f, 0.96f),
            BorderColor = new Color("E5B25C"),
            BorderWidthTop = 2,
            ContentMarginLeft = 28,
            ContentMarginRight = 28,
            ContentMarginTop = 12,
            ContentMarginBottom = 12
        };
        captionBar.AddThemeStyleboxOverride("panel", capStyle);
        cardBox.AddChild(captionBar);

        VBoxContainer capCopy = new() { Alignment = BoxContainer.AlignmentMode.Center };
        capCopy.AddThemeConstantOverride("separation", 6);
        captionBar.AddChild(capCopy);

        _mapShowcaseTitle = CreateHeading("", 26, new Color("FFF6E0"));
        _mapShowcaseTitle.HorizontalAlignment = HorizontalAlignment.Center;
        capCopy.AddChild(_mapShowcaseTitle);

        _mapShowcaseDesc = CreateTextLabel("", 15, new Color("C9D8E8"));
        _mapShowcaseDesc.HorizontalAlignment = HorizontalAlignment.Center;
        _mapShowcaseDesc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        capCopy.AddChild(_mapShowcaseDesc);

        // Launch Free Flight CTA Button (» VÀO TRẬN) + Back button
        Button launchBtn = CreateNexusButton("❯❯   VÀO TRẬN", "BtnLaunchMapShowcase", 76, () =>
        {
            var dest = FreeFlightDestinations[_freeFlightIndex];
            LaunchFreeFlightByMenuId(dest.MenuId);
        }, primary: true);
        view.AddChild(launchBtn);
        PlaceNexus(launchBtn, 0.362f, 0.786f, 0.688f, 0.892f);

        Button backBtn = CreateNexusButton("‹  VỀ SẢNH", "BtnCloseMapShowcase", 40, CloseFreeFlightMapShowcase);
        view.AddChild(backBtn);
        PlaceNexus(backBtn, 0.715f, 0.812f, 0.835f, 0.868f);

        RefreshFreeFlightMapShowcase();
    }

    private void OpenFreeFlightMapShowcase()
    {
        if (CurrentTab != HangarPanelTab.ModeSelect) ShowTab(HangarPanelTab.ModeSelect);
        if (_freeFlightShowcase == null) return;
        _freeFlightShowcase.Visible = true;
        RefreshFreeFlightMapShowcase();
        UpdateNexusNavigation();
        if (_turntablePivot != null) _turntablePivot.Visible = false;
    }

    private void CloseFreeFlightMapShowcase()
    {
        if (_freeFlightShowcase == null || !_freeFlightShowcase.Visible) return;
        _freeFlightShowcase.Visible = false;
        if (_turntablePivot != null) _turntablePivot.Visible = true;
        UpdateNexusNavigation();
    }

    private void StepFreeFlightMap(int delta)
    {
        int count = FreeFlightDestinations.Length;
        _freeFlightIndex = (_freeFlightIndex + delta + count) % count;
        PlayUiTone(_clickTone, -8);
        RefreshFreeFlightMapShowcase();
    }

    private void RefreshFreeFlightMapShowcase()
    {
        if (_mapShowcaseTitle == null || _mapShowcaseDesc == null || _mapShowcaseArt == null) return;
        var dest = FreeFlightDestinations[Mathf.Clamp(_freeFlightIndex, 0, FreeFlightDestinations.Length - 1)];
        _mapShowcaseArt.Texture = NexusUiKit.Tex(dest.PreviewArt);
        _mapShowcaseTitle.Text = dest.Title;
        _mapShowcaseDesc.Text = dest.Description;
    }

    private static PendingLaunchMode MapModeForButton(string name) => name switch
    {
        "BtnFreeForAll" => PendingLaunchMode.FreeForAll,
        "BtnNexusTeamDeathmatch" or "BtnTeamDeathmatch" => PendingLaunchMode.TeamDeathmatch,
        "BtnNexusSurvival" or "BtnSurvival" => PendingLaunchMode.Survival,
        "BtnTrainingOffline" => PendingLaunchMode.TrainingOffline,
        "BtnFreeFlight" => PendingLaunchMode.FreeFlight,
        "BtnNexusEndless" or "BtnEndlessAirspace" => PendingLaunchMode.EndlessOnline,
        "BtnCarrierCaptain" or "BtnCarrierPilot" => PendingLaunchMode.CarrierOnline,
        "BtnEliminationOnline" => PendingLaunchMode.EliminationOnline,
        "BtnDominationOnline" => PendingLaunchMode.DominationOnline,
        _ => PendingLaunchMode.DominationOffline
    };
}
