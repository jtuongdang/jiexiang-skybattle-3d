using System.Collections.Generic;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Domination;

namespace SkyBattle3D.Mobile;

/// <summary>Safe-area-aware multi-touch HUD for the offline iPhone prototype.</summary>
public partial class MobileFlightHud : Control
{
    private enum Action { Steer, SwipeSteer, Fire, Rocket, Shield, Boost, ThrottleUp, ThrottleDown, RollLeft, RollRight, Pause, Resume, Restart, FreeFlight, Lobby }
    private readonly Dictionary<int, Action> _fingers = new();
    private readonly HashSet<int> _inside = new();
    private readonly Dictionary<Action, Rect2> _buttons = new();
    private PlayerAircraft _player = null!;
    private TrainingDirector _director = null!;
    private DominationSimulation? _domination;
    private CombatSimulation _combat = null!;
    private Vector2 _swipePosition;
    private Rect2 _safe;
    private Vector2 _stick;
    private float _unit = 1;
    private float Radius => 98 * _unit;
    private bool _paused;
    private readonly Dictionary<int, StyleBoxFlat> _styles = new();
    private readonly Color _cyan = new(0.2f, 0.87f, 1f);
    private readonly Color _gold = new(1f, 0.78f, 0.32f);

    public override void _Ready()
    {
        Name = "MobileControls";
        ProcessMode = ProcessModeEnum.Always;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var scene = GetParent().GetParent();
        _player = scene.GetNode<PlayerAircraft>("FalconX");
        _director = scene.GetNode<TrainingDirector>("TrainingDirector");
        _domination=scene.GetNodeOrNull<DominationSimulation>("DominationSimulation");
        _combat=scene.GetNode<CombatSimulation>("CombatSimulation");
        _player.TouchInput.Enabled = true;
        _player.Respawned += OnRespawned;
        Layout();
    }

    public override void _ExitTree()
    {
        if (IsInstanceValid(_player))
        {
            _player.Respawned -= OnRespawned;
            _player.TouchInput.Reset();
        }
        foreach (var style in _styles.Values) style.Dispose();
        if (_paused) GetTree().Paused = false;
    }

    private void Layout()
    {
        _unit = Mathf.Clamp(Size.Y / 900f, 0.65f, 1.4f);
        _safe = new Rect2(new Vector2(44, 22) * _unit, Size - new Vector2(88, 44) * _unit);
        if (OS.HasFeature("ios"))
        {
            Rect2I physical = DisplayServer.GetDisplaySafeArea();
            Vector2 screen = DisplayServer.ScreenGetSize();
            if (physical.Size.X > 0 && screen.X > 0 && screen.Y > 0)
            {
                Vector2 factor = Size / screen;
                _safe = new Rect2((Vector2)physical.Position * factor + Vector2.One * 18 * _unit,
                    (Vector2)physical.Size * factor - Vector2.One * 36 * _unit);
            }
        }
        float x = _safe.Position.X, y = _safe.End.Y, r = _safe.End.X, u = _unit;
        _stick = new Vector2(x + 150 * u, y - 150 * u);
        _buttons.Clear();
        _buttons[Action.ThrottleDown] = new Rect2(x + 12*u, y - 386*u, 122*u, 96*u);
        _buttons[Action.ThrottleUp] = new Rect2(x + 146*u, y - 386*u, 122*u, 96*u);
        _buttons[Action.RollLeft] = new Rect2(x + 285*u, y - 202*u, 100*u, 96*u);
        _buttons[Action.RollRight] = new Rect2(x + 285*u, y - 101*u, 100*u, 96*u);
        _buttons[Action.Fire] = new Rect2(r - 178*u, y - 178*u, 164*u, 164*u);
        _buttons[Action.Rocket] = new Rect2(r - 178*u, y - 284*u, 164*u, 94*u);
        _buttons[Action.Shield] = new Rect2(r - 178*u, y - 390*u, 164*u, 94*u);
        _buttons[Action.Boost] = new Rect2(r - 356*u, y - 126*u, 164*u, 112*u);
        _buttons[Action.Pause] = new Rect2(r - 146*u, _safe.Position.Y, 146*u, 96*u);
        Vector2 center = Size / 2;
        _buttons[Action.Resume] = new Rect2(center + new Vector2(-200,-65)*u, new Vector2(400,86)*u);
        _buttons[Action.Restart] = new Rect2(center + new Vector2(-200,38)*u, new Vector2(400,86)*u);
        _buttons[Action.Lobby] = new Rect2(center + new Vector2(-200,244)*u, new Vector2(400,86)*u);
        _buttons[Action.FreeFlight] = new Rect2(center + new Vector2(-200,141)*u, new Vector2(400,86)*u);
    }

