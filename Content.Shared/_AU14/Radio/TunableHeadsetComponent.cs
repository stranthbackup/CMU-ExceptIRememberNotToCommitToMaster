using Content.Shared.Inventory;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Shared._AU14.Radio;

/// <summary>
///     Add to a headset (or ANPRC) entity to make it frequency-tunable.
///     Players who equip the item receive <see cref="TunedFrequencyComponent"/>
///     on their own entity with the current tuned frequency.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class TunableHeadsetComponent : Component
{
    /// <summary>The frequency currently dialled in. 0 means off/untuned.</summary>
    [DataField, AutoNetworkedField]
    public int TunedFrequency = 0;

    /// <summary>Inventory slots in which the headset actually functions.</summary>
    [DataField]
    public SlotFlags RequiredSlots = SlotFlags.EARS;

    /// <summary>Factory default frequency restored by the "Reset Frequency" verb. 0 = untuned.</summary>
    [DataField]
    public int DefaultFrequency = 0;

    [DataField]
    public int MinFrequency = 30000;

    [DataField]
    public int MaxFrequency = 87999;
}
