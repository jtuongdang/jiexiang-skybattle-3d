using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.UI;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private enum ShopFilter { All, ForSale, Owned, Special }
    private sealed record ShopPurchase(AircraftClassId ClassId, int Price, string Key, bool UseDiamonds = false);
    private sealed record ShopRow(Button Button, Label Name, Label Status);
    private sealed record ShopCarouselCard(Button Button, TextureRect Thumb, Label Name, Label Price);

    private static readonly Color ShopGold = new("E5C677");
    private readonly Dictionary<AircraftClassId, ShopRow> _shopRows = new();
    private readonly Dictionary<AircraftClassId, ShopCarouselCard> _shopCards = new();
    private readonly Dictionary<AircraftClassId, ShopPurchase> _shopPending = new();
    private AircraftClassId _shopPreviewClass;
    private ShopPurchase? _shopConfirmation;
    private bool _shopRefreshing;
    private bool _shopCatalogReady;
    private VBoxContainer? _shopPanel;
    private Control? _shopCarouselDock;
    private ScrollContainer? _shopCarouselScroll;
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
        panel.AddThemeConstantOverride("separation", 10);
        _shopPanel = panel;
        parent.AddChild(panel);

        _shopName = CreateHeading("Ravager Reaper Overlord", 26, Foreground);
        _shopName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        panel.AddChild(_shopName);

        var walletRow = new HBoxContainer();
        walletRow.AddThemeConstantOverride("separation", 8);
        TextureRect walletIcon = new()
        {
            Texture = NexusUiKit.Tex("icon_coin.png"),
            CustomMinimumSize = new Vector2(18, 18),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        walletRow.AddChild(walletIcon);
        _shopWallet = CreateHeading("Ví  ·  —", 15, ShopGold);
        _shopWallet.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _shopWallet.VerticalAlignment = VerticalAlignment.Center;
        walletRow.AddChild(_shopWallet);
        Button topUpBtn = CreateStyledButton("💎 Nạp", primary: true, minHeight: 32);
        topUpBtn.Name = "BtnShopOpenDiamondTopUp";
        topUpBtn.Pressed += () => _ = OpenDiamondTopUpModalAsync();
        walletRow.AddChild(topUpBtn);
        _shopRefresh = CreateStyledButton("Làm mới", primary: false, minHeight: 32);
        _shopRefresh.Pressed += () => _ = ReloadAircraftShopAsync();
        walletRow.AddChild(_shopRefresh);
        panel.AddChild(walletRow);

        var detail = new PanelContainer();
        detail.AddThemeStyleboxOverride("panel", CreateSurface(new Color("101C2B"), new Color("4C6B84"), 10, 12));
        var detailContent = new VBoxContainer();
        detailContent.AddThemeConstantOverride("separation", 5);
        detail.AddChild(detailContent);
        panel.AddChild(detail);

        _shopAvailability = CreateTextLabel(string.Empty, 12, Muted);
        detailContent.AddChild(_shopAvailability);
        _shopPrice = CreateTextLabel(string.Empty, 14, ShopGold);
        _shopPrice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailContent.AddChild(_shopPrice);

        _shopConfirmText = CreateTextLabel(string.Empty, 14, Foreground);
        _shopConfirmText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailContent.AddChild(_shopConfirmText);
        _shopConfirmRow = new HBoxContainer();
        _shopConfirmRow.AddThemeConstantOverride("separation", 8);
        var cancel = CreateStyledButton("Hủy", primary: false, minHeight: 38);
        cancel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        cancel.Pressed += () =>
        {
            _shopConfirmation = null;
            RefreshAircraftShop();
            DeferSafeGrabFocus(_shopAction);
        };
        _shopConfirmRow.AddChild(cancel);

        var confirm = CreateStyledButton("Xác nhận mua", primary: true, minHeight: 38);
        confirm.Name = "BtnShopConfirmPurchase";
        confirm.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        confirm.Pressed += () =>
        {
            if (_shopConfirmation is { } request) _ = PurchaseFromShopAsync(request);
        };
        _shopConfirmRow.AddChild(confirm);
        detailContent.AddChild(_shopConfirmRow);

        _shopNotice = CreateTextLabel(string.Empty, 13, Muted);
        _shopNotice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        panel.AddChild(_shopNotice);

        _shopFilter = new OptionButton { Name = "AircraftShopFilter", CustomMinimumSize = new Vector2(0, 36) };
        ApplyControlFocusTheme(_shopFilter);
        _shopFilter.AddThemeStyleboxOverride("normal", CreateSurface(new Color("142030"), new Color("55738E"), 8, 8));
        _shopFilter.AddItem("Tất cả máy bay", (int)ShopFilter.All);
        _shopFilter.AddItem("Đang bán", (int)ShopFilter.ForSale);
        _shopFilter.AddItem("Đã sở hữu", (int)ShopFilter.Owned);
        _shopFilter.AddItem("Phiên bản đặc biệt", (int)ShopFilter.Special);
        _shopFilter.Select(0);
        _shopFilter.ItemSelected += _ => RefreshAircraftShop();
        panel.AddChild(_shopFilter);

        _shopEmpty = CreateTextLabel("Không có máy bay trong mục này.", 14, Muted);
        panel.AddChild(_shopEmpty);

        // Contained scrollable list so aircraft rows NEVER clip off the bottom of the screen!
        ScrollContainer listScroll = new()
        {
            Name = "ShopListScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new Vector2(0, 236),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        panel.AddChild(listScroll);
        VBoxContainer listBox = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        listBox.AddThemeConstantOverride("separation", 5);
        listScroll.AddChild(listBox);

        foreach (var spec in AircraftCatalog.All)
        {
            var row = CreateStyledButton(string.Empty, primary: false, minHeight: 38);
            row.Name = $"ShopAircraft{spec.ClassId}";
            row.ToggleMode = true;
            listBox.AddChild(row);
            var rowLayout = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddChild(rowLayout);
            rowLayout.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            rowLayout.OffsetLeft = 10;
            rowLayout.OffsetRight = -10;
            rowLayout.AddThemeConstantOverride("separation", 6);
            var name = CreateTextLabel(spec.DisplayName, 14, Foreground);
            name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            rowLayout.AddChild(name);
            var status = CreateTextLabel(string.Empty, 13, Muted);
            status.VerticalAlignment = VerticalAlignment.Center;
            rowLayout.AddChild(status);
            _shopRows.Add(spec.ClassId, new ShopRow(row, name, status));
            row.Pressed += () => SelectShopPreviewAircraft(spec.ClassId);
        }

        // Prominent Hexagonal Metallic Gold CTA pinned cleanly at bottom of the Shop card (matching reference!)
        _shopAction = new Button
        {
            Name = "BtnShopPurchase",
            Text = "🛒   MUA NGAY",
            CustomMinimumSize = new Vector2(0, 68)
        };
        _shopAction.AddThemeFontOverride("font", CreateHeadingFont());
        NexusUiKit.StylePrimaryCtaButton(_shopAction, fontSize: 19, attachShimmer: true);
        _shopAction.Pressed += OnShopAction;
        panel.AddChild(_shopAction);
    }

    private void BuildShopCarouselDock(Control root)
    {
        Control dock = new()
        {
            Name = "ShopVisualCarouselDock",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.AddChild(dock);
        PlaceNexus(dock, 0.142f, 0.772f, 0.700f, 0.946f);
        _shopCarouselDock = dock;

        Button prevBtn = CreateChevronIconButton("chevron_left.png", "BtnShopPrevAircraft", "Máy bay trước", () => StepShopPreview(-1));
        dock.AddChild(prevBtn);
        PlaceNexus(prevBtn, 0.0f, 0.22f, 0.052f, 0.78f);

        Button nextBtn = CreateChevronIconButton("chevron_right.png", "BtnShopNextAircraft", "Máy bay tiếp theo", () => StepShopPreview(1));
        dock.AddChild(nextBtn);
        PlaceNexus(nextBtn, 0.948f, 0.22f, 1.0f, 0.78f);

        ScrollContainer scroll = new()
        {
            Name = "ShopCarouselScroll",
            FollowFocus = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        scroll.GetHScrollBar().Modulate = new Color(1, 1, 1, 0); // Clean visual strip driven by < > or wheel/drag
        dock.AddChild(scroll);
        PlaceNexus(scroll, 0.062f, 0.0f, 0.938f, 1.0f);
        _shopCarouselScroll = scroll;

        HBoxContainer cardsRow = new() { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        cardsRow.AddThemeConstantOverride("separation", 12);
        scroll.AddChild(cardsRow);

        foreach (var spec in AircraftCatalog.All)
        {
            Button card = new()
            {
                Name = $"ShopCarouselCard_{spec.CodeId}",
                ToggleMode = true,
                CustomMinimumSize = new Vector2(182, 162),
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            NexusUiKit.StyleAircraftCardButton(card);
            cardsRow.AddChild(card);

            VBoxContainer vbox = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
            vbox.AddThemeConstantOverride("separation", 4);
            card.AddChild(vbox);
            vbox.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            vbox.OffsetLeft = 10;
            vbox.OffsetRight = -10;
            vbox.OffsetTop = 8;
            vbox.OffsetBottom = -8;

            TextureRect thumb = new()
            {
                Texture = NexusUiKit.LoadAircraftThumb(spec.CodeId),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 82),
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            vbox.AddChild(thumb);

            Label nameLbl = CreateHeading(spec.DisplayName, 15, Colors.White);
            nameLbl.HorizontalAlignment = HorizontalAlignment.Center;
            nameLbl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            vbox.AddChild(nameLbl);

            HBoxContainer priceRow = new() { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
            priceRow.AddThemeConstantOverride("separation", 5);
            vbox.AddChild(priceRow);

            TextureRect coin = new()
            {
                Texture = NexusUiKit.Tex("icon_coin.png"),
                CustomMinimumSize = new Vector2(15, 15),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            priceRow.AddChild(coin);

            Label priceLbl = CreateHeading("—", 13, ShopGold);
            priceLbl.HorizontalAlignment = HorizontalAlignment.Center;
            priceRow.AddChild(priceLbl);

            _shopCards[spec.ClassId] = new ShopCarouselCard(card, thumb, nameLbl, priceLbl);
            card.Pressed += () => SelectShopPreviewAircraft(spec.ClassId);
        }
    }

    private void SelectShopPreviewAircraft(AircraftClassId classId)
    {
        _shopPreviewClass = classId;
        _shopConfirmation = null;
        PlayUiTone(_clickTone, -8.0f);
        RefreshSelectedAircraftShowcase();
        DeferSafeGrabFocus(_shopAction);
    }

    private void StepShopPreview(int delta)
    {
        int count = AircraftCatalog.All.Count;
        int cur = 0;
        for (int i = 0; i < count; i++)
        {
            if (AircraftCatalog.All[i].ClassId == _shopPreviewClass) { cur = i; break; }
        }
        int next = (cur + delta + count) % count;
        SelectShopPreviewAircraft(AircraftCatalog.All[next].ClassId);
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
        _shopWallet!.Text = _economySnapshot == null
            ? "Ví  ·  —"
            : $"{CoinBalance:N0} xu  ·  💎 {DiamondBalance:N0}";
        _shopName!.Text = selected.DisplayName;
        _shopRefresh!.Disabled = _shopRefreshing || _unlockInFlight;
        _shopAvailability!.Text = meta switch
        {
            { AcquisitionMode: "Free" } => "MIỄN PHÍ",
            { IsOwned: true } => "ĐÃ SỞ HỮU",
            { AcquisitionMode: "Diamonds" } => "💎 ĐỘC QUYỀN KIM CƯƠNG (KHÔNG BÁN BẰNG XU)",
            { AcquisitionMode: "Coins" } => "🪙 ĐANG BÁN BẰNG XU",
            { AcquisitionMode: "AdminGrantOnly" } => "PHIÊN BẢN ĐẶC BIỆT",
            _ => "CHƯA ĐỒNG BỘ"
        };
        _shopAvailability.AddThemeColorOverride("font_color",
            meta?.AcquisitionMode == "Diamonds" && !meta.IsOwned ? new Color("56E3FF") : Muted);

        bool owned = meta?.IsOwned == true;
        bool isDiamondExclusive = meta is { IsOwned: false, AcquisitionMode: "Diamonds" };
        bool canPurchaseCoins = meta is { IsOwned: false, AcquisitionMode: "Coins" or "Free" };
        bool retry = _shopPending.ContainsKey(_shopPreviewClass);
        bool confirming = _shopConfirmation != null;
        _shopPrice!.Text = GetShopPriceText(meta);
        _shopPrice.AddThemeColorOverride("font_color",
            isDiamondExclusive ? new Color("56E3FF") : ShopGold);
        _shopAction!.Visible = !confirming;
        // Note: For Diamond-Exclusive aircraft, if player lacks Diamonds, keep CTA enabled so clicking opens the Diamond Top-Up Store!
        _shopAction.Disabled = _unlockInFlight || _shopRefreshing ||
            (owned
                ? UserSettings.SelectedAircraft == _shopPreviewClass
                : isDiamondExclusive
                    ? !_shopCatalogReady
                    : !canPurchaseCoins || !_shopCatalogReady || (!retry && CoinBalance < meta!.CoinPrice));
        _shopAction.Text = GetShopActionText(meta, retry);
        _shopConfirmRow!.Visible = confirming;
        _shopConfirmText!.Visible = confirming;
        if (_shopConfirmation is { } confirmation)
        {
            _shopConfirmText.Text = confirmation.UseDiamonds
                ? $"Mở khóa độc quyền {selected.DisplayName} với 💎 {confirmation.Price:N0} Kim Cương?"
                : confirmation.Price == 0
                    ? $"Nhận {selected.DisplayName} miễn phí?"
                    : $"Mua {selected.DisplayName} với {confirmation.Price:N0} xu?";
        }

        ShopFilter filter = (ShopFilter)_shopFilter!.GetSelectedId();
        int visibleCount = 0;
        foreach (var (id, row) in _shopRows)
        {
            var item = ShopMeta(id);
            bool vis = filter switch
            {
                ShopFilter.ForSale => item is { IsOwned: false, AcquisitionMode: "Coins" or "Diamonds" or "Free" },
                ShopFilter.Owned => item?.IsOwned == true,
                ShopFilter.Special => item?.AcquisitionMode is "Diamonds" or "AdminGrantOnly",
                _ => true
            };
            row.Button.Visible = vis;
            if (vis) visibleCount++;
            row.Button.SetPressedNoSignal(id == _shopPreviewClass);
            row.Button.Disabled = _unlockInFlight;
            row.Name.AddThemeColorOverride("font_color", id == _shopPreviewClass ? Accent : Foreground);
            string statusText = item switch
            {
                { AcquisitionMode: "Free" } => "Miễn phí",
                { IsOwned: true } => "Đã sở hữu",
                { AcquisitionMode: "Diamonds" } => $"💎 {item.DiamondPrice:N0} KC",
                { AcquisitionMode: "Coins" } => $"{item.CoinPrice:N0} xu",
                { AcquisitionMode: "AdminGrantOnly" } => "Cấp riêng",
                _ => id == AircraftClassId.FalconX ? "Miễn phí" : "—"
            };
            row.Status.Text = statusText;
            row.Status.AddThemeColorOverride("font_color",
                item?.AcquisitionMode == "Diamonds" && item.IsOwned == false ? new Color("56E3FF") : Muted);

            if (_shopCards.TryGetValue(id, out var card))
            {
                card.Button.Visible = vis;
                card.Button.SetPressedNoSignal(id == _shopPreviewClass);
                card.Thumb.Texture ??= NexusUiKit.LoadAircraftThumb(AircraftCatalog.Get(id).CodeId);
                card.Price.Text = statusText;
                card.Price.AddThemeColorOverride("font_color",
                    item?.IsOwned == true || id == AircraftClassId.FalconX
                        ? new Color("6EE7FF")
                        : item?.AcquisitionMode == "Diamonds"
                            ? new Color("38BDF8")
                            : ShopGold);
                if (id == _shopPreviewClass)
                {
                    Callable.From(() =>
                    {
                        if (IsInstanceValid(card.Button) && card.Button.IsVisibleInTree())
                            _shopCarouselScroll?.EnsureControlVisible(card.Button);
                    }).CallDeferred();
                }
            }
        }
        _shopEmpty!.Visible = visibleCount == 0;
    }

    private string GetShopPriceText(HangarAircraftMeta? meta)
    {
        if (meta == null) return "Làm mới cửa hàng để xem giá và quyền sở hữu.";
        if (meta.AcquisitionMode == "Free") return "Có sẵn miễn phí trong kho máy bay.";
        if (meta.IsOwned) return "Có sẵn trong kho máy bay của bạn.";
        if (meta.AcquisitionMode == "AdminGrantOnly") return "Máy bay này do quản trị viên cấp.";
        if (meta.AcquisitionMode == "Diamonds")
        {
            int missingDiam = Math.Max(0, meta.DiamondPrice - DiamondBalance);
            return missingDiam > 0
                ? $"Giá độc quyền: 💎 {meta.DiamondPrice:N0} Kim Cương  ·  Còn thiếu {missingDiam:N0} KC"
                : $"Giá độc quyền: 💎 {meta.DiamondPrice:N0} Kim Cương (Đủ số dư mở khóa)";
        }
        int missing = Math.Max(0, meta.CoinPrice - CoinBalance);
        return missing > 0 ? $"Giá: {meta.CoinPrice:N0} xu  ·  Còn thiếu {missing:N0} xu" : $"Giá: {meta.CoinPrice:N0} xu";
    }

    private string GetShopActionText(HangarAircraftMeta? meta, bool retry)
    {
        if (_unlockInFlight) return "ĐANG XỬ LÝ…";
        if (meta == null) return "LÀM MỚI DANH MỤC";
        if (meta.IsOwned) return UserSettings.SelectedAircraft == _shopPreviewClass ? "ĐANG TRANG BỊ" : "TRANG BỊ NGAY";
        if (meta.AcquisitionMode == "AdminGrantOnly") return "CẤP RIÊNG";
        if (retry) return "THỬ LẠI GIAO DỊCH";
        if (meta.AcquisitionMode == "Diamonds")
        {
            return DiamondBalance < meta.DiamondPrice
                ? $"💎   NẠP KIM CƯƠNG · CẦN {meta.DiamondPrice:N0} KC"
                : $"💎   MUA ĐỘC QUYỀN · {meta.DiamondPrice:N0} KC";
        }
        if (CoinBalance < meta.CoinPrice) return "CHƯA ĐỦ XU";
        return meta.AcquisitionMode == "Free" ? "NHẬN MIỄN PHÍ" : $"🛒   MUA NGAY · {meta.CoinPrice:N0} XU";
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
        if (!_shopCatalogReady || meta.AcquisitionMode is not ("Coins" or "Diamonds" or "Free")) return;
        if (_shopPending.TryGetValue(_shopPreviewClass, out var retry))
        {
            _ = PurchaseFromShopAsync(retry);
            return;
        }
        if (meta.AcquisitionMode == "Diamonds")
        {
            if (DiamondBalance < meta.DiamondPrice)
            {
                _ = OpenDiamondTopUpModalAsync();
                return;
            }
            _shopConfirmation = new ShopPurchase(_shopPreviewClass, meta.DiamondPrice, Guid.NewGuid().ToString("N"), UseDiamonds: true);
            SetShopNotice(string.Empty);
            RefreshAircraftShop();
            DeferSafeGrabFocus(_shopConfirmRow!.GetChild<Button>(0));
            return;
        }
        if (CoinBalance < meta.CoinPrice) return;

        _shopConfirmation = new ShopPurchase(_shopPreviewClass, meta.CoinPrice, Guid.NewGuid().ToString("N"), UseDiamonds: false);
        SetShopNotice(string.Empty);
        RefreshAircraftShop();
        DeferSafeGrabFocus(_shopConfirmRow!.GetChild<Button>(0));
    }

    private async Task PurchaseFromShopAsync(ShopPurchase request)
    {
        if (_unlockInFlight || _shopRefreshing || !_shopCatalogReady) return;
        _shopConfirmation = null;
        _shopPending[request.ClassId] = request;
        SetShopNotice("Đang xác nhận giao dịch bảo mật…");

        UnlockAttemptResult result = request.UseDiamonds
            ? await UnlockAircraftWithDiamondsAsync(request.ClassId, request.Key, request.Price)
            : await UnlockAircraftAsync(request.ClassId, request.Key, request.Price);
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
