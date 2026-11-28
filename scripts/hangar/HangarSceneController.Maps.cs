using System.Collections.Generic;
using Godot;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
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
        foreach (BattleMapId map in new[] { BattleMapId.Archipelago, BattleMapId.Orbital })
            picker.AddItem("Bản đồ · " + BattleMaps.Name(map), (int)map);
        picker.Select((int)UserSettings.MapFor(_mapMode));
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
            picker.Select((int)UserSettings.MapFor(_mapMode));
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
