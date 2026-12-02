using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.UI;

namespace SkyBattle3D.Hangar;

public partial class HangarSceneController
{
    private static bool _startupPromoShownThisSession;
    private Label? _walletDiamondLabel;
    private PublicMonetizationSnapshot? _monetizationSnapshot;

    // Startup First Top-Up / Event Promotion Popup
    private ColorRect? _promoOverlay;
    private Label? _promoBadgeLabel;
    private Label? _promoTitleLabel;
    private Label? _promoSubtitleLabel;
    private TextureRect? _promoAircraftThumb;
    private Label? _promoBonusLabel;
    private Label? _promoPriceLabel;
    private Button? _promoCtaButton;

    // Diamond Top-Up Store Modal
    private ColorRect? _diamondStoreOverlay;
    private Label? _diamondStoreBalanceLabel;
    private Label? _diamondStorePilotIdLabel;
    private Label? _diamondStoreContactLabel;
    private GridContainer? _diamondPacksGrid;

    private void BuildMonetizationOverlays(Control root)
    {
        // 1. Startup First Top-Up / Event Promotion Popup
        ColorRect promoDim = new()
        {
            Name = "NexusPromoPopupOverlay",
            Color = new Color(0.02f, 0.04f, 0.09f, 0.80f),
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        promoDim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(promoDim);
        _promoOverlay = promoDim;

        CenterContainer promoCenter = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        promoCenter.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        promoDim.AddChild(promoCenter);

        PanelContainer promoCard = new() { CustomMinimumSize = new Vector2(780, 440) };
        promoCard.AddThemeStyleboxOverride("panel", CreateSurface(new Color("091324"), new Color("F5B841"), 16, 24));
        promoCenter.AddChild(promoCard);

        VBoxContainer promoBox = new();
        promoBox.AddThemeConstantOverride("separation", 14);
        promoCard.AddChild(promoBox);

        HBoxContainer topBar = new();
        topBar.AddThemeConstantOverride("separation", 12);
        promoBox.AddChild(topBar);

        _promoBadgeLabel = CreateHeading("★ ƯU ĐÃI TÂN THỦ · X3 GIÁ TRỊ", 14, new Color("FFD46A"));
        _promoBadgeLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _promoBadgeLabel.VerticalAlignment = VerticalAlignment.Center;
        topBar.AddChild(_promoBadgeLabel);

        Button closePromoBtn = CreateStyledButton("✕ Đóng", primary: false, minHeight: 34);
        closePromoBtn.Name = "BtnClosePromoPopup";
        closePromoBtn.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8.0f);
            promoDim.Visible = false;
        };
        topBar.AddChild(closePromoBtn);

        _promoTitleLabel = CreateHeading("GÓI NẠP ĐẦU SIÊU CẤP — TITANCLAW MAGMA", 25, new Color("FFF6DF"));
        _promoTitleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        promoBox.AddChild(_promoTitleLabel);

