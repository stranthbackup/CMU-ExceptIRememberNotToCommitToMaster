using Robust.Shared.GameStates;

namespace Content.Shared._AU14.Radio;

/// <summary>
///     Attached to entities (players) that are permitted to use an AN/PRC-117G backpack radio.
///     Without this component the radio can be picked up but transmit is blocked.
///     Typically granted via the RTO job's AddComponentSpecial.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class ANPRCRadioUserComponent : Component;
