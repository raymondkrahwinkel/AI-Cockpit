# Cockpit mobile protocol, v1 (AC-2222)

End-to-end encryption between the phone app and the Cockpit, with Depot as the relay that carries the bytes. Only the
two devices can read a message. Depot cannot open one, and it cannot slip in a key of its own without the handshake
failing. That is what enforces "nobody else, not an Admin or Operator either" (DEP-618) technically, not just as a promise.

Built only from primitives that both platforms ship:

| Primitive | .NET | Android |
|---|---|---|
| ECDH on P-256 | `ECDiffieHellman` | Android Keystore, `PURPOSE_AGREE_KEY` |
| HKDF-SHA256 (RFC 5869) | `HKDF` | `javax.crypto.Mac` (`HmacSHA256`) |
| HMAC-SHA256 | `HMACSHA256` | `javax.crypto.Mac` |
| AES-256-GCM, 96-bit nonce, 128-bit tag | `AesGcm` | `javax.crypto.Cipher` (`AES/GCM/NoPadding`) |

Code: `MobileKeyStore`, `PairingPayload`, `MobileHandshake` and `MobileFrameCipher` in this folder. Test vectors:
`protocol-vectors.json` next to this file. The C# side is tested against them (`MobileProtocolVectorTests`), and the
Kotlin side (AC-2226) has to pass the same vectors.

## 1. Notation

- `‖` is byte concatenation. `UTF8(s)` is the UTF-8 bytes of `s`, with no terminator and no length prefix.
- **Public key**: a P-256 point as the 65-byte uncompressed SEC1 encoding `0x04 ‖ X ‖ Y`, with X and Y as 32-byte
  big-endian values. This is the only form on the wire. A receiver refuses any other length, any other first byte,
  and any point that is not on the curve, before it runs an agreement with it.
- **ECDH(a, B)**: the raw shared secret, which is the 32-byte big-endian X coordinate of `a·B`. It is not hashed
  (.NET `DeriveRawSecretAgreement`, Java `KeyAgreement("ECDH").generateSecret()`).
- **base64url**: RFC 4648 §5, without padding.
- In the vectors every byte string is lowercase hex, unless the field says otherwise.

## 2. QR code (pairing)

The Cockpit asks Depot for a one-time pairing id (DEP-628: valid for 5 minutes, single use, bound to the user) and
shows a QR code. The QR text is:

```
base64url( UTF8( JSON ) )
```

The JSON object has these fields, written in this order (a reader must not depend on the order):

| Field | Type | Content |
|---|---|---|
| `v` | number | `1` |
| `depot` | string | The Depot base URL the phone talks to |
| `pairingId` | string | The id Depot issued, as Depot wrote it |
| `cockpitPub` | string | base64url of the Cockpit's static public key for this Depot connection (65 bytes → 87 characters) |
| `pairingSecret` | string | base64url of 32 random bytes (→ 43 characters), fresh for each QR code |

`pairingSecret` exists only in the Cockpit's memory while the code is on screen, and it reaches the phone only through
the camera. It is never stored, never logged and never sent to Depot. Depot only sees `pairingId`, because it
issued it.

**Single use and expiry, on the Cockpit's side.** The Cockpit enforces both itself and does not rely on Depot for them:

- A QR code expires 5 minutes after it is made (`PairingPayload.Lifetime`, the same 5 minutes as DEP-628).
- It pairs at most one phone. The handshake that pairs uses the code up with a compare-and-set, so of two pairing
  handshakes that both carry the right MAC, exactly one succeeds.
- The secret is wiped from memory as soon as the code pairs a phone, expires or is discarded (`Discard`, for example
  when the operator closes the dialog).
- A handshake that is refused (§ 3) does not use the code up, so a frame with a bad key cannot burn it for the real
  phone.

A phone refuses a payload whose `v` it does not know.

## 3. Handshake: the phone's first frame and the Cockpit's reply

The relay (DEP-629) opens a stream between the phone and the Cockpit and gives it a `streamId`. The first frame from
the phone is a handshake, sent in the clear:

| Offset | Bytes | Field |
|---|---|---|
| 0 | 1 | version, `0x01` |
| 1 | 1 | flag: `0x00` = a phone that is already paired, `0x01` = first pairing |
| 2 | 65 | `phonePub`: the phone's static public key (Android Keystore, never leaves the device) |
| 67 | 65 | `ephPub`: a new ephemeral public key, generated for this stream and thrown away when it ends |
| 132 | 32 | `mac`, only when the flag is `0x01` |

So the frame is exactly 132 bytes with flag `0x00` and exactly 164 bytes with flag `0x01`. Any other length, version
or flag is refused.

```
mac = HMAC-SHA256( key = pairingSecret, UTF8(pairingId) ‖ phonePub )
```

Because `phonePub` has a fixed length, the split between `pairingId` and `phonePub` is unambiguous.

**What the Cockpit checks.**

