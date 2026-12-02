using System;
using Godot;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

/// <summary>North-up navigation over the authored terrain. Coordinates remain in world metres.</summary>
internal sealed partial class WorldNavigationView : Control
{
    internal readonly record struct Landmark(string Name, Vector2 Position, float Radius);
    internal static readonly Landmark[] Places =
    {
        new("Silverfrost Canyon", new(7000, -49600), 13000),
        new("Azure Bay Harbor", new(13600, -22200), 7000),
        new("Lighthouse Island", new(23000, 39000), 6500),
        new("Azure Sands", new(41700, 71650), 12000),
        new("Ember Isles", new(-44100, 64700), 14000),
        new("Redstone Plateau", new(-36000, -8000), 18000),
        new("Redrim Crater", new(-43800, 4500), 4800),
        new("Rift Chasm", new(-51000, 14300), 4400),
        new("Terraced Abyss", new(-34800, 18300), 4500)
    };
    internal static readonly Rect2 Bounds = new(-64000, -64000, 128000, 144000);
    private static readonly Color Cyan = new("#66e3f4");
    private static readonly Color Gold = new("#ffcc65");
    private Vector2 _playerPosition;
    private float _heading;
    private float _horizontalSpeed;
    private readonly Vector2[] _playerMarker = new Vector2[3];
    internal SurvivalWorldSnapshot? SurvivalWorld { get; set; }
    internal SurvivalScoutSnapshot? SurvivalScouts { get; set; }
    internal SurvivalHotspot? SurvivalHotspot { get; set; }
    public Vector2? Waypoint { get; private set; }
    public string WaypointName { get; private set; } = "Waypoint";
    public bool Expanded { get; private set; }
    public bool SearchFocused => _search?.HasFocus() == true;
    public event Action<bool>? OpenChanged;
    private float _minimapScale = 1;
    private float _minimapZoom = 1;
    public float MinimapScale
    {
        get => _minimapScale;
        set { _minimapScale = value; RefreshLayout(); }
    }
    public float MinimapZoom
    {
        get => _minimapZoom;
        set { _minimapZoom = value; RefreshLayout(); }
    }
    private Texture2D? _terrain;
    private float _zoom = 1;
    private Vector2 _pan;
    private Vector2 _dragStart;
    private bool _dragging;
    private bool _moved;
    private LineEdit _search = null!;
    private Label _reading = null!;
    private VBoxContainer _places = null!;
    private Rect2 _mapRect;
    private Rect2 _frameRect;
    private string _minimapCaption = "";

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _terrain = GD.Load<Texture2D>("res://assets/world/azure_coast/navigation.png");
        _search = new LineEdit { PlaceholderText = "Search locations…", Position = new(30, 88), Size = new(280, 38), Visible = false };
        AddChild(_search);
        _places = new VBoxContainer { Position = new(30, 140), Size = new(280, 400), Visible = false };
        AddChild(_places);
        foreach (Landmark place in Places)
        {
            Button button = new() { Text = place.Name, CustomMinimumSize = new(280, 36) };
            _places.AddChild(button);
            button.Pressed += () => SetWaypoint(place.Position, place.Name);
        }
        _search.TextChanged += text =>
        {
            for (int i = 0; i < Places.Length; i++)
                ((Control)_places.GetChild(i)).Visible = Places[i].Name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        };
        _reading = new Label { Position = new(30, 540), Size = new(280, 110), Visible = false };
        _reading.AddThemeFontSizeOverride("font_size", 17);
        AddChild(_reading);
        Button clear = new() { Text = "Clear waypoint", Position = new(30, 670), Size = new(280, 36), Name = "ClearWaypoint", Visible = false };
        AddChild(clear);
        clear.Pressed += () => { Waypoint = null; RefreshReading(); QueueRedraw(); };
        Button close = new() { Text = "Close [M / Esc]", Position = new(30, 720), Size = new(280, 36), Name = "CloseMap", Visible = false };
        AddChild(close);
        close.Pressed += () => SetExpanded(false);
        Resized += RefreshLayout;
        RefreshLayout();
    }

    public void SetWaypoint(Vector2 position, string name = "Waypoint")
    {
        Waypoint = position.Clamp(Bounds.Position, Bounds.End);
        WaypointName = name;
        RefreshReading();
        QueueRedraw();
    }

    public void SetExpanded(bool open)
    {
        if (Expanded == open) return;
        Expanded = open;
        if (!open) _search.ReleaseFocus();
        if (open) Visible = true;
        _dragging = false;
        MouseFilter = open ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
        foreach (Control child in GetChildren()) child.Visible = open;
        RefreshLayout();
        RefreshReading();
        OpenChanged?.Invoke(open);
    }

    public static float Bearing(Vector2 delta) => Mathf.PosMod(Mathf.RadToDeg(Mathf.Atan2(delta.X, -delta.Y)), 360);
    public string Region
    {
        get
        {
            string name = "Azure Sea";
            float closest = float.MaxValue;
            foreach (Landmark place in Places)
            {
                float distance = _playerPosition.DistanceSquaredTo(place.Position) / (place.Radius * place.Radius);
                if (distance < 1 && distance < closest) { closest = distance; name = place.Name; }
            }
            return name;
        }
    }
    public string Sector => $"{(char)('A' + Mathf.Clamp((int)((_playerPosition.X + 64000) / 16000), 0, 7))}-{Mathf.Clamp((int)((_playerPosition.Y + 64000) / 16000) + 1, 1, 9):00}";

    public void UpdateAircraft(Vector2 position, float heading, float horizontalSpeed)
    {
        _playerPosition = position;
        _heading = heading;
        _horizontalSpeed = horizontalSpeed;
        if (!Visible) return;
        if (!Expanded)
        {
            _minimapCaption = $"{Region} · {Sector}";
            if (MinimapZoom > 1) RefreshLayout();
        }
        RefreshReading();
        QueueRedraw();
    }

    private void RefreshReading()
    {
        if (Expanded)
        {
            string destination = "Select a location or click the map";
            if (Waypoint is Vector2 point)
            {
                float distance = _playerPosition.DistanceTo(point);
                string eta = _horizontalSpeed > 1 ? $"{TimeSpan.FromSeconds(distance / _horizontalSpeed):hh\\:mm\\:ss}" : "—";
                destination = FormattableString.Invariant($"{WaypointName}\n{distance / 1000:F1} km · {Bearing(point - _playerPosition):F0}°\nETA {eta}");
            }
            _reading.Text = $"{Region} · {Sector}\n\n{destination}";
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (!Expanded) return;
        if (input is InputEventMouseButton mouse)
        {
            if (mouse.Pressed && _frameRect.HasPoint(mouse.Position)
                && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                float previous = _zoom;
                _zoom = Mathf.Clamp(_zoom * (mouse.ButtonIndex == MouseButton.WheelUp ? 1.25f : 0.8f), 1, 8);
                Vector2 center = _frameRect.GetCenter();
                _pan = mouse.Position - center - (mouse.Position - center - _pan) * (_zoom / previous);
                RefreshLayout();
            }
            if (mouse.ButtonIndex == MouseButton.Left && (_frameRect.HasPoint(mouse.Position) || _dragging))
            {
                if (mouse.Pressed) { _dragging = true; _dragStart = mouse.Position; _moved = false; }
                else if (_dragging)
                {
                    if (!_moved && _frameRect.HasPoint(mouse.Position) && _mapRect.HasPoint(mouse.Position))
                        SetWaypoint(ScreenToWorld(mouse.Position));
                    _dragging = false;
                }
            }
            AcceptEvent();
        }
        if (input is InputEventMouseMotion motion && _dragging)
        {
            _moved |= motion.Position.DistanceTo(_dragStart) > 5;
            if (_moved)
            {
                _pan += motion.Relative;
                RefreshLayout();
            }
            AcceptEvent();
        }
    }

    private Vector2 WorldToScreen(Vector2 world) => _mapRect.Position + (world - Bounds.Position) / Bounds.Size * _mapRect.Size;
    private Vector2 ScreenToWorld(Vector2 screen) => Bounds.Position + (screen - _mapRect.Position) / _mapRect.Size * Bounds.Size;

    private void RefreshLayout()
    {
        float minimapSize = 260 * MinimapScale;
        _frameRect = Expanded
            ? new Rect2(340, 70, Mathf.Max(1, Size.X - 375), Mathf.Max(1, Size.Y - 110))
            : new Rect2(30, Size.Y - 50 - minimapSize, minimapSize, minimapSize);
        float fit = Mathf.Min(_frameRect.Size.X / Bounds.Size.X, _frameRect.Size.Y / Bounds.Size.Y);
        Vector2 mapSize = Bounds.Size * fit * (Expanded ? _zoom : MinimapZoom);
        Vector2 center = _frameRect.GetCenter();
        if (Expanded)
        {
            Vector2 panLimit = ((mapSize + _frameRect.Size) * .5f - Vector2.One * 60).Max(Vector2.Zero);
            _pan = _pan.Clamp(-panLimit, panLimit);
            center += _pan;
        }
        Vector2 origin = MinimapZoom > 1 && !Expanded
            ? center - (_playerPosition - Bounds.Position) / Bounds.Size * mapSize
            : center - mapSize / 2;
        _mapRect = new Rect2(origin, mapSize);
        QueueRedraw();
    }

    public override void _Draw()
    {
        Font font = GetThemeDefaultFont();
        Rect2 frame = _frameRect;
        if (Expanded)
        {
            DrawRect(new Rect2(Vector2.Zero, Size), new Color("#04101e"));
            DrawString(font, new Vector2(30, 48), "AZURE COAST", fontSize: 29, modulate: Cyan);
            DrawString(font, new Vector2(30, Size.Y - 24), "Scroll · Zoom     Drag · Pan     Click · Set waypoint", fontSize: 15, modulate: Cyan);
        }
        DrawRect(frame.Grow(2), Cyan);
        DrawRect(frame, new Color("#081a28"));
        // Source rectangles crop terrain without a secondary 3D camera.
        if (_terrain != null && frame.Intersects(_mapRect))
        {
            Rect2 visible = frame.Intersection(_mapRect);
            DrawTextureRectRegion(_terrain, visible,
                new Rect2((visible.Position - _mapRect.Position) / _mapRect.Size * _terrain.GetSize(), visible.Size / _mapRect.Size * _terrain.GetSize()));
        }
        for (int x = 0; x <= 8; x++)
        {
            Vector2 p = WorldToScreen(new(-64000 + x * 16000, -64000));
            if (p.X >= frame.Position.X && p.X <= frame.End.X)
                DrawLine(new(p.X, frame.Position.Y), new(p.X, frame.End.Y), new Color(Cyan, .15f));
        }
        for (int z = 0; z <= 9; z++)
        {
            Vector2 p = WorldToScreen(new(-64000, -64000 + z * 16000));
            if (p.Y >= frame.Position.Y && p.Y <= frame.End.Y)
                DrawLine(new(frame.Position.X, p.Y), new(frame.End.X, p.Y), new Color(Cyan, .15f));
        }
        foreach (Landmark place in Places)
        {
            Vector2 p = WorldToScreen(place.Position);
            if (!frame.Grow(-12).HasPoint(p)) continue;
            DrawCircle(p, Expanded ? 4 : 2, Gold);
            if (Expanded) DrawString(font, p + new Vector2(8, -7), place.Name, fontSize: 17, modulate: Colors.White);
        }
        if (SurvivalWorld is { } survival)
        {
            DrawSurvivalBoundary(frame);
            if (Expanded)
                foreach (var zone in SurvivalMapLayout.DispatchZones)
                    DrawSurvivalMarker(font, frame, new Vector3(zone.Center.X, 0, zone.Center.Z), Cyan, zone.Name);
            foreach (var ship in survival.Ships)
                DrawSurvivalMarker(font, frame, ship.Position, new Color("ffb45f"), ship.Name);
            foreach (var pickup in survival.Pickups)
            {
                Vector2 p = WorldToScreen(new(pickup.Position.X, pickup.Position.Z));
                if (frame.HasPoint(p)) DrawCircle(p, Expanded ? 3.2f : 2.2f, new Color("55f2ff"));
            }
            foreach (var bounty in survival.Bounties)
                DrawSurvivalMarker(font, frame, bounty.Sector, new Color("ff767e"), $"Tier {bounty.Tier} bounty");
        }
        if (SurvivalScouts is { } scouts)
            foreach (var flock in scouts.Flocks)
                DrawSurvivalMarker(font, frame, flock.Center, new Color("ffd477"), $"{SurvivalNpcModels.DroneName(flock.Kind)} ({flock.Alive})");
        if (SurvivalHotspot is { } hotspot)
            DrawSurvivalMarker(font, frame, hotspot.Position, new Color("ff8062"), "Convoy hotspot");

        Vector2 player = WorldToScreen(_playerPosition).Clamp(frame.Position + Vector2.One * 8, frame.End - Vector2.One * 8);
        if (Waypoint is Vector2 target)
        {
            Vector2 p = WorldToScreen(target).Clamp(frame.Position + Vector2.One * 7, frame.End - Vector2.One * 7);
            DrawLine(player, p, Gold, 1.5f, true);
            DrawCircle(p, 6, Gold, false, 2, true);
        }
        Vector2 forward = new(Mathf.Sin(_heading), -Mathf.Cos(_heading));
        _playerMarker[0] = player + forward * 10;
        _playerMarker[1] = player + forward.Rotated(2.5f) * 8;
        _playerMarker[2] = player + forward.Rotated(-2.5f) * 8;
        DrawColoredPolygon(_playerMarker, Colors.White);
        if (!Expanded)
        {
            Rect2 headerRect = new(frame.Position.X - 2, frame.Position.Y - 26, frame.Size.X + 4, 24);
            DrawRect(headerRect, new Color("#061826", 0.88f));
            DrawRect(headerRect, new Color(Cyan, 0.55f), false, 1f);
            DrawString(font, new(frame.Position.X + 6, frame.Position.Y - 9), _minimapCaption.ToUpperInvariant(), fontSize: 13, modulate: new Color("#d8f6ff"));

            Rect2 footerRect = new(frame.Position.X - 2, frame.End.Y + 2, frame.Size.X + 4, 22);
            DrawRect(footerRect, new Color("#061826", 0.88f));
            DrawRect(footerRect, new Color(Cyan, 0.45f), false, 1f);
            DrawString(font, new(frame.Position.X + 6, frame.End.Y + 17), $"M MAP · +/− ZOOM · {MinimapZoom:0.#}×", fontSize: 12, modulate: new Color("#c5e6f5"));
        }
    }

    private void DrawSurvivalBoundary(Rect2 frame)
    {
        Vector2 center2 = SurvivalProtocol.PlayCenter;
        Vector2 previous = WorldToScreen(center2 + Vector2.Right * SurvivalProtocol.SectorRadius);
        for (int step = 1; step <= 64; step++)
        {
            Vector2 current = WorldToScreen(center2 + Vector2.FromAngle(step * Mathf.Tau / 64f) * SurvivalProtocol.SectorRadius);
            if (frame.HasPoint(current) && frame.HasPoint(previous))
                DrawLine(previous, current, new Color("ffb45f"), 1.5f, true);
            previous = current;
        }
    }

    private void DrawSurvivalMarker(Font font, Rect2 frame, Vector3 world, Color color, string caption)
    {
        Vector2 position = WorldToScreen(new(world.X, world.Z));
        if (!frame.Grow(-8).HasPoint(position)) return;
        DrawCircle(position, Expanded ? 5 : 4, color, false, 2f, true);
        if (Expanded) DrawString(font, position + new Vector2(9, 16), caption, fontSize: 15, modulate: color);
    }

}