        HBoxContainer bodySplit = new() { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        bodySplit.AddThemeConstantOverride("separation", 20);
        promoBox.AddChild(bodySplit);

        // Left: Featured Mythic Aircraft Showcase Box
        PanelContainer showcaseBox = new()
        {
            CustomMinimumSize = new Vector2(300, 210),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        showcaseBox.AddThemeStyleboxOverride("panel", CreateSurface(new Color("060D1A"), new Color("38BDF8"), 12, 12));
        bodySplit.AddChild(showcaseBox);

        VBoxContainer showcaseInner = new() { Alignment = BoxContainer.AlignmentMode.Center };
        showcaseInner.AddThemeConstantOverride("separation", 8);
        showcaseBox.AddChild(showcaseInner);

        _promoAircraftThumb = new TextureRect
        {
            Texture = NexusUiKit.LoadAircraftThumb("titanclaw_magma_crown"),
            CustomMinimumSize = new Vector2(260, 145),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        showcaseInner.AddChild(_promoAircraftThumb);

        _promoBonusLabel = CreateHeading("💎 +500 KIM CƯƠNG THƯỞNG", 16, new Color("56E3FF"));
        _promoBonusLabel.HorizontalAlignment = HorizontalAlignment.Center;
        showcaseInner.AddChild(_promoBonusLabel);

        // Right: Benefits & Price Anchoring
        VBoxContainer rightCol = new()
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        rightCol.AddThemeConstantOverride("separation", 12);
        bodySplit.AddChild(rightCol);

        _promoSubtitleLabel = CreateTextLabel(
            "Nạp lần đầu mở khóa ngay quyền sở hữu Siêu Chiến Đấu Cơ Độc Quyền + Tặng thêm Kim Cương.",
            15, new Color("DCEBFF"));
        _promoSubtitleLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rightCol.AddChild(_promoSubtitleLabel);

        _promoPriceLabel = CreateHeading("CHỈ 19.000đ  (Giá gốc: 99.000đ · GIẢM 80%)", 18, new Color("FFD46A"));
        _promoPriceLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rightCol.AddChild(_promoPriceLabel);

        _promoCtaButton = new Button
        {
            Name = "BtnPromoOpenStore",
            Text = "💎   NẠP KIM CƯƠNG NGAY",
            CustomMinimumSize = new Vector2(0, 62)
        };
        _promoCtaButton.AddThemeFontOverride("font", CreateHeadingFont());
        NexusUiKit.StylePrimaryCtaButton(_promoCtaButton, fontSize: 18, attachShimmer: true);
        _promoCtaButton.Pressed += () =>
        {
            PlayUiTone(_confirmTone, -6.0f);
            promoDim.Visible = false;
            _ = OpenDiamondTopUpModalAsync();
        };
        rightCol.AddChild(_promoCtaButton);

        Button viewAircraftBtn = CreateStyledButton("Xem Chiến Đấu Cơ Độc Quyền trong Cửa Hàng →", primary: false, minHeight: 38);
        viewAircraftBtn.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8.0f);
            promoDim.Visible = false;
            string code = _monetizationSnapshot?.Popup?.FeaturedAircraftCode ?? "titanclaw_magma_crown";
            var match = AircraftCatalog.All.FirstOrDefault(a => a.CodeId.Equals(code, StringComparison.OrdinalIgnoreCase));
            OpenAircraftShop();
            if (match != null) SelectShopPreviewAircraft(match.ClassId);
        };
        rightCol.AddChild(viewAircraftBtn);
        ConfigureMonetizationFocus(promoDim, closePromoBtn, _promoCtaButton, viewAircraftBtn);

        // 2. Diamond Top-Up Store Modal
        ColorRect storeDim = new()
        {
            Name = "NexusDiamondStoreOverlay",
            Color = new Color(0.02f, 0.04f, 0.09f, 0.84f),
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        storeDim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(storeDim);
        _diamondStoreOverlay = storeDim;

        CenterContainer storeCenter = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        storeCenter.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        storeDim.AddChild(storeCenter);

        PanelContainer storeCard = new() { CustomMinimumSize = new Vector2(880, 520) };
        storeCard.AddThemeStyleboxOverride("panel", CreateSurface(new Color("081222"), new Color("38BDF8"), 16, 22));
        storeCenter.AddChild(storeCard);

        VBoxContainer storeBox = new();
        storeBox.AddThemeConstantOverride("separation", 12);
        storeCard.AddChild(storeBox);

        HBoxContainer storeHeader = new();
        storeHeader.AddThemeConstantOverride("separation", 12);
        storeBox.AddChild(storeHeader);

        Label storeTitle = CreateHeading("💎 CỬA HÀNG NẠP KIM CƯƠNG & GÓI ƯU ĐÃI", 22, new Color("56E3FF"));
        storeTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        storeHeader.AddChild(storeTitle);

        _diamondStoreBalanceLabel = CreateHeading("Số dư: 💎 0", 17, new Color("FFD46A"));
        _diamondStoreBalanceLabel.VerticalAlignment = VerticalAlignment.Center;
        storeHeader.AddChild(_diamondStoreBalanceLabel);

        Button closeStoreBtn = CreateStyledButton("✕ Đóng", primary: false, minHeight: 34);
        closeStoreBtn.Name = "BtnCloseDiamondStore";
        closeStoreBtn.Pressed += () =>
        {
            PlayUiTone(_clickTone, -8.0f);
            storeDim.Visible = false;
        };
        storeHeader.AddChild(closeStoreBtn);

        _diamondPacksGrid = new GridContainer { Columns = 3, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _diamondPacksGrid.AddThemeConstantOverride("h_separation", 12);
        _diamondPacksGrid.AddThemeConstantOverride("v_separation", 12);
        storeBox.AddChild(_diamondPacksGrid);

        PanelContainer guidePanel = new();
        guidePanel.AddThemeStyleboxOverride("panel", CreateSurface(new Color("0D1C33"), new Color("2C4C70"), 10, 12));
        storeBox.AddChild(guidePanel);

        VBoxContainer guideBox = new();
        guideBox.AddThemeConstantOverride("separation", 6);
        guidePanel.AddChild(guideBox);

        HBoxContainer idRow = new();
        idRow.AddThemeConstantOverride("separation", 10);
        guideBox.AddChild(idRow);

        _diamondStorePilotIdLabel = CreateHeading("Mã Phi Công nhận Kim Cương: —", 15, Colors.White);
        _diamondStorePilotIdLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _diamondStorePilotIdLabel.VerticalAlignment = VerticalAlignment.Center;
        idRow.AddChild(_diamondStorePilotIdLabel);

        Button copyIdBtn = CreateStyledButton("📋 Sao chép Mã Phi Công", primary: true, minHeight: 34);
        copyIdBtn.Pressed += () =>
        {
            string pid = _economySnapshot?.PlayerId ?? BackendEconomyClient.PlayerId;
            if (!string.IsNullOrEmpty(pid))
            {
                DisplayServer.ClipboardSet(pid);
                PlayUiTone(_confirmTone, -7.0f);
                copyIdBtn.Text = "✓ Đã sao chép!";
            }
        };
        idRow.AddChild(copyIdBtn);

        Button syncWalletBtn = CreateStyledButton("↻ Kiểm tra số dư mới", primary: false, minHeight: 34);
        syncWalletBtn.Pressed += async () =>
        {
            await RefreshBackendEconomyAsync();
            if (_diamondStoreBalanceLabel != null)
                _diamondStoreBalanceLabel.Text = $"Số dư: 💎 {DiamondBalance:N0}";
        };
        idRow.AddChild(syncWalletBtn);

        _diamondStoreContactLabel = CreateTextLabel(
            "Liên hệ Quản trị viên kèm Mã Phi Công để nạp Kim Cương tức thì (ghi nhận tự động vào Sổ cái bảo mật SHA-256).",
            13, new Color("B8D4F0"));
        _diamondStoreContactLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        guideBox.AddChild(_diamondStoreContactLabel);
        Button history = CreateStyledButton("Lịch sử nạp · Phản hồi / Hỗ trợ", primary: false, minHeight: 40);
        history.Pressed += async () => await OpenPaymentHistory();
        guideBox.AddChild(history);
        BuildPaymentHistory(root);
        ConfigureMonetizationFocus(storeDim, closeStoreBtn, copyIdBtn, syncWalletBtn);
    }

    private void ConfigureMonetizationFocus(Control overlay, params Button[] buttons)
    {
        for (int i = 0; i < buttons.Length; i++)
        {
            Button current = buttons[i];
            NodePath previous = current.GetPathTo(buttons[(i + buttons.Length - 1) % buttons.Length]);
            NodePath next = current.GetPathTo(buttons[(i + 1) % buttons.Length]);
            current.FocusPrevious = current.FocusNeighborLeft = current.FocusNeighborTop = previous;
            current.FocusNext = current.FocusNeighborRight = current.FocusNeighborBottom = next;
        }
        overlay.VisibilityChanged += () =>
        {
            if (overlay.IsVisibleInTree()) DeferSafeGrabFocus(buttons[0]);
        };
    }

    private bool CloseMonetizationOverlay()
    {
        Control? open = _paymentOverlay?.IsVisibleInTree() == true ? _paymentOverlay : _diamondStoreOverlay?.IsVisibleInTree() == true ? _diamondStoreOverlay
            : _promoOverlay?.IsVisibleInTree() == true ? _promoOverlay : null;
        if (open == null) return false;
        open.Hide();
        return true;
    }

    private async Task MaybeShowStartupPromotionAsync()
    {
        if (_startupPromoShownThisSession || IsAutomatedHangarQaRun()) return;
        _startupPromoShownThisSession = true;

        var snap = await BackendEconomyClient.FetchActiveMonetizationAsync();
        if (!IsInstanceValid(this) || !IsInsideTree() || snap == null) return;
        _monetizationSnapshot = snap;

        if (!snap.HasActivePopup || snap.Popup == null || _promoOverlay == null) return;
        if (CurrentTab != HangarPanelTab.ModeSelect) return;

        ApplyPromoPopupContent(snap.Popup);
        _promoOverlay.Visible = true;
    }

    private static bool IsAutomatedHangarQaRun()
    {
        foreach (string arg in OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()))
        {
            if (arg.Contains("autotest", StringComparison.OrdinalIgnoreCase) ||
                arg.Contains("capture", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private void ApplyPromoPopupContent(MonetizationPopupInfo p)
    {
        if (_promoBadgeLabel != null)
            _promoBadgeLabel.Text = string.IsNullOrWhiteSpace(p.BadgeText) ? "★ ƯU ĐÃI ĐẶC BIỆT" : $"★ {p.BadgeText}";
        if (_promoTitleLabel != null)
            _promoTitleLabel.Text = p.Title;
        if (_promoSubtitleLabel != null)
            _promoSubtitleLabel.Text = p.Subtitle;
        if (_promoBonusLabel != null)
            _promoBonusLabel.Text = p.BonusDiamonds > 0 ? $"💎 +{p.BonusDiamonds:N0} KIM CƯƠNG THƯỞNG" : "💎 GÓI ĐỘC QUYỀN VIP";
        if (_promoPriceLabel != null)
        {
            string orig = string.IsNullOrWhiteSpace(p.OriginalPriceLabel) ? "" : $"  (Giá gốc: {p.OriginalPriceLabel})";
            string disc = p.DiscountPercent > 0 ? $" · GIẢM {p.DiscountPercent}%" : "";
            _promoPriceLabel.Text = string.IsNullOrWhiteSpace(p.PriceLabel)
                ? $"ƯU ĐÃI NẠP KIM CƯƠNG{disc}"
                : $"CHỈ {p.PriceLabel}{orig}{disc}";
        }
        if (_promoCtaButton != null && !string.IsNullOrWhiteSpace(p.CtaLabel))
            _promoCtaButton.Text = $"💎   {p.CtaLabel}";
        if (_promoAircraftThumb != null)
        {
            string code = string.IsNullOrWhiteSpace(p.FeaturedAircraftCode) ? "titanclaw_magma_crown" : p.FeaturedAircraftCode;
            _promoAircraftThumb.Texture = NexusUiKit.LoadAircraftThumb(code);
        }
    }

    private async Task OpenDiamondTopUpModalAsync()
    {
        PlayUiTone(_clickTone, -8.0f);
        if (_diamondStoreOverlay == null) return;

        _monetizationSnapshot ??= await BackendEconomyClient.FetchActiveMonetizationAsync();
        if (!IsInstanceValid(this) || !IsInsideTree()) return;

        if (_diamondStoreBalanceLabel != null)
            _diamondStoreBalanceLabel.Text = $"Số dư: 💎 {DiamondBalance:N0}";
        string pid = _economySnapshot?.PlayerId ?? BackendEconomyClient.PlayerId;
        if (_diamondStorePilotIdLabel != null)
            _diamondStorePilotIdLabel.Text = $"Mã Phi Công nhận Kim Cương: {(string.IsNullOrEmpty(pid) ? "Đang đồng bộ…" : pid)}";
        if (_diamondStoreContactLabel != null && !string.IsNullOrWhiteSpace(_monetizationSnapshot?.ContactInstruction))
            _diamondStoreContactLabel.Text = _monetizationSnapshot.ContactInstruction!;

        _diamondStoreOverlay.Visible = true;
        try
        {
            var catalog = await BackendEconomyClient.PaymentCatalogAsync(_accountLifetime.Token);
            if (!IsInsideTree()) return;
            RebuildDiamondPackCards(catalog.Packs);
            _diamondStoreContactLabel!.Text = catalog.Available
                ? "Chọn gói để tạo đơn và QR. Sau khi chuyển tiền, bấm Tôi đã chuyển tiền. Nếu chờ quá 10 phút, hãy liên hệ hỗ trợ theo đơn."
                : "Nạp tiền chưa mở. Bạn có thể xem đơn cũ và liên hệ hỗ trợ.";
        }
        catch (Exception)
        {
            if (IsInsideTree())
            {
                RebuildDiamondPackCards([]);
                _diamondStoreContactLabel!.Text = "Chưa kết nối được cửa hàng nạp. Hãy mở Lịch sử nạp để kiểm tra đơn hoặc thử lại.";
            }
        }
    }

    private void RebuildDiamondPackCards(PaymentPackInfo[] packs)
    {
        if (_diamondPacksGrid == null) return;
        foreach (Node child in _diamondPacksGrid.GetChildren())
            child.QueueFree();



        foreach (var pack in packs)
        {
            bool highlighted = pack.BonusDiamonds > 0;
            PanelContainer card = new()
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(240, 132)
            };
            card.AddThemeStyleboxOverride("panel", CreateSurface(
                highlighted ? new Color("10233D") : new Color("0B172A"),
                highlighted ? new Color("F5B841") : new Color("2B4C73"),
                10, 12));
            _diamondPacksGrid.AddChild(card);

            VBoxContainer box = new() { Alignment = BoxContainer.AlignmentMode.Center };
            box.AddThemeConstantOverride("separation", 5);
            card.AddChild(box);

            Label tagLbl = CreateHeading(
                pack.Name,
                11, highlighted ? new Color("FFD46A") : new Color("7DA2C8"));
            tagLbl.HorizontalAlignment = HorizontalAlignment.Center;
            box.AddChild(tagLbl);

            Label amountLbl = CreateHeading($"💎 {pack.Diamonds:N0}", 22, new Color("56E3FF"));
            amountLbl.HorizontalAlignment = HorizontalAlignment.Center;
            box.AddChild(amountLbl);

            Label bonusLbl = CreateTextLabel(
                pack.BonusDiamonds > 0 ? $"Tặng thêm +{pack.BonusDiamonds:N0} 💎" : " Chuẩn tỷ giá",
                13, pack.BonusDiamonds > 0 ? new Color("6EE7B7") : Muted);
            bonusLbl.HorizontalAlignment = HorizontalAlignment.Center;
            box.AddChild(bonusLbl);

            Label priceLbl = CreateHeading(pack.AmountVnd.ToString("N0") + " VNĐ", 16, new Color("FFF6DF"));
            priceLbl.HorizontalAlignment = HorizontalAlignment.Center;
            box.AddChild(priceLbl);
            Button buy = CreateStyledButton("Tạo đơn · Thanh toán QR", primary: true, minHeight: 40);
            buy.Pressed += async () => await CreatePaymentOrder(pack);
            box.AddChild(buy);
        }
    }
}
