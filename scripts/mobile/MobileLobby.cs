using System;
using System.Linq;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Settings;
using SkyBattle3D.World;
using SkyBattle3D.Network;

namespace SkyBattle3D.Mobile;

/// <summary>Touch layout of the Nexus lobby, using the same artwork, wordmark and aircraft as desktop.</summary>
public partial class MobileLobby : Control
{
    private enum Panel { Home, Hangar, Collection, Maps, Settings, Pilot, Modes }
    private static PendingLaunchMode _mode = PendingLaunchMode.TrainingOffline;
    private readonly AircraftClassSpec[] _aircraft=AircraftCatalog.All.Where(a=>a.ClassId!=AircraftClassId.Colossus).ToArray();
    private int _selected, _page, _modePage;
    private bool _launching;
    private MobileEmailLogin? _emailLogin;
    private MobileOnlineMenu? _onlineMenu;
    private string _onlineAlert = "";
    private SignedInPilot? _signedIn;
    private ConfirmationDialog? _deleteAccountDialog;
    private bool _deletingAccount;
    private Panel _panel;
    private Texture2D _wordmark=null!;
    private MobileHangarShowcase _showcase=null!;
    private Rect2 _area;
    private float _scale, _previewDelay;
    private AircraftClassId? _previewPending;
    private Vector2 _origin, _dragPosition;
    private int? _dragFinger;
    private StyleBoxFlat _surface=null!;
    private readonly Color _gold=new("FFD47D"), _white=new("F1F5FC"), _muted=new("ADC2D2");
    public MobileHangarShowcase Showcase => _showcase;
    private AircraftClassSpec Selected => _aircraft[_selected];
    private bool HasPanel => _panel!=Panel.Home;
    private int PageCount => (_aircraft.Length+3)/4;