- **Flag `0x01`** is accepted only while a QR code is open, meaning not used and not expired (§ 2). The Cockpit
  recomputes `mac` with its own `pairingId` and `pairingSecret`, never with values from the frame, and compares in
  constant time (`CryptographicOperations.FixedTimeEquals`). After that it checks both points and derives the keys
  (§ 4). Only once all of that holds does it use the code up. `phonePub` remains provisional until key confirmation (§ 4).
- **Flag `0x00`** is accepted only if `phonePub` was paired earlier.
- `phonePub` and `ephPub` must be points on P-256 (§ 1). The point at infinity cannot be encoded in this form, and an
  all-zero X and Y is not on the curve, so both are refused.

Every refusal looks the same: no reason, no exception that carries frame content, no log line with the frame. The
caller closes the stream.

**The Cockpit's reply.** After it accepts the handshake, the Cockpit sends one frame back, in the clear:

| Offset | Bytes | Field |
|---|---|---|
| 0 | 1 | version, `0x01` |
| 1 | 65 | `cockpitEphPub`: a new ephemeral public key that the Cockpit generates for this handshake only |

This frame is exactly 66 bytes. The Cockpit throws the private half away as soon as it has derived the keys (§ 4). The
phone waits for this reply and sends no encrypted frame before it arrives. It refuses a reply with any other length or
version, or with a point that is not on the curve.

**Why this stops Depot.**

- If Depot swaps `phonePub` for a key of its own, the MAC no longer matches, because Depot does not know
  `pairingSecret`.
- Depot cannot swap `cockpitPub`: that key reached the phone through the QR code, not through Depot.
- If Depot swaps `ephPub` or `cockpitEphPub`, the two sides derive different keys. The first encrypted frame then fails
  its tag, and Depot still cannot compute either side's keys.
- If Depot plays a recorded handshake again, the Cockpit answers with a new `cockpitEphPub`. The keys therefore differ
  from those of the recorded stream, and none of the recorded frames opens.
- If Depot changes the version or the flag, the frame is either refused, or the keys come out different, because both
  are in the HKDF info (§ 4).

## 4. Session keys per stream

Both sides compute:

```
ikm  = ECDH(eph_phone, cockpit) ‖ ECDH(phone, cockpit) ‖ ECDH(eph_phone, eph_cockpit)     (96 bytes)
salt = UTF8(streamId)
bind = version ‖ flag ‖ cockpitPub ‖ cockpitEphPub ‖ phonePub ‖ ephPub                     (1 + 1 + 4 × 65 bytes)
k_pc = HKDF-SHA256(ikm, salt, info = ASCII("cockpit-mobile v1 phone-to-cockpit") ‖ bind, L = 32)
k_cp = HKDF-SHA256(ikm, salt, info = ASCII("cockpit-mobile v1 cockpit-to-phone") ‖ bind, L = 32)
```

`version` and `flag` are the first two bytes of the phone's handshake frame.

The phone computes `ECDH(eph_phone_private, cockpitPub)`, `ECDH(phone_private, cockpitPub)` and
`ECDH(eph_phone_private, cockpitEphPub)`. The Cockpit computes the same three values with its static private key (from
`ephPub` and `phonePub`) and its ephemeral private key (from `ephPub`).

- `k_pc` encrypts phone → Cockpit, `k_cp` encrypts Cockpit → phone. Two keys, so the two directions never share a nonce
  space, and a frame sent back to its own sender does not open.
- The two static terms bind the keys to both paired devices: only the holder of the phone's Keystore key and the holder
  of the Cockpit's key can compute them. A relay that swaps an ephemeral key only breaks the stream (denial of
  service), and learns nothing from it.
- The ephemeral-ephemeral term makes the keys new for every handshake. It also gives forward secrecy on both sides:
  once both ephemeral private keys are gone, a later leak of either static key does not open a past stream.
- `bind` ties the keys to exactly this protocol version, this kind of handshake, this pairing and this handshake's
  ephemeral keys.

**Key confirmation (AC-2239), on every stream, including a known phone.** Immediately after the clear reply, the
Cockpit sends exactly one encrypted `ready` in the § 6 envelope, at counter 0:

```json
{"type":"ready","id":"ready","body":{}}
```

The phone opens this frame before it saves `cockpitPub` or shows Paired/Secure. A failing tag or no `ready` within
15 seconds means Refused, with no new stored pairing. After opening it, the phone answers with its own encrypted
`ready` envelope at counter 0 (`id` is any nonempty string, `body` is an object, normally `{}`). Application frames
then continue at counter 1 in both directions. The vectors' `ready` object supplies counter-0 frames in both directions;
the separate `frames` array tests the cipher in isolation and starts its own counters at 0.

The Cockpit keeps a new `phonePub` only in memory until that valid phone `ready` arrives. Only then does it store the
key and pairing and open the assistant channel. Before confirmation, a frame that fails authentication or is not a
`ready` envelope ends the stream. At 15 seconds after sending the clear reply, an unconfirmed stream and its provisional
pairing are discarded, with no new stored phone key or channel. A late `ready` cannot revive it; the operator needs a
new QR code. A failed known-phone stream retains its earlier pairing but grants no access on that stream.

