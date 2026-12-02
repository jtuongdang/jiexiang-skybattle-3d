using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private ColorRect? _paymentOverlay;
    private VBoxContainer? _paymentOrders;
    private Label? _paymentDetail;
    private Label? _paymentNotice;
    private Label? _paymentChat;
    private TextureRect? _paymentQr;
    private TextEdit? _paymentMessage;
    private Button? _paymentReport;
    private Button? _paymentReceipt;
    private Button? _paymentSupport;
    private Button? _paymentUnreadButton;
    private int _paymentIdlePolls;
    private string _paymentSelected = "";
    private string _paymentQrOrder = "";
    private string _paymentLastStatus = "";
    private bool _paymentBusy;
    private bool _paymentPolling;
    private readonly Dictionary<string,string> _paymentCreateKeys = new();
    private string _paymentMessageKey = Guid.NewGuid().ToString("N");
    private int _paymentGeneration;
    private readonly Dictionary<string,PaymentOrderInfo> _paymentHistoryCache = new();
    private bool _paymentHasMore = true;
    private string _paymentHistoryAccount = "";

    private void ResetPaymentAccount()
    {
        string account=BackendEconomyClient.PlayerToken;
        if(account==_paymentHistoryAccount) return;
        _paymentHistoryAccount=account;
        _paymentHistoryCache.Clear();
        _paymentSelected="";
        _paymentQrOrder="";
        _paymentLastStatus="";
        _paymentCreateKeys.Clear();
        _paymentGeneration++;
        _paymentHasMore=true;
        _paymentOverlay?.Hide();
        _paymentReport?.Hide();
        _paymentReceipt?.Hide();
        if(_paymentMessage!=null) _paymentMessage.Text="";
        if(_paymentUnreadButton!=null) _paymentUnreadButton.Text="Hỗ trợ nạp";
        if(_paymentNotice!=null) _paymentNotice.Text="Chọn đơn nạp để xem QR, xác nhận và liên hệ hỗ trợ.";
        if(_paymentDetail!=null) _paymentDetail.Text="";
        if(_paymentChat!=null) _paymentChat.Text="";
        if(_paymentQr!=null) { _paymentQr.Texture=null; _paymentQr.Hide(); }
        if(_paymentOrders!=null)
            foreach(Node child in _paymentOrders.GetChildren()) { _paymentOrders.RemoveChild(child); child.QueueFree(); }
    }

    private void BuildPaymentHistory(Control root)
    {
        _paymentOverlay = new ColorRect { Name="PaymentHistoryOverlay",Color=new Color(0.01f,0.025f,0.05f,.96f),
            Visible=false,MouseFilter=Control.MouseFilterEnum.Stop };
        _paymentOverlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(_paymentOverlay);
        var margin=new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach(string side in new[]{"left","right","top","bottom"}) margin.AddThemeConstantOverride("margin_"+side,32);
        _paymentOverlay.AddChild(margin);
        var box=new VBoxContainer(); margin.AddChild(box);
        var header=new HBoxContainer(); box.AddChild(header);
        var title=CreateHeading("Lịch sử nạp & Hỗ trợ",24,Colors.White);
        title.SizeFlagsHorizontal=Control.SizeFlags.ExpandFill; header.AddChild(title);
        var close=CreateStyledButton("Đóng",false,36);
        close.Pressed+=()=> { _paymentOverlay.Hide(); _paymentGeneration++; };
        header.AddChild(close);
        _paymentNotice=CreateTextLabel("Chọn đơn nạp để xem QR, xác nhận và liên hệ hỗ trợ.",15,new Color("FFD46A"));
        _paymentNotice.AutowrapMode=TextServer.AutowrapMode.WordSmart; box.AddChild(_paymentNotice);
        var split=new HBoxContainer {SizeFlagsVertical=Control.SizeFlags.ExpandFill};
        split.AddThemeConstantOverride("separation",24); box.AddChild(split);
        var left=new ScrollContainer {CustomMinimumSize=new Vector2(280,0),
            HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        split.AddChild(left);
        _paymentOrders=new VBoxContainer {SizeFlagsHorizontal=Control.SizeFlags.ExpandFill}; left.AddChild(_paymentOrders);
        var scroll=new ScrollContainer {SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        split.AddChild(scroll);
        var detail=new VBoxContainer {SizeFlagsHorizontal=Control.SizeFlags.ExpandFill}; detail.AddThemeConstantOverride("separation",12); scroll.AddChild(detail);
        _paymentDetail=CreateTextLabel("",16,Colors.White);
        _paymentDetail.AutowrapMode=TextServer.AutowrapMode.WordSmart; detail.AddChild(_paymentDetail);
        _paymentQr=new TextureRect {CustomMinimumSize=new Vector2(240,240),ExpandMode=TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode=TextureRect.StretchModeEnum.KeepAspectCentered,Visible=false};
        detail.AddChild(_paymentQr);
        _paymentReport=CreateStyledButton("Tôi đã chuyển tiền",true,44);
        _paymentReport.Hide();
        _paymentReport.Pressed+=async()=>await PaymentAction(async()=>
        {
            string id=_paymentSelected;
            await BackendEconomyClient.ReportPaymentAsync(id,_accountLifetime.Token);
            await RefreshPaymentThread(id);
            _paymentNotice.Text="Đã gửi yêu cầu xác nhận thanh toán. Nếu sau 10 phút số dư chưa cập nhật, hãy bấm Liên hệ hỗ trợ. Mã đơn được đính kèm tự động.";
        });
        detail.AddChild(_paymentReport);
        _paymentReceipt=CreateStyledButton("Tải biên nhận PDF",false,40);
        _paymentReceipt.Hide();
        _paymentReceipt.Pressed+=async()=>await PaymentAction(async()=>
        {
            string id=_paymentSelected;
            byte[] pdf=await BackendEconomyClient.PaymentDocumentAsync(id,true,_accountLifetime.Token);
            string folder="user://payment-receipts";
            DirAccess.MakeDirRecursiveAbsolute(folder);
            string path=folder+"/"+id+".pdf";
            using(var file=Godot.FileAccess.Open(path,Godot.FileAccess.ModeFlags.Write)) file.StoreBuffer(pdf);
            OS.ShellOpen(ProjectSettings.GlobalizePath(path));
        });
        detail.AddChild(_paymentReceipt);
        _paymentSupport=CreateStyledButton("Phản hồi / Liên hệ hỗ trợ",false,40);
        _paymentSupport.Pressed+=()=>_paymentMessage?.GrabFocus();
        detail.AddChild(_paymentSupport);
        _paymentChat=CreateTextLabel("",15,new Color("B8D4F0"));
        _paymentChat.AutowrapMode=TextServer.AutowrapMode.WordSmart; detail.AddChild(_paymentChat);
        _paymentMessage=new TextEdit {CustomMinimumSize=new Vector2(0,100),PlaceholderText="Nhắn cho Admin về đơn này…",
            WrapMode=TextEdit.LineWrappingMode.Boundary};
        detail.AddChild(_paymentMessage);
        var send=CreateStyledButton("Gửi hỗ trợ",true,42);
        send.Pressed+=async()=>await PaymentAction(async()=>
        {
            if(string.IsNullOrWhiteSpace(_paymentSelected)) throw new InvalidOperationException("Hãy chọn đơn nạp trước.");
            string id=_paymentSelected,text=_paymentMessage.Text.Trim();
            if(text.Length is <1 or >2000) throw new InvalidOperationException("Tin nhắn cần từ 1 đến 2.000 ký tự.");
            await BackendEconomyClient.SendPaymentMessageAsync(id,text,_paymentMessageKey,_accountLifetime.Token);
            _paymentMessageKey=Guid.NewGuid().ToString("N");
            if(_paymentSelected==id) _paymentMessage.Text="";
            await RefreshPaymentThread(id);
        });
        detail.AddChild(send);
        var timer=new Timer {WaitTime=5,Autostart=true};
        timer.Timeout+=async()=>await PollPaymentHistory();
        root.AddChild(timer);
    }

    private async Task PaymentAction(Func<Task> operation)
    {
        if(_paymentBusy) return;
        _paymentBusy=true;
        try { await operation(); }
        catch(OperationCanceledException)
        {
            if(!_accountLifetime.IsCancellationRequested && IsInsideTree() && _paymentNotice!=null)
                _paymentNotice.Text="Kết nối quá thời gian chờ. Hãy tải lại đơn trước khi thử lại.";
        }
        catch(Exception error) when(error is not OperationCanceledException)
        {
            if(IsInsideTree() && _paymentNotice!=null) _paymentNotice.Text=error is InvalidOperationException?error.Message:"Chưa kết nối được dịch vụ nạp. Hãy thử lại.";
        }
        finally { _paymentBusy=false; }
    }

    private async Task OpenPaymentHistory(string? selected=null)
    {
        if(_paymentOverlay==null) return;
        ResetPaymentAccount();
        _paymentOverlay.Show();
        if(selected!=null) { _paymentSelected=selected; _paymentGeneration++; }
        await PaymentAction(async()=>
        {
            string account=BackendEconomyClient.PlayerToken;
            var orders=await BackendEconomyClient.PaymentOrdersAsync(_accountLifetime.Token);
            if(!IsInsideTree() || account!=BackendEconomyClient.PlayerToken) return;
            RenderPaymentOrders(orders);
            if(_paymentSelected.Length==0 && orders.Length>0) _paymentSelected=orders[0].Details.OrderId;
            if(_paymentSelected.Length>0) await RefreshPaymentThread(_paymentSelected);
        });
    }

    private void RenderPaymentOrders(PaymentOrderInfo[] orders,bool older=false)
    {
        if(_paymentOrders==null) return;
        foreach(var order in orders) _paymentHistoryCache[order.Details.OrderId]=order;
        if(older || _paymentHistoryCache.Count<=100) _paymentHasMore=orders.Length==100;
        var loaded=_paymentHistoryCache.Values.OrderByDescending(order=>order.Details.CreatedAtUtc,StringComparer.Ordinal)
            .ThenByDescending(order=>order.Details.OrderId,StringComparer.Ordinal).ToArray();
        foreach(Node child in _paymentOrders.GetChildren()) { _paymentOrders.RemoveChild(child); child.QueueFree(); }
        foreach(var order in loaded)
        {
            string id=order.Details.OrderId;
            var button=CreateStyledButton(order.Details.Pack.Name+"\n"+PaymentStatus(order.Status)+
                (order.UnreadMessages>0?" · Tin mới":"")+"\n"+id,false,88);
            button.ClipText=true;
            button.TextOverrunBehavior=TextServer.OverrunBehavior.TrimEllipsis;
            button.TooltipText=id;
            button.Pressed+=async()=>
            {
                _paymentSelected=id; _paymentGeneration++; _paymentMessageKey=Guid.NewGuid().ToString("N");
                if(_paymentMessage!=null) _paymentMessage.Text="";
                await PaymentAction(()=>RefreshPaymentThread(id));
            };
            _paymentOrders.AddChild(button);
        }
        if(_paymentHasMore && loaded.Length>0)
        {
            var more=CreateStyledButton("Tải đơn cũ hơn",false,42);
            more.Pressed+=async()=>await PaymentAction(async()=>
            {
                string account=BackendEconomyClient.PlayerToken;
                var page=await BackendEconomyClient.PaymentOrdersAsync(_accountLifetime.Token,loaded[^1].Details.OrderId);
                if(IsInsideTree() && account==BackendEconomyClient.PlayerToken) RenderPaymentOrders(page,true);
            });
            _paymentOrders.AddChild(more);
        }
    }

    private static string PaymentStatus(string status)=>status switch {
        "Pending"=>"Chờ chuyển tiền","Reported"=>"Chờ xác nhận","Approved"=>"Nạp thành công",
        "Rejected"=>"Đã từ chối","Expired"=>"Quá hạn chuyển",_=>status };

    private async Task RefreshPaymentThread(string id)
    {
        int generation=_paymentGeneration;
        string account=BackendEconomyClient.PlayerToken;
        var thread=await BackendEconomyClient.PaymentThreadAsync(id,_accountLifetime.Token);
        if(!IsInsideTree() || account!=BackendEconomyClient.PlayerToken || generation!=_paymentGeneration || id!=_paymentSelected) return;
        var order=thread.Order; var d=order.Details;
        _paymentDetail!.Text=PaymentStatus(order.Status)+"\n"+d.OrderId+"\n"+
            d.Pack.AmountVnd.ToString("N0")+" VNĐ · "+d.Pack.Diamonds+" kim cương + "+d.Pack.BonusDiamonds+" thưởng\n"+
            d.Payee.BankName+" · "+d.Payee.AccountNumber+"\n"+d.Payee.AccountName+"\n"+
            "Nội dung chuyển khoản: "+d.TransferCode+"\n"+
            (order.ReportedAtUtc!=null?"Đã báo chuyển tiền. "+(order.SupportSuggested?"Đã quá 10 phút, hãy liên hệ hỗ trợ.":"Vui lòng chờ Admin đối chiếu."):"Chuyển đúng số tiền và nội dung trước "+DateTimeOffset.Parse(d.ExpiresAtUtc).ToLocalTime().ToString("HH:mm"))+
            (order.ReviewReason!=null?"\nAdmin: "+order.ReviewReason:"");
        _paymentReport!.Visible=order.Status is "Pending" or "Expired";
        _paymentReceipt!.Visible=order.Status=="Approved";
        _paymentSupport!.Text=order.SupportSuggested?"Quá 10 phút · Liên hệ hỗ trợ":"Phản hồi / Liên hệ hỗ trợ";
        _paymentChat!.Text=string.Join("\n\n",thread.Messages.Select(m=>(m.Role=="Admin"?"Admin":"Bạn")+" · "+
            DateTimeOffset.Parse(m.CreatedAtUtc).ToLocalTime().ToString("HH:mm dd/MM")+"\n"+m.Text));
        _paymentQr!.Visible=order.Status is "Pending" or "Reported";
        if(_paymentQr.Visible && _paymentQrOrder!=id)
        {
            _paymentQr.Texture=null;
            _paymentQr.Hide();
            byte[] png=await BackendEconomyClient.PaymentDocumentAsync(id,false,_accountLifetime.Token);
            if(account!=BackendEconomyClient.PlayerToken || generation!=_paymentGeneration || id!=_paymentSelected || !IsInsideTree()) return;
            var image=new Image();
            if(image.LoadPngFromBuffer(png)!=Error.Ok) throw new InvalidOperationException("Chưa đọc được mã QR.");
            _paymentQr.Texture=ImageTexture.CreateFromImage(image); _paymentQrOrder=id;
            _paymentQr.Show();
        }
        if(order.Status=="Approved" && _paymentLastStatus!="Approved")
        {
            _paymentNotice!.Text=order.EmailStatus=="Unavailable"
                ? "Nạp thành công. Cảm ơn bạn! Tải biên nhận PDF ngay trong đơn. Tài khoản này chưa có email đã xác minh để nhận thư."
                : "Nạp thành công. Cảm ơn bạn! Biên nhận được lưu trong đơn và xếp hàng gửi email tới địa chỉ đã xác minh.";
            await RefreshBackendEconomyAsync();
        }
        _paymentLastStatus=order.Status;
    }

    private async Task PollPaymentHistory()
    {
        ResetPaymentAccount();
        if(_paymentPolling || _paymentBusy || string.IsNullOrWhiteSpace(BackendEconomyClient.PlayerToken)) return;
        bool visible = _paymentOverlay?.IsVisibleInTree()==true;
        if(!visible && ++_paymentIdlePolls % 3 != 0) return;
        _paymentPolling=true;
        try
        {
            string account=BackendEconomyClient.PlayerToken;
            var orders=await BackendEconomyClient.PaymentOrdersAsync(_accountLifetime.Token);
            if(!IsInsideTree() || account!=BackendEconomyClient.PlayerToken) return;
            int unread = orders.Sum(order => order.UnreadMessages);
            if(_paymentUnreadButton!=null)
                _paymentUnreadButton.Text=unread>0 ? $"Hỗ trợ · {unread} tin mới" : "Hỗ trợ nạp";
            if(!visible || _paymentOverlay?.IsVisibleInTree()!=true) return;
            RenderPaymentOrders(orders);
            if(_paymentSelected.Length>0) await RefreshPaymentThread(_paymentSelected);
        }
        catch(OperationCanceledException)
        {
            if(!_accountLifetime.IsCancellationRequested && IsInsideTree() && _paymentNotice!=null)
                _paymentNotice.Text="Kết nối quá thời gian chờ. Đơn và tin nhắn đã gửi vẫn được lưu.";
        }
        catch(Exception error) when(error is not OperationCanceledException)
        {
            if(IsInsideTree() && _paymentNotice!=null) _paymentNotice.Text="Đang chờ kết nối. Đơn và tin nhắn của bạn đã được lưu.";
        }
        finally { _paymentPolling=false; }
    }

    private async Task CreatePaymentOrder(PaymentPackInfo pack)
    {
        ResetPaymentAccount();
        _paymentOverlay?.Show();
        await PaymentAction(async()=>
        {
            string account=BackendEconomyClient.PlayerToken;
            if(!_paymentCreateKeys.TryGetValue(pack.Id,out string? key)) _paymentCreateKeys[pack.Id]=key=Guid.NewGuid().ToString("N");
            var order=await BackendEconomyClient.CreatePaymentAsync(pack.Id,key,_accountLifetime.Token);
            if(!IsInsideTree() || account!=BackendEconomyClient.PlayerToken) return;
            _paymentSelected=order.Details.OrderId; _paymentGeneration++;
            _paymentCreateKeys.Remove(pack.Id);
            _paymentLastStatus="";
            var orders=await BackendEconomyClient.PaymentOrdersAsync(_accountLifetime.Token);
            if(!IsInsideTree() || account!=BackendEconomyClient.PlayerToken) return;
            RenderPaymentOrders(orders);
            await RefreshPaymentThread(_paymentSelected);
        });
    }
}
