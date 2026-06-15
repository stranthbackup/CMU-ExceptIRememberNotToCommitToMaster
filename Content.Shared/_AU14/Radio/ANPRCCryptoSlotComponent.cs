namespace Content.Shared._AU14.Radio;

/// <summary>
///     Marker: this ANPRC has a physical fill-card slot.
///     All fill state is derived at runtime from the ItemSlotsComponent's "fill_card" slot.
///     Managed by <see cref="ANPRCCryptoSystem"/>.
/// </summary>
[RegisterComponent]
public sealed partial class ANPRCCryptoSlotComponent : Component;
