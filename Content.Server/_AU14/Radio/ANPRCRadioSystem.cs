using System.Linq;
using Content.Server.Chat.Systems;
using Content.Server.Radio;
using Content.Server.Radio.Components;
using Content.Server.Radio.EntitySystems;
using Content.Shared._AU14.Radio;
using Content.Shared._RMC14.Chat;
using Content.Shared._RMC14.Communications;
using Content.Shared.Chat;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Popups;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._AU14.Radio;

public sealed partial class ANPRCRadioSystem : EntitySystem
{
    [Dependency] private RadioSystem _radio = default!;
    [Dependency] private SharedCMChatSystem _cmChat = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private TunableFrequencySystem _tunable = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _netMan = default!;
    [Dependency] private ANPRCCryptoSystem _crypto = default!;
    [Dependency] private ANPRCGarbleSystem _garble = default!;

    public static readonly ProtoId<RadioChannelPrototype> ANPRCSentinelChannel = "ANPRCActiveChannel";

    public override void Initialize()
    {
        SubscribeLocalEvent<ANPRCRadioComponent, GotEquippedEvent>(OnEquipped);
        SubscribeLocalEvent<ANPRCRadioComponent, GotUnequippedEvent>(OnUnequipped);

        SubscribeLocalEvent<WearingANPRCComponent, ChatGetPrefixEvent>(OnChatGetPrefix);

        SubscribeLocalEvent<EntitySpokeEvent>(OnSpeak,
            before: [typeof(HeadsetSystem)]);

        // The radio itself is the receiver (like a headset): net log, intercept
        // delivery and scan auto-switch all hang off the radio's receive event.
        SubscribeLocalEvent<ANPRCRadioComponent, RadioReceiveEvent>(OnRadioReceive);

        SubscribeLocalEvent<ANPRCRadioComponent, GetVerbsEvent<AlternativeVerb>>(OnGetAltVerbs);

        Subs.BuiEvents<ANPRCRadioComponent>(ANPRCRadioUI.Key, subs =>
        {
            subs.Event<ANPRCSelectSlotMsg>(OnSelectSlot);
            subs.Event<ANPRCSavePresetMsg>(OnSavePreset);
            subs.Event<ANPRCTogglePowerMsg>(OnTogglePower);
            subs.Event<ANPRCToggleMonitorMsg>(OnToggleMonitor);
            subs.Event<ANPRCSetModeMsg>(OnSetMode);
            subs.Event<ANPRCSetScanMsg>(OnSetScan);
            subs.Event<ANPRCSetSquelchMsg>(OnSetSquelch);
            subs.Event<ANPRCSetCallsignMsg>(OnSetCallsign);
            subs.Event<ANPRCAddSlotMsg>(OnAddSlot);
            subs.Event<ANPRCDeleteSlotMsg>(OnDeleteSlot);
            subs.Event<ANPRCSetSlotChannelMsg>(OnSetSlotChannel);
            subs.Event<ANPRCClearSlotMsg>(OnClearSlot);
            subs.Event<ANPRCManualFrequencyMsg>(OnManualFrequency);
        });

        SubscribeLocalEvent<ANPRCRadioComponent, ANPRCCryptoChangedEvent>(OnCryptoChanged);
    }

    // Chat prefix (transmit intercept)

