using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Network;

namespace SkyBattle3D.UI;

public partial class FlightHud
{
    private WorldNavigationView? _worldNavigation;
    private CompassView? _compass;
    private double _performanceTimer;
    private string _lastRegion = "";
    private string _pendingRegion = "";
    private double _regionDwell;
    private readonly Queue<(string Text, double Expires)> _notifications = new();
    private readonly List<string> _notificationHistory = new();
    private Label? _toastLabel;
    private bool _historyOpen;
    private bool _notificationsDirty = true;
    private Input.MouseModeEnum _mapPreviousMouse;

    private void BuildNavigation(Control root)
    {
        _compass = PlaceHud(root, new CompassView(), new Rect2(-360, 0, 720, 80), new Vector2(.5f, 0));
        _toastLabel = PlaceHud(root, HudLabel("", 18, HudCyan), new Rect2(30, 115, 500, 145));
        BuildRankAndCursorHud(root);
        if (GetParent().GetNodeOrNull("AzureCoastWorld") == null && GetParent().Name != "AzureCoastFlightScene") return;
        _worldNavigation = new WorldNavigationView { Name = "WorldNavigation", Theme = root.Theme };
        AddChild(_worldNavigation);
        _worldNavigation.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _worldNavigation.OpenChanged += OnWorldMapToggled;
    }

    private void OnWorldMapToggled(bool open)
    {
        if (_hudRoot != null) _hudRoot.Visible = !open;
        _hudRefreshRemaining = 0;
        _visibilityRefreshRemaining = 0;
        if (_aircraft == null) return;

        _aircraft.WorldMapBlockingInput = open;
        if (open)
        {
            _mapPreviousMouse = Input.MouseMode;
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
        else
        {
            _aircraft.SuppressNextClickFire();
            Input.MouseMode = _aircraft.GameplayOverlayBlockingInput ? Input.MouseModeEnum.Visible : _mapPreviousMouse;
        }
    }

    public override void _Input(InputEvent input)
    {
        if (_compass == null) return;
        if (HandleRankAndCursorInput(input)) return;
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (_worldNavigation?.SearchFocused == true && key.PhysicalKeycode != Key.Escape) return;
        if (_worldNavigation?.Expanded == true && (key.PhysicalKeycode == Key.M || key.PhysicalKeycode == Key.Escape))
        {
            _worldNavigation.SetExpanded(false);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_settingsOpen || IsResultModalVisible || _modeSelectModal?.Visible == true
            || _onlineLobbyModal?.Visible == true || _eliminationModal?.Visible == true) return;
        if (_worldNavigation?.Expanded == true) return;
        if (key.PhysicalKeycode == Key.M && _worldNavigation != null)
        {
            _worldNavigation.SetExpanded(true);
            _hudRefreshRemaining = 0;
            GetViewport().SetInputAsHandled();
        }
        if (_worldNavigation != null && !_worldNavigation.Expanded && (key.Unicode == '+' || key.Unicode == '-'))
        {
            _worldNavigation.MinimapZoom = Mathf.Clamp(_worldNavigation.MinimapZoom * (key.Unicode == '+' ? 1.5f : 1 / 1.5f), 1, 12);
            GetViewport().SetInputAsHandled();
        }
        if (key.PhysicalKeycode == Key.F10)
        {
            _minimalHud = !_minimalHud;
            _hudRefreshRemaining = 0;
            GetViewport().SetInputAsHandled();
        }
        if (key.PhysicalKeycode == Key.J)
        {
            _historyOpen = !_historyOpen;
            _notificationsDirty = true;
            RefreshNotifications();
            GetViewport().SetInputAsHandled();
        }
    }

    private void PushNotification(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || (_notificationHistory.Count > 0 && _notificationHistory[^1] == text)) return;
        _notificationHistory.Add(text);
        if (_notificationHistory.Count > 30) _notificationHistory.RemoveAt(0);
        _notifications.Enqueue((text, Time.GetTicksMsec() / 1000.0 + 7));
        while (_notifications.Count > 3) _notifications.Dequeue();
        _notificationsDirty = true;
    }

    private void UpdateNavigation(double delta, bool refreshHud)
    {
        ICombatActor? anchor = _onlineClient?.IsSpectatingElimination == true ? _onlineClient.SpectatedAircraft : _aircraft;
        if (anchor != null)
        {
            Vector3 forward = -anchor.CombatBasis.Z;
            float heading = Mathf.Atan2(forward.X, -forward.Z);
            Vector3 position = anchor.CombatPosition;
            Vector2 mapPosition = new(position.X, position.Z);
            if (_worldNavigation?.Expanded != true)
                _compass?.UpdateHeading(heading, _worldNavigation?.Waypoint, mapPosition, refreshHud);
            if (_worldNavigation != null)
            {
                _worldNavigation.Visible = _worldNavigation.Expanded || !_minimalHud;
                _regionDwell += delta;
                if (refreshHud)
                {
                    _worldNavigation.SurvivalWorld = _onlineClient?.LatestSurvivalWorld;
                    _worldNavigation.SurvivalScouts = _onlineClient?.LatestSurvivalScouts;
                    _worldNavigation.SurvivalHotspot = _onlineClient?.LatestSurvivalHotspot;
                    Vector3 velocity = anchor.CombatVelocity;
                    _worldNavigation.UpdateAircraft(mapPosition, heading, new Vector2(velocity.X, velocity.Z).Length());
                    string region = _worldNavigation.Region;
                    if (_pendingRegion != region)
                    {
                        _pendingRegion = region;
                        _regionDwell = 0;
                    }
                    if (region != _lastRegion && (_lastRegion.Length == 0 || _regionDwell >= 1))
                    {
                        PushNotification($"Entering {region}");
                        _lastRegion = region;
                    }
                }
            }
        }

        if (refreshHud) RefreshNotifications();
    }

