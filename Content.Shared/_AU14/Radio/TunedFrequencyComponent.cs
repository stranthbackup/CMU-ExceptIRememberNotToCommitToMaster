namespace Content.Shared._AU14.Radio;

/// <summary>
/// Placed on the wearer by TunableFrequencySystem while a tunable headset is worn
/// in the ears, removed on unequip. Server only; the frequency itself is synced
/// through the headset component.
/// </summary>
[RegisterComponent]
public sealed partial class TunedFrequencyComponent : Component
{
    public int Frequency = 0;

    /// <summary>The headset entity that granted this component.</summary>
    public EntityUid Source = EntityUid.Invalid;
}
