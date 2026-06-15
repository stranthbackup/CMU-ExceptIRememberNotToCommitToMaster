using Robust.Shared.GameObjects;

namespace Content.Shared._AU14.Radio;

/// <summary>
/// Transient marker set on a radio source or receiver by ANPRCRangeSystem while it
/// is within relay range of an active AN/PRC-117G. Added with EnsureComp and removed
/// with RemCompDeferred, so it only exists for the current frame's event processing.
/// </summary>
[RegisterComponent]
public sealed partial class ANPRCInRangeComponent : Component
{
    /// <summary>
    /// True when the entity sits in the 30-45 tile degraded-signal band, where
    /// ANPRCGarbleSystem applies light garble even without a jammer.
    /// </summary>
    [DataField]
    public bool IsPartial = false;
}
