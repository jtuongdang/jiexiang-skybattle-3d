using System.Threading.Tasks;
using Godot;

namespace SkyBattle3D.UI;

internal partial class ReleaseUpdateBanner : PanelContainer
{
    private static Task<ReleaseUpdateChecker.Update?>? _check;

    public ReleaseUpdateBanner()
    {
        Name = "ReleaseUpdateBanner";
        Visible = false;
    }

    public override async void _Ready()
    {
        string version = ProjectSettings.GetSetting("skybattle/release/version", "").AsString();
        string platform = OS.GetName() switch
        {
            "macOS" => "macOS",
            "Windows" => "windows-x64",
            _ => ""
        };
        if (version.Length == 0 || platform.Length == 0 || DisplayServer.GetName() == "headless") return;

        ReleaseUpdateChecker.Update? update = await (_check ??= ReleaseUpdateChecker.CheckAsync(version, platform));
        if (update != null)
        {
            Callable.From(() =>
            {
                if (IsInstanceValid(this) && IsInsideTree()) ShowUpdate(update);
            }).CallDeferred();
        }
    }

    private void ShowUpdate(ReleaseUpdateChecker.Update update)
    {
        StyleBoxFlat style = new()
        {
            BgColor = new Color("132130"),
            BorderColor = new Color("D8AC60"),
            ContentMarginLeft = 12,
            ContentMarginRight = 12,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(8);
        AddThemeStyleboxOverride("panel", style);

        VBoxContainer content = new();
        content.AddThemeConstantOverride("separation", 6);
        AddChild(content);
        Label title = new()
        {
            Text = $"Có bản cập nhật v{update.Version}",
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        title.AddThemeFontSizeOverride("font_size", 16);
        title.AddThemeColorOverride("font_color", new Color("FFD47D"));
        content.AddChild(title);

        HBoxContainer actions = new();
        actions.AddThemeConstantOverride("separation", 8);
        content.AddChild(actions);
        AddLink(actions, title, "Tải bản mới", update.DownloadUrl);
        AddLink(actions, title, "Xem thay đổi", update.NotesUrl);
        Show();
    }

    private static void AddLink(HBoxContainer actions, Label title, string text, string url)
    {
        Button button = new() { Text = text };
        button.AddThemeFontSizeOverride("font_size", 15);
        button.Pressed += () =>
        {
            if (OS.ShellOpen(url) != Error.Ok) title.Text = "Không mở được trình duyệt. Hãy thử lại.";
        };
        actions.AddChild(button);
    }
}
