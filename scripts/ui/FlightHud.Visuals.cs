using Godot;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private static readonly Color HudCyan = new("#28d8f5");
    private static readonly Color HudBlue = new("#28baf1");
    private static readonly Color HudGold = new("#ffb754");
    private static readonly Color HudRed = new("#ff655f");
    private static readonly Color HudHealthColor = new("#3bee65");

    private const float ControlStripWidth = 794;
    private const float ControlStripHeight = 43;
    private const float ControlStripBottom = -30;

    private FontVariation? _hudFont;

    // The rectangles use the project's 1920 × 1080 canvas. Anchors keep each
    // panel attached to the corresponding screen edge when the viewport expands.
    private void BuildAircraftHud(Control root)
    {
        HudFrame frame = PlaceHud(root, new HudFrame { Name = "AircraftStatus", GoldTrim = true },
            new Rect2(-650, -174, 328, 132), new Vector2(.5f, 1));
        _aircraftIcon = PlaceHud(frame, new HudIcon { Kind = HudIconKind.Aircraft }, new Rect2(14, 8, 63, 36));
        _topLeftHeaderLabel = PlaceHud(frame, HudLabel("FALCON X", 23), new Rect2(88, 5, 225, 31));
        _pilotTeamLabel = PlaceHud(frame, HudLabel("", 11, alignment: HorizontalAlignment.Right),
            new Rect2(88, 32, 218, 13));
        AddHudRule(frame, new Rect2(4, 44, 318, 1));

        _hpBar = AddAircraftMeter(frame, 47, HudIconKind.Health, "HP", out _, out _hpLabel);
        _shieldBar = AddAircraftMeter(frame, 73, HudIconKind.Shield, "SHIELD", out _, out _shieldLabel);
        _boostBar = AddAircraftMeter(frame, 99, HudIconKind.Power, "BOOST", out _boostCaption, out _boostStateLabel);
    }

    private HudMeter AddAircraftMeter(
        Control frame, int y, HudIconKind icon, string caption, out Label captionLabel, out Label reading)
    {
        PlaceHud(frame, new HudIcon { Kind = icon }, new Rect2(20, y + 2, 21, 20));
        captionLabel = PlaceHud(frame, HudLabel(caption, 16), new Rect2(52, y, 77, 24));
        HudMeter meter = PlaceHud(frame, new HudMeter(), new Rect2(126, y + 6, 184, 12));
        reading = PlaceHud(frame, HudLabel("", 16, alignment: HorizontalAlignment.Center), new Rect2(131, y, 173, 24));
        reading.AddThemeColorOverride("font_outline_color", new Color("#051a29"));
        reading.AddThemeConstantOverride("outline_size", 3);
        return meter;
    }

    private void BuildDominationHud(Control root)
    {
        Control board = PlaceHud(root, new Control { Name = "DominationBoard", Visible = false },
            new Rect2(-279, 100, 558, 125), new Vector2(0.5f, 0));
        _dominationTopBar = board;

        HudFrame title = PlaceHud(board, new HudFrame { Cut = 17, SlantedEnds = true }, new Rect2(134, 0, 290, 34));
        _teamModeTitle = PlaceHud(title, HudLabel("DOMINATION", 22, alignment: HorizontalAlignment.Center),
            new Rect2(18, 0, 254, 34));

        HudFrame scores = PlaceHud(board, new HudFrame { Cut = 24, SlantedEnds = true, RedSide = true },
            new Rect2(0, 39, 558, 46));
        PlaceHud(scores, HudLabel("★ BLUE", 23, HudCyan, HorizontalAlignment.Center), new Rect2(31, 0, 114, 46));
        _blueScoreLabel = PlaceHud(scores, HudLabel("000", 30, HudCyan, HorizontalAlignment.Center),
            new Rect2(144, 0, 66, 46));
        _redScoreLabel = PlaceHud(scores, HudLabel("000", 30, HudRed, HorizontalAlignment.Center),
            new Rect2(351, 0, 66, 46));
        PlaceHud(scores, HudLabel("RED ◆", 23, HudRed, HorizontalAlignment.Center), new Rect2(414, 0, 110, 46));
        HudFrame timer = PlaceHud(scores, new HudFrame { Cut = 18, GoldTrim = true }, new Rect2(220, -1, 118, 48));
        _matchClockLabel = PlaceHud(timer, HudLabel("05:00", 29, alignment: HorizontalAlignment.Center),
            new Rect2(15, 0, 88, 47));

        HudFrame zones = PlaceHud(board, new HudFrame { Cut = 12 }, new Rect2(40, 90, 478, 34));
        _captureZoneStrip = zones;
        for (int i = 0; i < _zoneChipLabels.Length; i++)
        {
            if (i > 0) AddHudRule(zones, new Rect2(18 + i * 147, 6, 1.5f, 22));
            _zoneChipLabels[i] = PlaceHud(zones, HudLabel($"{(char)('A' + i)}  ○", 20, alignment: HorizontalAlignment.Center),
                new Rect2(18 + i * 147, 0, 147, 34));
        }

        _localZoneHintLabel = PlaceHud(board, HudLabel("", 14, HudGold, HorizontalAlignment.Center),
            new Rect2(-105, 128, 768, 22));
        _localZoneHintLabel.Visible = false;
    }

    private void BuildRadarHud(Control root)
    {
        Vector2 right = new(1, 0);
        _radarControl = PlaceHud(root, new TacticalRadarControl { Name = "TacticalRadar" },
            new Rect2(-236, 70, 200, 200), right);

        HudFrame badge = PlaceHud(root, new HudFrame { Name = "FrameRate", Cut = 10 },
            new Rect2(-375, 22, 340, 31), right);
        PlaceHud(badge, new HudIcon { Kind = HudIconKind.Signal }, new Rect2(19, 6, 20, 18));
        _perfReadoutLabel = PlaceHud(badge, HudLabel("", 17, alignment: HorizontalAlignment.Center),
            new Rect2(38, 0, 295, 31));
        _perfReadoutLabel.ClipText = true;
    }

    private void BuildTelemetryHud(Control root)
    {
        HudFrame left = PlaceHud(root, new HudFrame { Name = "FlightTelemetry", Cut = 12 },
            new Rect2(-230, -150, 200, 52), new Vector2(1, 1));
        _speedValueLabel = PlaceHud(left, HudLabel("", 30, HudCyan, HorizontalAlignment.Center), new Rect2(8, 0, 100, 50));
        PlaceHud(left, HudLabel("SPD · km/h", 14, alignment: HorizontalAlignment.Center), new Rect2(106, 0, 86, 50));
        HudFrame right = PlaceHud(root, new HudFrame { Name = "Altitude", Cut = 12 },
            new Rect2(-230, -90, 200, 52), new Vector2(1, 1));
        _altitudeValueLabel = PlaceHud(right, HudLabel("", 30, HudCyan, HorizontalAlignment.Center), new Rect2(8, 0, 100, 50));
        PlaceHud(right, HudLabel("ALT · m", 14, alignment: HorizontalAlignment.Center), new Rect2(106, 0, 86, 50));
        _throttleValueLabel = PlaceHud(root, HudLabel("", 14), new Rect2(-300, -38, 60, 24), new Vector2(.5f, 1));
        _throttleBar = PlaceHud(root, new HudMeter(), new Rect2(-240, -30, 120, 8), new Vector2(.5f, 1));
    }

    private Label AddTelemetryReading(HudFrame frame, int y, HudIconKind icon, string unit)
    {
        PlaceHud(frame, new HudIcon { Kind = icon }, new Rect2(19, y + 6, 37, 33));
        HBoxContainer row = PlaceHud(frame, new HBoxContainer(), new Rect2(78, y, 151, 44));
        row.AddThemeConstantOverride("separation", 8);
        Label reading = HudLabel("", 31);
        reading.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        row.AddChild(reading);
        Label unitLabel = HudLabel(unit, 20);
        unitLabel.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        row.AddChild(unitLabel);
        return reading;
    }

    private void BuildControlStrips(Control root)
    {
        _standardControls = BuildControlStrip(root, "FlightControls", ControlStripWidth, ControlStripHeight,
            ControlStripBottom, out HBoxContainer standard);
        _primaryWeaponLabel = AddControlHint(standard, "LMB", "GUN");
        _missileStatusLabel = AddControlHint(standard, "RMB / E", "MISSILE");
        _standardAbilityLabel = AddControlHint(standard, "Q", "SHIELD");
        AddControlHint(standard, "SHIFT", "BOOST");
        AddControlHint(standard, "ESC", "MENU");

        if (_aircraft?.AllowFreeFlightHover == true)
        {
            const float hoverWidth = 560f;
            const float hoverHeight = 30f;
            float hoverTop = ControlStripBottom - ControlStripHeight - hoverHeight - 8f;
            _hoverStrip = PlaceHud(root, new HudFrame { Name = "HoverControls", Cut = 12, GoldTrim = true, Visible = false },
                new Rect2(-hoverWidth / 2f, hoverTop, hoverWidth, hoverHeight), new Vector2(0.5f, 1));
            _hoverControlsLabel = PlaceHud(_hoverStrip, HudLabel("", 17, alignment: HorizontalAlignment.Center),
                new Rect2(12, 0, hoverWidth - 24f, hoverHeight));
        }

        _flagshipControls = BuildControlStrip(root, "TitanclawControls", ControlStripWidth, ControlStripHeight,
            ControlStripBottom, out HBoxContainer flags);
        _primaryAbilityLabel = AddControlHint(flags, "Q", "DOMINION");
        _crownAbilityLabel = AddControlHint(flags, "F", "CROWN");
        _omegaAbilityLabel = AddControlHint(flags, "R", "OMEGA");
        AddControlHint(flags, "SHIFT", "OVERDRIVE");
        AddControlHint(flags, "ESC", "MENU");

        _flagshipWeapons = BuildControlStrip(root, "TitanclawWeapons", 570, 31, -79, out HBoxContainer weapons);
        _flagshipPrimaryWeaponLabel = AddControlHint(weapons, "LMB", "GUN", 16);
        _flagshipMissileLabel = AddControlHint(weapons, "RMB / E", "MISSILE", 16);
    }

    private static HudFrame BuildControlStrip(
        Control root, string name, float width, float height, float bottom, out HBoxContainer row)
    {
        HudFrame frame = PlaceHud(root, new HudFrame { Name = name, Cut = 18, GoldTrim = true, Visible = false },
            new Rect2(-300, bottom - height - 40, width, height), new Vector2(0.5f, 1));
        row = PlaceHud(frame, new HBoxContainer(), new Rect2(19, 0, width - 38, height));
        return frame;
    }

    private Label AddControlHint(HBoxContainer parent, string key, string action, int fontSize = 18)
    {
        if (parent.GetChildCount() > 0)
        {
            ColorRect divider = new()
            {
                Color = new Color(HudCyan, 0.69f), CustomMinimumSize = new Vector2(1.5f, fontSize + 7),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore
            };
            parent.AddChild(divider);
        }

        HBoxContainer hint = new()
        {
            Alignment = BoxContainer.AlignmentMode.Center, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        hint.AddThemeConstantOverride("separation", 9);
        parent.AddChild(hint);

        PanelContainer keycap = new()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        StyleBoxFlat keyStyle = new() { BgColor = new Color("#0a1c2c"), BorderColor = new Color("#bde2f3") };
        keyStyle.SetBorderWidthAll(1);
        keyStyle.SetCornerRadiusAll(4);
        keyStyle.ContentMarginLeft = keyStyle.ContentMarginRight = 7;
        keyStyle.ContentMarginTop = keyStyle.ContentMarginBottom = 2;
        keycap.AddThemeStyleboxOverride("panel", keyStyle);
        keycap.AddChild(HudLabel(key, fontSize - 1, alignment: HorizontalAlignment.Center));
        hint.AddChild(keycap);

        Label actionLabel = HudLabel(action, fontSize);
        actionLabel.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        hint.AddChild(actionLabel);
        return actionLabel;
    }

    private void BuildDepartureStrip(Control root)
    {
        HBoxContainer strip = new()
        {
            Name = "DepartureNotice", Alignment = BoxContainer.AlignmentMode.Center, Visible = false
        };
        strip.AddThemeConstantOverride("separation", 14);
        _departureStrip = PlaceHud(root, strip, new Rect2(-235, 151, 470, 29), new Vector2(0.5f, 0));
        strip.AddChild(new HudIcon
        {
            Kind = HudIconKind.Chevrons, CustomMinimumSize = new Vector2(32, 24), MouseFilter = Control.MouseFilterEnum.Ignore
        });
        _departureMessage = HudLabel("", 21, alignment: HorizontalAlignment.Center);
        strip.AddChild(_departureMessage);
        strip.AddChild(new HudIcon
        {
            Kind = HudIconKind.Chevrons, Mirrored = true, CustomMinimumSize = new Vector2(32, 24),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
    }

    private Label HudLabel(
        string text, int size, Color? color = null, HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        _hudFont ??= new FontVariation
        {
            BaseFont = GD.Load<Font>("res://assets/fonts/Inter.ttf"),
            VariationEmbolden = 0.25f,
            VariationTransform = Transform2D.Identity
        };
        Label label = CreateLabel(text, size, color ?? Colors.White);
        label.HorizontalAlignment = alignment;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.AddThemeFontOverride("font", _hudFont);
        return label;
    }

    private static T PlaceHud<T>(Control parent, T control, Rect2 rect, Vector2 anchor = default) where T : Control
    {
        control.MouseFilter = Control.MouseFilterEnum.Ignore;
        parent.AddChild(control);
        control.AnchorLeft = control.AnchorRight = anchor.X;
        control.AnchorTop = control.AnchorBottom = anchor.Y;
        control.OffsetLeft = rect.Position.X;
        control.OffsetTop = rect.Position.Y;
        control.OffsetRight = rect.End.X;
        control.OffsetBottom = rect.End.Y;
        return control;
    }

    private static void AddHudRule(Control parent, Rect2 rect) =>
        PlaceHud(parent, new ColorRect { Color = new Color(HudCyan, 0.44f) }, rect);

    private sealed partial class HudFrame : Control
    {
        public float Cut { get; init; } = 14;
        public bool SlantedEnds { get; init; }
        public bool GoldTrim { get; init; }
        public bool RedSide { get; init; }

        public override void _Draw()
        {
            float right = Size.X - 1.5f;
            float bottom = Size.Y - 1.5f;
            if (right <= 2 || bottom <= 2) return;
            float bevel = Mathf.Min(Cut, bottom * 0.48f);
            float slope = SlantedEnds ? Cut : 0.0f;
            Vector2[] outline =
            {
                new(1.5f + (SlantedEnds ? 2 : bevel), 1.5f), new(right * 0.5f, 1.5f),
                new(right - (SlantedEnds ? 2 : bevel), 1.5f), new(right, SlantedEnds ? 4 : bevel),
                new(right - slope, SlantedEnds ? bottom - 3 : bottom - bevel), new(right - Cut, bottom),
                new(right * 0.5f, bottom), new(1.5f + Cut, bottom),
                new(1.5f + slope, SlantedEnds ? bottom - 3 : bottom - bevel), new(1.5f, SlantedEnds ? 4 : bevel)
            };
            Color topColor = new("#143a57", 0.96f);
            Color bottomColor = new("#041523", 0.96f);
            Color[] fill = new Color[outline.Length];
            for (int i = 0; i < outline.Length; i++)
                fill[i] = topColor.Lerp(bottomColor, outline[i].Y / bottom);
            DrawPolygon(outline, fill);

            for (int i = 0; i < outline.Length; i++)
            {
                Vector2 from = outline[i];
                Vector2 to = outline[(i + 1) % outline.Length];
                Color edge = RedSide && (from.X + to.X) * 0.5f > right * 0.5f ? HudRed : HudCyan;
                if (GoldTrim && i is 4 or 7) edge = HudGold;
                DrawLine(from, to, new Color(edge, 0.17f), 6.0f, true);
                DrawLine(from, to, new Color(edge, 0.94f), 1.55f, true);
            }
            DrawLine(outline[0], outline[0] + new Vector2(23, 0), new Color("#cbf8ff"), 2.1f, true);
            if (GoldTrim) DrawLine(outline[5], outline[5] - new Vector2(22, 0), HudGold, 2.1f, true);
        }
    }

    private sealed partial class HudMeter : Control
    {
        public bool Striped { get; init; }
        private float _ratio = -1;
        private Color _color;

        public void SetMeter(float ratio, Color color)
        {
            ratio = Mathf.Clamp(ratio, 0, 1);
            if (Mathf.IsEqualApprox(_ratio, ratio) && _color == color) return;
            _ratio = ratio;
            _color = color;
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (Size.X <= 1 || Size.Y <= 1) return;
            float cut = Size.Y * 0.62f;
            DrawColoredPolygon(BarQuad(Size.X, cut), new Color("#123448", 0.92f));
            float filled = Size.X * Mathf.Max(0, _ratio);
            if (filled <= 0.5f) return;
            if (!Striped)
            {
                float bevel = Mathf.Min(cut, filled * 0.75f);
                DrawPolygon(BarQuad(filled, bevel), new[] { Colors.White.Lerp(_color, 0.74f),
                    _color, _color.Darkened(0.13f), _color.Darkened(0.04f) });
                return;
            }
            for (float x = 0; x + cut < filled; x += 7)
            {
                float stripe = Mathf.Min(4.6f, filled - x - cut);
                Vector2[] band = { new(x + cut, 1), new(x + cut + stripe, 1),
                    new(x + stripe, Size.Y - 1), new(x, Size.Y - 1) };
                DrawColoredPolygon(band, _color);
            }
        }

        private Vector2[] BarQuad(float width, float cut) =>
            new[] { new Vector2(cut, 0), new Vector2(width, 0), new Vector2(width - cut, Size.Y), new Vector2(0, Size.Y) };
    }

    private enum HudIconKind { Aircraft, Titanclaw, Health, Shield, Power, Speed, SpeedTrim, Altitude, Signal, Chevrons }

    private sealed partial class HudIcon : Control
    {
        public HudIconKind Kind { get; set; }
        public bool Mirrored { get; init; }

        public override void _Draw()
        {
            Vector2 center = Size * 0.5f;
            switch (Kind)
            {
                case HudIconKind.Aircraft:
                    DrawShape(new(0.50f, 0.02f), new(0.56f, 0.39f), new(0.93f, 0.77f),
                        new(0.58f, 0.68f), new(0.66f, 0.96f), new(0.50f, 0.82f), new(0.34f, 0.96f),
                        new(0.42f, 0.68f), new(0.07f, 0.77f), new(0.44f, 0.39f));
                    break;
                case HudIconKind.Titanclaw:
                    DrawShape(new(0.50f, 0.02f), new(0.58f, 0.30f), new(0.99f, 0.77f), new(0.71f, 0.72f),
                        new(0.58f, 0.58f), new(0.55f, 0.91f), new(0.50f, 0.98f), new(0.45f, 0.91f),
                        new(0.42f, 0.58f), new(0.29f, 0.72f), new(0.01f, 0.77f), new(0.42f, 0.30f));
                    for (int i = 0; i < 4; i++)
                    {
                        float spread = 0.17f + i * 0.065f;
                        Vector2 inner = new(0.055f + i * 0.018f, 0.39f + i * 0.06f);
                        DrawLine((new Vector2(0.50f, 0) + inner) * Size, new Vector2(0.50f + spread, 0.83f) * Size, HudCyan, 1.3f, true);
                        DrawLine((new Vector2(0.50f, 0) + new Vector2(-inner.X, inner.Y)) * Size,
                            new Vector2(0.50f - spread, 0.83f) * Size, HudCyan, 1.3f, true);
                    }
                    break;
                case HudIconKind.Health:
                    DrawArc(center, Size.Y * 0.44f, 0, Mathf.Tau, 26, HudCyan, 1.65f, true);
                    DrawLine(center - Vector2.Right * 4.0f, center + Vector2.Right * 4.0f, HudCyan, 2, true);
                    DrawLine(center - Vector2.Down * 4.0f, center + Vector2.Down * 4.0f, HudCyan, 2, true);
                    break;
                case HudIconKind.Shield:
                    DrawShape(new(0.50f, 0.03f), new(0.95f, 0.18f), new(0.86f, 0.70f), new(0.50f, 0.98f),
                        new(0.14f, 0.70f), new(0.05f, 0.18f));
                    DrawLine(new Vector2(0.50f, 0.20f) * Size, new Vector2(0.50f, 0.78f) * Size, new Color("#0d829c"), 1.6f, true);
                    break;
                case HudIconKind.Power:
                    DrawShape(new(0.56f, 0.01f), new(0.24f, 0.54f), new(0.49f, 0.54f), new(0.39f, 0.99f),
                        new(0.76f, 0.40f), new(0.53f, 0.40f));
                    break;
                case HudIconKind.Speed:
                    float radius = Mathf.Min(Size.X, Size.Y) * 0.48f;
                    Vector2 hub = center + new Vector2(0, 4);
                    DrawArc(hub, radius, Mathf.Pi * 0.87f, Mathf.Pi * 2.13f, 24, HudCyan, 1.8f, true);
                    for (int i = 0; i <= 6; i++)
                    {
                        Vector2 direction = Vector2.FromAngle(Mathf.Pi * (0.88f + i * 0.205f));
                        DrawLine(hub + direction * (radius - 4), hub + direction * (radius - 1), HudCyan, 1, true);
                    }
                    DrawLine(hub, hub + new Vector2(8, -9), HudCyan, 2.3f, true);
                    DrawCircle(hub, 2.7f, HudCyan, true, -1, true);
                    break;
                case HudIconKind.SpeedTrim:
                    DrawMultiline(new[] { new Vector2(3, Size.Y - 2), new Vector2(Size.X - 8, 2),
                        new Vector2(13, Size.Y - 2), new Vector2(Size.X + 2, 2) }, HudGold, 2.7f, true);
                    break;
                case HudIconKind.Altitude:
                    Vector2[] mountain = { new(0.04f, 0.83f), new(0.39f, 0.27f), new(0.47f, 0.41f),
                        new(0.62f, 0.10f), new(0.96f, 0.83f), new(0.04f, 0.83f) };
                    for (int i = 0; i < mountain.Length; i++) mountain[i] *= Size;
                    DrawPolyline(mountain, HudCyan, 1.8f, true);
                    DrawShape(new(0.62f, 0.24f), new(0.78f, 0.63f), new(0.62f, 0.55f), new(0.52f, 0.65f));
                    break;
                case HudIconKind.Signal:
                    for (int i = 0; i < 4; i++)
                    {
                        float height = 4 + 3.5f * i;
                        DrawRect(new Rect2(i * 4.6f + 1, Size.Y - height - 2, 2.5f, height), HudCyan);
                    }
                    break;
                case HudIconKind.Chevrons:
                    for (int i = 0; i < 3; i++)
                    {
                        float x = 2 + i * 9;
                        Vector2[] points = { new(x, center.Y - 5), new(x + 7, center.Y), new(x, center.Y + 5) };
                        if (Mirrored)
                            for (int j = 0; j < points.Length; j++) points[j].X = Size.X - points[j].X;
                        DrawPolyline(points, new Color(HudGold, 0.25f), 7, true);
                        DrawPolyline(points, HudGold, 2.7f, true);
                    }
                    break;
            }
        }

        private void DrawShape(params Vector2[] points)
        {
            for (int i = 0; i < points.Length; i++) points[i] *= Size;
            DrawColoredPolygon(points, HudCyan);
        }
    }
}