    private void OnChatGetPrefix(Entity<WearingANPRCComponent> ent, ref ChatGetPrefixEvent args)
    {
        if (args.Channel == null || args.Channel.ID != ANPRCSentinelChannel.Id)
            return;

        if (!TryComp(ent.Comp.Radio, out ANPRCRadioComponent? radio))
            return;

        if (!radio.Enabled || !radio.IsEquipped)
        {
            _cmChat.ChatMessageToOne(Loc.GetString("anprc-radio-off"), ent.Owner);
            args.Channel = null;
            return;
        }

        if (!HasComp<ANPRCRadioUserComponent>(ent.Owner))
        {
            _cmChat.ChatMessageToOne(Loc.GetString("anprc-not-authorized"), ent.Owner);
            args.Channel = null;
            return;
        }

        // Monitor mode is listen-only.
        if (radio.MonitorEnabled)
        {
            _cmChat.ChatMessageToOne(Loc.GetString("anprc-monitor-no-transmit"), ent.Owner);
            args.Channel = null;
            return;
        }

        if (radio.ActiveSlot < 0)
        {
            _cmChat.ChatMessageToOne(Loc.GetString("anprc-no-active-slot"), ent.Owner);
            args.Channel = null;
            return;
        }

        // CT mode requires crypto fill to transmit.
        if (radio.Mode == RadioMode.CipherText)
        {
            if (string.IsNullOrEmpty(_crypto.GetFillFaction(ent.Comp.Radio)))
            {
                _cmChat.ChatMessageToOne(Loc.GetString("anprc-ct-mode-no-fill"), ent.Owner);
                args.Channel = null;
                return;
            }
        }

        // Raw-frequency slot; OnSpeak routes it through BroadcastOnFrequency.
        if (radio.FrequencyOverrides.ContainsKey(radio.ActiveSlot))
        {
            ent.Comp.PendingANPRCTransmit = true;
            return;
        }

        if (!radio.Presets.TryGetValue(radio.ActiveSlot, out var channelId) ||
            string.IsNullOrEmpty(channelId.Id))
        {
            _cmChat.ChatMessageToOne(
                Loc.GetString("anprc-slot-empty", ("slot", radio.ActiveSlot + 1)),
                ent.Owner);
            args.Channel = null;
            return;
        }

        if (!_prototype.TryIndex(channelId, out var realChannel))
        {
            args.Channel = null;
            return;
        }

        ent.Comp.PendingANPRCTransmit = true;
        args.Channel = realChannel;
    }

    // EntitySpokeEvent

    private void OnSpeak(EntitySpokeEvent args)
    {
        if (!TryComp(args.Source, out WearingANPRCComponent? wearing))
            return;

        if (!wearing.PendingANPRCTransmit)
        {
            // Log headset channel transmissions (:a, :v, etc.) from the RTO to the net log.
            // Sentinel channels (frequency 0) are routed by other systems and logged there.
            if (args.Channel != null &&
                args.Channel.Frequency > 0 &&
                TryComp(wearing.Radio, out ANPRCRadioComponent? logRadio) &&
                logRadio.Enabled)
            {
                AppendNetLog(logRadio, _timing.CurTime.TotalSeconds, Name(args.Source),
                    $"{args.Channel.LocalizedName} ({TunableFrequencySystem.FormatFreq(args.Channel.Frequency)} MHz)",
                    args.Message);
                UpdateBuiState(new Entity<ANPRCRadioComponent>(wearing.Radio, logRadio));
            }
            return;
        }

        wearing.PendingANPRCTransmit = false;

        if (args.Channel == null)
            return;

        if (!TryComp(wearing.Radio, out ANPRCRadioComponent? radio))
            return;

        if (!radio.Enabled || !radio.IsEquipped)
            return;

        var outMessage = string.IsNullOrWhiteSpace(radio.Callsign)
            ? args.Message
            : $"{radio.Callsign} {args.Message}";

        // Raw-frequency slots route peer-to-peer instead of through RadioSystem.
        if (radio.FrequencyOverrides.TryGetValue(radio.ActiveSlot, out var dynFreq))
        {
            args.Channel = null;
            _tunable.BroadcastOnFrequency(args.Source, dynFreq, outMessage);
            AppendNetLog(radio, _timing.CurTime.TotalSeconds, Name(args.Source),
                TunableFrequencySystem.FormatFreq(dynFreq) + " MHz", outMessage);
            UpdateBuiState(new Entity<ANPRCRadioComponent>(wearing.Radio, radio));
            return;
        }

        if (!radio.Presets.Values.Any(p => !string.IsNullOrEmpty(p.Id) && p.Id == args.Channel.ID))
            return;

        var channel = args.Channel;
        args.Channel = null;

        // A faction-net transmission without matching fill goes out in the clear,
        // readable by hostile intercept. Warn the operator on every transmit.
        if (!string.IsNullOrEmpty(channel.Faction) &&
            radio.Mode != RadioMode.PlainText &&
            !_crypto.HasMatchingCrypto(wearing.Radio, channel))
        {
            _cmChat.ChatMessageToOne(
                Loc.GetString("anprc-comsec-unsecured",
                    ("channel", channel.LocalizedName),
                    ("faction", channel.Faction)),
                args.Source);
        }

        // The exemption skips the telecom server requirement for the duration of
        // the send. Deferred removal keeps it alive through the receive loop.
        var sourceWasExempt = HasComp<TelecomExemptComponent>(args.Source);
        var radioWasExempt = HasComp<TelecomExemptComponent>(wearing.Radio);

        if (!sourceWasExempt) EnsureComp<TelecomExemptComponent>(args.Source);
        if (!radioWasExempt) EnsureComp<TelecomExemptComponent>(wearing.Radio);

        _radio.SendRadioMessage(args.Source, outMessage, channel, wearing.Radio);

        if (!sourceWasExempt) RemCompDeferred<TelecomExemptComponent>(args.Source);
        if (!radioWasExempt) RemCompDeferred<TelecomExemptComponent>(wearing.Radio);

        AppendNetLog(radio, _timing.CurTime.TotalSeconds, Name(args.Source),
            $"{channel.LocalizedName} ({TunableFrequencySystem.FormatFreq(channel.Frequency)} MHz)",
            outMessage);
        UpdateBuiState(new Entity<ANPRCRadioComponent>(wearing.Radio, radio));
    }

