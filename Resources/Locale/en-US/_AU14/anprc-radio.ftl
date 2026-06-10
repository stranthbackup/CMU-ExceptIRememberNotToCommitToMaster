# AN/PRC-117G Radio locale strings

anprc-window-title = AN/PRC-117G Tactical Radio

anprc-transmit-hint-header = TRANSMIT
anprc-transmit-hint-active = :r transmits on active preset

anprc-power-off-button = POWER OFF
anprc-power-on-button  = POWER ON

anprc-status-equipped   = EQUIPPED
anprc-status-unequipped = UNEQUIPPED
anprc-status-on  = ON
anprc-status-off = OFF

anprc-slot-empty-display = NO CHANNEL

chat-radio-anprc-sentinel = ANPRC

anprc-radio-off       = The radio makes no sound. It is switched off.
anprc-not-authorized  = The radio clicks. You are not trained to operate this equipment.
anprc-no-active-slot  = No preset slot is active. Add a net first.
anprc-slot-empty      = Preset { $slot } has no channel assigned.
anprc-no-tower        = Static. { $channel } requires a communications tower or a qualified RTO relay.
anprc-not-rto-warning = This radio requires RTO certification to transmit.
anprc-verb-open       = Open Radio Panel

anprc-out-of-range    = Static. No relay in range on { $channel }.

# Frequency entry
anprc-frequency-invalid          = Invalid frequency format. Enter a number such as 1606 or 1.606.
anprc-frequency-not-found        = No channel found at frequency { $freq }.
anprc-frequency-set              = [{ $slot }] tuned to { $freq } MHz.
anprc-frequency-set-dynamic      = [{ $slot }] set to { $freq } MHz (direct frequency). Transmit with :r.

# Slot management
anprc-slot-max-reached = Maximum preset slots reached (4). Delete a slot first.

# Monitor mode
anprc-monitor-no-transmit = MONITOR ACTIVE — radio is in receive-only mode. Toggle MON to transmit.

# CT mode
anprc-ct-mode-no-fill = CT MODE — crypto fill required to transmit. Load COMSEC fill first.

# Scan
anprc-scan-switched = SCAN — traffic on [{ $label }] (P{ $slot } · { $channel }). Switched active net.

# Squelch
anprc-squelch-suppressed = *squelch*

# COMSEC
anprc-crypto-not-equipped    = The radio must be worn to load crypto fill.
anprc-crypto-already-loaded  = Already loaded: { $designation }. Zeroize first.
anprc-crypto-loaded          = { $designation } loaded. Transmissions encrypted.
anprc-crypto-zeroized        = { $designation } zeroized. Transmissions unsecured.
anprc-crypto-no-card         = No crypto fill loaded.
anprc-crypto-wrong-faction   = This fill device is not compatible with your radio.
anprc-crypto-examine-empty   = No crypto fill loaded. Transmissions unsecured.
anprc-crypto-examine-loaded  = { $designation } loaded ({ $faction }).

anprc-comsec-unsecured = COMSEC WARNING: Transmitting on { $channel } ({ $faction }) without crypto fill. Traffic is readable by all parties.
