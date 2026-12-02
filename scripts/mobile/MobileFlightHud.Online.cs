using System.Collections.Generic;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.World;

namespace SkyBattle3D.Mobile;

public partial class MobileFlightHud
{
    private OnlineClientController? _online;
    private EndlessAirspaceSimulation? _endless;
    private bool _onlineSession, _onlineResultShown;
    internal bool MenuOpen => _paused;
    internal bool IsOnlineSession => _onlineSession || _online?.State is OnlineConnectionState.Connecting or OnlineConnectionState.InMatch ||
        _director.SessionMode is GameSessionMode.OnlineLobby or GameSessionMode.OnlineDominationActive or
        GameSessionMode.OnlineDominationCompleted or GameSessionMode.OnlineEndlessActive or GameSessionMode.OnlineElimination;
    private bool OnlineCompleted => _online?.State==OnlineConnectionState.InMatch &&
        (_online.ActiveSessionMode==ServerSessionMode.Elimination ? _online.EliminationState.Phase==RoomPhase.Finished :
         _online.ActiveSessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle &&
         _domination?.Outcome is MatchOutcome.BlueVictory or MatchOutcome.RedVictory or MatchOutcome.Draw);
    private IEnumerable<ICombatActor> TargetActors => IsOnlineSession
        ? _combat.Actors.Values.Where(a=>a.ActorId!=_player.ActorId)
        : _director.SpawnedBots.Cast<ICombatActor>();
    private bool ActionVisible(Action action) => action switch
    {
        Action.Carrier => IsOnlineSession && _online?.State==OnlineConnectionState.InMatch && _online.ActiveSessionMode==ServerSessionMode.CarrierBattle,
        Action.Spectate => IsOnlineSession && _online?.State==OnlineConnectionState.InMatch &&
            _online.ActiveSessionMode==ServerSessionMode.Elimination && _online.EliminationState.Phase==RoomPhase.Playing && !_online.RoomCanFly,
        Action.Crown or Action.Singularity => _player.CombatState.Titanclaw != null,
        _ => true
    };
    private void DrawOnlineStatus()
    {
        if(_online==null) return;
        Vector2 middle=new(Size.X/2,_safe.Position.Y+29*_unit);
        Text(middle-new Vector2(225,0)*_unit,MobileOnlineMenu.ModeName(_online.ActiveSessionMode),25,_gold);
        string detail;
        if (_online.IsReconnecting) detail = "MẤT KẾT NỐI · ĐANG THỬ VÀO LẠI PHÒNG…";
        else if(_online.State!=OnlineConnectionState.InMatch) detail="ĐANG KẾT NỐI MÁY CHỦ… · MENU để về sảnh";
        else if(_online.ActiveSessionMode==ServerSessionMode.Elimination)
        {
            var room=_online.EliminationState;
            detail=room.Phase switch
            {
                RoomPhase.Waiting=> $"PHÒNG {LaunchContext.RoomCode} · {room.Standings.Length}/{room.Capacity} · CHỜ ADMIN BẮT ĐẦU",
                RoomPhase.Playing=>_online.RoomCanFly?$"CÒN {room.Standings.Count(s=>s.Alive)} CHIẾN CƠ":
                    "ĐANG QUAN SÁT · "+_online.SpectatedCallsign,
                RoomPhase.Finished=>"TRẬN ĐÃ KẾT THÚC · VỀ SẢNH ĐỂ CHỌN PHÒNG MỚI",
                _=>"PHÒNG ĐÃ ĐÓNG"
            };
        }
        else if(_online.ActiveSessionMode==ServerSessionMode.CarrierBattle && _domination!=null)
        {
            string Ship(int team)
            {
                var ship=_combat.Actors.Values.FirstOrDefault(a=>a.TeamId==team && a.CombatState.AircraftClass==AircraftClassId.Colossus);
                return ship==null?"—":$"{ship.CombatState.Health/Mathf.Max(1,ship.CombatState.MaxHealth)*100:0}%";
            }
            detail=$"TÀU XANH {Ship(1)} — TÀU ĐỎ {Ship(2)} · {Clock(_domination.RemainingSeconds)}";
        }
        else if(_online.ActiveSessionMode==ServerSessionMode.Domination && _domination!=null)
            detail=$"XANH {_domination.BlueScore} — {_domination.RedScore} ĐỎ · {Clock(_domination.RemainingSeconds)}";
        else if (_online.ActiveSessionMode == ServerSessionMode.OpenSurvival)
            detail = $"{_online.SurvivalOnlinePilots}/{_online.SurvivalPlayerCapacity} PHI CÔNG · HẠ {_player.CombatState.Kills} · TỔN THẤT {_player.CombatState.Deaths}";
        else detail=$"{_online.LatestRoster.Length} PHI CÔNG · HẠ {_player.CombatState.Kills} · TỔN THẤT {_player.CombatState.Deaths}";
        Text(middle+new Vector2(-290,38)*_unit,detail,23);
        Text(middle+new Vector2(-220,75)*_unit,$"{BattleMaps.Name(LaunchContext.SelectedMap)} · {_online.CurrentPingMs} ms · CẤU HÌNH v{_online.ActiveConfigVersion}",20,_cyan);
        if(_online.ActiveSessionMode==ServerSessionMode.Domination && _domination!=null)
        {
            int index=0;
            foreach(var zone in _domination.Zones)
            {
                string owner=zone.IsContested?"TRANH CHẤP":zone.OwnerTeam==1?"XANH":zone.OwnerTeam==2?"ĐỎ":"TRỐNG";
                Text(middle+new Vector2(-265+index++*190,110)*_unit,$"{zone.Id}: {owner}",21,_gold);
            }
        }
        if(_online.ActiveSessionMode==ServerSessionMode.EndlessAirspace && _endless!=null)
        {
            var drop=_endless.SupplyDrop;
            bool available=drop.EventId>0 && drop.Status==SupplyDropStatus.Active;
            var nearest=_endless.Zones.OrderBy(z=>z.WorldCenter.DistanceSquaredTo(_player.GlobalPosition)).First();
            string zone=_endless.IsInSafeZone(_player.GlobalPosition)?"VÙNG AN TOÀN · VŨ KHÍ KHÓA":
                $"{nearest.DisplayName} · {_player.GlobalPosition.DistanceTo(nearest.WorldCenter):0} m";
            Text(middle+new Vector2(-265,110)*_unit,zone,21,_cyan);
            Text(middle+new Vector2(-265,141)*_unit,available?
                $"TIẾP TẾ · {_player.GlobalPosition.DistanceTo(drop.Position):0} m · {Clock(drop.RemainingSeconds)}":
                "ĐANG CHỜ ĐỢT TIẾP TẾ MỚI",21,_gold);
        }
        if(_online.ActiveSessionMode==ServerSessionMode.CarrierBattle)
            Text(middle+new Vector2(-265,110)*_unit,"PHÁ HỦY TÀU MẸ ĐỊCH · ĐỔI VAI TRÒ KHI TÀU TRỐNG",21,_gold);
        if(_online.CarrierBoarding) Text(Size/2+new Vector2(-260,105)*_unit,"ĐANG Ở CHIẾN HẠM · BOOST ĐỂ XUẤT KÍCH",25,_gold);
        else if(!_player.CombatState.IsAlive && _online.ActiveSessionMode!=ServerSessionMode.Elimination)
            Text(Size/2+new Vector2(-180,125)*_unit,$"HỒI SINH SAU {_player.CombatState.RespawnTimer:0.0}s",28,_gold);
    }
    private void DrawOnlineMenu()
    {
        float u=_unit;
        Text(Size/2+new Vector2(-235,-165)*u,OnlineCompleted?"KẾT QUẢ TRẬN ONLINE":"MENU ONLINE",30,_gold);
        string detail=OnlineCompleted && _online?.ActiveSessionMode!=ServerSessionMode.Elimination && _domination!=null
            ? Outcome(_domination.Outcome) : "Trận trên máy chủ vẫn tiếp tục khi mở menu.";
        if(OnlineCompleted && _online?.ActiveSessionMode==ServerSessionMode.Elimination)
        {
            var winner=_online.EliminationState.Standings.FirstOrDefault(s=>s.ActorId==_online.EliminationState.WinnerActorId);
            detail=winner.ActorId==_online.EliminationState.WinnerActorId?$"CHIẾN THẮNG · {winner.Callsign}":"TRẬN ĐẤU ĐÃ KẾT THÚC";
        }
        Text(Size/2+new Vector2(-285,-115)*u,detail,24,_cyan);
        if(!OnlineCompleted) Button(Action.Resume,"TIẾP TỤC");
        else if(_online?.ActiveSessionMode!=ServerSessionMode.Elimination) Button(Action.Restart,"CHƠI LẠI · GỬI SERVER");
        else Text(Size/2+new Vector2(-265,65)*u,"Về sảnh và nhập mã phòng mới từ admin.",24,_gold);
        Text(Size/2+new Vector2(-175,191)*u,$"HẠ {_player.CombatState.Kills} · TỔN THẤT {_player.CombatState.Deaths}",24);
        Button(Action.Lobby,"RỜI TRẬN · VỀ SẢNH");
    }
}
