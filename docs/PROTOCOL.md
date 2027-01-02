# Trey protocol, version 1

The one contract between `windows/Trey.Core` and `android/core`. Change it here first, then in both.

## 1. Who does what

- **The phone listens. The laptop dials. Always.** Windows blocks incoming connections on public networks and asks for an administrator to change that; outgoing ones just work. The phone listening also costs it no battery.
- Every exchange, in both directions, therefore runs over connections the laptop opened.

## 2. Identity

- Each Android device and each Windows phone profile makes one P-256 key and one self-signed X.509 certificate for it, once, valid 2020-01-01 to 2099-12-31. Subject `CN=Trey`. The names in it mean nothing.
- `pin` = lowercase hex SHA-256 of the certificate's SubjectPublicKeyInfo (DER). 64 characters.
- `id` = first 16 characters of `pin`.
- Paired means: each side has stored the other's `pin`.

## 3. Transport

- TCP, port **28739** (8739 spells TREY). If taken, the phone uses the next free port up to 28747. IPv4, all interfaces. `TCP_NODELAY` on.
- TLS 1.3 (1.2 accepted). Both sides present their certificate; the phone demands one. Neither side checks issuer, name or date. **Both check the pin** straight after the handshake.
- Before the first frame a connection is worth nothing: the phone closes it after 10 s and keeps at most 16 such connections.

## 4. Frames

`uint32 big-endian length`, then that many bytes of UTF-8 JSON, one object. At most 4 MiB, and at most 4 KiB to the phone before it has accepted the laptop's pin (`open` and pairing); a larger length closes the connection.

- Field `t` names the message. Unknown `t` and unknown fields are ignored.
- Sizes are bytes, times are milliseconds since 1970 UTC, both plain JSON integers.
- `id` of a thing is 1 to 64 characters of `[A-Za-z0-9-]`. Anything else is refused.

Raw file bytes follow certain frames on a pipe (section 7), never on a link.

## 5. Opening

The laptop speaks first on every connection:

```json
{"t":"open","v":1,"as":"link","name":"MY-LAPTOP","app":"1.5.0","features":["link-open","text-inbox","capture-clipboard","phone-quiet","call-state","media-lock","transfer-sha256","clipboard-pull"]}
```

Optional `features` keeps `v:1` backward compatible with 1.2.x peers: an extension is enabled only when both sides advertise it on the current link. The laptop does so in `open`, the phone in `welcome`.

`transfer-sha256`: files on pipes are checked end to end with SHA-256, see section 7. Without it on both sides pipes work as they did in 1.3.x, with none of the `hash` fields and no `done` frame.

`as` is `link`, `pipe` or `pair`. The phone may answer on any of them:

```json
{"t":"refuse","why":"unpaired"}
```

| why | meaning | laptop does |
|---|---|---|
| `unpaired` | the phone does not hold this laptop's pin | shows that the phone forgot it, stops dialing until paired again |
| `closed` | pairing asked, but the phone is not showing its pairing screen | says to open Trey on the phone |
| `version` | `v` not supported | says which side to update |
| `busy` | too many pipes | tries again shortly |

`link` and `pipe` need the pin of the paired laptop. `pair` accepts any certificate while the pairing screen is open, and that of the paired laptop at any time: it asks only when it has forgotten this phone, and the phone then shows the number wherever its owner is in Trey.

## 6. The link

One per pair, kept open all the time. A new link from the same pin replaces the old one, which the phone closes.

Phone answers `open` with:

```json
{"t":"welcome","v":1,"name":"Demo Phone","app":"1.5.0",
 "battery":82,"charging":false,"photos":true,"port":28739,
 "addrs":["192.168.1.23","100.101.102.103"],"lacks":["copy","codes"],
 "features":["link-open","text-inbox","capture-clipboard","phone-quiet","call-state","media-lock","transfer-sha256","clipboard-pull"],
 "quietForMs":0}
```

