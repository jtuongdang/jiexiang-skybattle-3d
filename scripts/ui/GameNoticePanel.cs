using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Network;
using SkyBattle3D.Updates;

namespace SkyBattle3D.UI;

/// <summary>Small status banner; a full inbox is available in the hangar. No popups interrupt a match.</summary>
public partial class GameNoticePanel : Control
{
    public bool InMatch { get; set; }
    private readonly CancellationTokenSource _lifetime=new();
    private readonly ConfigFile _read=new();
    private const string ReadPath="user://game-notices-read.cfg";
    private GamePublicStatus? _status;
    private PanelContainer? _banner;
    private Label? _summary;
    private Button? _inbox;
    private Button? _close;
    private Label? _autoProgress;
    private ColorRect? _modal;
    private VBoxContainer? _contents;
    private bool _refreshing;
    private bool _requiredShown;
    private Godot.Timer? _timer;

    public override void _Ready()
    {
        if(DisplayServer.GetName()=="headless" || BackendEconomyClient.IsBackendDisabledByCli()) return;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        DesktopUpdateAgent.Ensure(GetTree());
        MouseFilter=MouseFilterEnum.Ignore;
        _read.Load(ReadPath);
        Build();
        _timer=new Godot.Timer {OneShot=true};
        _timer.Timeout+=async()=>await Refresh(); AddChild(_timer);
        var progressTimer=new Godot.Timer {WaitTime=1,Autostart=true};
        progressTimer.Timeout+=RefreshUpdateProgress;AddChild(progressTimer);
        _=Refresh();
    }

