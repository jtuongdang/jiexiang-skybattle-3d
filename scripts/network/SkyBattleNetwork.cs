using Godot;

namespace SkyBattle3D.Network;

internal static class SkyBattleNetwork
{
    public const string DisplayName = "SkyBattle Network";
    public static (string Host, int Port) Resolve(ServerSessionMode mode)
    {
        string? host = System.Environment.GetEnvironmentVariable("SKYBATTLE_GAME_HOST");
        int defaultPort = mode switch
        {
            ServerSessionMode.EndlessAirspace => NetProtocol.DefaultEndlessPort,
            ServerSessionMode.Elimination => NetProtocol.DefaultEliminationPort,
            ServerSessionMode.CarrierBattle => NetProtocol.CarrierPort,
            _ => NetProtocol.DefaultPort
        };
        string? overridePort = System.Environment.GetEnvironmentVariable("SKYBATTLE_GAME_PORT");
        int port = int.TryParse(overridePort, out int value) && value is >= 1024 and <= 65535
            ? value : defaultPort;
        string publicHost = ProjectSettings.GetSetting("skybattle/network/game_host", NetProtocol.DefaultHost).AsString();
        return (string.IsNullOrWhiteSpace(host) ? publicHost : host.Trim(), port);
    }
}