    private void RefreshNotifications()
    {
        if (_toastLabel == null) return;
        double now = Time.GetTicksMsec() / 1000.0;
        while (_notifications.TryPeek(out var toast) && toast.Expires < now)
        {
            _notifications.Dequeue();
            _notificationsDirty = true;
        }
        if (!_notificationsDirty || _worldNavigation?.Expanded == true) return;
        _notificationsDirty = false;
        int first = Math.Max(0, _notificationHistory.Count - 6);
        _toastLabel.Text = _historyOpen
            ? "HISTORY · J to close\n" + string.Join("\n", _notificationHistory.GetRange(first, _notificationHistory.Count - first))
            : string.Join("\n", System.Linq.Enumerable.Select(_notifications, item => item.Text));
    }

    private sealed partial class CompassView : Control
    {
        private static readonly string[] TickLabels =
        {
            "N", "15", "30", "NE", "60", "75", "E", "105", "120", "SE", "150", "165",
            "S", "195", "210", "SW", "240", "255", "W", "285", "300", "NW", "330", "345"
        };

        private readonly Vector2[] _headingMarker = new Vector2[3];
        private readonly Vector2[] _leftFadePts = new Vector2[4];
        private readonly Vector2[] _rightFadePts = new Vector2[4];
        private static readonly Color CompassBgDark = new("#061626", 0.52f);
        private static readonly Color CompassBgClear = new("#061626", 0.0f);
        private static readonly Color[] LeftFadeColors = { CompassBgClear, CompassBgDark, CompassBgDark, CompassBgClear };
        private static readonly Color[] RightFadeColors = { CompassBgDark, CompassBgClear, CompassBgClear, CompassBgDark };
        private float _headingDegrees = float.NaN;
        private Vector2? _waypoint;
        private float _waypointBearing;
        private string _waypointDistance = "";

        public void UpdateHeading(float heading, Vector2? waypoint, Vector2 player, bool refreshWaypoint)
        {
            float degrees = Mathf.PosMod(Mathf.RadToDeg(heading), 360);
            bool changed = float.IsNaN(_headingDegrees) ||
                Mathf.Abs(Mathf.PosMod(degrees - _headingDegrees + 180, 360) - 180) >= .1f;
            if (changed) _headingDegrees = degrees;
            if (waypoint != _waypoint || (refreshWaypoint && waypoint.HasValue))
            {
                _waypoint = waypoint;
                if (waypoint is Vector2 target)
                {
                    _waypointBearing = WorldNavigationView.Bearing(target - player);
                    _waypointDistance = FormattableString.Invariant($"{target.DistanceTo(player) / 1000:F1} km");
                }
                changed = true;
            }
            if (changed) QueueRedraw();
        }
        public override void _Draw()
        {
            // Subtle dark fade behind the compass tape (zero per-frame allocations).
            const float tapeHeight = 44f;
            const float edgeFade = 88f;
            _leftFadePts[0] = Vector2.Zero;
            _leftFadePts[1] = new(edgeFade, 0);
            _leftFadePts[2] = new(edgeFade, tapeHeight);
            _leftFadePts[3] = new(0, tapeHeight);
            DrawPolygon(_leftFadePts, LeftFadeColors);
            DrawRect(new Rect2(edgeFade, 0, Mathf.Max(0, Size.X - edgeFade * 2f), tapeHeight), CompassBgDark);
            _rightFadePts[0] = new(Size.X - edgeFade, 0);
            _rightFadePts[1] = new(Size.X, 0);
            _rightFadePts[2] = new(Size.X, tapeHeight);
            _rightFadePts[3] = new(Size.X - edgeFade, tapeHeight);
            DrawPolygon(_rightFadePts, RightFadeColors);

            Font font = GetThemeDefaultFont();
            float heading = float.IsNaN(_headingDegrees) ? 0 : _headingDegrees;
            int first = Mathf.CeilToInt((heading - 55) / 5) * 5;
            for (int degree = first; degree <= heading + 55; degree += 5)
            {
                float x = Size.X / 2 + (degree - heading) * Size.X / 110;
                DrawLine(new(x, 0), new(x, degree % 15 == 0 ? 13 : 7), Colors.White);
                if (degree % 15 != 0) continue;
                string label = TickLabels[((degree + 360) % 360) / 15];
                DrawString(font, new(x - 11, 34), label, fontSize: 18, modulate: new Color(0, 0, 0, .85f));
                DrawString(font, new(x - 12, 33), label, fontSize: 18, modulate: Colors.White);
            }
            _headingMarker[0] = new(Size.X / 2 - 6, 0);
            _headingMarker[1] = new(Size.X / 2 + 6, 0);
            _headingMarker[2] = new(Size.X / 2, 8);
            DrawColoredPolygon(_headingMarker, Colors.White);
            if (_waypoint.HasValue)
            {
                float relative = Mathf.PosMod(_waypointBearing - heading + 180, 360) - 180;
                float x = Size.X / 2 + Mathf.Clamp(relative, -52, 52) * Size.X / 110;
                DrawCircle(new(x, 49), 5, HudGold, false, 2);
                DrawString(font, new(x - 35, 72), _waypointDistance, fontSize: 16, modulate: HudGold);
            }
        }
    }
}