    public override void _ExitTree() { _lifetime.Cancel(); _lifetime.Dispose(); }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if(input is InputEventKey {Pressed:true,Echo:false,Keycode:Key.Escape} && _modal?.Visible==true)
        {
            MarkRead();_modal.Hide();GetViewport().SetInputAsHandled();
        }
    }

    private void Build()
    {
        _banner=new PanelContainer {Name="GameNoticeBanner",Visible=false}; AddChild(_banner);
        _banner.AnchorLeft=.28f; _banner.AnchorRight=.72f;
        _banner.OffsetTop=InMatch?116:135; _banner.OffsetBottom=InMatch?164:207;
        var style=new StyleBoxFlat {BgColor=new Color("101C2CF2"),BorderColor=new Color("CBA458"),
            ContentMarginLeft=14,ContentMarginRight=14,ContentMarginTop=10,ContentMarginBottom=10};
        style.SetBorderWidthAll(1); style.SetCornerRadiusAll(8); _banner.AddThemeStyleboxOverride("panel",style);
        var row=new HBoxContainer(); row.AddThemeConstantOverride("separation",12); _banner.AddChild(row);
        _summary=new Label {SizeFlagsHorizontal=SizeFlags.ExpandFill,AutowrapMode=TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible=InMatch?2:3,TextOverrunBehavior=TextServer.OverrunBehavior.TrimEllipsis};
        _summary.AddThemeFontSizeOverride("font_size",15); row.AddChild(_summary);
        if(InMatch) { _banner.MouseFilter=MouseFilterEnum.Ignore; row.MouseFilter=MouseFilterEnum.Ignore; _summary.MouseFilter=MouseFilterEnum.Ignore; return; }
        _inbox=new Button {Name="GameNoticeInbox",Text="Xem thông báo"};
        _inbox.Pressed+=()=>ShowInbox(); row.AddChild(_inbox);
        _modal=new ColorRect {Name="GameNoticeModal",Color=new Color(0.01f,.025f,.045f,.98f),Visible=false,
            MouseFilter=MouseFilterEnum.Stop};
        _modal.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(_modal);
        var margin=new MarginContainer(); margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach(string side in new[]{"left","right","top","bottom"}) margin.AddThemeConstantOverride("margin_"+side,44);
        _modal.AddChild(margin);
        var box=new VBoxContainer();box.AddThemeConstantOverride("separation",16); margin.AddChild(box);
        var header=new HBoxContainer(); box.AddChild(header);
        var title=new Label {Text="THÔNG BÁO HỆ THỐNG",SizeFlagsHorizontal=SizeFlags.ExpandFill};
        title.AddThemeFontSizeOverride("font_size",26);header.AddChild(title);
        var close=new Button {Name="CloseGameNotices",Text="Đã đọc · Đóng"};
        _close=close;
        close.Pressed+=()=> {MarkRead();_modal.Hide();}; header.AddChild(close);
        var scroll=new ScrollContainer {SizeFlagsVertical=SizeFlags.ExpandFill,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        box.AddChild(scroll);
        _contents=new VBoxContainer {SizeFlagsHorizontal=SizeFlags.ExpandFill};
        _contents.AddThemeConstantOverride("separation",20);scroll.AddChild(_contents);
    }

    private async Task Refresh()
    {
        if(_refreshing || _lifetime.IsCancellationRequested) return;
        _refreshing=true;
        try
        {
            var status=await BackendEconomyClient.GetGameStatusAsync(_lifetime.Token);
            if(!IsInsideTree() || _lifetime.IsCancellationRequested) return;
            Apply(status);
        }
        catch(Exception error) when(error is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            // Status delivery must not prevent offline play. Admission is enforced by the API.
            if(IsInsideTree() && _summary!=null && _status!=null)
                _summary.Text="Chưa cập nhật được thông báo. Hãy kiểm tra kết nối trước khi vào trận mới.";
        }
        finally
        {
            _refreshing=false;
            if(IsInsideTree() && !_lifetime.IsCancellationRequested)
                _timer?.Start(Math.Clamp(_status?.PollAfterSeconds??30,15,120)+Random.Shared.NextDouble()*5);
        }
    }

    private bool Unread(GameNotice notice) => _read.GetValue("read",notice.Id,0).AsInt32()<notice.Revision;

    private void Apply(GamePublicStatus status)
    {
        _status=status;
        DesktopUpdateAgent.Observe(status.Release);
        bool any=status.Notices.Length>0 || status.UpdateAvailable || status.UpdateRequired;
        _banner!.Visible=any;
        if(!any) { _modal?.Hide(); return; }
        var first=status.Notices.FirstOrDefault();
        _summary!.Text=status.MaintenanceActive ? "ĐANG BẢO TRÌ · Tạm dừng nhận trận mới" : status.UpdateRequired
            ? "CẦN CẬP NHẬT · "+status.Release.MinimumOnlineVersion : first!=null
            ? (first.Kind=="Maintenance"?"BẢO TRÌ · ":"THÔNG BÁO · ")+first.Title+Schedule(first)
            : "BẢN MỚI · "+status.Release.LatestVersion;
        if(InMatch) return;
        int unread=status.Notices.Count(Unread);
        _inbox!.Text=unread>0?$"Thông báo ({unread} mới)":"Xem thông báo";
        bool popup=status.Notices.Any(n=>n.Popup && Unread(n)) || status.UpdateRequired && !_requiredShown;
        if(_modal!.Visible) RenderInbox();
        else if(popup) { _requiredShown=status.UpdateRequired; ShowInbox(); }
        if(!status.UpdateRequired) _requiredShown=false;
    }

    private static string Schedule(GameNotice notice)
    {
        string start=notice.StartsAtUtc==null?"ngay bây giờ":DateTimeOffset.Parse(notice.StartsAtUtc).ToLocalTime().ToString("HH:mm dd/MM");
        string end=notice.EndsAtUtc==null?"đến khi có thông báo tiếp theo":DateTimeOffset.Parse(notice.EndsAtUtc).ToLocalTime().ToString("HH:mm dd/MM");
        return notice.Kind=="Maintenance"?$" · {start} → {end}":"";
    }

    private void ShowInbox()
    {
        if(_modal==null || _status==null) return;
        RenderInbox(); _modal.Show(); _modal.MoveToFront();
        _close?.GrabFocus();
    }

    private void RenderInbox()
    {
        if(_contents==null || _status==null) return;
        foreach(Node child in _contents.GetChildren()) {_contents.RemoveChild(child);child.QueueFree();}
        if(_status.UpdateAvailable || _status.UpdateRequired)
        {
            AddText(_status.UpdateRequired?"Cập nhật để tiếp tục chơi online":"Đã có bản mới",23,new Color("FFD47D"));
            AddText("Phiên bản "+_status.Release.LatestVersion+"\n"+_status.Release.Notes,17,Colors.White);
            if(_status.Release.AutoUpdateEnabled)
            {
                var progress=DesktopUpdateAgent.Progress;
                _autoProgress=AddText("",16,new Color("A8BED4"));RefreshUpdateProgress();
            }
            if(GameNoticeLinks.IsTrustedReleaseUrl(_status.Release.DownloadUrl))
            {
                string link=_status.Release.DownloadUrl;
                var download=new Button {Name="DownloadGameUpdate",Text="Mở trang tải bản mới",CustomMinimumSize=new Vector2(0,46)};
                download.Pressed+=()=> {if(OS.ShellOpen(link)!=Error.Ok) download.Text="Không mở được trình duyệt. Hãy thử lại.";};
                _contents.AddChild(download);
            }
        }
        foreach(var notice in _status.Notices)
        {
            AddText(notice.Title,22,new Color("FFD47D"));
            if(notice.Kind=="Maintenance") AddText("Lịch bảo trì"+Schedule(notice),15,new Color("A8BED4"));
            AddText(notice.Body,17,Colors.White);
        }
    }

    private void RefreshUpdateProgress()
    {
        if(!GodotObject.IsInstanceValid(_autoProgress))return;
        var progress=DesktopUpdateAgent.Progress;
        _autoProgress!.Text=progress.State switch {
            "Checking"=>"Đang kiểm tra bản cập nhật…",
            "Downloading"=>$"Đang tải bản mới: {progress.Percent}% · Có thể tiếp tục chơi.",
            "Ready"=>"Đã tải và xác minh. Game sẽ tự cài sau khi bạn thoát; lần mở tiếp theo dùng bản mới.",
            "Failed"=>"Cập nhật chưa thành công. Bản đang dùng được giữ lại; có thể tải bản mới thủ công.",
            "Unavailable"=>"Bản cài hoặc thiết bị này chưa hỗ trợ tự cập nhật. Hãy dùng trang tải chính thức.",
            "Updated"=>"Đã cập nhật thành công.",_=>"Game sẽ tải bản mới trong nền và cài sau khi bạn thoát."};
    }

    private Label AddText(string text,int size,Color color)
    {
        var label=new Label {Text=text,AutowrapMode=TextServer.AutowrapMode.WordSmart,SizeFlagsHorizontal=SizeFlags.ExpandFill};
        label.AddThemeFontSizeOverride("font_size",size); label.AddThemeColorOverride("font_color",color);_contents!.AddChild(label);
        return label;
    }

    private void MarkRead()
    {
        if(_status==null) return;
        foreach(var notice in _status.Notices) _read.SetValue("read",notice.Id,notice.Revision);
        string[] keys=_read.HasSection("read")?_read.GetSectionKeys("read"):Array.Empty<string>();
        if(keys.Length>200)
        {
            var keep=_status.Notices.Select(n=>n.Id).ToHashSet(StringComparer.Ordinal);
            foreach(string key in keys.Where(k=>!keep.Contains(k)).Take(keys.Length-200)) _read.EraseSectionKey("read",key);
        }
        _read.Save(ReadPath);
        if(_inbox!=null) _inbox.Text="Xem thông báo";
    }
}
