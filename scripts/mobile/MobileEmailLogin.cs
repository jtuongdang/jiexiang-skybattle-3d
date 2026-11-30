using System;
using System.Threading;
using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.Mobile;

/// <summary>Email/code sheet for online-enabled mobile exports. Offline exports never create it.</summary>
public partial class MobileEmailLogin : Control
{
    private readonly CancellationTokenSource _lifetime=new();
    private LineEdit _email=null!,_code=null!;
    private Button _send=null!,_verify=null!;
    private Label _notice=null!;
    private MarginContainer _margin=null!;
    private EmailLoginChallenge? _challenge;
    private double _resendAt;
    private bool _busy,_previousMouseEmulation;
    internal event Action<SignedInPilot>? SignedIn;
    public override void _Ready()
    {
        Name="MobileEmailLogin";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter=MouseFilterEnum.Stop;
        // Standard email fields use Godot's keyboard and touch GUI support while the modal owns input.
        _previousMouseEmulation=Input.EmulateMouseFromTouch;
        Input.EmulateMouseFromTouch=true;
        var dim=new ColorRect {Color=new Color(0.01f,0.025f,0.05f,0.96f),MouseFilter=MouseFilterEnum.Ignore};
        AddChild(dim);dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _margin=new MarginContainer();AddChild(_margin);_margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _margin.AddThemeConstantOverride("margin_left",80);_margin.AddThemeConstantOverride("margin_right",80);
        _margin.AddThemeConstantOverride("margin_top",28);_margin.AddThemeConstantOverride("margin_bottom",28);
        var scroll=new ScrollContainer {HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,FollowFocus=true};
        _margin.AddChild(scroll);
        var center=new CenterContainer {SizeFlagsHorizontal=SizeFlags.ExpandFill,SizeFlagsVertical=SizeFlags.ExpandFill};scroll.AddChild(center);
        var box=new VBoxContainer {CustomMinimumSize=new Vector2(780,0)};
        box.AddThemeConstantOverride("separation",14);center.AddChild(box);
        var title=new Label {Text="ĐĂNG NHẬP EMAIL",HorizontalAlignment=HorizontalAlignment.Center};
        title.AddThemeFontSizeOverride("font_size",34);box.AddChild(title);
        _email=new LineEdit {PlaceholderText="Email của bạn",MaxLength=254,VirtualKeyboardType=LineEdit.VirtualKeyboardTypeEnum.EmailAddress,CustomMinimumSize=new Vector2(0,76)};
        _email.AddThemeFontSizeOverride("font_size",28);box.AddChild(_email);
        _email.TextChanged+=_=>{_challenge=null;_verify.Disabled=true;_code.Text="";};
        _send=new Button {Text="GỬI MÃ XÁC NHẬN",CustomMinimumSize=new Vector2(0,76)};
        _send.AddThemeFontSizeOverride("font_size",28);box.AddChild(_send);_send.Pressed+=Send;
        _code=new LineEdit {PlaceholderText="Mã 6 số trong email",MaxLength=6,VirtualKeyboardType=LineEdit.VirtualKeyboardTypeEnum.Number,CustomMinimumSize=new Vector2(0,76)};
        _code.AddThemeFontSizeOverride("font_size",28);box.AddChild(_code);
        _verify=new Button {Text="XÁC NHẬN ĐĂNG NHẬP",Disabled=true,CustomMinimumSize=new Vector2(0,76)};
        _verify.AddThemeFontSizeOverride("font_size",28);box.AddChild(_verify);_verify.Pressed+=Verify;
        _notice=new Label {Text="Mã dùng một lần, có hiệu lực 5 phút.",AutowrapMode=TextServer.AutowrapMode.WordSmart,CustomMinimumSize=new Vector2(780,66),HorizontalAlignment=HorizontalAlignment.Center};
        _notice.AddThemeFontSizeOverride("font_size",24);box.AddChild(_notice);
        var close=new Button {Text="VỀ SẢNH",CustomMinimumSize=new Vector2(0,70)};
        close.AddThemeFontSizeOverride("font_size",27);box.AddChild(close);close.Pressed+=QueueFree;
        Restore();
    }
    public override void _Process(double delta)
    {
        if(OS.HasFeature("ios"))
        {
            Vector2 screen=DisplayServer.ScreenGetSize();
            float keyboard=screen.Y>0?DisplayServer.VirtualKeyboardGetHeight()*Size.Y/screen.Y:0;
            _margin.OffsetBottom=-keyboard;
        }
        double remaining=Math.Max(0,_resendAt-Time.GetTicksMsec()/1000.0);
        _send.Disabled=_busy || remaining>0;
        _send.Text=_busy?"ĐANG XỬ LÝ...":remaining>0?$"GỬI LẠI SAU {Math.Ceiling(remaining)}s":"GỬI MÃ XÁC NHẬN";
        _verify.Disabled=_busy || _challenge==null;
        _email.Editable=_code.Editable=!_busy;
    }
    private async void Restore()
    {
        BackendEconomyClient.EnsureAccountLoaded();
        if(string.IsNullOrWhiteSpace(BackendEconomyClient.PlayerToken)) return;
        _busy=true;_notice.Text="Đang kiểm tra phiên đăng nhập…";
        try
        {
            var reply=await BackendEconomyClient.ReadSignedInProfileAsync(_lifetime.Token);
            if(!IsInstanceValid(this) || !IsInsideTree()) return;
            if(reply.Profile is {DeviceApproved:true} profile) {SignedIn?.Invoke(profile);QueueFree();}
            else {if(reply.Unauthorized)BackendEconomyClient.ForgetGoogleSession();_notice.Text=reply.Message.Length>0?reply.Message:"Hãy nhập email để nhận mã đăng nhập.";}
        }
        catch(OperationCanceledException){}
        finally{_busy=false;}
    }
    private async void Send()
    {
        if(_busy) return;
        _busy=true;
        string email=_email.Text.Trim();
        try
        {
            var reply=await BackendEconomyClient.RequestEmailCodeAsync(email,_lifetime.Token);
            if(!IsInstanceValid(this) || !IsInsideTree()) return;
            _notice.Text=reply.Message;
            _challenge=reply.Challenge;
            if(_challenge!=null) _resendAt=Time.GetTicksMsec()/1000.0+_challenge.ResendAfterSeconds;
        }
        catch(OperationCanceledException){}
        catch { if(IsInstanceValid(this) && IsInsideTree()) _notice.Text="Không gửi được mã. Hãy thử lại."; }
        finally{_busy=false;}
    }
    private async void Verify()
    {
        if(_busy || _challenge==null) return;
        _busy=true;
        try
        {
            var reply=await BackendEconomyClient.VerifyEmailCodeAsync(_challenge.ChallengeId,_code.Text,_lifetime.Token);
            if(!IsInstanceValid(this) || !IsInsideTree()) return;
            if(reply.Profile is { } profile)
            {
                _notice.Text=profile.DeviceApproved?"Đã đăng nhập.":"Thiết bị hiện bị chặn. Hãy liên hệ quản trị viên.";
                SignedIn?.Invoke(profile);
                if(profile.DeviceApproved) QueueFree();
            }
            else _notice.Text=reply.Message;
        }
        catch(OperationCanceledException){}
        catch { if(IsInstanceValid(this) && IsInsideTree()) _notice.Text="Không xác nhận được mã. Hãy thử lại."; }
        finally{_busy=false;}
    }
    public override void _ExitTree()
    {
        _lifetime.Cancel();_lifetime.Dispose();
        Input.EmulateMouseFromTouch=_previousMouseEmulation;
        DisplayServer.VirtualKeyboardHide();
    }
}