## 5. Frames

Every frame after the handshake, in either direction:

| Offset | Bytes | Field |
|---|---|---|
| 0 | 1 | version, `0x01` |
| 1 | 8 | `counter`, unsigned 64-bit big-endian |
| 9 | n | ciphertext, with 0 ≤ n ≤ 65 511 (`MobileFrameCipher.MaxPlaintextBytes`), so a whole frame is at most 65 536 bytes, the relay's limit (DEP-629) |
| 9 + n | 16 | GCM tag |

```
nonce = 0x00000000 ‖ counter (8 bytes, big-endian)     (12 bytes)
aad   = the 9 header bytes (version ‖ counter)
ciphertext ‖ tag = AES-256-GCM(key = k_pc or k_cp, nonce, plaintext, aad)
```

- **Sender.** Each direction starts at counter 0 and adds exactly 1 per frame. After `2^64 − 1` the sender stops; a
  new stream gets new keys. A plaintext over the maximum is not sent.
- **Receiver.** The receiver accepts a frame only if:
  - it is at least 25 bytes and at most the maximum;
  - its version is `0x01`;
  - its counter is exactly the next one in that direction (0, 1, 2, …);
  - its tag checks.

  A repeat or a step back is refused (replay), and so is a gap: a relay cannot quietly leave a frame out.
- A frame that is refused does not move the counter, so the genuine frame with that counter still opens.
- A refusal is silent, the same as in § 3: no content in an exception, no payload in a log. The caller decides whether
  the stream closes.

## 6. Messages inside a frame

### Deliberate phone pings (AC-2298)

`notify` may carry `kind: "targeted"`, `senderId` (verified pane id), `sender` (session name, at most 80 characters),
`title` (1–80), `text` (1–240), `urgency` (`normal` or `important`) and `target` (`cockpit-assistant` or a live pane id).
These fields travel inside the authenticated encrypted frame only; no transcript is attached. The core tool
`cockpit-operator-phone.notify_operator_phone` derives the sender and limits each sender to three pings per minute.
Its result counts streams accepting a queued frame, without claiming receipt or display on the phone. An offline
phone has no backlog of pings. Existing `assistantMessage` notifications retain their payload and behavior.

The app filters targeted pings with its independent Targeted notifications category and source mute. Important
pings bypass app quiet hours and bundling, while category mutes and Android settings still apply. Normal pings
bundle for one minute per Cockpit/sender/target; tapping opens the target through the existing navigation.

The plaintext of a frame is one message as UTF-8 JSON:

```json
{ "type": "…", "id": "…", "body": { … } }
```

- `type`: what the message is. The types of v1 are in § 10.
- `id`: unique per sender within the stream, for correlating a reply.
- `body`: a JSON object whose shape depends on `type`.

A receiver ignores a `type` it does not know, and keeps the stream open.

## 7. Keys on the Cockpit

**What is stored, and where.** There is one static P-256 pair per Depot connection. It lives in the plugin's own
settings (`IPluginStorage`, which ends up as `Plugins.depot.Data` in `cockpit.json`):