    // Receive: net log, intercept delivery, scan auto-switch

    private void OnRadioReceive(Entity<ANPRCRadioComponent> ent, ref RadioReceiveEvent args)
    {
        var radio = ent.Comp;
        if (!radio.Enabled || !radio.IsEquipped)
            return;

        var wearer = Transform(ent.Owner).ParentUid;
        if (!wearer.IsValid())
            return;

        // Log all incoming traffic from other senders.
        if (args.MessageSource != wearer)
        {
            // Crypto-secured transmissions without matching fill come out as static,
            // same as the headset receive path. The log records what was heard.
            var heard = _garble.ApplyComsecGarble(args.MessageSource, ent.Owner, args.Channel, args.Message);

            AppendNetLog(radio, _timing.CurTime.TotalSeconds, Name(args.MessageSource),
                $"{args.Channel.LocalizedName} ({TunableFrequencySystem.FormatFreq(args.Channel.Frequency)} MHz)",
                heard);
            UpdateBuiState(ent);

            // Channels the wearer's own radios cover are already delivered normally,
            // by HeadsetSystem for the ears headset or by RadioSystem's intrinsic
            // receiver for accessory earpieces and implants. Anything else is an
            // intercept the operator has no key for and goes to chat as red text.
            var covered = false;
            if (TryComp(wearer, out WearingHeadsetComponent? wh) &&
                TryComp(wh.Headset, out EncryptionKeyHolderComponent? keys))
            {
                covered = keys.Channels.Contains(args.Channel.ID);
            }

            if (!covered &&
                HasComp<IntrinsicRadioReceiverComponent>(wearer) &&
                TryComp(wearer, out ActiveRadioComponent? wearerRadio) &&
                wearerRadio.Channels.Contains(args.Channel.ID))
            {
                covered = true;
            }

            if (!covered && TryComp(wearer, out ActorComponent? actor))
            {
                var senderName = FormattedMessage.EscapeText(Name(args.MessageSource));
                var msgEsc = FormattedMessage.EscapeText(heard);
                var wrapped = $"[color=#FF6B6B]{senderName}: {msgEsc}[/color]";
                var chatMsg = new ChatMessage(
                    ChatChannel.Radio,
                    heard,
                    wrapped,
                    GetNetEntity(args.MessageSource),
                    null,
                    hideChat: false);
                _netMan.ServerSendMessage(new MsgChatMessage { Message = chatMsg },
                    actor.PlayerSession.Channel);
            }
        }

        if (!radio.ScanEnabled)
            return;

        // Traffic on a non-active preset auto-switches the active slot.
        foreach (var (slot, protoId) in radio.Presets)
        {
            if (protoId.Id != args.Channel.ID || slot == radio.ActiveSlot)
                continue;

            radio.ActiveSlot = slot;
            Dirty(ent);
            UpdateRelayAnchor(ent);
            UpdateBuiState(ent);

            _cmChat.ChatMessageToOne(
                Loc.GetString("anprc-scan-switched",
                    ("slot", slot + 1),
                    ("label", radio.SlotLabels.TryGetValue(slot, out var lbl) ? lbl : $"P{slot + 1}"),
                    ("channel", args.Channel.LocalizedName)),
                wearer);
            return;
        }
    }

    // Equip / Unequip

    private void OnEquipped(Entity<ANPRCRadioComponent> ent, ref GotEquippedEvent args)
    {
        if (args.Slot != ent.Comp.RequiredSlot)
            return;

        ent.Comp.IsEquipped = true;
        Dirty(ent);

        var wearer = EnsureComp<WearingANPRCComponent>(args.Equipee);
        wearer.Radio = ent.Owner;
        wearer.PendingANPRCTransmit = false;

        GrantReceiveChannels(ent);
        UpdateRelayAnchor(ent);

        if (TryComp(ent.Owner, out RTORelayComponent? relay))
        {
            relay.Active = true;
            Dirty(ent.Owner, relay);
        }

        if (!HasComp<ANPRCRadioUserComponent>(args.Equipee))
        {
            _popup.PopupEntity(
                Loc.GetString("anprc-not-rto-warning"),
                args.Equipee, args.Equipee, PopupType.MediumCaution);
        }
    }

