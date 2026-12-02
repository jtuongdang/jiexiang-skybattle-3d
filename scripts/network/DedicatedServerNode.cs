using Godot;

namespace SkyBattle3D.Network;

/// <summary>The existing scene entry point for a headless game worker.</summary>
public partial class DedicatedServerNode : Node
{
    [Export] public string BindAddress { get; set; } = NetProtocol.DefaultHost;
    [Export] public int Port { get; set; } = NetProtocol.DefaultPort;
    [Export] public ServerSessionMode SessionMode { get; set; } = ServerSessionMode.Domination;
    [Export] public bool BotFillEnabled { get; set; } = true;
    [Export] public float CustomMatchDurationSeconds { get; set; } = 300.0f;
    [Export] public int MaxHumanSlots { get; set; } = NetProtocol.MaxRoomSlots;
    [Export] public int EndlessPatrolBotCount { get; set; } = 4;
    [Export] public bool EnableDistantEntityThrottle { get; set; } = false;
    [Export] public float DistantEntityRangeMeters { get; set; } = 1400.0f;
    [Export] public float MetricsLogIntervalSeconds { get; set; } = 0.0f;

    private GameServerHost? _host;
    internal string? PublicRoomId { get; set; }

    public int LockedConfigVersion => _host?.LockedConfigVersion ?? 1;

    public override void _Ready()
    {
        _host = new GameServerHost(this);
        _host.Start();
    }

    public override void _PhysicsProcess(double delta) => _host?.Tick(delta);

    public override void _ExitTree()
    {
        _host?.Dispose();
        _host = null;
    }
}
