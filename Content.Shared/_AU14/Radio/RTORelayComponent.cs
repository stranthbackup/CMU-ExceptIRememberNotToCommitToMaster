using Content.Shared.Radio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._AU14.Radio;

/// <summary>
/// Marks an AN/PRC radio as a squad-net bridge. Currently bookkeeping only: the
/// actual relay runs through ANPRCRelayAnchorComponent, this exists for future
/// per-channel bridging rules.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class RTORelayComponent : Component
{
    /// <summary>Squad-level nets this relay is meant to bridge.</summary>
    [DataField, AutoNetworkedField]
    public HashSet<ProtoId<RadioChannelPrototype>> BridgedChannels = new()
    {
        "radioGovforAlpha",
        "radioGovforBravo",
        "radioGovforCharlie",
    };

    /// <summary>Whether the radio is currently worn and relaying.</summary>
    [DataField, AutoNetworkedField]
    public bool Active = false;
}
