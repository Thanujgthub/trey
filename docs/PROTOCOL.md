# Trey protocol, version 1

The one contract between `windows/Trey.Core` and `android/core`. Change it here first, then in both.

## 1. Who does what

- **The phone listens. The laptop dials. Always.** Windows blocks incoming connections on public networks and asks for an administrator to change that; outgoing ones just work. The phone listening also costs it no battery.
- Every exchange, in both directions, therefore runs over connections the laptop opened.

## 2. Identity

- Each device makes one P-256 key and one self-signed X.509 certificate for it, once, valid 2020-01-01 to 2099-12-31. Subject `CN=Trey`. The names in it mean nothing.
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
{"t":"open","v":1,"as":"link","name":"MY-LAPTOP","app":"1.0.0"}
```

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
{"t":"welcome","v":1,"name":"realme GT 6T","app":"1.0.0",
 "battery":82,"charging":false,"photos":true,"port":28739,
 "addrs":["192.168.1.23","100.101.102.103"]}
```

- `addrs`: IPv4 addresses of every interface that is up, except loopback and mobile data. The laptop stores them and tries them later.
- `photos`: the phone may show its camera roll (permission given and the owner left it on).
- Whenever any of these change: `{"t":"status", ...same fields without v...}`.

Messages on the link, any time, either direction unless marked:

| t | dir | fields | meaning |
|---|---|---|---|
| `ping` / `pong` | L→P / P→L | | see below |
| `status` | P→L | as in welcome | something changed |
| `offer` | P→L | `id name mime size mtime` `thumb?` `batch?` | the phone put a file on the bar, fetch it |
| `got` | both | `id` | I have that file or text safely; forget about it |
| `failed` | both | `id why` | this thing will not finish; do not retry by yourself |
| `cancel` | both | `id` | the owner stopped it; both sides drop partial data. With the id of a batch: everything of it that has not finished. Each side sends its last 100 again after every `welcome`, because it cannot know whether the other one heard them. The laptop answers an `offer` of a cancelled thing with `cancel` |
| `text` | both | `id text how` `secret?` | `how` is `copy` (put on the clipboard) or `share` (same, and show it as an item). `secret:true` comes with `copy` only: its app marked it as private, so the receiver marks it too, never shows it and keeps it nowhere else |
| `photos` | L→P | `before` (ms or null) `limit` (1 to 60) | send me camera roll entries older than `before`; all that share the last one's `taken` come along, even beyond `limit` |
| `shots` | P→L | `items end` | answer, 10 items at most per frame, last frame has `end:true`; fewer than `limit` in all means there are no older ones |
| `shot.new` | P→L | `items` | new photos or videos just appeared |
| `shot.gone` | P→L | `ids` | these no longer exist |
| `forget` | both | | unpair: both sides delete the other's pin and close |

**Keepalive.** The laptop sends `ping` when it has sent nothing for 20 s, or for 45 s while nobody is using the laptop, so a phone in a pocket sleeps longer. If nothing at all arrives within 8 s of a ping, not even a part of a frame, the link is dead: close and dial again. The phone closes a link that has been silent for 60 s. When the owner does something and the last frame received is older than 5 s, the laptop pings at once and waits 2 s only. It does the same whenever its network changes.

**A shot**: `{"id":"m-1234","name":"IMG_1.jpg","mime":"image/jpeg","size":4181234,"taken":1798400000000,"w":4000,"h":3000,"ms":0,"thumb":"<base64 jpeg, longest side 320>"}`. `ms` is video length. Newest first.

**Thumb** in `offer`: same format, only for images and videos.

**Batch**: `{"id":"b-…","n":3,"of":12}`, things put on the bar in one move. For showing them together, `of` from the first one on, and for cancelling the rest.

**Offers and texts survive.** The sender keeps an `offer` or a `how:"share"` text until it gets `got`, `failed` or `cancel`, across restarts, and sends all waiting ones again after every `welcome`. The receiver remembers the last 500 finished ids and answers a repeat with `got` straight away. `how:"copy"` texts are never repeated.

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

**Names.** The receiver never trusts a name. It takes the last path part only, removes characters its system forbids, control characters, marks that turn the reading direction, trailing dots or spaces, avoids reserved names, shortens to 180 characters keeping the extension, and adds ` (1)`, ` (2)` when taken. `dir` parts get the same treatment; `.` and `..` are dropped.

## 8. Pairing

The owner compares one six digit number on both screens. No typing, no camera.

```
L  {"t":"open","v":1,"as":"pair","name":"MY-LAPTOP","app":"1.0.0","commit":"<base64 SHA-256 of nonceL>"}
P  {"t":"pair","name":"realme GT 6T","nonce":"<base64 nonceP>"}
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
P → sender     {"trey":1,"id":"<phone id>","name":"realme GT 6T","port":28739,"open":false}
```

The phone answers only the laptop it is paired with, or anybody while its pairing screen is open (`open:true`). A laptop without a phone therefore offers one that answers `open:false`, too: that phone still knows it. It ignores everything else, and answers one sender at most 5 times a second.

While not connected the laptop repeats rounds, 3 s apart at first, 10 s apart after two minutes or while the screen is locked, and at once after waking up or any network change. In each round it tries, in parallel, first pinned TLS handshake wins:

1. the cable (section 10),
2. every address the phone ever told it, newest first, at most 8,
3. whoever answers the broadcast on any interface,
4. the default gateway of every interface (the phone is the gateway when it is the hotspot),
5. once per network change, and only when the first four found nothing within a second: every address in the laptop's own /24 on interfaces that have a gateway, quietly, 32 at a time, 400 ms each.

A connect attempt gets 1.5 s.

## 10. Lanes

The link stays where it was made. Every new pipe takes the best lane that works now:

1. **Cable**: an Android Debug Bridge server is running on `127.0.0.1:5037` and a USB device is attached. Connect there, send `host:transport:<serial>`, then `tcp:<port>`; after both `OKAY` the socket leads to the phone. All adb requests are 4 hex digits of length, then the text.
2. **Local**: an address of the phone in the same subnet as one of the laptop's interfaces. Wired first.
3. **Remote**: any other address (Tailscale).

TLS and pins are the same on every lane. When a better lane appears, running transfers with more than 16 MiB left close their pipe and continue on it; the others finish the file they carry, and the next one takes the better lane.

At most three pipes carry something with more than 16 MiB left. The fourth is for small things, so a photo does not wait behind films.
