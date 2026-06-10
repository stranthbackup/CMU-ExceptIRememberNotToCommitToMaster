using System.Linq;
using Content.Server.Chat.Systems;
using Content.Server.Radio.EntitySystems;
using Content.Shared._AU14.Radio;
using Content.Shared._RMC14.Chat;
using Content.Shared.Chat;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._AU14.Radio;

/// <summary>
/// Drives the free-frequency radio for tunable headsets. A headset with
/// <see cref="TunableHeadsetComponent"/> can be dialled to any integer frequency
/// between 30000 and 87999; :x transmits on it peer-to-peer, clean within 30 tiles,
/// lightly garbled out to 50, blocked beyond that unless an ANPRC carrying the same
/// frequency bridges the gap. ANPRC manual-frequency entry routes through here too
/// for any frequency with no matching <c>RadioChannelPrototype</c>.
/// </summary>
public sealed class TunableFrequencySystem : EntitySystem
{
    [Dependency] private readonly INetManager _netMan = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedUserInterfaceSystem _ui = default!;
    [Dependency] private readonly SharedCMChatSystem _cmChat = default!;
    [Dependency] private readonly ANPRCGarbleSystem _garble = default!;

    private static readonly ProtoId<RadioChannelPrototype> TunableSentinel = "TunableFrequencyChannel";

    public const float FullRange = 30f;
    public const float PartialRange = 50f;