    private void OnUnequipped(Entity<ANPRCRadioComponent> ent, ref GotUnequippedEvent args)
    {
        if (args.Slot != ent.Comp.RequiredSlot)
            return;

        ent.Comp.IsEquipped = false;
        Dirty(ent);

        RemComp<WearingANPRCComponent>(args.Equipee);
        RevokeReceiveChannels(ent);
        RemComp<ANPRCRelayAnchorComponent>(ent.Owner);

        if (TryComp(ent.Owner, out RTORelayComponent? relay))
        {
            relay.Active = false;
            Dirty(ent.Owner, relay);
        }
    }

    // The radio item itself carries the ActiveRadioComponent, like a headset does.
    // Granting to the wearer instead would collide with accessory earpieces and
    // radio implants: those put IntrinsicRadioReceiverComponent on the player, and
    // RadioSystem would then relay every channel in the player's ActiveRadio to
    // chat ungarbled, on top of our own delivery.
    private void GrantReceiveChannels(Entity<ANPRCRadioComponent> radio)
    {
        if (!radio.Comp.Enabled || !radio.Comp.IsEquipped)
            return;

        var active = EnsureComp<ActiveRadioComponent>(radio.Owner);

        // Monitor/scan receive every preset, otherwise only the active slot.
        if (radio.Comp.MonitorEnabled || radio.Comp.ScanEnabled)
        {
            foreach (var channel in radio.Comp.Presets.Values)
            {
                GrantChannel(radio.Comp, active, channel);
            }
        }
        else if (radio.Comp.ActiveSlot >= 0 &&
                 radio.Comp.Presets.TryGetValue(radio.Comp.ActiveSlot, out var activeChannel))
        {
            GrantChannel(radio.Comp, active, activeChannel);
        }
    }

    private static void GrantChannel(ANPRCRadioComponent radio, ActiveRadioComponent active, ProtoId<RadioChannelPrototype> channel)
    {
        if (string.IsNullOrEmpty(channel.Id))
            return;

        if (active.Channels.Add(channel))
            radio.GrantedChannels.Add(channel);
    }

    private void RevokeReceiveChannels(Entity<ANPRCRadioComponent> radio)
    {
        // Revoke from the tracked grant set, not the current presets; the presets
        // may have been retuned or deleted since the channels were granted.
        if (radio.Comp.GrantedChannels.Count == 0)
            return;

        if (TryComp(radio.Owner, out ActiveRadioComponent? active))
        {
            foreach (var channel in radio.Comp.GrantedChannels)
            {
                active.Channels.Remove(channel);
            }

            if (active.Channels.Count == 0)
                RemComp<ActiveRadioComponent>(radio.Owner);
        }

        radio.Comp.GrantedChannels.Clear();
    }

    // Relay anchor

    private void UpdateRelayAnchor(Entity<ANPRCRadioComponent> ent)
    {
        if (!ent.Comp.IsEquipped || !ent.Comp.Enabled)
        {
            RemComp<ANPRCRelayAnchorComponent>(ent.Owner);
            return;
        }

        var anchor = EnsureComp<ANPRCRelayAnchorComponent>(ent.Owner);
        anchor.Channels.Clear();

        foreach (var channel in ent.Comp.Presets.Values)
        {
            if (string.IsNullOrEmpty(channel.Id))
                continue;

            // The relay only carries the operator faction's own nets. Anchoring
            // anything else (colony, third-party or intercepted enemy channels)
            // would range-gate that net for every uninvolved player on the map.
            if (!string.IsNullOrEmpty(ent.Comp.OperatorFaction) &&
                (!_prototype.TryIndex(channel, out var proto) ||
                 proto.Faction != ent.Comp.OperatorFaction))
            {
                continue;
            }

            anchor.Channels.Add(channel);
        }
    }

    // BUI: verbs

