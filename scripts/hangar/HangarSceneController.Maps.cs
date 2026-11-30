using System.Collections.Generic;
using Godot;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private const int SnowCanyonMenuId = 100;
    private const int OffshoreMenuId = 101;
    private const int BadlandsMenuId = 102;
    private const int VolcanicMenuId = 103;
    private readonly List<OptionButton> _mapPickers = new();
    private PendingLaunchMode _mapMode = PendingLaunchMode.DominationOffline;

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
        Button? buttonForPopup = null;
        var button = CreateNexusButton("↗  BAY TỰ DO", "BtnNexusFreeFlight", 64, () =>
        {
            if (!BattleMaps.AzureCoastAvailable)
            {
                LaunchOfflineMode(PendingLaunchMode.FreeFlight);
                return;
            }
            maps.Clear();
            foreach (BattleMapId map in MapsFor(PendingLaunchMode.FreeFlight))
            {
                string label = map == BattleMapId.AzureCoast ? "Azure Coast · Hải đăng" : BattleMaps.Name(map);
                maps.AddItem(label, (int)map);
            }
            maps.AddItem("Azure Coast · Hẻm núi tuyết", SnowCanyonMenuId);
            maps.AddItem("Azure Coast · Quần đảo ngoài khơi", OffshoreMenuId);
            maps.AddItem("Azure Coast · Cao nguyên khô", BadlandsMenuId);
            maps.AddItem("Azure Coast · Quần đảo núi lửa", VolcanicMenuId);
            Button anchor = buttonForPopup!;
            maps.Position = (Vector2I)(anchor.GetScreenTransform() * new Vector2(anchor.Size.X, 0));
            maps.ResetSize();
            maps.Popup();
        });
        buttonForPopup = button;
        button.AddChild(maps);
        maps.IdPressed += id =>
        {
            var departure = id switch
            {
                OffshoreMenuId => AzureCoastDeparture.Offshore,
                SnowCanyonMenuId => AzureCoastDeparture.SnowCanyon,
                BadlandsMenuId => AzureCoastDeparture.Badlands,
                VolcanicMenuId => AzureCoastDeparture.Volcanic,
                _ => AzureCoastDeparture.Lighthouse
            };
            var map = id is OffshoreMenuId or SnowCanyonMenuId or BadlandsMenuId or VolcanicMenuId
                ? BattleMapId.AzureCoast : (BattleMapId)id;
            UserSettings.SetMap(PendingLaunchMode.FreeFlight, map);
            RequestOfflineLaunch(PendingLaunchMode.FreeFlight, departure);
        };
        return button;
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
