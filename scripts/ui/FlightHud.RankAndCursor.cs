using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private readonly struct RankRowSlot
    {
        public readonly HBoxContainer Row;
        public readonly Label RankLabel;
        public readonly Label NameLabel;
        public readonly Label LevelLabel;
        public readonly Label XpLabel;

        public RankRowSlot(HBoxContainer row, Label rank, Label name, Label level, Label xp)
        {
            Row = row;
            RankLabel = rank;
            NameLabel = name;
            LevelLabel = level;
            XpLabel = xp;
        }
    }

    private const int Top10RowCapacity = 10;
    private static readonly Color RankGoldColor = new("FFD46A");
    private static readonly Color RankSilverColor = new("E2E8F0");
    private static readonly Color RankBronzeColor = new("F5A85C");
    private static readonly Color RankSelfColor = new("56E3FF");
    private static readonly Color RankDefaultColor = new("C5DCF2");
    private static readonly Color RankLevelColor = new("86B2D8");
    private static readonly Color RankXpMutedColor = new("B6D8F2");
    private static readonly Color CursorIdleFontColor = new("9EE6FF");
    private static readonly Color CursorActiveFontColor = new("07101C");
    private static readonly string CursorKeyHint = OS.HasFeature("macos") ? "⌥ OPT" : "ALT";

    private bool _cursorModeActive;
    private bool _top10Expanded;
    private Button? _cursorModeButton;
    private StyleBoxFlat? _cursorIdleNormal;
    private StyleBoxFlat? _cursorIdleHover;
    private StyleBoxFlat? _cursorActiveNormal;
    private StyleBoxFlat? _cursorActiveHover;

    private PanelContainer? _rankCardPanel;
    private Button? _rankHeaderButton;
    private Label? _rankSelfSummaryLabel;
    private Label? _rankLeaderSummaryLabel;
    private VBoxContainer? _rankTop10Container;
    private readonly RankRowSlot[] _rankRowPool = new RankRowSlot[Top10RowCapacity];
    private bool _rankRowPoolReady;
    private Label? _rankPinnedSelfLabel;
    private Label? _rankGapHintLabel;

    private LeaderboardPilotEntry[]? _cachedLeaderboard;
    private int _cachedCareerSelfXp;
    private int _cachedSelfRank;
    private double _nextLeaderboardFetch;
    private double _lastLeaderboardFetch;
    private bool _leaderboardFetching;
    private int _lastLiveSelfXp = -1;
    private int _lastLiveMatchXp = -1;

    private readonly List<(int Rank, string Name, int Xp, int Level, bool IsSelf)> _top10Scratch = new(Top10RowCapacity);

    private static int ComputePilotXp(LeaderboardPilotEntry entry) =>
        Math.Max(0, entry.RatingPoints * 10 + entry.TotalKills * 25 + entry.Wins * 50);

    private static int ComputePilotLevel(int xp) =>
        BackendEconomyClient.ResolveLevelProgress(xp).Level;

    private int ComputeLiveInMatchXp()
    {
        if (_aircraft == null) return (_onlineClient?.LatestSurvivalWorld?.Energy ?? 0) * 5;
        var st = _aircraft.CombatState;
        int survivalEnergy = _onlineClient?.LatestSurvivalWorld?.Energy ?? 0;
        return Math.Max(0, st.Kills * 50 + st.MissilesHit * 10 + st.ShotsHit * 2 + survivalEnergy * 5);
    }

    private void RefreshCachedSelfFromLeaderboard()
    {
        _cachedCareerSelfXp = 0;
        _cachedSelfRank = 0;
        if (_cachedLeaderboard is not { Length: > 0 } lb) return;

        string selfPid = BackendEconomyClient.PlayerId;
        string selfName = string.IsNullOrWhiteSpace(UserSettings.PilotCallsign) ? "Pilot" : UserSettings.PilotCallsign;
        for (int i = 0; i < lb.Length; i++)
        {
            var item = lb[i];
            if ((!string.IsNullOrEmpty(selfPid) && item.PlayerId == selfPid) ||
                item.Callsign.Equals(selfName, StringComparison.OrdinalIgnoreCase))
            {
                _cachedCareerSelfXp = ComputePilotXp(item);
                _cachedSelfRank = item.Rank;
                return;
            }
        }
    }

    private void UpdateLiveXpMeter()
    {
        int matchXp = ComputeLiveInMatchXp();
        int totalXp = _cachedCareerSelfXp + matchXp;
        if (totalXp == _lastLiveSelfXp && matchXp == _lastLiveMatchXp) return;

        _lastLiveSelfXp = totalXp;
        _lastLiveMatchXp = matchXp;

        var lvInfo = BackendEconomyClient.ResolveLevelProgress(totalXp);
        _xpBar?.SetMeter(lvInfo.Progress01, RankGoldColor);
        if (_xpLevelLabel != null)
        {
            if (lvInfo.IsMaxLevel)
            {
                _xpLevelLabel.Text = matchXp > 0
                    ? $"LV.{lvInfo.Level} MAX · {totalXp:N0} XP (+{matchXp})"
                    : $"LV.{lvInfo.Level} MAX · {totalXp:N0} XP";
            }
            else
            {
                _xpLevelLabel.Text = matchXp > 0
                    ? $"LV.{lvInfo.Level} · {lvInfo.XpIntoLevel}/{lvInfo.XpNeededForNext} XP (+{matchXp})"
                    : $"LV.{lvInfo.Level} · {lvInfo.XpIntoLevel}/{lvInfo.XpNeededForNext} XP";
            }
        }

        RebuildTop10Visuals();
    }

    private void BuildRankAndCursorHud(Control root)
    {
        EnsureCursorButtonStyles();

        // 1. Free-Cursor / Return-to-Flight Toggle Button (Top-Right, cleanly to the left of Settings gear)
        Button cursorBtn = new()
        {
            Name = "BtnToggleCursorMode",
            TooltipText = $"Bấm phím {CursorKeyHint} để hiện chuột bấm giao diện, hoặc bấm lại để quay về điều khiển máy bay",
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        cursorBtn.AddThemeFontSizeOverride("font_size", 12);
        cursorBtn.Pressed += () => SetCursorMode(!_cursorModeActive);
        PlaceHud(root, cursorBtn, new Rect2(-404, 74, 120, 30), new Vector2(1, 0));
        _cursorModeButton = cursorBtn;
        SyncCursorButtonVisual(false);

        // 2. Expandable Top-10 XP Rank Card tucked cleanly below Top-Right Radar
        PanelContainer card = new()
        {
            Name = "RankTop10Card",
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        var cardStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.025f, 0.055f, 0.105f, 0.84f),
            BorderColor = new Color(0.22f, 0.74f, 0.97f, 0.72f),
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 7,
            ContentMarginBottom = 7
        };
        cardStyle.SetBorderWidthAll(1);
        cardStyle.SetCornerRadiusAll(9);
        card.AddThemeStyleboxOverride("panel", cardStyle);
        card.AnchorLeft = 1.0f;
        card.AnchorRight = 1.0f;
        card.AnchorTop = 0.0f;
        card.AnchorBottom = 0.0f;
        card.OffsetLeft = -274;
        card.OffsetRight = -18;
        card.OffsetTop = 276;
        card.GrowVertical = Control.GrowDirection.End;
        root.AddChild(card);
        _rankCardPanel = card;

        VBoxContainer mainBox = new();
        mainBox.AddThemeConstantOverride("separation", 6);
        card.AddChild(mainBox);

        // Clickable compact header (always visible; clicking expands/collapses Top 10 downward)
        Button headerBtn = new()
        {
            Name = "BtnToggleTop10Dropdown",
            Flat = true,
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(236, 42),
            MouseFilter = Control.MouseFilterEnum.Stop,
            TooltipText = "Bấm để mở rộng / thu gọn Bảng Xếp Hạng Top 10 XP"
        };
        var hoverStyle = new StyleBoxFlat { BgColor = new Color(0.22f, 0.74f, 0.97f, 0.14f) };
        hoverStyle.SetCornerRadiusAll(6);
        headerBtn.AddThemeStyleboxOverride("hover", hoverStyle);
        headerBtn.AddThemeStyleboxOverride("pressed", hoverStyle);
        headerBtn.Pressed += () =>
        {
            if (!_cursorModeActive) SetCursorMode(true);
            SetTop10Expanded(!_top10Expanded);
        };
        mainBox.AddChild(headerBtn);
        _rankHeaderButton = headerBtn;

        VBoxContainer headerTexts = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        headerTexts.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        headerTexts.AddThemeConstantOverride("separation", 2);
        headerBtn.AddChild(headerTexts);

        _rankSelfSummaryLabel = CreateLabel("★ HẠNG #—  ·  0 XP (Lv.1)", 13, RankGoldColor);
        _rankSelfSummaryLabel.MouseFilter = Control.MouseFilterEnum.Ignore;
        headerTexts.AddChild(_rankSelfSummaryLabel);

        _rankLeaderSummaryLabel = CreateLabel("Bấm xem Top 10 XP ▾", 11, new Color("8EC8EE"));
        _rankLeaderSummaryLabel.MouseFilter = Control.MouseFilterEnum.Ignore;
        headerTexts.AddChild(_rankLeaderSummaryLabel);

        // Expandable vertical Top 10 body (hidden when collapsed)
        VBoxContainer expandedBox = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };
        expandedBox.AddThemeConstantOverride("separation", 4);
        mainBox.AddChild(expandedBox);
        _rankTop10Container = expandedBox;

        ColorRect sepTop = new() { Color = new Color(0.22f, 0.74f, 0.97f, 0.40f), CustomMinimumSize = new Vector2(0, 1) };
        expandedBox.AddChild(sepTop);

        VBoxContainer rowsBox = new();
        rowsBox.AddThemeConstantOverride("separation", 2);
        expandedBox.AddChild(rowsBox);

        // Pre-allocate 10 reusable row slots once (zero runtime QueueFree/new node churn)
        for (int i = 0; i < Top10RowCapacity; i++)
        {
            HBoxContainer line = new() { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
            line.AddThemeConstantOverride("separation", 6);
            rowsBox.AddChild(line);

            Label rLbl = CreateLabel("", 11, RankDefaultColor);
            rLbl.CustomMinimumSize = new Vector2(28, 0);
            line.AddChild(rLbl);

            Label nLbl = CreateLabel("", 11, RankDefaultColor);
            nLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            nLbl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            line.AddChild(nLbl);

            Label lvLbl = CreateLabel("", 10, RankLevelColor);
            lvLbl.CustomMinimumSize = new Vector2(32, 0);
            line.AddChild(lvLbl);

            Label xpLbl = CreateLabel("", 11, RankXpMutedColor);
            xpLbl.HorizontalAlignment = HorizontalAlignment.Right;
            xpLbl.CustomMinimumSize = new Vector2(58, 0);
            line.AddChild(xpLbl);

            _rankRowPool[i] = new RankRowSlot(line, rLbl, nLbl, lvLbl, xpLbl);
        }
        _rankRowPoolReady = true;

        ColorRect sepBottom = new() { Color = new Color(0.22f, 0.74f, 0.97f, 0.45f), CustomMinimumSize = new Vector2(0, 1) };
        expandedBox.AddChild(sepBottom);

        PanelContainer selfHighlight = new();
        var selfStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.055f, 0.45f, 0.70f, 0.55f),
            BorderColor = new Color(0.34f, 0.89f, 1.0f, 0.9f),
            ContentMarginLeft = 6,
            ContentMarginRight = 6,
            ContentMarginTop = 4,
            ContentMarginBottom = 4
        };
        selfStyle.SetBorderWidthAll(1);
        selfStyle.SetCornerRadiusAll(5);
        selfHighlight.AddThemeStyleboxOverride("panel", selfStyle);
        expandedBox.AddChild(selfHighlight);

        _rankPinnedSelfLabel = CreateLabel("#—  BẠN  ·  0 XP (Lv.1)", 12, Colors.White);
        selfHighlight.AddChild(_rankPinnedSelfLabel);

        _rankGapHintLabel = CreateLabel("Bấm ra ngoài để thu gọn · [ALT] Quay lại bay", 10, new Color("A8D4F5"));
        _rankGapHintLabel.HorizontalAlignment = HorizontalAlignment.Center;
        expandedBox.AddChild(_rankGapHintLabel);

        RebuildTop10Visuals();
        _ = RefreshLevelConfigAsync();
        _ = RefreshLeaderboardAsync();
    }

    private async Task RefreshLevelConfigAsync()
    {
        var cfg = await BackendEconomyClient.FetchLevelProgressionAsync();
        if (!IsInstanceValid(this) || !IsInsideTree()) return;
        if (cfg != null)
        {
            _lastLiveSelfXp = -1;
            UpdateLiveXpMeter();
        }
    }

    private void EnsureCursorButtonStyles()
    {
        if (_cursorIdleNormal != null) return;

        _cursorIdleNormal = MakeCursorStyle(new Color(0.03f, 0.08f, 0.15f, 0.78f), new Color(0.22f, 0.74f, 0.97f, 0.7f));
        _cursorIdleHover = MakeCursorStyle(new Color(0.08f, 0.19f, 0.32f, 0.92f), new Color(0.22f, 0.74f, 0.97f, 0.9f));
        _cursorActiveNormal = MakeCursorStyle(new Color(0.86f, 0.58f, 0.08f, 0.94f), new Color("FFE28A"));
        _cursorActiveHover = MakeCursorStyle(new Color(0.95f, 0.67f, 0.14f, 0.98f), new Color("FFE28A"));
    }

    private static StyleBoxFlat MakeCursorStyle(Color bg, Color border)
    {
        var style = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 4,
            ContentMarginBottom = 4
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(7);
        return style;
    }

    private void SyncCursorButtonVisual(bool active)
    {
        if (_cursorModeButton == null) return;
        EnsureCursorButtonStyles();

        _cursorModeButton.Text = active ? $"▶ QUAY LẠI BAY [{CursorKeyHint}]" : $"[{CursorKeyHint}] Chuột";
        _cursorModeButton.OffsetLeft = active ? -486 : -414;
        _cursorModeButton.OffsetRight = -284;
        _cursorModeButton.AddThemeStyleboxOverride("normal", active ? _cursorActiveNormal! : _cursorIdleNormal!);
        _cursorModeButton.AddThemeStyleboxOverride("hover", active ? _cursorActiveHover! : _cursorIdleHover!);
        _cursorModeButton.AddThemeStyleboxOverride("pressed", active ? _cursorActiveHover! : _cursorIdleHover!);
        _cursorModeButton.AddThemeColorOverride("font_color", active ? CursorActiveFontColor : CursorIdleFontColor);
    }

    public void SetCursorMode(bool active)
    {
        if (_settingsOpen || _worldNavigation?.Expanded == true || IsResultModalVisible)
            active = false;

        _cursorModeActive = active;
        if (!active) SetTop10Expanded(false);

        bool blockedInRoom = _onlineClient?.ActiveSessionMode == ServerSessionMode.Elimination && !_onlineClient.RoomCanFly;
        if (_aircraft != null)
        {
            _aircraft.GameplayOverlayBlockingInput = active || _settingsOpen || blockedInRoom;
            if (!active) _aircraft.SuppressNextClickFire();
        }

        if (DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = (active || _settingsOpen || blockedInRoom)
                ? Input.MouseModeEnum.Visible
                : Input.MouseModeEnum.Captured;
        }

        SyncCursorButtonVisual(active);
    }

    public void SetTop10Expanded(bool expanded)
    {
        bool changed = _top10Expanded != expanded;
        _top10Expanded = expanded;
        if (_rankTop10Container != null) _rankTop10Container.Visible = expanded;
        if (changed) RebuildTop10Visuals();

        if (expanded)
        {
            double now = Time.GetTicksMsec() / 1000.0;
            if (_cachedLeaderboard == null || now - _lastLeaderboardFetch >= 5.0)
                _ = RefreshLeaderboardAsync();
        }
    }

    private bool HandleRankAndCursorInput(InputEvent input)
    {
        if (_settingsOpen || _worldNavigation?.Expanded == true || IsResultModalVisible
            || _modeSelectModal?.Visible == true || _onlineLobbyModal?.Visible == true || _eliminationModal?.Visible == true)
        {
            return false;
        }

        if (input is InputEventKey { Pressed: true, Echo: false } key)
        {
            if (key.PhysicalKeycode == Key.Alt)
            {
                SetCursorMode(!_cursorModeActive);
                GetViewport().SetInputAsHandled();
                return true;
            }
            if (key.PhysicalKeycode == Key.Tab)
            {
                if (!_top10Expanded)
                {
                    SetCursorMode(true);
                    SetTop10Expanded(true);
                }
                else
                {
                    SetTop10Expanded(false);
                }
                GetViewport().SetInputAsHandled();
                return true;
            }
        }

        // Click outside the expanded Top-10 card collapses it back cleanly
        if (_top10Expanded && input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb)
        {
            if (_rankCardPanel != null && !_rankCardPanel.GetGlobalRect().HasPoint(mb.Position))
            {
                SetTop10Expanded(false);
                // Do not swallow if user clicked the "QUAY LẠI BAY" button or Settings gear so those work in 1 click
                bool clickedCursorBtn = _cursorModeButton != null && _cursorModeButton.GetGlobalRect().HasPoint(mb.Position);
                bool clickedSettingsBtn = _radarSettingsBtn != null && _radarSettingsBtn.GetGlobalRect().HasPoint(mb.Position);
                if (!clickedCursorBtn && !clickedSettingsBtn)
                {
                    GetViewport().SetInputAsHandled();
                    return true;
                }
            }
        }

        return false;
    }

    private void RefreshRankAndCursor(bool mapOpen)
    {
        bool show = !_minimalHud && !mapOpen && !_settingsOpen && !IsResultModalVisible;
        if (_rankCardPanel != null && _rankCardPanel.Visible != show) _rankCardPanel.Visible = show;
        if (_cursorModeButton != null && _cursorModeButton.Visible != show) _cursorModeButton.Visible = show;

        double now = Time.GetTicksMsec() / 1000.0;
        if (show && !_leaderboardFetching && now >= _nextLeaderboardFetch)
        {
            _nextLeaderboardFetch = now + 20.0;
            _ = RefreshLeaderboardAsync();
        }
    }

    private async Task RefreshLeaderboardAsync()
    {
        if (_leaderboardFetching) return;
        _leaderboardFetching = true;
        _lastLeaderboardFetch = Time.GetTicksMsec() / 1000.0;
        try
        {
            var entries = await BackendEconomyClient.FetchLeaderboardAsync(50);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (entries != null)
            {
                _cachedLeaderboard = entries;
                RefreshCachedSelfFromLeaderboard();
                _lastLiveSelfXp = -1; // Force XP bar & Top 10 resync with new career baseline
                UpdateLiveXpMeter();
            }
        }
        finally
        {
            _leaderboardFetching = false;
        }
    }

    private void RebuildTop10Visuals()
    {
        if (_rankSelfSummaryLabel == null || _rankLeaderSummaryLabel == null) return;

        string selfPid = BackendEconomyClient.PlayerId;
        string selfName = string.IsNullOrWhiteSpace(UserSettings.PilotCallsign) ? "Pilot" : UserSettings.PilotCallsign;
        int liveMatchXp = ComputeLiveInMatchXp();

        _top10Scratch.Clear();
        int selfRank = _cachedSelfRank;
        int selfXp = _cachedCareerSelfXp + liveMatchXp;

        if (_cachedLeaderboard is { Length: > 0 } lb)
        {
            int count = Math.Min(Top10RowCapacity, lb.Length);
            for (int i = 0; i < count; i++)
            {
                var item = lb[i];
                bool isSelf = (!string.IsNullOrEmpty(selfPid) && item.PlayerId == selfPid) ||
                              item.Callsign.Equals(selfName, StringComparison.OrdinalIgnoreCase);
                int xp = ComputePilotXp(item) + (isSelf ? liveMatchXp : 0);
                if (isSelf)
                {
                    selfRank = item.Rank;
                    selfXp = xp;
                }
                _top10Scratch.Add((item.Rank, item.Callsign, xp, ComputePilotLevel(xp), isSelf));
            }
        }

        if (_top10Scratch.Count == 0)
        {
            selfRank = 1;
            _top10Scratch.Add((1, selfName, selfXp, ComputePilotLevel(selfXp), true));
        }

        int selfLevel = ComputePilotLevel(selfXp);
        string selfRankStr = selfRank > 0 ? $"#{selfRank}" : "Chưa xếp hạng";
        _rankSelfSummaryLabel.Text = $"★ HẠNG {selfRankStr}  ·  {selfXp:N0} XP (Lv.{selfLevel})";

        string arrow = _top10Expanded ? "▲" : "▾";
        var leader = _top10Scratch[0];
        _rankLeaderSummaryLabel.Text = $"#1 {leader.Name} ({leader.Xp:N0}) · Top 10 {arrow}";

        // Skip updating hidden expanded rows when collapsed
        if (!_top10Expanded || !_rankRowPoolReady) return;

        for (int i = 0; i < Top10RowCapacity; i++)
        {
            ref readonly var slot = ref _rankRowPool[i];
            if (i >= _top10Scratch.Count)
            {
                slot.Row.Visible = false;
                continue;
            }

            var row = _top10Scratch[i];
            slot.Row.Visible = true;

            Color color = row.IsSelf
                ? RankSelfColor
                : row.Rank == 1
                    ? RankGoldColor
                    : row.Rank == 2
                        ? RankSilverColor
                        : row.Rank == 3
                            ? RankBronzeColor
                            : RankDefaultColor;

            slot.RankLabel.Text = $"#{row.Rank}";
            slot.RankLabel.AddThemeColorOverride("font_color", color);

            slot.NameLabel.Text = row.Rank == 1 ? $"★ {row.Name}" : row.Name;
            slot.NameLabel.AddThemeColorOverride("font_color", color);

            slot.LevelLabel.Text = $"Lv.{row.Level}";

            slot.XpLabel.Text = $"{row.Xp:N0} XP";
            slot.XpLabel.AddThemeColorOverride("font_color", row.Rank <= 3 ? RankSelfColor : RankXpMutedColor);
        }

        if (_rankPinnedSelfLabel != null)
        {
            _rankPinnedSelfLabel.Text = $"{selfRankStr}  BẠN ({selfName})  ·  Lv.{selfLevel}  ·  {selfXp:N0} XP";
        }
        if (_rankGapHintLabel != null)
        {
            if (selfRank > 0 && selfRank <= Top10RowCapacity)
            {
                _rankGapHintLabel.Text = "★ Bạn đang trong Top 10 · Bấm ra ngoài để thu gọn";
            }
            else if (_top10Scratch.Count >= Top10RowCapacity)
            {
                int gap = Math.Max(1, _top10Scratch[Top10RowCapacity - 1].Xp - selfXp);
                _rankGapHintLabel.Text = $"▲ Còn {gap:N0} XP vào Top 10 · Bấm ra ngoài để thu gọn";
            }
            else
            {
                _rankGapHintLabel.Text = $"Bấm ra ngoài để thu gọn · [{CursorKeyHint}] Quay lại bay";
            }
        }
    }
}
