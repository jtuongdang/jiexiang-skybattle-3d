using Godot;
using System.Linq;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Modes;

namespace SkyBattle3D.Mobile;

public partial class MobileFlightHud
{
    private void Bar(Vector2 position,string title,float current,float maximum,Color color)
    {
        Text(position,title,19,color);
        Rect2 bar=new(position+new Vector2(120,-17)*_unit,new Vector2(240,12)*_unit);
        DrawRect(bar,new Color(0.1f,0.16f,0.22f,0.9f));
        DrawRect(new Rect2(bar.Position,new Vector2(bar.Size.X*Mathf.Clamp(current/Mathf.Max(maximum,1),0,1),bar.Size.Y)),color);
    }
    private void DrawPlayerStatus(Vector2 origin)
    {
        float u=_unit;
        var combat=_player.CombatState;
        var state=_player.State;
        DrawRect(new Rect2(origin,new Vector2(420,164)*u),new Color(0.015f,0.04f,0.07f,0.8f));
        Text(origin+new Vector2(16,30)*u,SkyBattle3D.Flight.AircraftCatalog.Get(_player.SelectedClassId).DisplayName,22,_gold);
        Bar(origin+new Vector2(16,66)*u,$"HP {combat.Health:0}",combat.Health,combat.MaxHealth,new Color("6AE1A2"));
        Bar(origin+new Vector2(16,101)*u,$"GIÁP {combat.Shield:0}",combat.Shield,combat.MaxShield,_cyan);
        Text(origin+new Vector2(16,143)*u,$"{state.CurrentSpeed*3.6f:0} km/h · GA {state.Throttle*100:0}% · BOOST {state.BoostEnergy:0}",21,_gold);
    }
    private static string Clock(float seconds)
    {
        int time=Mathf.CeilToInt(Mathf.Max(seconds,0));
        return $"{time/60:00}:{time%60:00}";
    }
    private void DrawMatchStatus()
    {
        if(IsOnlineSession) { DrawOnlineStatus(); return; }
        Vector2 middle=new(Size.X/2,_safe.Position.Y+29*_unit);
        GameSessionMode session=_director.SessionMode;
        string title=MobileGameModes.Name(MobileGameModes.FromSession(session));
        Text(middle-new Vector2(145,0)*_unit,title,26,_gold);
        string status=session switch
        {
            GameSessionMode.FreeFlight => "Bay khám phá · DỪNG để đổi chế độ",
            GameSessionMode.DominationActive or GameSessionMode.DominationCompleted when _domination!=null
                => $"XANH {_domination.BlueScore}  —  {_domination.RedScore} ĐỎ · {Clock(_domination.RemainingSeconds)}",
            GameSessionMode.TeamDeathmatchActive or GameSessionMode.TeamDeathmatchCompleted
                => $"XANH {_director.TdmBlueScore} — {_director.TdmRedScore} ĐỎ · {Clock(_director.TdmRemainingSeconds)} · Đích {_director.TdmActiveTargetScore}",
            GameSessionMode.FreeForAllActive or GameSessionMode.FreeForAllCompleted
                => $"ĐIỂM {_director.GetFfaScore(_player.ActorId)}/{_director.FfaActiveTargetScore} · {Clock(_director.FfaRemainingSeconds)}",
            GameSessionMode.SurvivalActive or GameSessionMode.SurvivalCompleted
                => $"ĐỢT {_director.SurvivalCurrentWave} · CÒN {_director.SurvivalEnemiesRemaining} ĐỊCH · HẠ {_director.SurvivalTotalEnemiesDestroyed}",
            _ => $"HUẤN LUYỆN · {Mathf.Min(4,(int)_director.CurrentStep+1)}/4"
        };
        Text(middle+new Vector2(-255,38)*_unit,status,24);
        if(session==GameSessionMode.TrainingActive)
        {
            string instruction=_director.CurrentStep switch
            {
                TrainingStep.FindTarget => "Joystick / vuốt phải để đưa mục tiêu vào tâm",
                TrainingStep.TailTarget => "GA + / BOOST để bám đuôi mục tiêu",
                TrainingStep.GunElimination => "Giữ BẮN / LASER và hạ mục tiêu trong khung đỏ",
                TrainingStep.MissileAndDogfight => $"Khóa rồi ROCKET · Trúng {_director.Stage4MissileHits}/1 · Hạ {_director.Stage4Kills}/2",
                _ => "Hoàn thành huấn luyện"
            };
            Text(middle+new Vector2(-265,77)*_unit,instruction,22,_cyan);
        }
        if(session is GameSessionMode.DominationActive or GameSessionMode.DominationCompleted && _domination!=null)
        {
            int i=0;
            foreach(var zone in _domination.Zones)
            {
                Color color=zone.OwnerTeam==1?_cyan:zone.OwnerTeam==2?new Color("FF6A55"):_gold;
                string label=$"{zone.Id}: "+(zone.IsContested?"TRANH CHẤP":zone.CapturingTeam!=0?$"{zone.CaptureProgress01*100:0}%":zone.OwnerTeam==0?"TRỐNG":zone.OwnerTeam==1?"XANH":"ĐỎ");
                Text(middle+new Vector2(-265+i*195,79)*_unit,label,23,color);
                i++;
            }
            var closest=_domination.Zones.OrderBy(z=>z.WorldPosition.DistanceSquaredTo(_player.GlobalPosition)).FirstOrDefault();
            if(closest!=null) Text(middle+new Vector2(-220,115)*_unit,$"{closest.Id} · {_player.GlobalPosition.DistanceTo(closest.WorldPosition):0}m · Độ cao {closest.MinAltitudeY:0}–{closest.MaxAltitudeY:0}m",21,_cyan);
        }
    }
    private void DrawRadar()
    {
        ICombatActor? anchor = _online?.IsSpectatingElimination == true ? _online.SpectatedAircraft : _player;
        if (anchor == null) return;

        Vector3 anchorPosition = anchor.CombatPosition;
        Vector2 center=new(_safe.End.X-278*_unit,_safe.Position.Y+155*_unit);
        float radius=72*_unit;
        DrawCircle(center,radius,new Color(0.01f,0.035f,0.06f,0.78f));
        DrawArc(center,radius,0,Mathf.Tau,48,_cyan,1.5f*_unit,true);
        Vector3 forward=-anchor.CombatBasis.Z;
        Vector2 heading=new Vector2(forward.X,forward.Z).Normalized();
        float angle=Mathf.Atan2(heading.Y,heading.X)+Mathf.Pi/2;
        Vector2 Dot(Vector3 position)
        {
            Vector3 delta=position-anchorPosition;
            return center+new Vector2(delta.X,delta.Z).Rotated(-angle).LimitLength(1600)/1600*radius*0.86f;
        }
        if((_director.SessionMode==GameSessionMode.DominationActive ||
            (IsOnlineSession && _online?.ActiveSessionMode==SkyBattle3D.Network.ServerSessionMode.Domination)) && _domination!=null)
        foreach(var zone in _domination.Zones)
        {
            Vector2 point=Dot(zone.WorldPosition);
            DrawRect(new Rect2(point-Vector2.One*4*_unit,Vector2.One*8*_unit),_gold);
        }
        foreach(var bot in TargetActors)
            if(bot.ActorId!=anchor.ActorId && bot.CombatState.IsAlive && (bot.TeamId==anchor.TeamId || !bot.CombatState.IsStealthCloaked))
                DrawCircle(Dot(bot.CombatPosition),3.5f*_unit,bot.TeamId==anchor.TeamId?_cyan:new Color("FF6A55"));
        if(IsOnlineSession && _online?.ActiveSessionMode==SkyBattle3D.Network.ServerSessionMode.EndlessAirspace &&
            _endless?.SupplyDrop is {EventId:>0,Status:SkyBattle3D.Endless.SupplyDropStatus.Active} supply)
        {
            Vector2 point=Dot(supply.Position);
            DrawRect(new Rect2(point-Vector2.One*5*_unit,Vector2.One*10*_unit),_gold);
        }
        DrawColoredPolygon([center+new Vector2(0,-8)*_unit,center+new Vector2(-6,6)*_unit,center+new Vector2(6,6)*_unit],Colors.White);
    }
    private void DrawWarnings()
    {
        string warning=_player.CombatState.IncomingMissileCount>0?"⚠ TÊN LỬA ĐANG BÁM ĐUÔI · BOOST!":
            _player.CombatState.Health<_player.CombatState.MaxHealth*0.25f?"⚠ MÁY BAY HƯ HẠI NẶNG":string.Empty;
        if(warning.Length>0) Text(new Vector2(Size.X/2-260*_unit,_safe.End.Y-90*_unit),warning,27,new Color("FF7055"));
        if(!_player.CombatState.IsAlive && !IsOnlineSession && !MobileGameModes.Completed(_director.SessionMode))
            Text(Size/2+new Vector2(-170,125)*_unit,$"HỒI SINH SAU {_player.CombatState.RespawnTimer:0.0}s",28,_gold);
    }
    private void DrawResult()
    {
        string result=_director.SessionMode switch
        {
            GameSessionMode.TrainingCompleted=>"HOÀN THÀNH HUẤN LUYỆN",
            GameSessionMode.DominationCompleted when _domination!=null=>Outcome(_domination.Outcome),
            GameSessionMode.TeamDeathmatchCompleted=>Outcome(_director.TdmOutcome),
            GameSessionMode.SurvivalCompleted=>$"VƯỢT {_director.SurvivalWavesCleared} ĐỢT · HẠ {_director.SurvivalTotalEnemiesDestroyed}",
            _=>$"ĐIỂM {_director.GetFfaScore(_player.ActorId)}/{_director.FfaActiveTargetScore}"
        };
        Text(Size/2+new Vector2(-220,-55)*_unit,result,27,_gold);
        Text(Size/2+new Vector2(-175,-13)*_unit,$"HẠ {_player.CombatState.Kills} · TỔN THẤT {_player.CombatState.Deaths}",24);
    }
    private static string Outcome(MatchOutcome outcome)=>outcome switch
    {
        MatchOutcome.BlueVictory=>"ĐỘI XANH CHIẾN THẮNG",
        MatchOutcome.RedVictory=>"ĐỘI ĐỎ CHIẾN THẮNG",
        _=>"HAI ĐỘI HÒA NHAU"
    };
}
