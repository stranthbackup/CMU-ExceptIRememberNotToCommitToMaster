using System.Linq;
using Content.Server.Radio.Components;
using Content.Server._RMC14.Telephone;
using Content.Server.Radio;
using Content.Server.Radio.EntitySystems;
using Content.Shared._AU14.Radio;
using Content.Shared._RMC14.Chat;
using Content.Shared._RMC14.Communications;
using Content.Shared._RMC14.Radio;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Robust.Shared.Map;

namespace Content.Server._AU14.Radio;

/// <summary>
/// Enforces the ANPRC relay range model for headset users. Within 30 tiles of an
/// anchor the signal is clean, out to 45 tiles it's degraded (light garble), beyond
/// that the transmission is blocked.
///
/// Subscribes after <see cref="RMCTelephoneSystem"/> (tower/planet gating) and
/// <see cref="JammerSystem"/> (hard-block inside jam fields) and overrides their
/// verdict where the relay applies, rather than patching exemptions into those
/// systems. Cancellations that have to stand regardless (muted channels, jammed
/// non-ANPRC senders) are re-checked here before un-cancelling.
/// </summary>
public sealed class ANPRCRangeSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedCMChatSystem _cmChat = default!;
    [Dependency] private ANPRCGarbleSystem _garble = default!;

    public const float FullSignalRange = 30f;
    public const float PartialSignalRange = 45f;

    public override void Initialize()
    {
        SubscribeLocalEvent<RadioSendAttemptEvent>(OnSendAttempt,
            after: [typeof(RMCTelephoneSystem), typeof(JammerSystem)]);

        SubscribeLocalEvent<RadioReceiveAttemptEvent>(OnReceiveAttempt,
            after: [typeof(RMCTelephoneSystem)]);
    }

    private void OnSendAttempt(ref RadioSendAttemptEvent args)
    {
        // Muted channels stay muted no matter what the relay provides.
        if (TryComp(args.RadioSource, out RMCRadioFilterComponent? sourceFilter) &&
            sourceFilter.DisabledChannels.Contains(args.Channel.ID))
        {
            return;
        }

        // ANPRC :r transmissions bypass tower/planet gating and the jammer
        // hard-block. Jamming degrades them via ANPRCGarbleSystem instead,
        // scaled by the radio's operating mode.
        if (HasComp<ANPRCRadioComponent>(args.RadioSource))
        {
            args.Cancelled = false;
            return;
        }

        // Intercoms/handhelds with their own exemption keep upstream's verdict.
        if (HasComp<TelecomExemptComponent>(args.RadioSource))
            return;

        var channelId = args.Channel.ID;

        // Only gate when an anchor covering this channel exists on the sender's map.
        // An RTO on the planet must not block traffic on the ship; maps without a
        // covering anchor fall through to normal tower routing.
        if (!AnyAnchorCoversChannel(channelId, Transform(args.RadioSource).MapID))
            return;

        var tier = GetRangeTier(args.RadioSource, channelId);

        switch (tier)
        {
            case ANPRCRangeTier.OutOfRange:
                args.Cancelled = true;
                var wearer = Transform(args.RadioSource).ParentUid;
                if (wearer.IsValid())
                {
                    _cmChat.ChatMessageToOne(
                        Loc.GetString("anprc-out-of-range", ("channel", args.Channel.LocalizedName)),
                        wearer);
                }
                return;

            case ANPRCRangeTier.Partial:
            case ANPRCRangeTier.Full:
                // The relay carries this transmission past the tower requirement,
                // but a sender standing inside a jam field stays hard-blocked.
                // Only the ANPRC itself transmits through jamming.
                if (_garble.GetJamIntensity(args.RadioSource) == RadioJamIntensity.None)
                    args.Cancelled = false;

                var sendRange = EnsureComp<ANPRCInRangeComponent>(args.RadioSource);
                sendRange.IsPartial = tier == ANPRCRangeTier.Partial;
                RemCompDeferred<ANPRCInRangeComponent>(args.RadioSource);
                return;
        }
    }

    private void OnReceiveAttempt(ref RadioReceiveAttemptEvent args)
    {
        // The receiver's muted channels stay muted.
        if (TryComp(args.RadioReceiver, out RMCRadioFilterComponent? receiverFilter) &&
            receiverFilter.DisabledChannels.Contains(args.Channel.ID))
        {
            return;
        }

        // ANPRC :r transmissions reach every receiver regardless of tower state.
        if (HasComp<ANPRCRadioComponent>(args.RadioSource))
        {
            args.Cancelled = false;
            return;
        }

        var channelId = args.Channel.ID;

        // Same map-local rule as OnSendAttempt.
        if (!AnyAnchorCoversChannel(channelId, Transform(args.RadioReceiver).MapID))
            return;

        var tier = GetRangeTier(args.RadioReceiver, channelId);

        switch (tier)
        {
            case ANPRCRangeTier.OutOfRange:
                args.Cancelled = true;
                return;

            case ANPRCRangeTier.Partial:
            case ANPRCRangeTier.Full:
                args.Cancelled = false;
                var receiveRange = EnsureComp<ANPRCInRangeComponent>(args.RadioReceiver);
                receiveRange.IsPartial = tier == ANPRCRangeTier.Partial;
                RemCompDeferred<ANPRCInRangeComponent>(args.RadioReceiver);
                return;
        }
    }

    /// <summary>
    /// Range tier of <paramref name="entity"/> relative to the nearest anchor
    /// covering <paramref name="channelId"/> on the same map.
    /// </summary>
    private ANPRCRangeTier GetRangeTier(EntityUid entity, string channelId)
    {
        var entityPos = _transform.GetWorldPosition(entity);
        var entityMap = Transform(entity).MapID;

        var closestDist = float.MaxValue;

        var q = EntityQueryEnumerator<ANPRCRelayAnchorComponent, TransformComponent>();
        while (q.MoveNext(out _, out var anchor, out var anchorXform))
        {
            if (!anchor.Channels.Any(c => c.Id == channelId))
                continue;

            if (anchorXform.MapID != entityMap)
                continue;

            var anchorPos = _transform.GetWorldPosition(anchorXform);
            var dist = (entityPos - anchorPos).Length();

            if (dist < closestDist)
                closestDist = dist;
        }

        if (closestDist == float.MaxValue)
            return ANPRCRangeTier.OutOfRange;

        if (closestDist <= FullSignalRange)
            return ANPRCRangeTier.Full;

        if (closestDist <= PartialSignalRange)
            return ANPRCRangeTier.Partial;

        return ANPRCRangeTier.OutOfRange;
    }

    private bool AnyAnchorCoversChannel(string channelId, MapId mapId)
    {
        var q = EntityQueryEnumerator<ANPRCRelayAnchorComponent, TransformComponent>();
        while (q.MoveNext(out _, out var anchor, out var xform))
        {
            if (xform.MapID != mapId)
                continue;

            if (anchor.Channels.Any(c => c.Id == channelId))
                return true;
        }
        return false;
    }
}

public enum ANPRCRangeTier : byte
{
    /// <summary>No relay in range, transmission blocked.</summary>
    OutOfRange = 0,
    /// <summary>30-45 tiles, message delivered with light garble.</summary>
    Partial = 1,
    /// <summary>Within 30 tiles, full signal.</summary>
    Full = 2,
}
