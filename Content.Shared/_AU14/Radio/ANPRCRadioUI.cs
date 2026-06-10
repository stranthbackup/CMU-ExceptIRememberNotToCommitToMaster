using Content.Shared.Radio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._AU14.Radio;

[Serializable, NetSerializable]
public enum ANPRCRadioUI
{
    Key,
}

[Serializable, NetSerializable]
public enum RadioMode : byte
{
    /// <summary>
    /// Default. Shrugs off one tier of jamming; standard headsets can't follow the
    /// hopping pattern and hear added light garble.
    /// </summary>
    FrequencyHopping,

    /// <summary>No modifiers, clean for everyone.</summary>
    SingleChannel,

    /// <summary>Transmit is blocked until crypto fill is loaded.</summary>
    CipherText,

    /// <summary>No crypto, jamming hits one tier harder, readable by anyone.</summary>
    PlainText,
}

[Serializable, NetSerializable]
public sealed class ANPRCNetLogEntry(float timestamp, string senderName, string channelDisplay, string message)
{
    public readonly float Timestamp = timestamp;
    public readonly string SenderName = senderName;
    public readonly string ChannelDisplay = channelDisplay;
    public readonly string Message = message;
}

[Serializable, NetSerializable]
public sealed class ANPRCSelectSlotMsg(int slot) : BoundUserInterfaceMessage
{
    public readonly int Slot = slot;
}

[Serializable, NetSerializable]
public sealed class ANPRCSavePresetMsg(int slot, ProtoId<RadioChannelPrototype> channel) : BoundUserInterfaceMessage
{
    public readonly int                            Slot    = slot;
    public readonly ProtoId<RadioChannelPrototype> Channel = channel;
}

[Serializable, NetSerializable]
public sealed class ANPRCTogglePowerMsg : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class ANPRCToggleMonitorMsg : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class ANPRCSetModeMsg(RadioMode mode) : BoundUserInterfaceMessage
{
    public readonly RadioMode Mode = mode;
}

[Serializable, NetSerializable]
public sealed class ANPRCSetScanMsg(bool enabled) : BoundUserInterfaceMessage
{
    public readonly bool Enabled = enabled;
}

[Serializable, NetSerializable]
public sealed class ANPRCSetSquelchMsg(int level) : BoundUserInterfaceMessage
{
    public readonly int Level = level;
}

[Serializable, NetSerializable]
public sealed class ANPRCSetCallsignMsg(string callsign) : BoundUserInterfaceMessage
{
    public readonly string Callsign = callsign;
}

/// <summary>Add a new empty slot with the given label (max 8 chars).</summary>
[Serializable, NetSerializable]
public sealed class ANPRCAddSlotMsg(string label) : BoundUserInterfaceMessage
{
    public readonly string Label = label;
}

/// <summary>Delete a slot entirely (removes label, preset, and frequency override).</summary>
[Serializable, NetSerializable]
public sealed class ANPRCDeleteSlotMsg(int slot) : BoundUserInterfaceMessage
{
    public readonly int Slot = slot;
}

/// <summary>Assign a named group channel (RadioChannelPrototype) to a slot.</summary>
[Serializable, NetSerializable]
public sealed class ANPRCSetSlotChannelMsg(int slot, ProtoId<RadioChannelPrototype> channel) : BoundUserInterfaceMessage
{
    public readonly int                            Slot    = slot;
    public readonly ProtoId<RadioChannelPrototype> Channel = channel;
}

/// <summary>Clear a slot's frequency/channel assignment but keep the slot and its label.</summary>
[Serializable, NetSerializable]
public sealed class ANPRCClearSlotMsg(int slot) : BoundUserInterfaceMessage
{
    public readonly int Slot = slot;
}

[Serializable, NetSerializable]
public sealed class ANPRCCryptoZeroizeMsg : BoundUserInterfaceMessage;

/// <summary>
/// Set a preset slot to a manually entered frequency string. The server stores it
/// as a dynamic frequency override if no matching RadioChannelPrototype exists.
/// </summary>
[Serializable, NetSerializable]
public sealed class ANPRCManualFrequencyMsg(int slot, string frequencyText) : BoundUserInterfaceMessage
{
    public readonly int Slot = slot;
    public readonly string FrequencyText = frequencyText;
}

[Serializable, NetSerializable]
public sealed class ANPRCRadioState(
    Dictionary<int, ProtoId<RadioChannelPrototype>> presets,
    Dictionary<int, int> frequencyOverrides,
    Dictionary<int, string> slotLabels,
    int activeSlot,
    bool enabled,
    bool isEquipped,
    bool monitorEnabled,
    RadioMode mode,
    bool scanEnabled,
    int squelchLevel,
    string callsign,
    string cryptoDesignation,
    string cryptoFaction,
    string operatorFaction,
    List<ANPRCNetLogEntry> netLog)
    : BoundUserInterfaceState
{
    public readonly Dictionary<int, ProtoId<RadioChannelPrototype>> Presets = presets;
    public readonly Dictionary<int, int> FrequencyOverrides = frequencyOverrides;
    /// <summary>All existing slots (slot index to user label). A slot exists iff it has an entry here.</summary>
    public readonly Dictionary<int, string> SlotLabels = slotLabels;
    public readonly int ActiveSlot = activeSlot;
    public readonly bool Enabled = enabled;
    public readonly bool IsEquipped = isEquipped;
    public readonly bool MonitorEnabled = monitorEnabled;
    public readonly RadioMode Mode = mode;
    public readonly bool ScanEnabled = scanEnabled;
    public readonly int SquelchLevel = squelchLevel;
    public readonly string Callsign = callsign;
    public readonly string CryptoDesignation = cryptoDesignation;
    public readonly string CryptoFaction = cryptoFaction;
    /// <summary>Faction of the radio, used by the client to filter the NET list. Empty means unrestricted.</summary>
    public readonly string OperatorFaction = operatorFaction;
    public readonly List<ANPRCNetLogEntry> NetLog = netLog;
}
