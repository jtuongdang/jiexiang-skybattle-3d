using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;

namespace SkyBattle3D.Mobile;

/// <summary>Per-player touch state. Edge-triggered weapons are consumed once by the physics tick.</summary>
public sealed class MobileFlightInput
{
    public bool Enabled { get; set; }
    public Vector2 StickAim { get; set; }
    public Vector2 SwipeAim { get; private set; }
    public Vector2 Aim => (StickAim + SwipeAim).LimitLength();

    /// <summary>Right-thumb travel commands the same pitch/yaw axes as the left stick.</summary>
    public void DragAim(Vector2 normalizedTravel)
    {
        if (!normalizedTravel.IsFinite()) return;
        SwipeAim = (SwipeAim + normalizedTravel * 3.2f).LimitLength();
    }

    public void ReleaseSwipe() => SwipeAim = Vector2.Zero;
    public float Throttle { get; set; }
    public float Roll { get; set; }
    public bool Primary { get; set; }
    public bool Boost { get; set; }
    private bool _missile;
    private bool _ability;
    public void RequestMissile() => _missile = true;
    public void RequestAbility() => _ability = true;
    public bool ConsumeMissile() { bool value = _missile; _missile = false; return value; }
    public bool ConsumeAbility() { bool value = _ability; _ability = false; return value; }
    /// <summary>Transfer one-shot touch weapons to an online packet; blocked presses are discarded.</summary>
    public InputButtons ConsumeNetworkActions(bool permitted)
    {
        bool missile=ConsumeMissile(), ability=ConsumeAbility();
        if(!permitted || !Enabled) return InputButtons.None;
        return (missile?InputButtons.FireMissile:InputButtons.None) |
            (ability?InputButtons.ShieldAbility:InputButtons.None);
    }
    public FlightInputSample Sample(bool inverted) => new(Throttle, Aim.Y * (inverted ? 1 : -1), Aim.X, Roll, Boost);
    public void Reset()
    {
        StickAim = SwipeAim = Vector2.Zero;
        Throttle = Roll = 0;
        Primary = Boost = _missile = _ability = false;
    }
}
