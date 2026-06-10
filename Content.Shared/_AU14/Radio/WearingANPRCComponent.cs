using Robust.Shared.GameObjects;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Shared._AU14.Radio;

/// <summary>
/// Placed on a player while an AN/PRC radio sits in their back slot, removed on
/// unequip. Server only.
/// </summary>
[RegisterComponent]
public sealed partial class WearingANPRCComponent : Component
{
    /// <summary>The radio that is currently equipped.</summary>
    [DataField]
    public EntityUid Radio;

    /// <summary>
    /// Set by OnChatGetPrefix when the player used :r and consumed in OnSpeak, to
    /// tell ANPRC transmits apart from headset transmits on the same channel.
    /// </summary>
    [DataField]
    public bool PendingANPRCTransmit;
}