    public override void Initialize()
    {
        SubscribeLocalEvent<HeadsetComponent, MapInitEvent>(OnHeadsetMapInit);

        SubscribeLocalEvent<TunableHeadsetComponent, GotEquippedEvent>(OnEquipped);
        SubscribeLocalEvent<TunableHeadsetComponent, GotUnequippedEvent>(OnUnequipped);

        SubscribeLocalEvent<TunedFrequencyComponent, EntitySpokeEvent>(OnSpoke,
            before: [typeof(HeadsetSystem)]);

        SubscribeLocalEvent<TunableHeadsetComponent, GetVerbsEvent<ActivationVerb>>(OnGetVerbs);
        SubscribeLocalEvent<TunableHeadsetComponent, GetVerbsEvent<AlternativeVerb>>(OnGetAltVerbs);
        Subs.BuiEvents<TunableHeadsetComponent>(TunableFrequencyUI.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnUiOpened);
            subs.Event<TunableFrequencySetMsg>(OnSetFrequency);
        });
    }

    // Every headset becomes tunable at spawn. There's no yml mechanism to extend a
    // foreign prototype, and editing the upstream ship_headsets.yml base would be a
    // standing merge conflict, so the component and BUI get injected at runtime.
    private void OnHeadsetMapInit(Entity<HeadsetComponent> ent, ref MapInitEvent args)
    {
        if (!HasComp<TunableHeadsetComponent>(ent))
            AddComp<TunableHeadsetComponent>(ent.Owner);

        _ui.SetUi(ent.Owner, TunableFrequencyUI.Key,
            new InterfaceData("TunableFrequencyBoundUserInterface"));
    }

    private void OnEquipped(Entity<TunableHeadsetComponent> ent, ref GotEquippedEvent args)
    {
        // Only act when worn in the proper slot. A headset stuffed in a pocket must
        // not overwrite (or later remove) the state of the one in your ears.
        if ((args.SlotFlags & ent.Comp.RequiredSlots) == SlotFlags.NONE)
            return;

        var wearer = EnsureComp<TunedFrequencyComponent>(args.Equipee);
        wearer.Source = ent.Owner;
        wearer.Frequency = ent.Comp.TunedFrequency;
        UpdateBuiState(ent);
    }

    private void OnUnequipped(Entity<TunableHeadsetComponent> ent, ref GotUnequippedEvent args)
    {
        if (TryComp(args.Equipee, out TunedFrequencyComponent? wearer) && wearer.Source == ent.Owner)
            RemComp<TunedFrequencyComponent>(args.Equipee);
    }

    // :x intercept

    private void OnSpoke(Entity<TunedFrequencyComponent> ent, ref EntitySpokeEvent args)
    {
        // Player typed :x and the sentinel channel resolved from its keycode.
        // Named-net keys (:h, :a, ...) are untouched.
        if (args.Channel?.ID != TunableSentinel.Id)
            return;

        args.Channel = null; // suppress all normal radio routing

        if (ent.Comp.Frequency <= 0)
        {
            _cmChat.ChatMessageToOne(Loc.GetString("tunable-radio-off"), ent.Owner);
            return;
        }

        BroadcastOnFrequency(ent.Owner, ent.Comp.Frequency, args.Message);
    }

    /// <summary>
    /// Delivers <paramref name="message"/> to every entity tuned to
    /// <paramref name="frequency"/>, applying range and garble rules. Callable from
    /// any system that transmits on a dynamic frequency, e.g. ANPRC manual presets.
    /// </summary>
    public void BroadcastOnFrequency(EntityUid sender, int frequency, string message)
    {
        if (frequency <= 0 || string.IsNullOrWhiteSpace(message))
            return;

        var senderPos = _transform.GetWorldPosition(sender);
        var senderMap = Transform(sender).MapID;

        // This path bypasses RadioSystem entirely, so jamming has to be checked here.
        var senderJam = _garble.GetJamIntensity(sender);

        var q = EntityQueryEnumerator<TunedFrequencyComponent, TransformComponent>();
        while (q.MoveNext(out var receiver, out var tuned, out var xform))
        {
            if (tuned.Frequency != frequency)
                continue;

            if (receiver == sender)
                continue;

            if (xform.MapID != senderMap)
                continue;

            var receiverPos = _transform.GetWorldPosition(xform);
            var dist = (receiverPos - senderPos).Length();

            RadioJamIntensity intensity;
            if (dist <= PartialRange)
            {
                intensity = dist > FullRange ? RadioJamIntensity.Light : RadioJamIntensity.None;
            }
            else
            {
                // Outside direct range, try to bridge via an ANPRC that's within
                // PartialRange of both ends.
                var relay = FindANPRCRelay(sender, receiver, frequency);
                if (relay == null)
                    continue;

                var relayPos = _transform.GetWorldPosition(relay.Value);
                var distToRelay = (receiverPos - relayPos).Length();
                intensity = distToRelay > FullRange ? RadioJamIntensity.Light : RadioJamIntensity.None;
            }

            var jam = MaxIntensity(senderJam, _garble.GetJamIntensity(receiver));
            intensity = MaxIntensity(intensity, jam);

            var finalMsg = intensity != RadioJamIntensity.None
                ? _garble.GarbleMessage(message, intensity)
                : message;

            SendToEntity(sender, receiver, finalMsg, frequency);
        }

        // Also deliver to ANPRCs with this frequency loaded as an override.
        // ANPRCRadioSystem calls us for ANPRC transmit; this covers the receive side.
        var aq = EntityQueryEnumerator<ANPRCRadioComponent, TransformComponent>();
        while (aq.MoveNext(out var anprc, out var radio, out var xform))
        {
            if (!radio.FrequencyOverrides.Values.Contains(frequency))
                continue;

            if (!radio.IsEquipped || !radio.Enabled)
                continue;

            if (xform.MapID != senderMap)
                continue;

            var wearerUid = Transform(anprc).ParentUid;
            if (!wearerUid.IsValid())
                continue;

            // The transmitting RTO already sees their message via the sender echo below.
            if (wearerUid == sender)
                continue;

            // A wearer whose tuned headset is on this frequency was already served by
            // the loop above; don't deliver the same message twice.
            if (TryComp(wearerUid, out TunedFrequencyComponent? wearerTuned) &&
                wearerTuned.Frequency == frequency)
                continue;

            var anprcPos = _transform.GetWorldPosition(xform);
            var dist = (anprcPos - senderPos).Length();

            RadioJamIntensity intensity;
            if (dist <= PartialRange)
            {
                intensity = dist > FullRange ? RadioJamIntensity.Light : RadioJamIntensity.None;
            }
            else
            {
                var relay = FindANPRCRelay(sender, anprc, frequency, anprc);
                if (relay == null)
                    continue;

                var relayPos = _transform.GetWorldPosition(relay.Value);
                var distToRelay = (anprcPos - relayPos).Length();
                intensity = distToRelay > FullRange ? RadioJamIntensity.Light : RadioJamIntensity.None;
            }

            var jam = MaxIntensity(senderJam, _garble.GetJamIntensity(anprc));
            intensity = MaxIntensity(intensity, jam);

            var finalMsg = intensity != RadioJamIntensity.None
                ? _garble.GarbleMessage(message, intensity)
                : message;

            SendToEntity(sender, wearerUid, finalMsg, frequency);
        }

        // Echo the outgoing message back to the sender so they see what they transmitted.
        // Normal chat routing is suppressed for tunable-frequency transmissions, so without
        // this the sender's message is invisible to them.
        SendToEntity(sender, sender, message, frequency);
    }

    /// <summary>
    /// Returns the first worn, powered ANPRC that has <paramref name="frequency"/>
    /// loaded as an override and sits within <see cref="PartialRange"/> of both ends.
    /// <paramref name="excludeAnprc"/> stops a radio from relaying to its own wearer.
    /// </summary>
    private EntityUid? FindANPRCRelay(EntityUid sender, EntityUid receiver, int frequency,
        EntityUid excludeAnprc = default)
    {
        var senderPos = _transform.GetWorldPosition(sender);
        var receiverPos = _transform.GetWorldPosition(receiver);
        var mapId = Transform(sender).MapID;

        var q = EntityQueryEnumerator<ANPRCRadioComponent, TransformComponent>();
        while (q.MoveNext(out var anprcUid, out var radio, out var xform))
        {
            if (anprcUid == excludeAnprc)
                continue;

            if (!radio.IsEquipped || !radio.Enabled)
                continue;

            if (!radio.FrequencyOverrides.Values.Contains(frequency))
                continue;

            if (xform.MapID != mapId)
                continue;

            var anprcPos = _transform.GetWorldPosition(xform);

            if ((senderPos - anprcPos).Length() > PartialRange)
                continue;

            if ((receiverPos - anprcPos).Length() > PartialRange)
                continue;

            return anprcUid;
        }

        return null;
    }

    private void SendToEntity(EntityUid sender, EntityUid receiver, string message, int frequency)
    {
        if (!TryComp(receiver, out ActorComponent? actor))
            return;

        var freqStr = FormatFreq(frequency);
        var senderName = FormattedMessage.EscapeText(Name(sender));
        var msgEsc = FormattedMessage.EscapeText(message);

        var wrapped = $"[color=#5B9BD5][bold]FREQ {freqStr}[/bold][/color] " +
                      $"[color=#C8D2E8]{senderName}[/color] " +
                      $"says, \"{msgEsc}\"";

        var chatMsg = new ChatMessage(
            ChatChannel.Radio,
            message,
            wrapped,
            GetNetEntity(sender),
            null,
            hideChat: false);

        _netMan.ServerSendMessage(new MsgChatMessage { Message = chatMsg },
            actor.PlayerSession.Channel);
    }

    // BUI

    private void OnGetAltVerbs(Entity<TunableHeadsetComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        // Show verb whenever the headset has a tuned frequency to clear or reset.
        if (ent.Comp.TunedFrequency <= 0)
            return;

        var targetFreq = ent.Comp.DefaultFrequency > 0 ? ent.Comp.DefaultFrequency : 0;
        var alreadyAtTarget = ent.Comp.TunedFrequency == targetFreq;
        var hasDefault = ent.Comp.DefaultFrequency > 0;
        var user = args.User;

        args.Verbs.Add(new AlternativeVerb
        {
            Text     = hasDefault
                ? Loc.GetString("tunable-radio-verb-reset")
                : Loc.GetString("tunable-radio-verb-clear"),
            Priority = 1,
            Disabled = alreadyAtTarget,
            Act      = () =>
            {
                ent.Comp.TunedFrequency = targetFreq;
                Dirty(ent);

                var wearer = Transform(ent.Owner).ParentUid;
                if (wearer.IsValid() &&
                    TryComp(wearer, out TunedFrequencyComponent? tuned) &&
                    tuned.Source == ent.Owner)
                {
                    tuned.Frequency = targetFreq;
                }

                _cmChat.ChatMessageToOne(
                    hasDefault
                        ? Loc.GetString("tunable-radio-reset", ("freq", FormatFreq(targetFreq)))
                        : Loc.GetString("tunable-radio-cleared"),
                    user);

                UpdateBuiState(ent);
            },
        });
    }

    private void OnGetVerbs(Entity<TunableHeadsetComponent> ent, ref GetVerbsEvent<ActivationVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        var user = args.User;
        args.Verbs.Add(new ActivationVerb
        {
            Text     = Loc.GetString("tunable-radio-verb-tune"),
            Priority = 2,
            Act      = () => _ui.OpenUi(ent.Owner, TunableFrequencyUI.Key, user),
        });
    }

    private void OnSetFrequency(Entity<TunableHeadsetComponent> ent, ref TunableFrequencySetMsg args)
    {
        var text = args.FrequencyText.Trim().Replace(".", "").Replace(",", "");

        if (!int.TryParse(text, out var freq))
        {
            _cmChat.ChatMessageToOne(Loc.GetString("tunable-radio-invalid-freq"), args.Actor);
            return;
        }

        freq = Math.Clamp(freq, ent.Comp.MinFrequency, ent.Comp.MaxFrequency);

        ent.Comp.TunedFrequency = freq;
        Dirty(ent);

        var wearer = Transform(ent.Owner).ParentUid;
        if (wearer.IsValid() && TryComp(wearer, out TunedFrequencyComponent? tuned) && tuned.Source == ent.Owner)
            tuned.Frequency = freq;

        _cmChat.ChatMessageToOne(
            Loc.GetString("tunable-radio-freq-set", ("freq", FormatFreq(freq))),
            args.Actor);

        UpdateBuiState(ent);
    }

    private void OnUiOpened(Entity<TunableHeadsetComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateBuiState(ent);
    }

    private void UpdateBuiState(Entity<TunableHeadsetComponent> ent)
    {
        _ui.SetUiState(ent.Owner, TunableFrequencyUI.Key, new TunableFrequencyState(
            ent.Comp.TunedFrequency,
            ent.Comp.MinFrequency,
            ent.Comp.MaxFrequency));
    }

    private static RadioJamIntensity MaxIntensity(RadioJamIntensity a, RadioJamIntensity b) => a > b ? a : b;

    public static string FormatFreq(int raw) => TunableFrequencyHelpers.FormatFreq(raw);
}