    private void OnGetAltVerbs(Entity<ANPRCRadioComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        if (!HasComp<ANPRCRadioUserComponent>(args.User))
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("anprc-verb-open"),
            IconEntity = GetNetEntity(ent.Owner),
            Priority = 2,
            Act = () => _ui.OpenUi(ent.Owner, ANPRCRadioUI.Key, user),
        });
    }

    // BUI: slot management

    private void OnSelectSlot(Entity<ANPRCRadioComponent> ent, ref ANPRCSelectSlotMsg args)
    {
        if (!ent.Comp.SlotLabels.ContainsKey(args.Slot))
            return;

        ent.Comp.ActiveSlot = args.Slot;
        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnAddSlot(Entity<ANPRCRadioComponent> ent, ref ANPRCAddSlotMsg args)
    {
        if (ent.Comp.SlotLabels.Count >= ANPRCRadioComponent.MaxSlots)
        {
            _cmChat.ChatMessageToOne(Loc.GetString("anprc-slot-max-reached"), args.Actor);
            return;
        }

        // Find the first unused slot index.
        var index = -1;
        for (var i = 0; i < ANPRCRadioComponent.MaxSlots; i++)
        {
            if (!ent.Comp.SlotLabels.ContainsKey(i))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
            return;

        var label = SanitizeLabel(args.Label);
        if (string.IsNullOrWhiteSpace(label))
            label = $"P{index + 1}";

        ent.Comp.SlotLabels[index] = label;

        // Auto-activate first slot added.
        if (ent.Comp.ActiveSlot < 0)
            ent.Comp.ActiveSlot = index;

        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnDeleteSlot(Entity<ANPRCRadioComponent> ent, ref ANPRCDeleteSlotMsg args)
    {
        if (!ent.Comp.SlotLabels.ContainsKey(args.Slot))
            return;

        ent.Comp.SlotLabels.Remove(args.Slot);
        ent.Comp.Presets.Remove(args.Slot);
        ent.Comp.FrequencyOverrides.Remove(args.Slot);

        // If the deleted slot was active, pick another.
        if (ent.Comp.ActiveSlot == args.Slot)
        {
            ent.Comp.ActiveSlot = ent.Comp.SlotLabels.Keys
                .OrderBy(k => k)
                .FirstOrDefault(-1);
        }

        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnClearSlot(Entity<ANPRCRadioComponent> ent, ref ANPRCClearSlotMsg args)
    {
        if (!ent.Comp.SlotLabels.ContainsKey(args.Slot))
            return;

        ent.Comp.Presets.Remove(args.Slot);
        ent.Comp.FrequencyOverrides.Remove(args.Slot);

        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnSetSlotChannel(Entity<ANPRCRadioComponent> ent, ref ANPRCSetSlotChannelMsg args)
    {
        if (!ent.Comp.SlotLabels.ContainsKey(args.Slot))
            return;

        if (!_prototype.HasIndex(args.Channel))
            return;

        ent.Comp.FrequencyOverrides.Remove(args.Slot);
        ent.Comp.Presets[args.Slot] = args.Channel;
        Dirty(ent);

        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnSavePreset(Entity<ANPRCRadioComponent> ent, ref ANPRCSavePresetMsg args)
    {
        if (!ent.Comp.SlotLabels.ContainsKey(args.Slot))
            return;

        if (!_prototype.HasIndex(args.Channel))
            return;

        ent.Comp.FrequencyOverrides.Remove(args.Slot);
        ent.Comp.Presets[args.Slot] = args.Channel;
        Dirty(ent);

        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnManualFrequency(Entity<ANPRCRadioComponent> ent, ref ANPRCManualFrequencyMsg args)
    {
        if (!ent.Comp.SlotLabels.ContainsKey(args.Slot))
            return;

        var text = args.FrequencyText.Trim().Replace(".", "").Replace(",", "");
        if (!int.TryParse(text, out var freq) || freq <= 0)
        {
            _cmChat.ChatMessageToOne(Loc.GetString("anprc-frequency-invalid"), args.Actor);
            return;
        }

        // Try to match a known channel prototype first.
        RadioChannelPrototype? match = null;
        foreach (var proto in _prototype.EnumeratePrototypes<RadioChannelPrototype>())
        {
            // The hivemind is telepathy, not radio. It can never be tuned in.
            if (proto.ID == SharedChatSystem.HivemindChannel.Id)
                continue;

            if (proto.Frequency == freq)
            {
                match = proto;
                break;
            }
        }

        if (match == null)
        {
            ent.Comp.FrequencyOverrides[args.Slot] = freq;
            ent.Comp.Presets.Remove(args.Slot);
        }
        else
        {
            ent.Comp.FrequencyOverrides.Remove(args.Slot);
            ent.Comp.Presets[args.Slot] = new ProtoId<RadioChannelPrototype>(match.ID);
        }

        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);

        var label = ent.Comp.SlotLabels.TryGetValue(args.Slot, out var lbl)
            ? lbl
            : $"P{args.Slot + 1}";

        _cmChat.ChatMessageToOne(
            Loc.GetString("anprc-frequency-set",
                ("slot", label),
                ("freq", TunableFrequencySystem.FormatFreq(freq))),
            args.Actor);
    }

    // BUI: power / monitor

    private void OnTogglePower(Entity<ANPRCRadioComponent> ent, ref ANPRCTogglePowerMsg args)
    {
        ent.Comp.Enabled = !ent.Comp.Enabled;
        Dirty(ent);

        if (ent.Comp.Enabled)
            GrantReceiveChannels(ent);
        else
            RevokeReceiveChannels(ent);

        UpdateRelayAnchor(ent);
        UpdateBuiState(ent);
    }

    private void OnToggleMonitor(Entity<ANPRCRadioComponent> ent, ref ANPRCToggleMonitorMsg args)
    {
        ent.Comp.MonitorEnabled = !ent.Comp.MonitorEnabled;
        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateBuiState(ent);
    }

    // BUI: mode / scan / squelch / callsign

    private void OnSetMode(Entity<ANPRCRadioComponent> ent, ref ANPRCSetModeMsg args)
    {
        ent.Comp.Mode = args.Mode;
        Dirty(ent);
        UpdateBuiState(ent);
    }

    private void OnSetScan(Entity<ANPRCRadioComponent> ent, ref ANPRCSetScanMsg args)
    {
        ent.Comp.ScanEnabled = args.Enabled;
        Dirty(ent);
        UpdateEquippedChannels(ent);
        UpdateBuiState(ent);
    }

    private void OnSetSquelch(Entity<ANPRCRadioComponent> ent, ref ANPRCSetSquelchMsg args)
    {
        ent.Comp.SquelchLevel = Math.Clamp(args.Level, 0, 5);
        Dirty(ent);
        UpdateBuiState(ent);
    }

    private void OnSetCallsign(Entity<ANPRCRadioComponent> ent, ref ANPRCSetCallsignMsg args)
    {
        var callsign = args.Callsign.ToUpperInvariant().Trim();
        if (callsign.Length > 12)
            callsign = callsign[..12];
        ent.Comp.Callsign = callsign;
        Dirty(ent);
        UpdateBuiState(ent);
    }

    // Crypto event

    private void OnCryptoChanged(Entity<ANPRCRadioComponent> ent, ref ANPRCCryptoChangedEvent args)
    {
        UpdateBuiState(ent);
    }

    // Helpers

    private void UpdateEquippedChannels(Entity<ANPRCRadioComponent> ent)
    {
        RevokeReceiveChannels(ent);
        GrantReceiveChannels(ent);
    }

    private void UpdateBuiState(Entity<ANPRCRadioComponent> ent)
    {
        _ui.SetUiState(ent.Owner, ANPRCRadioUI.Key, new ANPRCRadioState(
            new Dictionary<int, ProtoId<RadioChannelPrototype>>(ent.Comp.Presets),
            new Dictionary<int, int>(ent.Comp.FrequencyOverrides),
            new Dictionary<int, string>(ent.Comp.SlotLabels),
            ent.Comp.ActiveSlot,
            ent.Comp.Enabled,
            ent.Comp.IsEquipped,
            ent.Comp.MonitorEnabled,
            ent.Comp.Mode,
            ent.Comp.ScanEnabled,
            ent.Comp.SquelchLevel,
            ent.Comp.Callsign,
            _crypto.GetFillDesignation(ent.Owner),
            _crypto.GetFillFaction(ent.Owner),
            ent.Comp.OperatorFaction,
            new List<ANPRCNetLogEntry>(ent.Comp.NetLog)));
    }

    private void AppendNetLog(ANPRCRadioComponent radio, double timestamp, string sender, string channel, string message)
    {
        radio.NetLog.Add(new ANPRCNetLogEntry((float)timestamp, sender, channel, message));
        while (radio.NetLog.Count > ANPRCRadioComponent.MaxNetLogEntries)
            radio.NetLog.RemoveAt(0);
    }

    private static string SanitizeLabel(string input)
    {
        var upper = input.ToUpperInvariant().Trim();
        var filtered = new string(upper.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == ' ').ToArray());
        return filtered.Length > 8 ? filtered[..8] : filtered;
    }
}