- `addrs`: IPv4 addresses of every interface that is up, except loopback and mobile data. The laptop stores them and tries them later.
- `photos`: the phone may show its camera roll (permission given and the owner left it on).
- `lacks`: what the owner of the phone wants but its system does not allow yet: `bar` (the bar at the phone's edge), `copy` (what is copied there arrives here by itself), `codes`. Set-up over ADB (section 11) allows all three. Missing in versions before 1.2.0.
- `features`: extensions supported on this link. Android advertises `clipboard-pull` when phone-to-laptop copying and overlay permission are enabled.
- Whenever any of these change: `{"t":"status", ...same fields without v...}`.

Messages on the link, any time, either direction unless marked:

| t | dir | fields | meaning |
|---|---|---|---|
| `ping` / `pong` | L→P / P→L | | see below |
| `status` | P→L | as in welcome | something changed |
| `offer` | P→L | `id name mime size mtime` `thumb?` `batch?` `how?` `paste?` | the phone put a file on the bar, fetch it. `how:"copy"` is a copied picture; `how:"capture"` with optional `paste:true` is a fresh photo or PDF scan requested for the laptop clipboard |
| `got` | both | `id` | I have that file or text safely; forget about it |
| `failed` | both | `id why` | this thing will not finish; do not retry by yourself |
| `clipboard.get` | L→P | `id` | Both advertise `clipboard-pull`. Read once on the authenticated link with the same privacy and quiet checks as automatic copying. The laptop waits 800 ms, then pastes what it has. |
| `clipboard.result` | P→L | `id`, `secret`, optional `text` or `data` | Same live link and request only. Text up to 1 MiB or non-private base64 PNG/JPEG up to 3,000,000 decoded bytes. Empty means unavailable. No queue, history or relay. A reading that took the phone more than 1.2 s is dropped and answered empty. The laptop ignores a late answer, and a clip that is among the last 16 the two exchanged. |
| `cancel` | both | `id` | the owner stopped it; both sides drop partial data. With the id of a batch: everything of it that has not finished. Each side sends its last 100 again after every `welcome`, because it cannot know whether the other one heard them. The laptop answers an `offer` of a cancelled thing with `cancel` |
| `text` | both | `id text how` `secret?` `old?` | `how` is `copy` (put on the clipboard), `share` (same, and show it as an item), or `inbox` (bar item only, ≤ 16 KiB UTF-8, leaves both clipboards untouched). `old:true` marks a queued `share` replay older than 60 s so the receiver keeps it in history without overwriting the clipboard. `secret:true` comes with `copy` only |
| `link.open` | both | `id url` | ask the other device to open an absolute `http`/`https` URL (≤ 4096 bytes, no credentials/control chars). Acked with `got` or `failed` (`why:"bad"`). Never writes clipboards; 5-min in-memory ID dedupe |
| `quiet.set` | L→P | `id ms` | set phone timed quiet mode (`900000`, `3600000`, or `0` to resume). Phone emits updated `status` (`quietForMs`) and acks `got` |
| `capture.ask` | L→P | `id scan` | ask the phone to show a camera photo (`scan:false`) or document scan (`scan:true`) prompt |
| `call` | P→L | `on active? from app` | ephemeral call state detected via notifications (`active:true` stays set while an answered call continues; never stored or logged) |
| `laptop.status` | L→P | `battery? charging media playing title muted canControl` | laptop battery and active media state; `canControl` mirrors the laptop's opt-in remote control switch |
| `laptop.cmd` | P→L | `do` | `play-pause`, `next`, `mute`, `lock`, or `sleep`; honored only when the laptop enabled `canControl` |
| `picture` | L→P | `id mime data` | a picture copied on the laptop, for the phone's clipboard. `data` is base64 of a PNG or JPEG of at most 3 000 000 bytes, 500 000 when the link was made over a remote lane |
| `photos` | L→P | `before` (ms or null) `limit` (1 to 60) | send me camera roll entries older than `before`; all that share the last one's `taken` come along, even beyond `limit` |
| `shots` | P→L | `items end` | answer, 10 items at most per frame, last frame has `end:true`; fewer than `limit` in all means there are no older ones |
| `shot.new` | P→L | `items` | new photos or videos just appeared |
| `shot.gone` | P→L | `ids` | these no longer exist |
| `want` | L→P | `codes` | whether the laptop shows one-time codes now: wanted by its owner and the laptop not locked. Sent after every `welcome` and when it changes. Until then: no |
| `code` | P→L | `id code from app` | a message with a one-time code just arrived on the phone. `code` is digits only, `from` who sent it, `app` what shows it |
| `ring` | both | `on` | L→P: ring until found, for 60 s at most, or stop. P→L: `on:false` when it stopped, whoever stopped it |
| `forget` | both | | unpair: both sides delete the other's pin and close, and the laptop the pictures it kept from that phone |

**Keepalive.** The laptop sends `ping` when it has sent nothing for 20 s, or for 35 s while nobody is using the laptop, so a phone in a pocket sleeps longer while keeping a comfortable cushion under the phone's 60 s cutoff. If nothing at all arrives within 8 s of a ping, not even a part of a frame, the link is dead: close and dial again. The phone closes a link that has been silent for 60 s. When the owner does something and the last frame received is older than 5 s, the laptop pings at once and waits 3.5 s (immediately closing if suspended > 62 s or if its local IP vanished). Large outgoing frames postpone the ping timeout so a picture never self-kills a healthy link.

**A shot**: `{"id":"m-1234","name":"IMG_1.jpg","mime":"image/jpeg","size":4181234,"taken":1798400000000,"w":4000,"h":3000,"ms":0,"thumb":"<base64 jpeg, longest side 320>"}`. `ms` is video length. `screen:true` marks a screenshot less than two minutes old: the laptop puts it on its clipboard, and an older one that only now came into sight is no news. Newest first.

**Thumb** in `offer`: same format, only for images and videos.

**Batch**: `{"id":"b-…","n":3,"of":12}`, things put on the bar in one move. For showing them together, `of` from the first one on, and for cancelling the rest.

**Offers and texts survive.** The sender keeps an `offer` or a `how:"share"` text until it gets `got`, `failed` or `cancel`, across restarts, and sends all waiting ones again after every `welcome`. The receiver remembers the last 500 finished ids and answers a repeat with `got` straight away. `how:"copy"` texts are never repeated.

**Copied there, pasted here.** Whatever its owner copies goes to the other device's clipboard at once, or not at all: nothing copied is queued, repeated after a `welcome` or shown as an item. That is `text` with `how:"copy"` in both directions, `picture` from the laptop and `offer` with `how:"copy"` from the phone. The laptop fetches such an offer at once like a shot (section 7), only the newest one, and answers `got`; the phone keeps it readable until `got`, `failed` or the next copy, at most 10 minutes. What a device wrote on its clipboard for the other one it never sends back. A picture its app marked as private stays where it is.

**Codes** are never repeated, never written to a disk or a log on either side. The phone sends only the digits and who they are from, never the message.

## 7. Pipes

Carry file bytes. The laptop opens as many as it needs, at most 4 at a time, and reuses them. After `open` the phone answers `{"t":"ready"}`. Then the laptop makes one request at a time. The phone closes a pipe after 60 s without a request.

**Phone to laptop**

```
L  {"t":"get","id":"s-9f…","offset":0}
P  {"t":"data","size":4181234,"mtime":1798400000000,"name":"IMG_1.jpg","mime":"image/jpeg","offset":0}
P  <size - offset raw bytes>
```

or `{"t":"no","why":"gone"}`. `id` is an offered id or a shot id (`m-…`). If `size` or `mtime` differ from what the laptop's partial file was made from, it asks again from 0. When a file came from an `offer`, the laptop sends `got` on the link after the file is in its final place.

**Laptop to phone**

```
L  {"t":"put","id":"p-77…","name":"Report.pdf","dir":"","mime":"application/pdf","size":123,"mtime":1798400000000}
P  {"t":"go","offset":0}
L  <size - offset raw bytes>
P  {"t":"saved","where":"Download/Trey/Report.pdf"}
```

- Instead of `go` the phone may answer `saved` (it already has this id complete) or `no` with a `why`.
- `offset` is how much of this id the phone already holds. The laptop continues from there.
- `dir` is a relative folder with `/`, for dropped folders. `batch` as above, optional.
- Sizes are exact. Zero is a valid size. `mtime` is never negative.
- Before the last part the laptop looks whether the file changed meanwhile. If so it closes the pipe, cancels this id and sends the file again under a new one.

**Checked transfers**

Only while both sides advertise `transfer-sha256` on the current link. The laptop asks for it on each request with `"hash":"sha256"`.

```
L  {"t":"get","id":"s-9f…","offset":1048576,"hash":"sha256","prefixSha256":"<64-hex>"}
P  {"t":"data","size":4181234,"mtime":1798400000000,"name":"IMG_1.jpg","mime":"image/jpeg","offset":1048576,"hash":"sha256"}
P  <size - offset raw bytes>
P  {"t":"done","sha256":"<64-hex>"}
```

```
L  {"t":"put","id":"p-77…","name":"Report.pdf","dir":"","mime":"application/pdf","size":2097152,"mtime":1798400000000,"hash":"sha256"}
P  {"t":"go","offset":1048576,"prefixSha256":"<64-hex>"}
L  <size - offset raw bytes>
L  {"t":"done","sha256":"<64-hex>"}
P  {"t":"saved","where":"Download/Trey/Report.pdf"}
```

- All hashes are 64 lowercase hex characters. `prefixSha256` covers the first `offset` bytes, `done.sha256` the whole file from byte 0, also when the transfer was continued.
- `prefixSha256` is optional in `get`, and only there when `offset` is above 0. In `go` it is there whenever `offset` is above 0; a phone that cannot hash what it holds answers `"offset":0`.
- **`get`, start again in place.** When `offset` is larger than the file or `prefixSha256` does not match, the phone answers `data` with `"offset":0,"reset":true` and sends the whole file. The laptop drops its partial data first. This replaces `no` with `gone` for an `offset` that is too large.
- **`put`, wrong prefix.** When `prefixSha256` in `go` is not that of the laptop's file, the laptop treats the file as changed: it closes the pipe, cancels this id and sends the file again under a new one.
- `done` is a normal frame (section 4). It follows exactly `size - offset` raw bytes, also when that is none. A sender that cannot deliver that many closes the pipe as below. After `no`, or `saved` instead of `go`, there is no `done`.
- A sender that sees after the last byte that the file changed meanwhile sends `{"t":"done","aborted":true,"why":"changed"}` instead of a hash.
- **Phone receives.** It compares `done.sha256` before it answers `saved`. When it differs, it discards its partial data and answers `no` with `"why":"corrupt"`; for `aborted` it does the same with `"why":"gone"`.
- **Laptop receives.** It moves the file to its final place and sends `got` only after `done.sha256` matched. When it differs, or for `aborted`, it discards its partial data.

**When something breaks**

- Either side that cannot continue in the middle of the bytes closes the pipe. The other side keeps the partial data.
- If the reason is final (disk full, source file unreadable), it first sends `failed` with a `why` on the link.
- Otherwise the laptop opens a new pipe and continues from the offset, for as long as it takes.

| why | meaning |
|---|---|
| `gone` | the source no longer exists or changed |
| `full` | no space left on the receiving side |
| `denied` | permission missing |
| `unreadable` / `unwritable` | the file system said no |
| `bad` | the request made no sense |
| `corrupt` | the bytes that arrived do not have the SHA-256 of the source |

**Names.** The receiver never trusts a name. It takes the last path part only, removes characters its system forbids, control characters, marks that turn the reading direction, trailing dots or spaces, avoids reserved names, shortens to 180 characters keeping the extension, and adds ` (1)`, ` (2)` when taken. `dir` parts get the same treatment; `.` and `..` are dropped.

## 8. Pairing

The owner compares one six digit number on both screens. No typing, no camera.

```
L  {"t":"open","v":1,"as":"pair","name":"MY-LAPTOP","app":"1.5.0","commit":"<base64 SHA-256 of nonceL>"}
P  {"t":"pair","name":"Demo Phone","nonce":"<base64 nonceP>"}
L  {"t":"pair","nonce":"<base64 nonceL>"}        phone checks it against commit, closes if wrong
   both show the code
*  {"t":"yes"}                                   sent by each side when its owner agrees
*  {"t":"no"}                                    either side, then close
```

- Nonces are 32 random bytes.
- `code` = first 4 bytes, big-endian, of `SHA-256("trey pair v1" ‖ 0x00 ‖ pinL ‖ pinP ‖ nonceL ‖ nonceP)`, modulo 1 000 000, six digits with leading zeros, shown as `482 913`. Pins as 32 raw bytes, taken from the certificates **of this connection**.
- A side that has both sent and received `yes` stores the other's pin and name. Then the laptop closes this connection and opens a link.
- Nothing after 120 s: close. One pairing at a time. After three `no` or broken attempts the phone answers `closed` until its owner opens pairing again.
- The commitment stops a machine in the middle from searching for a matching code.

Test vector: `pinL = SHA-256("laptop")`, `pinP = SHA-256("phone")`, `nonceL = 00 01 … 1f`, `nonceP = 20 21 … 3f` gives `commit = Yw3NKWbEM2aRElRIu7JbT/QSpJxzLbLIq8G4WBvXEN0=` and `code = 814171`.

## 9. Finding the phone

UDP, phone side port 28739 (same fallback as TCP).

```
L → broadcast  {"trey":1,"who":"<laptop id>"}
P → sender     {"trey":1,"id":"<phone id>","name":"Demo Phone","port":28739,"open":false}
```

The phone answers only the laptop it is paired with, or anybody while its pairing screen is open (`open:true`). A laptop without a phone therefore offers one that answers `open:false`, too: that phone still knows it. It ignores everything else, and answers one sender at most 20 times a second.

While not connected the laptop repeats rounds, 3 s apart at first, 10 s apart after two minutes of searching, and at once after waking up or any network change. In each round it tries, in parallel, first pinned TLS handshake wins:

1. the cable (section 10),
2. every address the phone ever told it, newest first, at most 8,
3. whoever answers the broadcast on any interface,
4. the default gateway of every interface (the phone is the gateway when it is the hotspot),
5. only when the first four found nothing within a second, at most every 30 s (every 10 minutes once nobody has used the laptop for two minutes) and at once after a network change: every other address in the laptop's own subnet on interfaces that have a gateway, or that are Wi-Fi without one (see below), quietly, 32 at a time, 400 ms each. A subnet larger than a `/22` is cut to the `/22` around the laptop; a `/30` leaves one address, a `/31` or `/32` none.

The exception in step 5 is the mobile hotspot of Windows: a virtual Wi-Fi adapter (`Wireless80211`) with an address and no gateway, because the laptop itself is the gateway of its phones. An address of `169.254.0.0/16` does not count, and neither does any other interface without a gateway.

A connect attempt gets 1.5 s.

**First pairing.** Some networks swallow broadcasts. While the laptop looks for a phone to pair and rounds of the broadcast stay empty, it sends the same question by unicast to the default gateway of every interface and to the addresses of step 5. The answer and the phone's rules for giving it stay the same.

## 10. Lanes

The link stays where it was made. Every new pipe takes the best lane that works now:

1. **Cable**: an Android Debug Bridge server is running on `127.0.0.1:5037` and a USB device is attached. Connect there, send `host:transport:<serial>`, then `tcp:<port>`; after both `OKAY` the socket leads to the phone. All adb requests are 4 hex digits of length, then the text.
2. **Local**: an address of the phone in the same subnet as one of the laptop's interfaces. Wired first.
3. **Remote**: any other address (Tailscale).

TLS and pins are the same on every lane. When a better lane appears, running transfers with more than 16 MiB left close their pipe and continue on it; the others finish the file they carry, and the next one takes the better lane.

At most three pipes carry something with more than 16 MiB left. The fourth is for small things, so a photo does not wait behind films.

## 11. Set-up over ADB

The default setup transport is USB. Current source also supports explicit Android Wireless debugging pairing and connection from the setup page. This is separate from Trey's normal Wi-Fi transfer protocol and does not alter its mutual-TLS pairing requirements.

Wireless setup enumerates authorized ADB network transports as well as USB devices. Cable discovery and lane selection continue to exclude wireless ADB transports, so a wireless debugging connection is never classified as a cable. Pairing uses the phone's pairing endpoint and six-digit code; connection uses its separately displayed connect endpoint. The code is passed to `adb pair` over stdin, not argv, and is neither logged nor persisted. Only the existing user-invoked setup grants the permissions described below.

Some things only the Android Debug Bridge can allow. The laptop does it once, when its owner asks for it, on a phone authorized over USB or Wireless debugging. Every step is read back afterwards; one that the phone refuses does not stop the others.

| What | Command (`adb -s <serial>`) |
|---|---|
| Trey itself, unless the same file is installed | `shell cmd package install -r -S <bytes>`, the APK on its input |
| what is copied on the phone arrives by itself | `shell pm grant app.trey android.permission.READ_LOGS` |
| the bar at the edge | `shell appops set app.trey SYSTEM_ALERT_WINDOW allow` |
| codes | `shell cmd notification allow_listener app.trey/app.trey.NoteListener`, from Android 15 on before it `shell cmd appops set --user 0 app.trey RECEIVE_SENSITIVE_NOTIFICATIONS allow` |
| photos and notifications | `shell pm grant` of `READ_MEDIA_IMAGES`, `READ_MEDIA_VIDEO`, `POST_NOTIFICATIONS`; before Android 13 (`sdk < 33`) of `READ_EXTERNAL_STORAGE` instead |
| stays alive in the background | `shell cmd deviceidle whitelist +app.trey`, `shell appops set app.trey AUTO_REVOKE_PERMISSIONS_IF_UNUSED ignore` |
| last | `shell am start -n app.trey/.MainActivity --ez ask true` |

- With `ask` the phone shows Android's question whether Trey may read the device log. Only its owner can answer it, and Android asks again after every start of Trey. The log is read for two lines: that something was copied, and which app came to the front. Nothing of it is kept or sent.
- realme, OnePlus and OPPO refuse `pm grant` and `appops set` with a `SecurityException` until "Disable permission monitoring" is on in their developer options. `getprop persist.sys.permission.enable` is `false` then. While it is not, the laptop opens that list at the switch (`shell am start -a android.settings.APPLICATION_DEVELOPMENT_SETTINGS --es :settings:fragment_args_key safecenter_prohibit_monitor`) instead of the last command, asks once a second and does the set-up again by itself when it changed. A phone that still refuses then has to be restarted.
- Nothing else is changed on the phone, and nothing of this needs USB debugging or that switch afterwards.