    public override void _Process(double delta)
    {
        Layout();
        if (!_paused && MobileGameModes.Completed(_director.SessionMode)) Pause(true);
        QueueRedraw();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationApplicationPaused)
        {
            if (IsInstanceValid(_player)) Pause(true);
        }
    }

    private void Pause(bool value)
    {
        _paused = value;
        ResetTouches();
        _player.GameplayOverlayBlockingInput = value;
        GetTree().Paused = value;
    }

    private void OnRespawned(string reason) => ResetTouches();

    private void ResetTouches()
    {
        _fingers.Clear();
        _inside.Clear();
        _player.TouchInput.Reset();
    }

    public override void _Input(InputEvent ev)
    {
        if (ev is InputEventScreenTouch touch)
        {
            if (!touch.Pressed || touch.Canceled) Release(touch.Index);
            else Press(touch.Index, touch.Position);
            GetViewport().SetInputAsHandled();
        }
        else if (ev is InputEventScreenDrag drag)
        {
            Move(drag.Index, drag.Position);
            GetViewport().SetInputAsHandled();
        }
        // Editor preview supports mouse dragging without emulating one finger on the actual phone.
        else if (OS.HasFeature("editor") && ev is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
        {
            if (mouse.Pressed) Press(-1, mouse.Position); else Release(-1);
        }
        else if (OS.HasFeature("editor") && ev is InputEventMouseMotion motion && _fingers.ContainsKey(-1))
            Move(-1, motion.Position);
    }

    private void Press(int id, Vector2 position)
    {
        if (_paused)
        {
            if (!MobileGameModes.Completed(_director.SessionMode) && _buttons[Action.Resume].HasPoint(position)) Pause(false);
            else if (_buttons[Action.Restart].HasPoint(position)) { Pause(false); MobileGameModes.Start(_director,MobileGameModes.FromSession(_director.SessionMode)); }
            else if (_buttons[Action.FreeFlight].HasPoint(position)) { Pause(false); _director.StartFreeFlight(captureMouse: false); }
            else if (_buttons[Action.Lobby].HasPoint(position))
            {
                Pause(false);
                _player.GameplayOverlayBlockingInput = true;
                GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, "res://scenes/mobile/MobilePlaytest.tscn");
            }
            return;
        }
        if (_buttons[Action.Pause].HasPoint(position)) { Pause(true); return; }
        foreach (var (action, rect) in _buttons)
        {
            if (action >= Action.Pause || !rect.HasPoint(position)) continue;
            _fingers[id] = action;
            _inside.Add(id);
            if (action == Action.Rocket) _player.TouchInput.RequestMissile();
            if (action == Action.Shield) _player.TouchInput.RequestAbility();
            UpdateHeld();
            return;
        }
        if (position.DistanceTo(_stick) <= Radius * 1.5f && !_fingers.ContainsValue(Action.Steer))
        {
            _fingers[id] = Action.Steer;
            Move(id, position);
            return;
        }
        // Buttons win hit-testing. The steering finger never becomes a weapon press when crossing them.
        if (position.X >= Size.X * 0.48f && _safe.HasPoint(position) && !_fingers.ContainsValue(Action.SwipeSteer))
        {
            _fingers[id] = Action.SwipeSteer;
            _swipePosition = position;
            _player.TouchInput.ReleaseSwipe();
        }
    }

    private void Move(int id, Vector2 position)
    {
        if (!_fingers.TryGetValue(id, out Action action)) return;
        if (action == Action.Steer)
        {
            Vector2 aim = ((position - _stick) / Radius).LimitLength();
            _player.TouchInput.StickAim = aim.Length() < 0.1f ? Vector2.Zero : aim.Normalized() * ((aim.Length() - 0.1f) / 0.9f);
        }
        else if (action == Action.SwipeSteer)
        {
            // Use screen height for both axes so sensitivity matches across landscape aspect ratios.
            _player.TouchInput.DragAim((position - _swipePosition) / Mathf.Max(1, Size.Y));
            _swipePosition = position;
        }
        else
        {
            if (_buttons[action].HasPoint(position)) _inside.Add(id); else _inside.Remove(id);
            UpdateHeld();
        }
    }

    private void Release(int id)
    {
        if (_fingers.Remove(id, out Action action))
        {
            if (action == Action.Steer) _player.TouchInput.StickAim = Vector2.Zero;
            if (action == Action.SwipeSteer) _player.TouchInput.ReleaseSwipe();
        }
        _inside.Remove(id);
        UpdateHeld();
    }

    private bool Held(Action action) => _fingers.Any(pair => pair.Value == action && _inside.Contains(pair.Key));
    private void UpdateHeld()
    {
        var input = _player.TouchInput;
        input.Primary = Held(Action.Fire);
        input.Boost = Held(Action.Boost);
        input.Throttle = (Held(Action.ThrottleUp) ? 1 : 0) - (Held(Action.ThrottleDown) ? 1 : 0);
        input.Roll = (Held(Action.RollRight) ? 1 : 0) - (Held(Action.RollLeft) ? 1 : 0);
    }

    private void Text(Vector2 position, string text, int size = 25, Color? color = null)
        => DrawString(ThemeDB.FallbackFont, position, text, fontSize: Mathf.RoundToInt(size*_unit), modulate: color ?? Colors.White);

    private void Button(Action action, string label, Color? color = null)
    {
        Rect2 rect = _buttons[action];
        Color accent = color ?? _cyan;
        int key = (accent == _gold ? 2 : 0) + (Held(action) ? 1 : 0);
        if (!_styles.TryGetValue(key, out var style))
        {
            style = new StyleBoxFlat
            {
                BgColor = Held(action) ? new Color(accent,0.48f) : new Color(0.025f,0.065f,0.1f,0.8f),
                BorderColor = accent, BorderWidthLeft=2, BorderWidthRight=2, BorderWidthTop=2, BorderWidthBottom=2,
                CornerRadiusTopLeft=18, CornerRadiusTopRight=18, CornerRadiusBottomLeft=18, CornerRadiusBottomRight=18
            };
            _styles[key] = style;
        }
        DrawStyleBox(style,rect);
        int font=Mathf.RoundToInt(25*_unit);
        while(font>14*_unit && ThemeDB.FallbackFont.GetStringSize(label,fontSize:font).X>rect.Size.X-14*_unit) font--;
        float width=ThemeDB.FallbackFont.GetStringSize(label,fontSize:font).X;
        DrawString(ThemeDB.FallbackFont,rect.GetCenter()+new Vector2(-width/2,font*0.32f),label,
            fontSize:font,modulate:accent);
    }

    public override void _Draw()
    {
        if (!IsInstanceValid(_player)) return;
        float u = _unit;
        var combat = _player.CombatState;
        var flight = _player.State;
        Vector2 origin = _safe.Position;
        DrawPlayerStatus(origin);
        Text(new Vector2(_safe.End.X-312*u,origin.Y+35*u),$"{Engine.GetFramesPerSecond()} FPS",24,_cyan);
        DrawMatchStatus();
        var camera = GetViewport().GetCamera3D();
        Vector2 aim = Size/2;
        DrawArc(aim,15*u,0,Mathf.Tau,32,_cyan,2*u,true);
        DrawLine(aim-new Vector2(25,0)*u,aim-new Vector2(10,0)*u,_cyan,2*u,true);
        DrawLine(aim+new Vector2(10,0)*u,aim+new Vector2(25,0)*u,_cyan,2*u,true);
        Text(new Vector2(Size.X/2-210*u, _safe.End.Y-20*u),
            "VUỐT BÊN PHẢI ĐỂ LÁI VÀ NGẮM",20,_cyan);
        // Radar covers distant contacts; keep the central aim area readable for actionable targets.
        int marked=combat.CandidateTargetId;
        float closest=float.PositiveInfinity;
        if(marked<0 && camera!=null)
        foreach(var bot in _director.SpawnedBots)
        {
            if(!IsInstanceValid(bot) || !bot.CombatState.IsAlive || bot.TeamId==_player.TeamId ||
                bot.CombatState.IsStealthCloaked || camera.IsPositionBehind(bot.GlobalPosition)) continue;
            float distance=bot.GlobalPosition.DistanceTo(_player.GlobalPosition);
            if(distance<closest && distance<=_combat.Config.MissileLockRange*1.25f) { closest=distance; marked=bot.ActorId; }
        }
        foreach (var bot in _director.SpawnedBots)
        {
            if (!IsInstanceValid(bot) || !bot.CombatState.IsAlive || camera == null || camera.IsPositionBehind(bot.GlobalPosition)) continue;
            bool ally=bot.TeamId==_player.TeamId;
            if(!ally && bot.CombatState.IsStealthCloaked) continue;
            float distance=bot.GlobalPosition.DistanceTo(_player.GlobalPosition);
            if(distance>_combat.Config.MissileLockRange*1.25f) continue;
            Vector2 point=camera.UnprojectPosition(bot.GlobalPosition);
            if(!_safe.HasPoint(point) || (point.X<_safe.Position.X+440*u && point.Y<_safe.Position.Y+180*u) ||
                (point.X>_safe.End.X-400*u && point.Y<_safe.Position.Y+260*u)) continue;
            if(ally) DrawArc(point,9*u,0,Mathf.Pi,12,_cyan,2*u,true);
            else
            {
                Color target=bot.ActorId==marked?_gold:new Color(1,0.34f,0.16f);
                DrawRect(new Rect2(point-Vector2.One*24*u,Vector2.One*48*u),target,false,2*u);
                if(bot.ActorId==marked) Text(point+new Vector2(30,-25)*u,$"{distance:0} m",22,_gold);
            }
        }
        float progress = combat.LockProgress01;
        Text(aim+new Vector2(-70,62)*u,$"KHÓA {progress*100:0}%",24,progress>=1 ? _gold : _cyan);
        DrawCircle(_stick,Radius,new Color(0.02f,0.06f,0.09f,0.65f));
        DrawArc(_stick,Radius,0,Mathf.Tau,64,_cyan,3*u,true);
        DrawCircle(_stick+_player.TouchInput.StickAim*Radius,38*u,new Color(_cyan,0.65f));
        Button(Action.ThrottleDown,"GA −"); Button(Action.ThrottleUp,"GA +");
        Button(Action.RollLeft,"LĂN ←"); Button(Action.RollRight,"LĂN →");
        Button(Action.Fire,_combat.CanUseTrainingLaser(_player)?"LASER":"BẮN",_gold); Button(Action.Rocket,$"ROCKET {combat.MissileCharges}",_gold);
        Button(Action.Shield,combat.AbilityCooldownTimer>0?$"HỒI {combat.AbilityCooldownTimer:0.0}s":AircraftCatalog.Get(_player.SelectedClassId).AbilityHudShortName); Button(Action.Boost,"BOOST"); Button(Action.Pause,"DỪNG");
        DrawRadar();
        DrawWarnings();
        if (_paused)
        {
            DrawRect(new Rect2(Vector2.Zero,Size),new Color(0.01f,0.025f,0.045f,0.92f));
            Text(Size/2+new Vector2(-190,-115)*u,MobileGameModes.Completed(_director.SessionMode)?"KẾT QUẢ TRẬN ĐẤU":"SKYBATTLE · TẠM DỪNG",30,_gold);
            if(MobileGameModes.Completed(_director.SessionMode)) DrawResult();
            if (!MobileGameModes.Completed(_director.SessionMode)) Button(Action.Resume,"TIẾP TỤC");
            Button(Action.Restart,"CHƠI LẠI"); Button(Action.FreeFlight,"BAY TỰ DO"); Button(Action.Lobby,"VỀ SẢNH");
        }
    }
}
