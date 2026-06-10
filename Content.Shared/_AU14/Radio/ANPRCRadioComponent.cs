using Content.Shared.Radio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._AU14.Radio;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ANPRCRadioComponent : Component
{
    /// <summary>
    /// All existing slots, keyed by slot index with the user-defined label (max 8
    /// chars) as the value. A slot exists iff it has an entry here; the radio
    /// starts empty and players add slots through the UI.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Dictionary<int, string> SlotLabels = new();

    /// <summary>Slots assigned to named group channels.</summary>
    [DataField, AutoNetworkedField]
    public Dictionary<int, ProtoId<RadioChannelPrototype>> Presets = new();

    /// <summary>
    /// Slots set to a raw integer frequency with no matching RadioChannelPrototype,
    /// e.g. 30500 for 30.500 MHz. TunableFrequencySystem routes these peer-to-peer.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Dictionary<int, int> FrequencyOverrides = new();

    public const int MaxSlots = 4;

    /// <summary>Currently selected slot index, -1 for none.</summary>
    [DataField, AutoNetworkedField]
    public int ActiveSlot = -1;

    [DataField, AutoNetworkedField]
    public bool Enabled = true;

    [DataField]
    public string RequiredSlot = "back";

    [DataField, AutoNetworkedField]
    public bool IsEquipped = false;

    [DataField, AutoNetworkedField]
    public bool MonitorEnabled = false;

    [DataField, AutoNetworkedField]
    public RadioMode Mode = RadioMode.FrequencyHopping;

    [DataField, AutoNetworkedField]
    public bool ScanEnabled = false;

    /// <summary>Noise gate, 0 (open) to 5 (maximum). See ANPRCGarbleSystem.IsSquelched.</summary>
    [DataField, AutoNetworkedField]
    public int SquelchLevel = 3;

    /// <summary>
    /// Player-set callsign, prefixed to every ANPRC transmission. Max 12 chars,
    /// uppercased. Empty means no prefix.
    /// </summary>
    [DataField, AutoNetworkedField]
    public string Callsign = string.Empty;

    /// <summary>
    /// Faction this radio belongs to. Limits the NET list in the UI and which
    /// channels the relay anchor will carry. Empty means unrestricted (testing).
    /// </summary>
    [DataField, AutoNetworkedField]
    public string OperatorFaction = string.Empty;

    /// <summary>Recent traffic log, capped at <see cref="MaxNetLogEntries"/>.</summary>
    public List<ANPRCNetLogEntry> NetLog = new();

    public const int MaxNetLogEntries = 50;

    /// <summary>
    /// Server only. Channels this radio has granted to its own ActiveRadioComponent;
    /// the radio item is the receiver, like a headset, never the wearer (whose
    /// ActiveRadio belongs to accessory earpieces and implants). Revocation must use
    /// this set rather than the current presets, which may have been retuned or
    /// deleted since the grant.
    /// </summary>
    public HashSet<string> GrantedChannels = new();
}
