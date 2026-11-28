using Godot;
using SkyBattle3D.Modes;

namespace SkyBattle3D.Mobile;

/// <summary>Offline modes supported by the touch pilot controls.</summary>
public static class MobileGameModes
{
    public static readonly PendingLaunchMode[] All =
    [ PendingLaunchMode.TrainingOffline, PendingLaunchMode.FreeFlight, PendingLaunchMode.DominationOffline,
      PendingLaunchMode.TeamDeathmatch, PendingLaunchMode.FreeForAll, PendingLaunchMode.Survival ];
    public static string Name(PendingLaunchMode mode) => mode switch
    {
        PendingLaunchMode.FreeFlight => "BAY TỰ DO",
        PendingLaunchMode.DominationOffline => "CHIẾM CỨ ĐIỂM",
        PendingLaunchMode.TeamDeathmatch => "ĐẤU ĐỘI 4v4",
        PendingLaunchMode.FreeForAll => "ĐẤU TỰ DO",
        PendingLaunchMode.Survival => "SINH TỒN",
        _ => "HUẤN LUYỆN"
    };
    public static PendingLaunchMode FromSession(GameSessionMode mode) => mode switch
    {
        GameSessionMode.FreeFlight => PendingLaunchMode.FreeFlight,
        GameSessionMode.DominationActive or GameSessionMode.DominationCompleted => PendingLaunchMode.DominationOffline,
        GameSessionMode.TeamDeathmatchActive or GameSessionMode.TeamDeathmatchCompleted => PendingLaunchMode.TeamDeathmatch,
        GameSessionMode.FreeForAllActive or GameSessionMode.FreeForAllCompleted => PendingLaunchMode.FreeForAll,
        GameSessionMode.SurvivalActive or GameSessionMode.SurvivalCompleted => PendingLaunchMode.Survival,
        _ => PendingLaunchMode.TrainingOffline
    };
    public static bool Completed(GameSessionMode mode) => mode is GameSessionMode.TrainingCompleted or
        GameSessionMode.DominationCompleted or GameSessionMode.TeamDeathmatchCompleted or
        GameSessionMode.FreeForAllCompleted or GameSessionMode.SurvivalCompleted;
    public static void Start(TrainingDirector director, PendingLaunchMode mode)
    {
        switch(mode)
        {
            case PendingLaunchMode.FreeFlight: director.StartFreeFlight(false); break;
            case PendingLaunchMode.DominationOffline: director.StartDominationMatch(false); break;
            case PendingLaunchMode.TeamDeathmatch: director.StartTeamDeathmatchMatch(false); break;
            case PendingLaunchMode.FreeForAll: director.StartFreeForAllMatch(false); break;
            case PendingLaunchMode.Survival: director.StartSurvivalMatch(false); break;
            default: director.StartTraining(false); break;
        }
    }
}
