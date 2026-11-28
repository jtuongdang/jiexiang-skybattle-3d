using Godot;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

internal static class SkyBattleNetwork
{
    public const string DisplayName = "SkyBattle Network";
    public static (string Host, int Port) Resolve(ServerSessionMode mode, BattleMapId map = BattleMapId.Archipelago)
    {
        string? host = System.Environment.GetEnvironmentVariable("SKYBATTLE_GAME_HOST");
        int defaultPort = BattleMaps.Port(mode, map);
        if (map == BattleMapId.Orbital && mode == ServerSessionMode.Domination)
        {
            int configured = ProjectSettings.GetSetting("skybattle/network/orbital_port", defaultPort).AsInt32();
            if (configured is >= 1024 and <= 65535) defaultPort = configured;
        }
        string? overridePort = System.Environment.GetEnvironmentVariable("SKYBATTLE_GAME_PORT");
        int port = int.TryParse(overridePort, out int value) && value is >= 1024 and <= 65535
            ? value : defaultPort;
        string publicHost = ProjectSettings.GetSetting("skybattle/network/game_host", NetProtocol.DefaultHost).AsString();
        if (map == BattleMapId.Orbital)
        {
            string orbitalHost = ProjectSettings.GetSetting("skybattle/network/orbital_host", "").AsString().Trim();
            if (orbitalHost.Length > 0) publicHost = orbitalHost;
        }
        return (string.IsNullOrWhiteSpace(host) ? publicHost : host.Trim(), port);
    }
}