    public override void _Ready()
    {
        Name="MobileLobby";
        _onlineAlert=LaunchContext.ConsumeHangarOnlineAlert();
        MouseFilter=MouseFilterEnum.Ignore;
        _selected=Array.FindIndex(_aircraft,a=>a.ClassId==UserSettings.SelectedAircraft);
        if(_selected<0) _selected=0;
        _page=_selected/4;
        _wordmark=GD.Load<Texture2D>("res://assets/ui/nexus-wordmark.png");
        _surface=new StyleBoxFlat { BgColor=new Color(0.025f,0.05f,0.075f,0.94f),
            BorderColor=new Color("536375"), BorderWidthLeft=1, BorderWidthRight=1,
            BorderWidthTop=1, BorderWidthBottom=1, CornerRadiusTopLeft=20, CornerRadiusTopRight=20,
            CornerRadiusBottomLeft=20, CornerRadiusBottomRight=20 };
        _showcase=GetParent().GetNode<MobileHangarShowcase>("MobileHangarShowcase");
        Layout();
        QueuePreview();
    }
    public override void _ExitTree() => _surface.Dispose();
    private void Layout()
    {
        Size=GetViewportRect().Size;
        _area=new Rect2(44,22,Size.X-88,Size.Y-44);
        if(OS.HasFeature("ios"))
        {
            Rect2I physical=DisplayServer.GetDisplaySafeArea();
            Vector2 screen=DisplayServer.ScreenGetSize();
            if(physical.Size.X>0 && screen.X>0 && screen.Y>0)
                _area=new Rect2((Vector2)physical.Position*Size/screen+Vector2.One*18,
                    (Vector2)physical.Size*Size/screen-Vector2.One*36);
        }
        _scale=Mathf.Min(_area.Size.X/1760,_area.Size.Y/820);
        _origin=_area.GetCenter()-new Vector2(1760,820)*_scale/2;
        _showcase.SetHeroArea(HasPanel?Rect(285,140,880,435):Rect(280,120,1460,470));
    }
    private Rect2 Rect(float x,float y,float w,float h)=>new(_origin+new Vector2(x,y)*_scale,new Vector2(w,h)*_scale);
    public override void _Process(double delta)
    {
        Layout();
        if(_previewPending is { } id && (_previewDelay-=(float)delta)<=0)
        {
            _previewPending=null;
            _showcase.Select(id);
        }
        QueueRedraw();
    }
    private void QueuePreview() { _previewPending=Selected.ClassId; _previewDelay=0.15f; }
    private void Select(int index)
    {
        _selected=(index+_aircraft.Length)%_aircraft.Length;
        _page=_selected/4;
        UserSettings.SetSelectedAircraft(Selected.ClassId);
        QueuePreview();
    }
    public override void _Input(InputEvent ev)
    {
        if(IsInstanceValid(_emailLogin) || IsInstanceValid(_onlineMenu)) return;
        switch(ev)
        {
            case InputEventScreenTouch touch:
                if(!touch.Pressed || touch.Canceled) { if(_dragFinger==touch.Index)_dragFinger=null; }
                else Press(touch.Position,touch.Index);
                GetViewport().SetInputAsHandled(); break;
            case InputEventScreenDrag drag when _dragFinger==drag.Index:
                _showcase.Orbit((drag.Position.X-_dragPosition.X)/Mathf.Max(Size.X,1));
                _dragPosition=drag.Position;
                GetViewport().SetInputAsHandled(); break;
            case InputEventMouseButton { ButtonIndex:MouseButton.Left } mouse when OS.HasFeature("editor"):
                if(mouse.Pressed) Press(mouse.Position,-1); else if(_dragFinger==-1)_dragFinger=null;
                break;
            case InputEventMouseMotion motion when _dragFinger==-1:
                _showcase.Orbit(motion.Relative.X/Mathf.Max(Size.X,1)); break;
        }
    }
    public override void _Notification(int what)
    {
        if(what==NotificationApplicationFocusOut || what==NotificationApplicationPaused) _dragFinger=null;
    }
    private void Press(Vector2 p,int finger)
    {
        if(_launching || _deletingAccount || _deleteAccountDialog?.Visible == true) return;
        bool Hit(float x,float y,float w,float h)=>Rect(x,y,w,h).HasPoint(p);
        if(Hit(0,205,250,90)) _panel=Panel.Home;
        else if(Hit(0,315,250,90)) { _panel=Panel.Hangar; _page=_selected/4; }
        else if(Hit(0,425,250,90)) { _mode=PendingLaunchMode.TrainingOffline; _panel=Panel.Home; }
        else if(Hit(0,535,250,90)) { _mode=PendingLaunchMode.FreeFlight; _panel=Panel.Home; }
        else if(Hit(0,645,250,90)) { _panel=Panel.Collection; _page=_selected/4; }
        else if(Hit(0,745,250,75)) { _panel=Panel.Modes; _modePage=System.Array.IndexOf(MobileGameModes.All,_mode)/4; }
        else if(Hit(1320,15,180,80)) _panel=_panel==Panel.Settings?Panel.Home:Panel.Settings;
        else if(Hit(1515,15,245,80))
        {
            if(MobilePlatform.OnlineEnabled && _signedIn==null)
            {
                OpenEmailLogin(false);
            }
            else _panel=_panel==Panel.Pilot?Panel.Home:Panel.Pilot;
        }
        else if(HasPanel && Hit(1640,165,90,70)) _panel=Panel.Home;
        else if(HasPanel && Rect(1210,145,550,580).HasPoint(p)) HandlePanel(p);
        else if(Hit(290,535,105,78)) Select(_selected-1);
        else if(Hit(HasPanel?1055:1635,535,105,78)) Select(_selected+1);
        else if(Hit(300,625,430,90)) { _mode=PendingLaunchMode.TrainingOffline; _panel=Panel.Home; }
        else if(Hit(750,625,430,90))
        {
            if(MobilePlatform.OnlineEnabled) OpenOnlineMenu();
            else { _mode=PendingLaunchMode.FreeFlight; _panel=Panel.Home; }
        }
        else if(Hit(1200,625,540,90)) _panel=Panel.Maps;
        else if(Hit(680,730,660,88)) Launch();
        else if((HasPanel?Rect(285,150,880,375):Rect(280,150,1460,375)).HasPoint(p) && _dragFinger==null)
        { _dragFinger=finger; _dragPosition=p; }
    }
    private void OpenEmailLogin(bool returnToOnline)
    {
        if(IsInstanceValid(_emailLogin)) return;
        _dragFinger=null;
        _emailLogin=new MobileEmailLogin();
        bool approved=false;
        _emailLogin.SignedIn+=profile=>{_signedIn=profile;_panel=Panel.Pilot;approved=profile.DeviceApproved;};
        if(returnToOnline) _emailLogin.TreeExited+=()=>
        {
            if(approved && IsInsideTree()) Callable.From(OpenOnlineMenu).CallDeferred();
        };
        AddChild(_emailLogin);
    }
    private void OpenOnlineMenu()
    {
        if(!MobilePlatform.OnlineEnabled || IsInstanceValid(_onlineMenu)) return;
        BackendEconomyClient.EnsureAccountLoaded();
        if(string.IsNullOrWhiteSpace(BackendEconomyClient.PlayerToken)) { OpenEmailLogin(true); return; }
        _dragFinger=null;
        _onlineAlert="";
        _onlineMenu=new MobileOnlineMenu();
        bool loginRequired=false;
        _onlineMenu.LoginRequired+=()=>loginRequired=true;
        _onlineMenu.TreeExited+=()=>
        {
            if(loginRequired && IsInsideTree()) Callable.From(()=>OpenEmailLogin(true)).CallDeferred();
        };
        AddChild(_onlineMenu);
    }
    private void HandlePanel(Vector2 p)
    {
        bool Hit(float x,float y,float w,float h)=>Rect(x,y,w,h).HasPoint(p);
        if(_panel is Panel.Hangar or Panel.Collection)
        {
            for(int row=0;row<4;row++)
            {
                int index=_page*4+row;
                if(index<_aircraft.Length && Hit(1240,245+row*95,490,86)) { Select(index); return; }
            }
            if(Hit(1240,635,130,75)) _page=(_page+PageCount-1)%PageCount;
            else if(Hit(1600,635,130,75)) _page=(_page+1)%PageCount;
        }
        else if(_panel==Panel.Modes)
        {
            for(int row=0;row<4;row++)
            {
                int index=_modePage*4+row;
                if(index<MobileGameModes.All.Length && Hit(1240,245+row*95,490,86))
                { _mode=MobileGameModes.All[index]; _panel=Panel.Home; return; }
            }
            if(Hit(1240,635,130,75) || Hit(1600,635,130,75)) _modePage=1-_modePage;
        }
        else if(_panel==Panel.Maps)
        {
            if(Hit(1240,255,490,160)) { UserSettings.SetMap(_mode,BattleMapId.Archipelago); _panel=Panel.Home; }
            else if(Hit(1240,440,490,160)) { UserSettings.SetMap(_mode,BattleMapId.Orbital); _panel=Panel.Home; }
        }
        else if(_panel==Panel.Settings)
        {
            if(Hit(1240,275,90,80)) UserSettings.SetMasterVolume(UserSettings.MasterVolume-0.1f);
            else if(Hit(1640,275,90,80)) UserSettings.SetMasterVolume(UserSettings.MasterVolume+0.1f);
            else if(Hit(1240,405,90,80)) UserSettings.SetCameraShakeScale(UserSettings.CameraShakeScale-0.1f);
            else if(Hit(1640,405,90,80)) UserSettings.SetCameraShakeScale(UserSettings.CameraShakeScale+0.1f);
            else if(Hit(1240,515,490,80)) UserSettings.SetInvertPitch(!UserSettings.InvertPitch);
            else if(Hit(1240,620,490,80)) UserSettings.SetReduceCameraEffects(!UserSettings.ReduceCameraEffects);
        }
        else if (_panel == Panel.Pilot && _signedIn != null && Hit(1240, 620, 490, 80))
        {
            ShowDeleteAccountConfirmation();
        }
    }

