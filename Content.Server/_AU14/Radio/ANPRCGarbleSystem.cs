using System.Text;
using Content.Server.Radio;
using Content.Server.Radio.EntitySystems;
using Content.Shared._AU14.Radio;
using Content.Shared.Chat;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server._AU14.Radio;

/// <summary>
/// Corrupts radio messages before they reach a player's chat. Distortion comes from
/// relay range degradation, jammers near either endpoint (scaled by the transmitter's
/// ANPRC mode), COMSEC mismatches and the FH intercept penalty. Once the effective
/// intensity is known, the receiver's squelch setting decides whether the message is
/// suppressed outright.
/// </summary>
public sealed partial class ANPRCGarbleSystem : EntitySystem
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private ANPRCCryptoSystem _crypto = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static readonly string[] LightNoise = ["~~~~", "~~~~", "~~~~", "---"];
    private static readonly string[] MediumNoise = ["~~~~", "*static*", "kzzkt", "---", "~~~~"];
    private static readonly string[] HeavyNoise = ["*static*", "kzzkt", "fzzzt", "~~~~", "krrkk", "----", "*static*"];

    public override void Initialize()
    {
        // The event bus only allows one subscription per (component, event) pair and
        // HeadsetSystem already owns <HeadsetComponent, RadioReceiveEvent>, so we hook
        // TunableHeadsetComponent instead. TunableFrequencySystem adds it to every
        // headset on mapinit, so the coverage is the same. Running before HeadsetSystem
        // means the mutated message is what gets relayed to the wearer's chat.
        SubscribeLocalEvent<TunableHeadsetComponent, RadioReceiveEvent>(OnRadioReceive,
            before: [typeof(HeadsetSystem)]);
    }

    private void OnRadioReceive(Entity<TunableHeadsetComponent> receiver, ref RadioReceiveEvent args)
    {
        RadioMode? txMode = null;
        if (TryComp(args.MessageSource, out WearingANPRCComponent? transmitterWearing) &&
            TryComp(transmitterWearing.Radio, out ANPRCRadioComponent? txRadio))
        {
            txMode = txRadio.Mode;
        }

        // Range degradation. ANPRCRangeSystem flags the receiver in OnReceiveAttempt
        // and the transmitting headset in OnSendAttempt; either endpoint sitting in
        // the partial-signal band degrades the whole link.
        var rangePartial =
            TryComp(receiver.Owner, out ANPRCInRangeComponent? rxRange) && rxRange.IsPartial ||
            TryComp(args.RadioSource, out ANPRCInRangeComponent? txRange) && txRange.IsPartial;
        var rangeDegradation = rangePartial ? RadioJamIntensity.Light : RadioJamIntensity.None;

        // Jamming. A jammed transmitter degrades what every receiver hears, not just
        // receivers standing in the field themselves.
        var rxJam = GetJamIntensity(receiver.Owner);
        var txJam = GetJamIntensity(args.RadioSource);
        var rawJam = rxJam > txJam ? rxJam : txJam;
        var jamIntensity = ApplyModeToJam(rawJam, txMode);

        // COMSEC. Only a crypto-secured transmitter garbles receivers; an unsecured
        // ANPRC goes out in the clear (the transmit path warns the operator) and PT
        // mode skips encryption entirely. Regular headset users have no fill slot and
        // always receive clearly, this only hits ANPRC wearers with the wrong fill.
        var needsCryptoGarble = false;
        if (txMode != RadioMode.PlainText &&
            !string.IsNullOrEmpty(args.Channel.Faction) &&
            transmitterWearing != null &&
            _crypto.HasMatchingCrypto(transmitterWearing.Radio, args.Channel))
        {
            var receiverAnprc = GetReceiverAnprc(receiver.Owner);
            if (receiverAnprc != null && !_crypto.HasMatchingCrypto(receiverAnprc.Value, args.Channel))
                needsCryptoGarble = true;
        }

        RadioJamIntensity effectiveIntensity;
        if (needsCryptoGarble)
        {
            effectiveIntensity = RadioJamIntensity.Heavy;
        }
        else
        {
            effectiveIntensity = rangeDegradation > jamIntensity ? rangeDegradation : jamIntensity;
        }

        // Standard headsets can't follow the hopping pattern of an FH transmission.
        var fhInterceptPenalty = false;
        if (txMode == RadioMode.FrequencyHopping && !needsCryptoGarble)
        {
            var receiverAnprcForFH = GetReceiverAnprc(receiver.Owner);
            if (receiverAnprcForFH == null ||
                !TryComp(receiverAnprcForFH.Value, out ANPRCRadioComponent? rxRadio) ||
                rxRadio.Mode != RadioMode.FrequencyHopping)
            {
                fhInterceptPenalty = true;
            }
        }

        // Apply garble
        var original = args.Message;
        string garbled;
        if (needsCryptoGarble)
        {
            // Encryption is all-or-nothing: an undecodable transmission is pure
            // static, never partially readable words.
            garbled = FullStatic(args.Message);
        }
        else if (effectiveIntensity != RadioJamIntensity.None)
        {
            garbled = GarbleMessage(args.Message, effectiveIntensity);
        }
        else
        {
            garbled = args.Message;
        }

        if (fhInterceptPenalty && effectiveIntensity < RadioJamIntensity.Heavy)
        {
            // Add a Light garble pass on top of whatever already happened.
            garbled = GarbleMessage(garbled, RadioJamIntensity.Light);
        }

        // Squelch is a noise gate, not a mute switch: clean traffic always passes.
        // A suppressed message turns into a click so the player knows traffic existed.
        var suppressed = false;
        var receiverAnprcForSquelch = GetReceiverAnprc(receiver.Owner);
        if (receiverAnprcForSquelch != null &&
            TryComp(receiverAnprcForSquelch.Value, out ANPRCRadioComponent? sqRadio))
        {
            suppressed = IsSquelched(sqRadio.SquelchLevel, needsCryptoGarble, jamIntensity, rangePartial, fhInterceptPenalty);
        }

        if (suppressed)
            garbled = Loc.GetString("anprc-squelch-suppressed");

        if (garbled == original && !suppressed)
            return;

        var garbledChat = RebuildChatMessage(args.ChatMsg.Message, garbled);
        args = args with { Message = garbled, ChatMsg = new MsgChatMessage { Message = garbledChat } };
    }

    /// <summary>
    /// SQL 0 is an open gate. 1 cuts heavy jam garble and COMSEC static, 2 adds medium,
    /// 3 (the default) cuts all jammer garble. 4 also drops range-degraded relay traffic
    /// and 5 drops FH intercept noise on top.
    /// </summary>
    private static bool IsSquelched(int squelch, bool comsecGarble, RadioJamIntensity jam, bool rangePartial, bool fhIntercept)
    {
        if (squelch <= 0)
            return false;

        if (comsecGarble || jam == RadioJamIntensity.Heavy)
            return squelch >= 1;

        if (jam == RadioJamIntensity.Medium)
            return squelch >= 2;

        if (jam == RadioJamIntensity.Light)
            return squelch >= 3;

        if (rangePartial)
            return squelch >= 4;

        if (fhIntercept)
            return squelch >= 5;

        return false;
    }

    // Mode-aware jam modifier

    private RadioJamIntensity ApplyModeToJam(RadioJamIntensity raw, RadioMode? mode)
    {
        if (raw == RadioJamIntensity.None || mode == null)
            return raw;

        return mode switch
        {
            // FH shrugs off one tier of jamming.
            RadioMode.FrequencyHopping => raw switch
            {
                RadioJamIntensity.Heavy  => RadioJamIntensity.Medium,
                RadioJamIntensity.Medium => RadioJamIntensity.Light,
                RadioJamIntensity.Light  => RadioJamIntensity.None,
                _                        => RadioJamIntensity.None,
            },
            // PT eats one extra tier.
            RadioMode.PlainText => raw switch
            {
                RadioJamIntensity.Light  => RadioJamIntensity.Medium,
                RadioJamIntensity.Medium => RadioJamIntensity.Heavy,
                RadioJamIntensity.Heavy  => RadioJamIntensity.Heavy,
                _                        => RadioJamIntensity.None,
            },
            _ => raw,
        };
    }

    // Jam intensity

    /// <summary>
    ///     Jamming tier at this entity's position, from the closest active jammer
    ///     whose field covers it. Public so TunableFrequencySystem can apply
    ///     jamming to direct-frequency traffic, which bypasses RadioSystem.
    /// </summary>
    public RadioJamIntensity GetJamIntensity(EntityUid radioSource)
    {
        var closestDist  = float.MaxValue;
        var closestRange = 1f;

        var sourcePos = _transform.GetWorldPosition(radioSource);
        var sourceMap = Transform(radioSource).MapID;

        var q = EntityQueryEnumerator<ActiveRadioJammerComponent, RadioJammerComponent, TransformComponent>();
        while (q.MoveNext(out _, out _, out var jam, out var xform))
        {
            if (xform.MapID != sourceMap)
                continue;

            if (jam.Settings.Length == 0)
                continue;

            var index = Math.Clamp(jam.SelectedPowerLevel, 0, jam.Settings.Length - 1);
            var range = jam.Settings[index].Range;

            var jamPos = _transform.GetWorldPosition(xform);
            var dist   = (sourcePos - jamPos).Length();

            if (dist <= range && dist < closestDist)
            {
                closestDist  = dist;
                closestRange = range;
            }
        }

        if (closestDist == float.MaxValue)
            return RadioJamIntensity.None;

        var normalised = closestDist / closestRange;

        if (normalised < 0.33f) return RadioJamIntensity.Heavy;
        if (normalised < 0.66f) return RadioJamIntensity.Medium;
        return RadioJamIntensity.Light;
    }

    // Text garbling

    public string GarbleMessage(string message, RadioJamIntensity intensity)
    {
        if (string.IsNullOrWhiteSpace(message) || intensity == RadioJamIntensity.None)
            return message;

        var words = message.Split(' ');

        var corruptChance = intensity switch
        {
            RadioJamIntensity.Light  => 0.30f,
            RadioJamIntensity.Medium => 0.55f,
            RadioJamIntensity.Heavy  => 0.80f,
            _                        => 0f,
        };

        var pool = intensity switch
        {
            RadioJamIntensity.Light  => LightNoise,
            RadioJamIntensity.Medium => MediumNoise,
            RadioJamIntensity.Heavy  => HeavyNoise,
            _                        => LightNoise,
        };

        var corrupted = 0;
        var result    = new StringBuilder();

        for (var i = 0; i < words.Length; i++)
        {
            if (i > 0) result.Append(' ');

            if (_random.NextFloat() < corruptChance)
            {
                result.Append(_random.Pick(pool));
                corrupted++;
            }
            else
            {
                result.Append(words[i]);
            }
        }

        // Guarantee at least one corrupted word, otherwise short messages regularly
        // roll zero corruptions and a degraded signal reads as a clean one.
        if (corrupted == 0)
        {
            var index = _random.Next(words.Length);
            words[index] = _random.Pick(pool);
            return string.Join(' ', words);
        }

        return result.ToString();
    }

    /// <summary>
    /// Same COMSEC rule as the headset path, for messages delivered directly to an
    /// ANPRC (intercepted traffic shown to the wearer): if the transmitter is a
    /// crypto-secured ANPRC and <paramref name="receiverAnprc"/> lacks matching fill,
    /// the message becomes static. Otherwise it's returned unchanged.
    /// </summary>
    public string ApplyComsecGarble(EntityUid messageSource, EntityUid receiverAnprc, RadioChannelPrototype channel, string message)
    {
        if (string.IsNullOrEmpty(channel.Faction))
            return message;

        if (!TryComp(messageSource, out WearingANPRCComponent? txWearing) ||
            !TryComp(txWearing.Radio, out ANPRCRadioComponent? txRadio))
            return message;

        if (txRadio.Mode == RadioMode.PlainText)
            return message;

        if (!_crypto.HasMatchingCrypto(txWearing.Radio, channel))
            return message;

        if (_crypto.HasMatchingCrypto(receiverAnprc, channel))
            return message;

        return FullStatic(message);
    }

    /// <summary>
    /// Replaces every word with noise. Encryption is all-or-nothing: unlike jam
    /// garble, no fragment of an undecodable transmission may leak through.
    /// </summary>
    public string FullStatic(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return message;

        var words = message.Split(' ');
        var result = new StringBuilder();

        for (var i = 0; i < words.Length; i++)
        {
            if (i > 0) result.Append(' ');
            result.Append(_random.Pick(HeavyNoise));
        }

        return result.ToString();
    }

    private EntityUid? GetReceiverAnprc(EntityUid headset)
    {
        var wearer = Transform(headset).ParentUid;
        if (!wearer.IsValid())
            return null;

        return TryComp(wearer, out WearingANPRCComponent? wearing) ? wearing.Radio : null;
    }

    private ChatMessage RebuildChatMessage(ChatMessage original, string garbledBody)
    {
        var newWrapped = ReplaceMessageBody(original.WrappedMessage, original.Message, garbledBody);
        return new ChatMessage(
            original.Channel,
            garbledBody,
            newWrapped,
            original.SenderEntity,
            original.SenderKey,
            repeatCheckSender: false,
            display: original.Display);
    }

    private static string ReplaceMessageBody(string wrapped, string original, string replacement)
    {
        var escaped         = FormattedMessage.EscapeText(original);
        var replacedEscaped = FormattedMessage.EscapeText(replacement);
        return wrapped.Replace(escaped, replacedEscaped);
    }
}
