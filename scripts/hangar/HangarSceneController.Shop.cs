using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private enum ShopFilter { All, ForSale, Owned, Special }
    private sealed record ShopPurchase(AircraftClassId ClassId, int Price, string Key);
    private sealed record ShopRow(Button Button, Label Name, Label Status);

    private static readonly Color ShopGold = new("E5C677");
    private readonly Dictionary<AircraftClassId, ShopRow> _shopRows = new();
    private readonly Dictionary<AircraftClassId, ShopPurchase> _shopPending = new();
    private AircraftClassId _shopPreviewClass;
    private ShopPurchase? _shopConfirmation;
    private bool _shopRefreshing;
    private bool _shopCatalogReady;
    private VBoxContainer? _shopPanel;
    private Button? _navShopButton;
    private OptionButton? _shopFilter;
    private Button? _shopRefresh;
    private Button? _shopAction;
    private Label? _shopWallet;
    private Label? _shopName;
    private Label? _shopAvailability;
    private Label? _shopPrice;
    private Label? _shopEmpty;
    private Label? _shopNotice;
    private HBoxContainer? _shopConfirmRow;
    private Label? _shopConfirmText;

    private AircraftClassId ShowcaseAircraft => CurrentTab == HangarPanelTab.AircraftShop
        ? _shopPreviewClass : UserSettings.SelectedAircraft;

    private void OpenAircraftShop()
    {
        if (CurrentTab == HangarPanelTab.AircraftShop)
        {
            _navShopButton?.SetPressedNoSignal(true);
            return;
        }

        _shopPreviewClass = UserSettings.SelectedAircraft;
        _shopCatalogReady = false;
        PlayUiTone(_clickTone, -8.0f);
        ShowTab(HangarPanelTab.AircraftShop);
        _ = ReloadAircraftShopAsync();
    }

    private void BuildAircraftShop(Control parent)
    {
        var panel = new VBoxContainer { Name = "AircraftShop", Visible = false };
        panel.AddThemeConstantOverride("separation", 11);
        _shopPanel = panel;
        parent.AddChild(panel);

        panel.AddChild(CreateHeading("Cửa hàng máy bay", 29, Foreground));
        var walletRow = new HBoxContainer();
        walletRow.AddThemeConstantOverride("separation", 8);
        _shopWallet = CreateHeading("Ví xu  ·  —", 16, ShopGold);
        _shopWallet.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _shopWallet.VerticalAlignment = VerticalAlignment.Center;
        walletRow.AddChild(_shopWallet);
        _shopRefresh = CreateStyledButton("Làm mới", primary: false, minHeight: 34);
        _shopRefresh.Pressed += () => _ = ReloadAircraftShopAsync();
        walletRow.AddChild(_shopRefresh);
        panel.AddChild(walletRow);

        var detail = new PanelContainer();
        detail.AddThemeStyleboxOverride("panel", CreateSurface(new Color("192630"), new Color("496575"), 9, 12));
        var detailContent = new VBoxContainer();
        detailContent.AddThemeConstantOverride("separation", 6);
        detail.AddChild(detailContent);
        panel.AddChild(detail);

        _shopAvailability = CreateTextLabel(string.Empty, 13, Muted);
        detailContent.AddChild(_shopAvailability);
        _shopName = CreateHeading(string.Empty, 21, Foreground);
        _shopName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailContent.AddChild(_shopName);
        _shopPrice = CreateTextLabel(string.Empty, 15, ShopGold);
        _shopPrice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailContent.AddChild(_shopPrice);

        _shopAction = CreateStyledButton("Mua bằng xu", primary: true, minHeight: 41);
        _shopAction.Name = "BtnShopPurchase";
        _shopAction.Pressed += OnShopAction;
        detailContent.AddChild(_shopAction);

        _shopConfirmText = CreateTextLabel(string.Empty, 14, Foreground);
        _shopConfirmText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailContent.AddChild(_shopConfirmText);
        _shopConfirmRow = new HBoxContainer();
        _shopConfirmRow.AddThemeConstantOverride("separation", 8);
        var cancel = CreateStyledButton("Hủy", primary: false, minHeight: 40);
        cancel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        cancel.Pressed += () =>
        {
            _shopConfirmation = null;
            RefreshAircraftShop();
            DeferSafeGrabFocus(_shopAction);
        };
        _shopConfirmRow.AddChild(cancel);

        var confirm = CreateStyledButton("Xác nhận mua", primary: true, minHeight: 40);
        confirm.Name = "BtnShopConfirmPurchase";
        confirm.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        confirm.Pressed += () =>
        {
            if (_shopConfirmation is { } request) _ = PurchaseFromShopAsync(request);
        };
        _shopConfirmRow.AddChild(confirm);
        detailContent.AddChild(_shopConfirmRow);

        _shopNotice = CreateTextLabel(string.Empty, 14, Muted);
        _shopNotice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        panel.AddChild(_shopNotice);

        _shopFilter = new OptionButton { Name = "AircraftShopFilter", CustomMinimumSize = new Vector2(0, 35) };
        ApplyControlFocusTheme(_shopFilter);
        _shopFilter.AddThemeStyleboxOverride("normal", CreateSurface(new Color("19232D"), Border, 8, 8));
        _shopFilter.AddItem("Tất cả máy bay", (int)ShopFilter.All);
        _shopFilter.AddItem("Đang bán", (int)ShopFilter.ForSale);
        _shopFilter.AddItem("Đã sở hữu", (int)ShopFilter.Owned);
        _shopFilter.AddItem("Phiên bản đặc biệt", (int)ShopFilter.Special);
        _shopFilter.Select(0);
        _shopFilter.ItemSelected += _ => RefreshAircraftShop();
        panel.AddChild(_shopFilter);

        _shopEmpty = CreateTextLabel("Không có máy bay trong mục này.", 14, Muted);
        panel.AddChild(_shopEmpty);
        foreach (var spec in AircraftCatalog.All)
        {
            var row = CreateStyledButton(string.Empty, primary: false, minHeight: 42);
            row.Name = $"ShopAircraft{spec.ClassId}";
            row.ToggleMode = true;
            panel.AddChild(row);
            var rowLayout = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddChild(rowLayout);
            rowLayout.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            rowLayout.OffsetLeft = 10;
            rowLayout.OffsetRight = -10;
            rowLayout.AddThemeConstantOverride("separation", 6);
            var name = CreateTextLabel(spec.DisplayName, 15, Foreground);
            name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            rowLayout.AddChild(name);
            var status = CreateTextLabel(string.Empty, 13, Muted);
            status.VerticalAlignment = VerticalAlignment.Center;
            rowLayout.AddChild(status);
            _shopRows.Add(spec.ClassId, new ShopRow(row, name, status));
            row.Pressed += () =>
            {
                _shopPreviewClass = spec.ClassId;
                _shopConfirmation = null;
                PlayUiTone(_clickTone, -8.0f);
                RefreshSelectedAircraftShowcase();
                DeferSafeGrabFocus(_shopAction);
            };
        }
    }

    private async Task ReloadAircraftShopAsync()
    {
        if (_shopRefreshing || _unlockInFlight) return;
        _shopRefreshing = true;
        _shopConfirmation = null;
        SetShopNotice("Đang cập nhật danh mục và ví xu…");
        RefreshAircraftShop();

        bool ok = await RefreshBackendEconomyAsync();
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        _shopRefreshing = false;
        _shopCatalogReady = ok;
        SetShopNotice(ok ? string.Empty : "Chưa cập nhật được cửa hàng. Bấm Làm mới để thử lại.", isError: !ok);
        RefreshAircraftShop();
    }

    private HangarAircraftMeta? ShopMeta(AircraftClassId classId)
        => _economySnapshot?.ByClass.GetValueOrDefault(classId);

    private void RefreshAircraftShop()
    {
        if (_shopPanel is null || CurrentTab != HangarPanelTab.AircraftShop) return;

        var selected = AircraftCatalog.Get(_shopPreviewClass);
        HangarAircraftMeta? meta = ShopMeta(_shopPreviewClass);
        _shopWallet!.Text = _economySnapshot == null ? "Ví xu  ·  —" : $"Ví xu  ·  {CoinBalance:N0}";
        _shopName!.Text = selected.DisplayName;
        _shopRefresh!.Disabled = _shopRefreshing || _unlockInFlight;
        _shopAvailability!.Text = meta switch
        {
            { AcquisitionMode: "Free" } => "MIỄN PHÍ",
            { IsOwned: true } => "ĐÃ SỞ HỮU",
            { AcquisitionMode: "Coins" } => "ĐANG BÁN",
            { AcquisitionMode: "AdminGrantOnly" } => "PHIÊN BẢN ĐẶC BIỆT",
            _ => "CHƯA ĐỒNG BỘ"
        };

        bool owned = meta?.IsOwned == true;
        bool canPurchase = meta is { IsOwned: false, AcquisitionMode: "Coins" or "Free" };
        bool retry = _shopPending.ContainsKey(_shopPreviewClass);
        bool confirming = _shopConfirmation != null;
        _shopPrice!.Text = GetShopPriceText(meta);
        _shopAction!.Visible = !confirming;
        _shopAction.Disabled = _unlockInFlight || _shopRefreshing ||
            (owned ? UserSettings.SelectedAircraft == _shopPreviewClass : !canPurchase || !_shopCatalogReady || (!retry && CoinBalance < meta!.CoinPrice));
        _shopAction.Text = GetShopActionText(meta, retry);
        _shopConfirmRow!.Visible = confirming;
        _shopConfirmText!.Visible = confirming;
        if (_shopConfirmation is { } confirmation)
        {
            _shopConfirmText.Text = confirmation.Price == 0
                ? $"Nhận {selected.DisplayName} miễn phí?"
                : $"Mua {selected.DisplayName} với {confirmation.Price:N0} xu?";
        }

        ShopFilter filter = (ShopFilter)_shopFilter!.GetSelectedId();
        int visibleCount = 0;
        foreach (var (id, row) in _shopRows)
        {
            var item = ShopMeta(id);
            row.Button.Visible = filter switch
            {
                ShopFilter.ForSale => item is { IsOwned: false, AcquisitionMode: "Coins" or "Free" },
                ShopFilter.Owned => item?.IsOwned == true,
                ShopFilter.Special => item?.AcquisitionMode == "AdminGrantOnly",
                _ => true
            };
            if (row.Button.Visible) visibleCount++;
            row.Button.SetPressedNoSignal(id == _shopPreviewClass);
            row.Button.Disabled = _unlockInFlight;
            row.Name.AddThemeColorOverride("font_color", id == _shopPreviewClass ? Accent : Foreground);
            row.Status.Text = item switch
            {
                { AcquisitionMode: "Free" } => "Miễn phí",
                { IsOwned: true } => "Đã sở hữu",
                { AcquisitionMode: "Coins" } => $"{item.CoinPrice:N0} xu",
                { AcquisitionMode: "AdminGrantOnly" } => "Cấp riêng",
                _ => "—"
            };
        }
        _shopEmpty!.Visible = visibleCount == 0;
    }

    private string GetShopPriceText(HangarAircraftMeta? meta)
    {
        if (meta == null) return "Làm mới cửa hàng để xem giá và quyền sở hữu.";
        if (meta.AcquisitionMode == "Free") return "Có sẵn miễn phí trong kho máy bay.";
        if (meta.IsOwned) return "Có sẵn trong kho máy bay của bạn.";
        if (meta.AcquisitionMode == "AdminGrantOnly") return "Máy bay này do quản trị viên cấp.";
        int missing = Math.Max(0, meta.CoinPrice - CoinBalance);
        return missing > 0 ? $"Giá: {meta.CoinPrice:N0} xu  ·  Còn thiếu {missing:N0} xu" : $"Giá: {meta.CoinPrice:N0} xu";
    }

    private string GetShopActionText(HangarAircraftMeta? meta, bool retry)
    {
        if (_unlockInFlight) return "Đang xử lý giao dịch…";
        if (meta == null) return "Chưa cập nhật danh mục";
        if (meta.IsOwned) return UserSettings.SelectedAircraft == _shopPreviewClass ? "Đang dùng" : "Dùng máy bay này";
        if (meta.AcquisitionMode == "AdminGrantOnly") return "Cấp riêng";
        if (retry) return "Thử lại giao dịch";
        if (CoinBalance < meta.CoinPrice) return "Chưa đủ xu";
        return meta.AcquisitionMode == "Free" ? "Nhận miễn phí" : $"Mua · {meta.CoinPrice:N0} xu";
    }

    private void OnShopAction()
    {
        HangarAircraftMeta? meta = ShopMeta(_shopPreviewClass);
        if (_unlockInFlight || _shopRefreshing || meta == null) return;
        if (meta.IsOwned)
        {
            SelectAircraft(_shopPreviewClass);
            ShowTab(HangarPanelTab.ModeSelect);
            return;
        }
        if (!_shopCatalogReady || meta.AcquisitionMode is not ("Coins" or "Free")) return;
        if (_shopPending.TryGetValue(_shopPreviewClass, out var retry))
        {
            _ = PurchaseFromShopAsync(retry);
            return;
        }
        if (CoinBalance < meta.CoinPrice) return;

        _shopConfirmation = new ShopPurchase(_shopPreviewClass, meta.CoinPrice, Guid.NewGuid().ToString("N"));
        SetShopNotice(string.Empty);
        RefreshAircraftShop();
        DeferSafeGrabFocus(_shopConfirmRow!.GetChild<Button>(0));
    }

    private async Task PurchaseFromShopAsync(ShopPurchase request)
    {
        if (_unlockInFlight || _shopRefreshing || !_shopCatalogReady) return;
        _shopConfirmation = null;
        _shopPending[request.ClassId] = request;
        SetShopNotice("Đang xác nhận giao dịch…");

        UnlockAttemptResult result = await UnlockAircraftAsync(request.ClassId, request.Key, request.Price);
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        if (!result.NetworkError) _shopPending.Remove(request.ClassId);
        string message = result.Message;
        if (result.Ok && !_shopCatalogReady)
            message += " Làm mới để cập nhật kho và số dư.";
        else if (result.Ok && ShopMeta(request.ClassId)?.IsOwned == true)
            SelectAircraft(request.ClassId);
        SetShopNotice(message, isError: !result.Ok);
        RefreshAircraftShop();
        if (CurrentTab == HangarPanelTab.AircraftShop) DeferSafeGrabFocus(_shopAction);
    }

    private void SetShopNotice(string text, bool isError = false)
    {
        if (_shopNotice == null) return;
        _shopNotice.Text = text;
        _shopNotice.Visible = text.Length > 0;
        _shopNotice.AddThemeColorOverride("font_color", isError ? new Color("FFA08A") : Accent);
    }
}
