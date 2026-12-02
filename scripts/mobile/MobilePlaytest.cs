using System.Linq;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Mobile;

/// <summary>The offline iPhone prototype is an explicit export feature; desktop login stays unchanged.</summary>
public static class MobilePlatform
{
    public static bool OnlineEnabled => IsPlaytest &&
        (ProjectSettings.GetSetting("skybattle/mobile/online_enabled",false).AsBool() ||
         (OS.HasFeature("editor") && OS.GetCmdlineUserArgs().Contains("--mobile-online")));
    public static bool IsPlaytest => OS.HasFeature("mobile_playtest") ||
        (OS.HasFeature("editor") && OS.GetCmdlineUserArgs().Contains("--mobile-playtest"));
}

public partial class MobilePlaytest : Node
{
    public override void _Ready()
    {
        if (!MobilePlatform.IsPlaytest)
        {
            GD.PushError("Use the iOS playtest preset or --mobile-playtest in the editor.");
            GetTree().Quit(2);
            return;
        }
        UserSettings.EnsureLoaded();
        if(MobilePlatform.OnlineEnabled)SkyBattle3D.Updates.DesktopUpdateAgent.Ensure(GetTree());
        UserSettings.SetGraphicsPreset(GraphicsQualityPreset.Performance, save: false);
        Engine.MaxFps = OS.HasFeature("ios") ? 30 : 15;
        Input.EmulateMouseFromTouch = false;
        Input.EmulateTouchFromMouse = false;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        AddChild(new MobileHangarShowcase());
        AddChild(new MobileLobby());
    }
}