    private void ShowDeleteAccountConfirmation()
    {
        if (!MobilePlatform.OnlineEnabled || _deletingAccount) return;
        if (!IsInstanceValid(_deleteAccountDialog))
        {
            _deleteAccountDialog = new ConfirmationDialog
            {
                Title = "Xóa tài khoản SkyBattle",
                DialogText = "Tài khoản, chiến cơ đã mở khóa và tiến trình online sẽ bị xóa vĩnh viễn.",
                OkButtonText = "Xóa vĩnh viễn",
                CancelButtonText = "Hủy",
                Exclusive = true
            };
            AddChild(_deleteAccountDialog);
            _deleteAccountDialog.Confirmed += DeleteAccount;
        }
        bool previousMouseEmulation = Input.EmulateMouseFromTouch;
        Input.EmulateMouseFromTouch = true;
        void RestoreTouch()
        {
            if (_deleteAccountDialog!.Visible) return;
            Input.EmulateMouseFromTouch = previousMouseEmulation;
            _deleteAccountDialog.VisibilityChanged -= RestoreTouch;
        }
        _deleteAccountDialog!.VisibilityChanged += RestoreTouch;
        _deleteAccountDialog.PopupCentered(new Vector2I(620, 175));
    }

    private async void DeleteAccount()
    {
        if (_deletingAccount) return;
        _deletingAccount = true;
        _panel = Panel.Home;
        _onlineAlert = "Đang xóa tài khoản…";
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            string? error = await BackendEconomyClient.DeleteMobileAccountAsync(timeout.Token);
            if (!IsInstanceValid(this)) return;
            _onlineAlert = error ?? "Đã xóa tài khoản SkyBattle.";
            if (error == null || string.IsNullOrWhiteSpace(BackendEconomyClient.PlayerToken))
            {
                MobileMatchResume.Clear();
                _signedIn = null;
            }
        }
        catch (OperationCanceledException)
        {
            if (IsInstanceValid(this)) _onlineAlert = "Hết thời gian chờ xác nhận. Hãy kiểm tra lại tài khoản.";
        }
        finally { _deletingAccount = false; }
    }
    private void Launch()
    {
        _launching=true;
        _dragFinger=null;
        UserSettings.SetSelectedAircraft(Selected.ClassId);
        LaunchContext.SelectedMap=UserSettings.MapFor(_mode);
        LaunchContext.QueueOfflineMode(_mode);
        Callable.From(()=>LaunchContext.TransitionViaLoading(GetTree(),BattleMaps.ClientScene(LaunchContext.SelectedMap),
            "ĐANG CHUẨN BỊ CHUYẾN BAY...")).CallDeferred();
    }
    private void Text(float x,float y,string value,int size=28,Color? color=null,float width=0)
    {
        int font=Mathf.Max(1,Mathf.RoundToInt(size*_scale));
        if(width>0)
        {
            while(font>14*_scale && ThemeDB.FallbackFont.GetStringSize(value,fontSize:font).X>width*_scale) font--;
        }
        DrawString(ThemeDB.FallbackFont,_origin+new Vector2(x,y)*_scale,value,fontSize:font,modulate:color??_white);
    }
    // Angular panels and gold trim follow the desktop Nexus chrome.
    private void Button(float x,float y,float w,float h,string label,bool active=false,int size=29)
    {
        Rect2 r=Rect(x,y,w,h); float cut=14*_scale;
        Vector2[] points=[r.Position+new Vector2(cut,0),r.Position+new Vector2(r.Size.X-cut,0),
            new(r.End.X,r.Position.Y+cut),r.End-new Vector2(0,cut),r.End-new Vector2(cut,0),
            new(r.Position.X+cut,r.End.Y),new(r.Position.X,r.End.Y-cut),r.Position+new Vector2(0,cut)];
        DrawColoredPolygon(points,active?new Color(0.34f,0.22f,0.075f,0.95f):new Color(0.025f,0.05f,0.08f,0.92f));
        DrawPolyline([..points,points[0]],active?_gold:new Color("60778A"),active?2.5f:1.2f,true);
        int font=Mathf.Max(1,Mathf.RoundToInt(size*_scale));
        while(font>14*_scale && ThemeDB.FallbackFont.GetStringSize(label,fontSize:font).X>(w-30)*_scale) font--;
        float tw=ThemeDB.FallbackFont.GetStringSize(label,fontSize:font).X;
        DrawString(ThemeDB.FallbackFont,r.GetCenter()+new Vector2(-tw/2,font*0.32f),label,fontSize:font,modulate:active?_gold:_white);
    }
    public override void _Draw()
    {
        if(_surface==null) return;
        Vector2 At(float x,float y)=>_origin+new Vector2(x,y)*_scale;
        Vector2[] port=[At(-100,-50),At(430,-50),At(300,130),At(260,150),At(260,690),At(160,800),At(-100,920)];
        DrawColoredPolygon(port,new Color(0.018f,0.035f,0.06f,0.96f));
        DrawPolyline([port[1],port[2],port[3],port[4],port[5],port[6]],_gold,1.5f,true);
        DrawLine(At(320,815),At(650,815),_gold,2,true);
        DrawLine(At(1370,815),At(1740,815),_gold,2,true);
        Text(12,55,"DJX",54); Text(12,91,"DÈNG JIÉ XIÁNG",22,_gold); Text(12,124,"J TUONG",25,_gold);
        DrawTextureRect(_wordmark,Rect(650,-5,480,160),false);
        Button(1320,15,180,80,"⚙ CÀI ĐẶT",_panel==Panel.Settings,25);
        Button(1515,15,245,80,"✦ PHI CÔNG",_panel==Panel.Pilot,26);
        Text(1375,125,MobilePlatform.OnlineEnabled?"●  ONLINE + OFFLINE · iPHONE":"●  OFFLINE · iPHONE",23,_gold,380);
        Button(0,205,250,90,"⌂ SẢNH CHÍNH",_panel==Panel.Home);
        Button(0,315,250,90,"✦ HANGAR",_panel==Panel.Hangar);
        Button(0,425,250,90,"◇ HUẤN LUYỆN",_panel==Panel.Home && _mode==PendingLaunchMode.TrainingOffline);
        Button(0,535,250,90,"↗ BAY TỰ DO",_panel==Panel.Home && _mode==PendingLaunchMode.FreeFlight);
        Button(0,645,250,90,"▣ CỬA HÀNG",_panel==Panel.Collection);
        Button(0,745,250,75,"MỌI CHẾ ĐỘ  ›",_panel==Panel.Modes,25);
        float plateX=HasPanel?410:480, plateW=HasPanel?620:1060;
        DrawStyleBox(_surface,Rect(plateX,535,plateW,78));
        Text(plateX+25,566,Selected.DisplayName.ToUpperInvariant(),28,_gold,plateW-50);
        Text(plateX+25,597,HasPanel?$"Tốc độ {Selected.SpeedRating} · Hỏa lực {Selected.FirepowerRating} · Giáp {Selected.DefenseRating}":MobileGameModes.Name(_mode)+" · Kéo để xoay chiến cơ",22,_muted,plateW-50);
        Button(290,535,105,78,"◀"); Button(HasPanel?1055:1635,535,105,78,"▶");
        if(_previewPending!=null) Text(HasPanel?500:830,480,"ĐANG CHUẨN BỊ CHIẾN CƠ...",23,_gold);
        if(_onlineAlert.Length>0) Text(340,520,_onlineAlert,24,new Color("FF9D7D"),1350);
        if(HasPanel) DrawPanel();
        // A side panel owns the space above this row, so its touch targets never overlap map/mode buttons.
        Button(300,625,430,90,"◇ HUẤN LUYỆN",_mode==PendingLaunchMode.TrainingOffline);
        Button(750,625,430,90,MobilePlatform.OnlineEnabled?"◎ CHƠI ONLINE":"↗ BAY TỰ DO",!MobilePlatform.OnlineEnabled && _mode==PendingLaunchMode.FreeFlight);
        if(!HasPanel) Button(1200,625,540,90,"BẢN ĐỒ · "+(UserSettings.MapFor(_mode)==BattleMapId.Orbital?"VÀNH ĐAI":"QUẦN ĐẢO"),false,27);
        Button(680,730,660,88,_launching?"ĐANG TẢI...":"❯❯  VÀO TRẬN",true,40);
    }
    private void DrawPanel()
    {
        DrawStyleBox(_surface,Rect(1210,145,550,580));
        string title=_panel switch { Panel.Hangar=>"HANGAR",Panel.Collection=>"CỬA HÀNG",Panel.Maps=>"CHỌN BẢN ĐỒ",Panel.Settings=>"CÀI ĐẶT",Panel.Modes=>"CHẾ ĐỘ OFFLINE",_=>"PHI CÔNG" };
        Text(1240,205,title,32,_gold,375);
        Button(1640,165,90,70,"×",false,32);
        if(_panel is Panel.Hangar or Panel.Collection)
        {
            for(int row=0;row<4;row++)
            {
                int index=_page*4+row;
                if(index>=_aircraft.Length) break;
                Button(1240,245+row*95,490,86,_aircraft[index].DisplayName,index==_selected,29);
            }
            Button(1240,635,130,75,"◀"); Button(1600,635,130,75,"▶");
            Text(1400,680,$"{_page+1} / {PageCount} · BAY THỬ",25,_muted);
        }
        else if(_panel==Panel.Modes)
        {
            for(int row=0;row<4;row++)
            {
                int index=_modePage*4+row;
                if(index>=MobileGameModes.All.Length) break;
                var mode=MobileGameModes.All[index];
                Button(1240,245+row*95,490,86,MobileGameModes.Name(mode),mode==_mode,29);
            }
            Button(1240,635,130,75,"◀"); Button(1600,635,130,75,"▶");
            Text(1420,680,$"{_modePage+1} / 2",25,_muted);
        }
        else if(_panel==Panel.Maps)
        {
            bool orbital=UserSettings.MapFor(_mode)==BattleMapId.Orbital;
            Button(1240,255,490,160,"01 · QUẦN ĐẢO",!orbital,35);
            Button(1240,440,490,160,"02 · VÀNH ĐAI HẮC THẠCH",orbital,30);
            Text(1240,665,"Áp dụng cho chế độ đang chọn",25,_muted,490);
        }
        else if(_panel==Panel.Settings)
        {
            Text(1240,260,"ÂM LƯỢNG",26,_muted);
            Button(1240,275,90,80,"−"); Button(1640,275,90,80,"+"); Text(1420,330,$"{UserSettings.MasterVolume*100:0}%",31,_gold);
            Text(1240,390,"RUNG CAMERA",26,_muted);
            Button(1240,405,90,80,"−"); Button(1640,405,90,80,"+"); Text(1420,460,$"{UserSettings.CameraShakeScale*100:0}%",31,_gold);
            Button(1240,515,490,80,"ĐẢO TRỤC DỌC · "+(UserSettings.InvertPitch?"BẬT":"TẮT"),UserSettings.InvertPitch,27);
            Button(1240,620,490,80,"GIẢM CHUYỂN ĐỘNG · "+(UserSettings.ReduceCameraEffects?"BẬT":"TẮT"),UserSettings.ReduceCameraEffects,24);
        }
        else
        {
            Text(1240,285,_signedIn?.Player.Callsign??"J TUONG",40,_gold,490);
            Text(1240,345,"SKYBATTLE NEXUS",28);
            Text(1240,410,_signedIn?.Google.Email??"Phi công offline",28,_muted,490);
            Text(1240,475,$"{_aircraft.Length} chiến cơ · 2 bản đồ",28);
            Text(1240,540,"Joystick trái + vuốt phải để lái",25,_muted,490);
            if (MobilePlatform.OnlineEnabled && _signedIn != null)
                Button(1240,620,490,80,"XÓA TÀI KHOẢN",false,25);
            else
            {
                Text(1240,600,"Giữ BẮN · Khóa rồi ROCKET",25,_muted,490);
                Text(1240,660,"DỪNG → VỀ SẢNH để đổi máy bay",24,_muted,490);
            }
        }
    }
}
