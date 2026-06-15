using Content.Shared._AU14.Radio;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Popups;
using Content.Shared.Radio;
using Robust.Shared.Containers;

namespace Content.Server._AU14.Radio;

/// <summary>
/// Manages COMSEC fill for the AN/PRC-117G via a physical fill-card item slot.
/// Inserting a card secures that faction's traffic; zeroize ejects it back into
/// the operator's hands (or drops it if they're full).
/// </summary>
public sealed class ANPRCCryptoSystem : EntitySystem
{
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;

    public const string FillSlotId = "fill_card";

    public override void Initialize()
    {
        SubscribeLocalEvent<ANPRCCryptoSlotComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<ANPRCCryptoSlotComponent, EntInsertedIntoContainerMessage>(OnFillInserted);
        SubscribeLocalEvent<ANPRCCryptoSlotComponent, EntRemovedFromContainerMessage>(OnFillRemoved);

        Subs.BuiEvents<ANPRCCryptoSlotComponent>(ANPRCRadioUI.Key, subs =>
        {
            subs.Event<ANPRCCryptoZeroizeMsg>(OnZeroize);
        });
    }

    private void OnFillInserted(EntityUid uid, ANPRCCryptoSlotComponent comp, EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID != FillSlotId)
            return;

        RaiseLocalEvent(uid, new ANPRCCryptoChangedEvent());
    }

    private void OnFillRemoved(EntityUid uid, ANPRCCryptoSlotComponent comp, EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID != FillSlotId)
            return;

        RaiseLocalEvent(uid, new ANPRCCryptoChangedEvent());
    }

    private void OnZeroize(Entity<ANPRCCryptoSlotComponent> ent, ref ANPRCCryptoZeroizeMsg args)
    {
        if (!_itemSlots.TryGetSlot(ent.Owner, FillSlotId, out var slot) || !slot.HasItem)
        {
            _popup.PopupEntity(
                Loc.GetString("anprc-crypto-no-card"),
                args.Actor, args.Actor, PopupType.SmallCaution);
            return;
        }

        var designation = GetFillDesignation(ent.Owner);
        _itemSlots.TryEjectToHands(ent.Owner, slot, args.Actor);

        _popup.PopupEntity(
            Loc.GetString("anprc-crypto-zeroized", ("designation", designation)),
            args.Actor, args.Actor, PopupType.Medium);
        // ANPRCCryptoChangedEvent raised via OnFillRemoved
    }

    private void OnExamine(Entity<ANPRCCryptoSlotComponent> ent, ref ExaminedEvent args)
    {
        using (args.PushGroup(nameof(ANPRCCryptoSlotComponent)))
        {
            var faction = GetFillFaction(ent.Owner);
            if (string.IsNullOrEmpty(faction))
                args.PushMarkup(Loc.GetString("anprc-crypto-examine-empty"));
            else
                args.PushMarkup(Loc.GetString("anprc-crypto-examine-loaded",
                    ("designation", GetFillDesignation(ent.Owner)),
                    ("faction", faction)));
        }
    }

    // Public API

    public bool HasMatchingCrypto(EntityUid anprc, RadioChannelPrototype channel)
    {
        var faction = GetFillFaction(anprc);
        if (string.IsNullOrEmpty(faction))
            return false;

        if (string.IsNullOrEmpty(channel.Faction))
            return true;

        return faction == channel.Faction;
    }

    public string GetFillFaction(EntityUid anprc)
    {
        if (!HasComp<ANPRCCryptoSlotComponent>(anprc))
            return string.Empty;

        if (!_itemSlots.TryGetSlot(anprc, FillSlotId, out var slot) || slot.Item is not { } card)
            return string.Empty;

        return TryComp(card, out ANPRCFillCardComponent? fill) ? fill.Faction : string.Empty;
    }

    public string GetFillDesignation(EntityUid anprc)
    {
        if (!HasComp<ANPRCCryptoSlotComponent>(anprc))
            return string.Empty;

        if (!_itemSlots.TryGetSlot(anprc, FillSlotId, out var slot) || slot.Item is not { } card)
            return string.Empty;

        return TryComp(card, out ANPRCFillCardComponent? fill) ? fill.Designation : string.Empty;
    }
}

public record struct ANPRCCryptoChangedEvent;