| Value | How it is stored |
|---|---|
| Private key (PKCS#8) | Wrapped with the plugin's `ProjectSecretProtector` (AES-256-GCM, associated data `mobile/<connectionId>/cockpitKey`), then written as a declared secret (`SetSecret`) |
| Wrapping key (32 random bytes) | A declared secret (`SetSecret`) |
| Paired `phonePub`s | Plain JSON. They are public keys |

**What that protects against, and what it does not.**

- *Settings sync.* `Plugins.*.Data` is never carried (`SettingsCarrierWhitelist.NeverCarried`, and it is not in
  `Carried`), so nothing of this goes to Depot.
- *A backup.* A backup without credentials empties both declared secrets. A backup with credentials carries both: that
  is the operator's choice, as with every other credential. Restoring such a backup on another machine makes that
  machine the Cockpit the phones know.
- *Someone who can read the disk.* Encryption at rest of declared secrets is off by default. When it is off, the
  wrapping key sits next to the wrapped key in the same file, and anyone who can read `cockpit.json` can unwrap the
  private key. The wrapping then only binds the key to its connection; it is not protection. When the operator has
  turned encryption at rest on, both secrets are encrypted under the operator's key.

**Behaviour.**

- `TryGetCockpitKey` creates the pair the first time it is needed, when nothing is stored for that connection yet.
- If a stored key cannot be read, the Cockpit never silently makes a new pair. This covers:
  - a missing or different wrapping key;
  - a damaged value;
  - phones that are paired while the key itself is gone.

  `TryGetCockpitKey` then returns `false` and changes nothing; the caller tells the operator. Only `ResetCockpitKey` (an
  explicit choice of the operator) makes a new pair. It forgets every paired phone, and each phone has to pair again.
- `RemovePhone` revokes one phone. The Cockpit's pair and the other phones stay.
- All `MobileKeyStore` instances share one lock, so two of them can never both create a pair for the same connection.

## 8. What Depot sees, and what it does not

| Depot sees | Depot does not see |
|---|---|
| The `pairingId` it issued, and which user and Cockpit asked for it (DEP-628) | `pairingSecret` and `cockpitPub` (they are only in the QR code) |
| Which phone talks to which Cockpit, when, and for how long (`streamId`, relay metadata) | Any session key, or any private key of either device |
| The size and time of every frame, and the counter in the frame header | The content of any frame: message types, ids and bodies |
| The handshake's `phonePub` and `ephPub`, and the reply's `cockpitEphPub` (public keys) | Anything that lets it compute the shared secrets |

A relay that tampers can still drop, delay or swap frames, or swap keys. The result is a refused handshake, a refused
frame or a stream that stops, never a frame that the other side accepts as genuine.

## 9. Known limits of v1, and what the caller must do

1. **Frames are not hidden in size or timing** (see § 8).
2. **A relay can refuse service.** It can drop a stream, swap an ephemeral key or hold frames back. Each of these ends
   in a refused handshake, a failing tag or a stream that stops. None of them leads to a frame that is accepted.
3. **A stream has no authenticated end.** The relay can cut a stream after any frame. The receiver then has a correct
   prefix of what was sent, never a changed or reordered one, but it cannot tell a cut from a sender that stopped. A
   message type that needs to know it is complete has to say so itself (AC-2227).
4. **"Phone online" and a new pairing require explicit `ready` confirmation (§ 4).** An accepted handshake proves
   only that the frame carried a paired key, or the right MAC. Each side must open the other's encrypted `ready`
   within 15 seconds. A QR with a substituted `cockpitPub` can pass the MAC check, but produces different keys:
   the phone refuses the Cockpit's `ready`, and the Cockpit never stores the provisional phone key. No application
   message reaches the assistant before the phone's valid `ready`; timeout discards the provisional pairing.

The two limits of the first draft, forward secrecy on one side only and a recorded handshake that could be played
again, are gone since the Cockpit's ephemeral key (§ 3, § 4). Zyra decided this on 09-11, from Raymond's requirement
in DEP-618: Depot must not be able to interact with anybody's Cockpit in any way.

## 10. Message types (AC-2227, AC-2273)

Every message is an envelope as in § 6. A reply carries the `id` of the message it answers as `replyTo` in its body.
The confirmation has id `ready`; the Cockpit's application ids are `c1`, `c2`, ….

**Who may send.** A frame reaches the assistant only from a phone this Cockpit holds a key for, over that phone's current
stream, after its keys opened the frame. Each paired phone is its own channel onto the assistant (the same conversation
as the chat window, next to Slack and Discord), opened for that phone's device id alone. Forget closes the channel, drops
the stream and wipes the key: from then on that phone gets nothing and nothing it sends gets in. The Cockpit sends to a
phone only after the phone's `ready` opened (§ 9.4), apart from its own initial `ready`.

**Phone → Cockpit.**

| `type` | `body` | What happens |
|---|---|---|
| `assistant.send` | `{ "text": string, "attachmentIds"?: [string] }` | Handed to the assistant as the operator's message, by the same route as typed text. Answered with `assistant.sent`. Refused while a question of the assistant waits (see `assistant.question`), because the Cockpit would read the text as its answer. The refusal lifts at the operator's next message, the moment the host stops reading text as the answer. |
| `assistant.history` | `{ "limit"?: number, "before"?: string }` | The tail of the conversation: at most 50 rows (`limit` is clamped to 1…50), older than the row with id `before` when given. Answered with `assistant.history`. |
| `assistant.chat` | `{ "open": bool }` | The chat is on screen on the phone (`true`) or not (`false`). Live rows go out only while it is open. A new stream starts closed. |
| `cockpit.status` | `{}` | Answered with `cockpit.status`. |
| `attachment.chunk` | `{ "attachmentId", "seq", "total", "mime", "data" }` | One piece of an image (§ 12). No answer, unless it is refused. |
| `attachment.get` | `{ "imageId": string }` | One image a row names in `images` (§ 12a). Answered with `attachment.image`. |

**Cockpit → phone.**

| `type` | `body` | When |
|---|---|---|
| `assistant.sent` | `{ "replyTo", "ok": bool, "error"?: string, "imagesRefused"?: string }` | After `assistant.send`. `imagesRefused` says why images did not go along (§ 12). |
| `assistant.history` | `{ "replyTo", "more": bool, "last": bool, "rows": [row] }` | After `assistant.history`. A page fills as few frames as it can; `last` marks the final frame of the page, `more` says there are older rows. |
| `assistant.rows` | `{ "last": bool, "rows": [row] }` | While the chat is open: rows that arrived or changed. A streaming row is sent as its latest snapshot, at most about four times a second. |
| `assistant.turnEnded` | `{}` | While the chat is open: the assistant finished its turn. |
| `assistant.consent` | `{ "promptId": string, "title": string }` | While the chat is open (and on opening it): the assistant waits on a permission prompt. Read-only in v1: the app shows "Waiting for you on the desktop", and the Cockpit takes no answer from the phone. |
| `assistant.consentClosed` | `{ "promptId": string }` | The prompt was answered on the desktop. |
| `assistant.question` | `{ "questionId": string, "question": string }` | While the chat is open (and on opening it): the assistant asked a question that is answered on the desktop. Read-only in v1, like `assistant.consent`. |
| `assistant.questionClosed` | `{ "questionId": string }` | The operator's next message, typed anywhere, moved past the question. |
| `notify` | `{ "kind": "assistantMessage" }` | The assistant finished a turn with a new answer while the chat was not open. No text, nothing of the answer; only to a phone with an open stream. |
| `cockpit.status` | `{ "replyTo", "name": string, "version": string?, "assistant": bool, "images": bool }` | After `cockpit.status`, and unsolicited with `replyTo: null` when image support changes: the machine name, the Cockpit version, whether this Cockpit has an assistant, and whether the assistant sees images right now (§ 12). |
| `attachment.refused` | `{ "attachmentId", "error": string }` | An image was dropped (§ 12). |
| `attachment.image` | `{ "replyTo", "imageId", "seq", "total", "mime", "data" }` or `{ "replyTo", "imageId", "error" }` | After `attachment.get` (§ 12a). |

Status attempts are logged at Information with the exact `images` value, stream/device ids, queue acceptance and
the reason: `first status`, `capability change`, `reconnect`, or `requested` for another request on the same stream.
Queue acceptance does not prove delivery to the phone. Runtime image decisions log pane/runtime ids, model and source
when first known or changed; neither log contains message content or keys, and ordinary frames add no log entries.

A `row` is `{ "id", "kind", "text", "timestamp", "toolName"?, "resultText"?, "senderTitle"?, "questionId"?, "questionJson"?, "pendingQuestion": bool, "truncated": bool, "images"?: [string] }`. `kind` is one of
`assistantText`, `userText`, `toolUse`, `toolResult`, `thinking`, `question`, `turnCompleted`, `error`, `divider`, `inbox`, `status`. Inbox and Status retain their real type and visible sender name in history and live rows; clients ignore unknown kinds. `questionJson` carries saved answers or a resolution, and `questionId` matches the current operator action. A row
too big for one frame keeps the start of its text and says `truncated: true`. `images` names the row's images by id, the
operator's own first and then the assistant's; the bytes come only on request (§ 12a). Null or absent means none.

**History comes from the host.** The Cockpit reads the page from the assistant's own transcript (`ReadRowsAsync`, host 0.171.0),
which a resumed conversation repaints from its log, so it works after a restart of Cockpit as well and nothing is kept by this
plugin. `before` is a row `id` the phone already holds; one it does not hold, or a Cockpit with no assistant, gives an empty page
with `more: false`. A page is at most 50 rows, sent oldest first, each frame within the 64 KiB limit.
Nothing of the conversation is written to disk or to a log by this plugin.

**Back-pressure.** At most 32 frames wait to go to one phone. Past that a frame is not queued but dropped, so a phone
that keeps asking cannot hold up the relay for the others; a page that loses a frame never sends its `last`.

## 11. Sessions (AC-2257)

The phone also talks to the other sessions of the Cockpit it is paired with: their list, one session's transcript on
request, and a message to that session. The messages go in the same encrypted stream as § 10, and the same rule applies
to who may send: only a paired phone, over its current stream, after its keys opened the frame. After Forget or
`deviceUnpaired`, nothing of that phone is handled any more. Session transcripts still use request/poll. Pending operator decisions also publish through section 13, independently of an open chat.

The assistant pane (`cockpit-assistant`) is not in the list. Every message about it is answered as for a pane that does
not exist: the assistant has its own channel, one conversation (§ 10, AC-1092).

| Direction | `type` | `body` |
|---|---|---|
| phone → Cockpit | `sessions.list` | `{}` |
| Cockpit → phone | `sessions.list` | `{ "replyTo", "sessions": [{ "paneId", "name", "statusline", "state", "terminal", "readable", "images" }] }` |
| phone → Cockpit | `session.transcript` | `{ "paneId", "count" }` with `count` ≤ 200, or `{ "paneId", "since" }` |
| Cockpit → phone | `session.transcript` | `{ "replyTo", "paneId", "total", "readable", "rows": [row], "pending": [{ "toolName", "summary" }] }` |
| phone → Cockpit | `session.send` | `{ "paneId", "text", "attachmentIds"? }` |
| Cockpit → phone | `session.sent` | `{ "replyTo", "ok", "queued", "error", "imagesRefused"? }` |

**`sessions.list`.**

- `statusline` is what the session last said it is working on, or `null`.
- `state` is one of:
  - `waiting`: the session waits on the operator, for example on a permission;
  - `working`: a turn is running, or background work it started;
  - `idle`: idle or done;
  - `failed`.
- `terminal` is `true` for a plain shell pane.
- `readable` says whether the transcript can be read at all.
- `images` says whether the session takes images with a message (§ 12): its model sees images and its route carries
  them. Always `false` for a plain terminal and a TTY session.

**`session.transcript`.**

- `count` asks for the newest rows: 1…200, 50 when it is missing.
- `since` asks for the rows from index `since` onwards, including that row itself. The phone passes the id of its last
  row, so a row that was still streaming comes back as its latest snapshot. At most the newest 200 rows come back; if the
  first row's id is higher than `since`, rows are missing in between.
- A row has the shape of § 10. Its `id` is the row's index in the whole transcript, a number. Indices skip the host's
  own markers (turn end, divider), so they are not always consecutive. The index only rises.
- `total` is the length of the whole transcript.
- A `kind` is one of `userText`, `assistantText`, `toolUse`, `toolResult`, `thinking` and `error`. These rows carry no `toolName`.
- `timestamp` is the host transcript entry time as an ISO-8601 DateTimeOffset, as in section 10, on both
  `session.transcript` and `session.history` rows. It is omitted when the source has no time; no time is invented.
  The field is optional, so older phones remain compatible.
- A row too big for a frame is cut, with `truncated: true`, as in § 10. When the rows do not all fit in one frame, the
  oldest are left out, and `more: true` says that rows were left out before the first row.
- `readable: false` with no rows: the session has no readable transcript (a plain terminal, a provider without a reader),
  or the pane does not exist.
- `pending` lists the permissions the session is waiting on. `summary` is the tool's name plus the start of its input
  (the command, the path), cut to 120 characters. They are read-only: the answer is given on the desktop.

**`session.send`.**

- The text goes to the session as a submitted message, by the host's own route (`SendToSessionAsync`). An SDK session
  starts a turn. A TTY session gets the text plus Enter in its terminal.
- `queued: true` means the session was `working` when the message was sent. The host's send queue holds the message
  until the turn ends (AC-294).
- `ok: false` comes with an `error` when the message is empty, or the pane is unknown or the assistant. It also comes
  for a plain terminal (`terminal: true`): messages go to agent sessions, not to a shell. And it comes when the session
  did not take the message.
- With `attachmentIds`, the images go along as in § 12. A session that cannot see them (`images: false`) still gets the
  text, with `ok: true` and the reason in `imagesRefused`.

No session content leaves the encrypted frame, and nothing of it reaches a log: only the message type and size.

## 12. Images from the phone (AC-2265)

The phone can send images with a message to the assistant (§ 10) or to a session (§ 11). An image does not fit in one
frame, so it goes in chunks first, and the message that follows names it. Everything stays inside the encrypted stream;
Depot sees frames of the usual size and nothing else.

**A chunk.**

```json
{ "type": "attachment.chunk", "id": "p7", "body": { "attachmentId": "a1", "seq": 0, "total": 63, "mime": "image/jpeg", "data": "…" } }
```

- `attachmentId`: 1 to 64 characters, chosen by the phone, unique within the stream.
- `seq`: 0, 1, 2, … up to `total − 1`, in order. Frames arrive in order (§ 5), so a chunk that is not the next one is
  an error, never a reordering to repair.
- `total`: the number of chunks, the same in every chunk of the attachment.
- `mime`: `image/jpeg`, `image/png` or `image/webp`, the same in every chunk.
- `data`: base64 (RFC 4648 § 4, with padding) of 1 to 48 000 bytes of the file. A 3 MB JPEG is 63 chunks. 48 000 bytes
  is 64 000 base64 characters, which leaves room for the envelope within `MobileFrameCipher.MaxPlaintextBytes`.
  Write `+` and `/` as they are: a JSON writer that escapes them (`+`) makes a full chunk too big for a frame.

A chunk gets no answer. The attachment is complete when chunk `total − 1` has arrived.

**The message.** `assistant.send` (§ 10) and `session.send` (§ 11) take `"attachmentIds": [string]`. The text may be
empty when at least one image comes along. The images go to the host as one message with the text: the assistant by the
same route as images from Slack or Discord (`IAssistantChannelGateway.SendAsync`), a session by
`ICockpitHost.SendToSessionAsync` with images. The host checks every image again (`InboundImage`: it decodes it, refuses
more than 8000 pixels a side and scales it to the model's size), so this section is a first gate, not the only one.

A message uses up every attachment it names, whether it goes through or not. When images do not go along, the answer
(`assistant.sent`, `session.sent`) says why in `imagesRefused`, and the text still arrives:

- an id that is unknown, incomplete, expired or refused;
- more than 4 ids (`AssistantChannelImageLimits.MaxPerMessage`): the first 4 complete ones go;
- a target that cannot see images. The phone knows that in advance: `images` in `cockpit.status` for the assistant, and
  per session in `sessions.list`. A missing `images` field means `false`, so an older Cockpit offers no button.

**Limits.** Checked on the bytes as they come in, never on what the phone declares:

| Limit | Value | Why |
|---|---|---|
| Size of one image | 8 MiB (`AssistantChannelImageLimits.MaxBytes`); a `total` above 175 is refused at the first chunk | The host refuses larger files anyway |
| Images per message | 4 (`AssistantChannelImageLimits.MaxPerMessage`) | The host passes no more on |
| Type | JPEG, PNG or WebP, and the first chunk starts with that format's signature (`FF D8 FF`, `89 50 4E 47 0D 0A 1A 0A`, `RIFF` + 4 bytes + `WEBP`) | A declared type is not believed |
| Open attachments per phone | 10. The phone does not start an 11th while 10 are open (sent, but not yet named by a message, refused or expired) | Bounds the memory one phone holds |
| Bytes held per phone | 20 MB, complete and incomplete together | idem |

**Refusal.** Any of these refuses the whole attachment and frees what it held: a chunk out of order, a `mime` or `total`
that changed, bad base64, an empty chunk or one over 48 000 bytes, a broken limit, a wrong signature. The Cockpit
answers once:

```json
{ "type": "attachment.refused", "id": "c9", "body": { "attachmentId": "a1", "error": "a chunk arrived out of order" } }
```

`attachment.refused` is the last message about that `attachmentId`: the Cockpit ignores later chunks under that id within
the stream, and the phone stops sending them. A message that names the id gets `imagesRefused`.

**Clean-up.** An attachment that gets no chunk for 60 seconds expires, complete or not, and is refused with
`"the image expired before it was sent"`. When the stream ends, every attachment of that phone is dropped without a
message. Nothing of an image is written to disk or to a log; a log line names only the message type and size.

**Compatibility.** An older Cockpit ignores `attachment.chunk` and `attachmentIds` (§ 6) and sends no `images`, so the
phone offers no button there. An older phone never sends them, and text works as before.

The vectors' `attachment` object is a two-chunk JPEG and the `assistant.send` that names it, as the phone sends them.


## 12a. Images of a chat row (AC-2445)

A row of § 10 names its images in `images`: the ones the operator sent with a `userText` row (from the desktop or a
phone), and the images the assistant attached to a reply. The phone asks for one at a time:

```json
{ "type": "attachment.get", "id": "p8", "body": { "imageId": "3f2a…-0" } }
```

The Cockpit answers with the image as a display copy: a JPEG of at most 1280 pixels a side (quality 80, a transparent
image on white), in chunks shaped like § 12's (`seq` from 0 to `total − 1`, `data` base64 of at most 48 000 bytes):

```json
{ "type": "attachment.image", "id": "c12", "body": { "replyTo": "p8", "imageId": "3f2a…-0", "seq": 0, "total": 4, "mime": "image/jpeg", "data": "…" } }
```

An id the Cockpit no longer holds, or bytes that do not decode, get one frame with `"error": "Image unavailable"`. The
Cockpit holds the images of the rows it sent on this stream, up to 64 MiB, oldest forgotten first, and forgets them all
when the stream ends; a history page names them again. A chunk that does not fit the queue (back-pressure, § 10) is
dropped with the rest of that image, so the phone gives up on an image that stops arriving and may ask again later.
The host keeps the operator's images only while the conversation runs, so a row restored after a restart names none.

## 13. Pending decisions and structured answers (AC-2273)

A new host advertises `operatorActions: true` in `cockpit.status`. Older hosts remain read-only.

### Session lifecycle (AC-2275, Depot 0.63.0 / host 0.177.0)

`cockpit.status.sessionLifecycle` advertises lifecycle support. These messages use the same host-authorised
operator channel as decisions, available only to the Depot transport after the paired stream handshake.
No lifecycle method is exposed as an agent tool; model callers are refused by the host. There is no extra consent click.

| Phone request | Host response |
| --- | --- |
| `sessions.catalog {}` | `sessions.catalog {replyTo, capability, epoch, desks:[{id,name}], profiles:[{id,name}]}` |
| `session.start {requestId, capability, epoch, deskId, profileId}` | `session.started {replyTo, ok, error, paneId}` |
| `session.stop {capability, paneId}` | `session.stopped {replyTo, ok, error, paneId}` |

The opaque lifecycle capability belongs to this live operator channel; discard it on stream closure and fetch a
fresh catalog after reconnect. Host validation uses the current Sessions desks and profiles (profile ids are their
labels; ambiguous labels are excluded and refused case-insensitively), never phone-supplied executable paths,
configuration or commands. Startup goes through the normal launcher
and composer, choosing the profile's SDK/TTY route and applying its launch validation. A failure is acknowledged as
a failure, including a start requiring a desktop worktree decision. Stop closes exactly one grid agent pane; terminal,
assistant and embedded panes are refused. An already closed pane returns a clear error with no side effects.

`requestId` is a unique nonempty start id, at most 128 characters, kept across reconnect/ack loss. The host retains
the task and result for each paired device/id for its process lifetime; a different desk/profile under that id is
refused. Replays use the fresh stream capability and expected host epoch. The store refuses further new starts
when that device's 4096 entries are full,
rather than evicting ids and risking duplicate processes. A host restart closes the relay stream and starts a new
deduplication lifetime, identified by the catalog's `epoch`; do not replay an unresolved start across a changed epoch. Refresh the list after a successful
ack and open its returned pane. Older hosts hide lifecycle controls with an explanation; `session.send` still works.

The shared host send path refuses tasks while a session needs attention or has a pending consent, permission or
question, for SDK and TTY alike. Text cannot answer a permission dialog; use the bound operator action or desktop.
TTY tasks arriving while the agent works are held (at most one) until idle with the guard free; the delayed Enter
rechecks the same guard. Gateway,
REST, plugin and wake submissions share the session's own prompt guard, including SDK permission state.
The phone requests `operator.pending` after each authenticated reconnect, independently of whether chat is open.
Snapshots also publish when an action opens or closes. Every snapshot has `snapshotId`, `last` and `items`;
the phone replaces its list only after the final batch of that snapshot arrives. An empty final batch clears it.
A lost connection discards partial snapshots and capabilities. Responses are never persisted or retried on reconnect.

Each item carries `id`, `revision`, `kind`, `target`, `summary`, `decisions` and `capability`.
Consent also carries its exact `title`, `risk` and `sourcePlugin`; a missing pane is not attributed to the assistant.
Dangerous consent is explicitly marked in the app.
`target` is the session pane id, `cockpit-assistant`, or an Autopilot issue id. The source Cockpit is the authenticated
stream, never the currently selected Cockpit in the UI. `decisions` are the exact allowed decision strings.
The capability is unpredictable, held only in memory, and scoped to the authenticated device's current channel,
request and revision. It never appears in a transcript, model input, MCP result or log.

The phone sends `operator.respond` with `{id, revision, capability, decision}`. The host checks the capability,
current registration and allowed decision and consumes authority atomically across every device before invoking
the existing callback. It replies `operator.result` with `{replyTo, ok, error}`. A failed callback reoffers a still-current request with new capabilities; old capabilities stay consumed.
A stale, wrong-device, replayed or
closed-channel decision is refused without reaching the callback. Desktop answers, expiration and unpair revoke
pending authority. One explicit button press is sufficient; there is no second consent prompt.

Autopilot owns its registrations. Sub-PR merge-go is unavailable on the phone.
`epic-go` only opens the existing PR-to-main gate and does not grant permission to merge that PR.
The host records `phone operator` provenance in consent audit and session permission decisions without accepting
a caller-supplied person name. Only the host-allowlisted Depot plugin receives the transport channel factory;
other plugins may publish requests but cannot open an operator channel. The factory accepts no claimed device id.
Chat text and `assistant.send`/`session.send` do not carry this authority; no MCP tool mints or submits it.

Ordinary questions have `kind: question`, `questionId`, and `questions` containing every question's text, header,
options (label and description), `multiSelect` and `allowOther`. They carry the same device-bound, one-use capability as other operator actions.
They use `assistant.answer` with `{questionId, revision, capability, answers: [[string]]}` (one selection group per question),
answered by `assistant.answered` with `{replyTo, ok, error}`. These are content answers, never operator approvals.
The existing desktop question/consent messages remain available to older phone versions.


## 14. Android request notifications (AC-2270)

The complete `operator.pending` snapshot in Section 13 is also the notification source while chat is closed.
An absent request withdraws its notification; disconnect/unpair clears all notification authority.
No additional notification event, request store or session poller is required. Idle is not a request.

A notification is scoped to Depot, Cockpit and request and deduplicated by revision. Its explicit private
PendingIntent contains an opaque process-local reference, never a capability or an approval in text.
Android requires authentication for response actions; the receiver also refuses a locked device.
Only free-text RemoteInput intents are mutable; all other intents are immutable.
The public lock-screen version contains no source, question, options or answer.

Every response resolves the exact still-current in-memory item and uses Section 13's `operator.respond` or
`assistant.answer`, including its existing request/revision/device binding and one-use host callback.
Sending disables actions; acknowledgement or closure removes them. Nothing is persisted or retried.
Multiple questions, multiselect and options beyond Android's action limit remain available through
Open request, which opens the matching source's complete request card.
Notifications require the existing Keep connection stream; no delivery is promised without it.


### Older session pages (AC-2301, Depot 0.65.5 / host 0.180.1)

`sessions.list.history: true` advertises `session.history`. Missing means unsupported: clients must not
replace this request with another tail load. Existing `session.transcript` count/since behavior is unchanged.

Phone request: `session.history { paneId, before, count? }`. `before` is a non-negative global source-row
index, exclusive; count defaults to 50 and is clamped to 1..50 source entries. Host markers can leave fewer
visible rows. The host reads strictly before this boundary, then keeps the newest part of that older page
that fits one encrypted frame; it never includes newer rows to fill the page.

Reply: `session.history { replyTo, paneId, readable, rows, nextBefore, more, error? }`. Rows are oldest first,
with the original global indices as ids. The client prepends unseen ids, preserving all existing rows and
live updates, and uses nextBefore for the next request. Even an empty page of filtered host markers advances
the cursor; more is false at the beginning. Unreadable/error replies leave the existing conversation intact.

The assistant channel already uses `assistant.history { before }` with byte-bounded multiple frames and
`last`; it does not share the single-frame tail truncation of session.transcript.
