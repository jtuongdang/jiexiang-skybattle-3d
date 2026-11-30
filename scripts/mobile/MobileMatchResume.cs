using System;
using Godot;
using SkyBattle3D.Network;
using SkyBattle3D.World;

namespace SkyBattle3D.Mobile;

internal sealed record MobileMatchResume(string PlayerId, string MatchId, string Session, ServerSessionMode Mode,
    BattleMapId Map, string RoomCode, bool Captain)
{
    private const string Path = "user://mobile-active-match.cfg";
    private const string Section = "match";

    internal static MobileMatchResume? Load(string playerId)
    {
        if (playerId.Length == 0) return null;
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok || config.GetValue(Section, "player", "").AsString() != playerId)
            return null;

        string id = config.GetValue(Section, "id", "").AsString();
        string session = config.GetValue(Section, "session", "").AsString();
        string room = config.GetValue(Section, "room", "").AsString();
        var mode = (ServerSessionMode)config.GetValue(Section, "mode", -1).AsInt32();
        var map = (BattleMapId)config.GetValue(Section, "map", -1).AsInt32();
        if (id.Length is < 1 or > 64 || session.Length is < 12 or > 64 ||
            !Enum.IsDefined(mode) || map != BattleMapId.Archipelago ||
            (mode == ServerSessionMode.Elimination && room.Length != 8))
            return null;
        return new MobileMatchResume(playerId, id, session, mode, map, room,
            config.GetValue(Section, "captain", false).AsBool());
    }

    internal void Save()
    {
        var config = new ConfigFile();
        config.SetValue(Section, "player", PlayerId);
        config.SetValue(Section, "id", MatchId);
        config.SetValue(Section, "session", Session);
        config.SetValue(Section, "mode", (int)Mode);
        config.SetValue(Section, "map", (int)Map);
        config.SetValue(Section, "room", RoomCode);
        config.SetValue(Section, "captain", Captain);
        const string temporary = Path + ".tmp";
        if (config.Save(temporary) == Error.Ok)
            DirAccess.RenameAbsolute(ProjectSettings.GlobalizePath(temporary), ProjectSettings.GlobalizePath(Path));
    }

    internal static void Clear()
    {
        string path = ProjectSettings.GlobalizePath(Path);
        if (System.IO.File.Exists(path)) DirAccess.RemoveAbsolute(path);
    }
}
