# Trey design

Mode: Operate. Picture: `docs/assets/trey-promo-poster.png` (states and proportions). When this text and the picture disagree, this text wins.

## Idea

A dark glass-style bar hangs from the edge of every paired screen. The edge is the opening between devices: things leave **through the edge** on one screen and come **out of the edge** on another. That is the only expressive motion in the product.

The bar uses a restrained cool dark tint, reflective edge highlights and layered translucent surfaces. Photos remain the focus. Mint marks a living connection (the small dot, the phone's link in the logo), coral marks failure. Text stays opaque and readable. This treatment uses gradients and tint, not native background blur; never blur the text or lower the opacity of the whole window to simulate glass. Use opaque surfaces in high contrast, and retain reduced-motion behavior.

On the laptop there are two ways in: the bar, which is always there, and the window, for whoever wants to see everything at once. The window is the phone app's screen in landscape: the same black bar on top, the phone's photos under it.

On the phone it is the same: the bar on its side edge, which is there over every app, and Trey itself.

Copying is not a function of the bar. What is copied on one device is on the clipboard of the other, and the bar only says so.

## Tokens

| Token | Value | Use |
|---|---|---|
| black | `#000000` (Windows), `#151518` (Android) | opaque fallback and text backing where contrast requires it |
| glass surface | `#F5222226 → #F00D0D10 → #F619191D` | primary bar and header, subtle translucency with reflective edge |
| ink | `#FFFFFF` | primary text, icons in use, primary button fill (its text is black) |
| ink2 | `#D7DEE9` (Windows), `#C5C5CB` (Android) | secondary text, readable independently of the desktop |
| ink3 | `#B5C0D1` (Windows), `#A3A3AA` (Android) | hints, idle dot ring. Never smaller than 11.5 |
| fill1 | `#19FFFFFF` (Windows), `#14FFFFFF` (Android) | chips, wells |
| fill2 | `#29FFFFFF` (Windows), `#2C2C30` (Android) | secondary buttons, hover on chips and icon buttons |
| fill3 | `#3BFFFFFF` (Windows) | pressed |
| line | `#38FFFFFF` (Windows) | 1 px hairline around the bar so it reads on a black desktop |
| live | `#5FE3A1` | connected dot, tucked line, the phone's link in the logo. Nothing else |
| page | `#080809` (`#141416 → #080809 → #0C0C0E`) | gallery and app background |
| fail | `#FF7A6B` | failure text and icon, dot and tucked line until the failure was seen. Nothing else |

Type. Windows: `Segoe UI Variable Text` (codes: `Segoe UI Variable Display`). Android: system font through the Material type scale. Numbers that change use tabular figures.

Windows sizes (DIP): title 13 semibold, chip title 12.5 medium, secondary 11.5 to 12 regular, code 44 semibold.

Radius: photo tile 12, chip 18, icon well 9, buttons fully round.

Icons: `design/icons/*.svg`, from [Lucide](https://lucide.dev) (ISC), some of them derived from [Feather](https://feathericons.com) (MIT); both licences are in `design/icons/LICENSE.txt`. Stroke 1.75 on the 24 grid, round caps. No emoji, no other icon set.

## The bar on Windows

Sizes in DIP, width x height, corner radius, shoulder (the concave curve where the bar meets the edge).

| State | Size | r | s | Content |
|---|---|---|---|---|
| tucked | 64 x 5 | 4 | 3 | a 26 x 2 line: live when connected, ink3 when not, fail after an unseen failure |
| rest | 104 x 28 | 13 | 7 | dot (fail after an unseen failure), phone icon 14, battery `82%` |
| live | 348 x 64 | 24 | 10 | one thing that moves, waits or just finished, or a short note |
| drop | 400 x 148 | 28 | 12 | drop target |
| open | 652 x 226 | 36 | 14 | header, photo strip, chips |
| open, no photos to show | 652 x 128 | 36 | 14 | header, chips |
| find | 420 x 138 | 28 | 12 | pairing, looking (182 with one phone, 56 more for each other). Also when the phone forgot this laptop, or the known one is away and one that does not know this laptop is found |
| compare | 420 x 186 | 28 | 12 | pairing, same number |
| code | 348 x 64 | 24 | 10 | live, with a one-time code from the phone |
| settings | 652 x 478 | 36 | 14 | settings page, two columns, scrolls when it has to (bar canvas 720 x 496) |

Behaviour:

- Default place: top edge, centre of the primary screen. The owner can drag the bar sideways along the top edge, by the closed bar or by the header of the open one; the place is remembered.
- **Tucks** itself when the top edge of any window is under it, maximized or not, also behind a small window in front, so browser tabs stay clickable. **Hides** completely while a full-screen app is in front. Comes back by itself.
- Opens when the pointer rests on it for 90 ms, including while tucked, or at once on click. A pointer that only passes does not open it. Closes 400 ms after the pointer leaves.
- Never takes the keyboard by itself, only for typing an address and for a file dialog. It stays open as long as it has the keyboard, Escape closes it, and the app the owner was working in gets the keyboard back.
- Grows with Windows' text size, as far as the screen has room.
- Right-click anywhere on the bar gives Open Trey (the window), Settings and Quit, also while no phone is paired, and `Ring the phone` while it is connected.
- Goes to **drop** the moment something is dragged over it, whatever state it was in: `Drop to send` on the left (with its info line prefixed by `To <device>. ` when two or more phones are paired), `Pin here` on the right.
- Global shortcuts (toggleable): `Alt+Shift+S` sends the active Explorer selection (or clipboard), `Alt+Shift+P` copies the newest phone photo, `Alt+Shift+T` opens the bar with keyboard focus. `Shift+Drag` on a photo tile (or `Copy smaller`) exports a clean <= 1600 px JPEG stripped of EXIF/GPS metadata.
- Goes to **live** by itself when a transfer starts while the bar is closed. Files sent together are one thing there, from the first to the last. Finished: stays 5 s for something that arrived (it can be dragged from there) or failed, 2 s for something that left. When two or more phones are paired, sending says `Sent to <device>` (or `Waiting for <device>` while it is away).
- What is put on it while the phone is away shows in **live** for 5 s, with when it goes.
- A failure waits to be seen: dot and tucked line stay in fail until the bar is opened.
- Whatever it cannot do, it says for 3 s: in the header while it is open, else in **live** with a warning triangle.
- One thing at a time in the closed bar, the first of these that there is: a drop, the number to compare, a code, a note, what crosses. The others wait or go on unseen.
- **Code.** A one-time code that arrives on any connected phone comes down as `482 913`, 22 semibold (Display), tabular, under it who sent it (prefixed with `<device>, ` when two or more phones are paired), a key in the well, a copy icon on the right. A click anywhere on it copies it as private, and the bar says `Copied` / `Paste it with Ctrl+V` for 2 s. It stays 40 s or until it is clicked, and opens nothing under the pointer. It waits for a full-screen app to end or the open bar to close, for 2 min at most. Never while the laptop is locked. While it shows, the bar is left out of screenshots, recordings and shared screens, and so it is while something copied on the phone shows. Links sent with `Open on laptop` also arrive from any connected phone (`Link from <device>` when two or more phones are paired, otherwise `Link from your phone`), following that phone's own `Open links from the phone` setting and waiting while locked or quiet.
- **Copied on the phone.** Text and pictures copied there go on this clipboard by themselves, and live says `Copied from phone` for 2 s. When the owner copied something on the laptop while such a picture was on its way, that stays, and live says `Picture from your phone` with a button `Copy`.
- **A new screenshot on the phone** goes on this clipboard, too: `Screenshot` / `Ready to paste` with its picture for 5 s, and it can be dragged from there. Not when the owner has copied something on the laptop in the last 2 min: then it says `Screenshot from your phone` with a button `Copy`, and after that `Copied` / `Paste it with Ctrl+V`.
- **While the phone rings**, live says `Ringing` with a button `Stop`.

Open bar, top to bottom:

1. Header, 48 high: dot, phone name, secondary text (`82%, Wi-Fi`), optional `Open on phone` URL pill, then icon buttons 32 round: recent clips (RAM-only last 5, hidden from capture), quick note/dictation box (`Enter` sends without touching clipboard), camera/scan request, paste to phone, add files, received folder, open the window, settings. Every icon button has a tooltip.
2. Photo strip: phone photos, newest first, tiles 92 x 92, gap 8, side padding 18, so a seventh peeks in; scrolls sideways with the wheel, the touchpad or a finger, more load as it scrolls. Video shows its length bottom right. Click opens, drag takes it into any app (`Shift+Drag` for a smaller EXIF-free JPEG), right-click gives Open, Copy, Copy smaller, Show in folder. When that takes longer than 250 ms, the tile goes under 45% black with the percentage on it, 13 semibold.
3. Chips, 48 high: pinned items first (up to 4, kept across scrolls and auto-close), then things that crossed, newest first, both directions. Icon well 34 (thumbnail when there is one), name (a long file name is cut in the middle: `Final final real…27 (1).pdf`), one status line with a small arrow or tick. While a single file moves, that line ends with the time left: `42%, 18 MB/s, 3 min`. Click opens (text: copies again), drag works, right-click gives Open, Copy, Copy smaller, Pin/Unpin, Show in folder, Try again, Remove.
   More than three files sent in one move are one chip: `24 photos`, `7 of 24, 18 MB/s`, `3 of 24 failed`. Dragging or copying it takes all of them, cancelling it cancels the rest.
   Text, links and recent clips can be dragged out, too: as text into an app that takes text, as a file into a folder, `.txt` for text and `.url` for a link.
4. Nothing crossed yet: `Drop anything here. It lands on your phone.` in ink2, centred in the chip row.

Settings, rows 46 high, two columns of the same width with 32 between them. A row whose thing the phone does not allow yet says `Needs Set up on the laptop` instead of its second line.

Top right, a button `Phones • Demo Phone ▾`. Its menu lists the paired phones with their state and a tick at the selected one, then `Turn on clipboard sharing` or `Turn off clipboard sharing`, and `Pair another phone`. While sharing is off for the selected phone, the first three switches on the left cannot be used. `Fetch phone clipboard with Ctrl+V` is **off by default (opt-in)**; it requires `Copy on phone, paste here` and `Shortcuts in every app` enabled, does not ask within 5 s of a copy on the laptop, never brings back one of the last 16 clips the two exchanged, and steps aside over elevated windows.

| Left | Right |
|---|---|
| `Copy here, paste on phone` / `Text and pictures you copy on this laptop` | `Start with Windows` / `Connects by itself after a restart` |
| `Copy on phone, paste here` / `Text and pictures you copy on the phone` | `Bar follows the pointer` / `To the screen you are using` |
| `Fetch phone clipboard with Ctrl+V` / `Paste from the selected phone when available` | `Shortcuts in every app` / `Alt+Shift with S send, P photo, T bar` |
| `Phone screenshots` / `A new one is ready to paste here` | `Phone controls this laptop` / `Music, sound, lock and sleep` |
| `Codes from messages` / `Shown here when one arrives. Click copies it` | `Received files` / the folder; `Change` |
| `Show phone photos` / `Newest first, nothing is saved until you use it` | `Set up the phone` / `From this laptop, only once`; `Open` |
| `Open links from the phone` / `In your browser, without asking first` | the phone's name / `Connected over Wi-Fi`; `Ring`, `Forget` (only while one is paired) |
| `Pause music for calls` / `It goes on after the call` | `Trey 1.5.1`; `Quit` |
| `Battery of the phone` / `Says when it is low or full` | |

## The window on Windows

A normal window with Windows' own title bar, black, with the small logo and `Trey`. 1040 x 700 at first (never larger than the screen has room), at least 720 x 480 (more with larger text), in the middle of the screen. Page background under it all, the bar on top of the page.

- Opens when Trey is started by hand, also while it already runs, and from the bar (menu, button). Not when it starts with Windows, and not when a start only hands over files. There is one: opening it again brings it to the front.
- Closing it leaves the bar. Nothing of the window stays in memory.
- The bar on top: dark glass with a 1 px rim, 10 in from both sides, all corners 28. Solid black with a white rim in high contrast. It is one object that grows and shrinks with what it holds (240 ms, ease-out), over the photos, which do not move.

| The window shows | The bar holds | Under it |
|---|---|---|
| home | header, chips; 154 high | photos |
| away | header, chips | `It connects by itself` |
| settings | the settings page of the bar, in the middle | photos |
| set-up | the set-up page, in the middle | photos, or nothing while no phone is paired |
| first start, no phone paired | the logo 84 high, then the pairing panel; 88% of the page's height. Only the settings button top right | nothing |
| the phone forgot this laptop, or one that does not know it is found | header, chips | the pairing panel, also for comparing the number |

- Header, 48 high: the logo 36 high, phone name 20 semibold (Display), status line 12.5 ink2 under it, the same words as in the bar's header. Right: buttons `Clipboard` and `Files` 36 high with icon and word, then received folder and settings as icon buttons 36 round. `Clipboard` only while connected.
- **The logo is the connection light.** The phone's link is live while connected and ink3 while not. In the logo of the first start it is always live.
- Chips: the same row as in the bar.
- Photos: the same tiles as in the bar, in a grid: as many columns as fit with tiles of at least 148, at least 3, gap 8, side padding 28, 20 under the bar. The grid scrolls up and down under the round corners of the bar, more load as it scrolls. A slim scrollbar (6 wide, fill3, ink3 under the pointer) in the right margin.
- **Several photos.** `Ctrl+Click` adds a photo to the selection or takes it out, `Shift+Click` selects everything from the last one clicked. `Ctrl+C` copies all selected, dragging one of them takes all. Copied or dragged together they are one batch, so more than three are one chip. A click without a key opens, as before, and Escape clears the selection first.
- When the phone lacks something the cable can allow, or has an older Trey, the header has one more button before the others: `Set up`, primary.
- The pairing panel is the bar's, 1.2 times as large.
- Nothing to show: one line 17 semibold (Display), one line 13 ink2, sometimes one button, in the middle of the page.
- Anything can be dropped anywhere on the window: the page goes under 80% black, in the middle a well 560 x 250, radius 28, `#1B1C1E`, with the drop panel's icon and words. Ctrl+V does what `Clipboard` does.
- What the bar would say in its header, the window says in its status line. Escape leaves the settings.
- Keyboard: Tab goes through the bar, then to the photos as one stop. Arrows, Page Up, Page Down, Home and End go from photo to photo, and the one that has the keyboard is never under the bar.
- While the window is the one in front, it asks to compare the number, not the bar.
- A maximized window or one at the top edge makes the bar tuck itself, like any other window.

### Set-up by cable or Wireless debugging

A page like the settings, 652 wide, two columns. Opens from `Set up` in the header, in the settings and under the pairing panel (there `Not on the phone yet? Set it up from here`).

- Left, three numbered lines, 13 ink with the second line of each in ink2: `Switch on developer options` / `On the phone: Settings, About device, Version. Tap Version number seven times.`; `Switch on USB debugging` / `Search for it in Settings. On realme, OnePlus and OPPO also switch on "Disable permission monitoring".`; `Plug in the cable` / `The phone asks whether this laptop may do that. Press Allow.` (hidden while connected over Wireless debugging).
- Right, what is going on now, one line 17 semibold (Display) and one 13 ink2, then the button. Nothing plugged in: `Waiting for the phone` / `Use the cable you charge it with, or connect with wireless debugging.` Not allowed yet: `Look at the phone` / `Press Allow there.` Also `Phone is offline`, `Waiting for authorization`, `Phone is not ready` and `Could not reach the phone`, each with what to do. Ready: `Demo Phone` / `Trey does the rest.` (plus a fail warning `The Android security patch on this device is older than May 2026. Use a USB cable for the set-up, not Wireless debugging.` when connected over Wireless debugging and `ro.build.version.security_patch` is older than `2026-05-01`) with the button `Set up`, primary.
- While it works and afterwards the right column is a list with a tick, a ring that turns or a coral triangle for each: `Trey 1.5.1`, `Copy there, paste here`, `The bar at its edge`, `Codes`, `Stays connected`. A coral line says under itself what to do; several with the same reason say it once, under the first. `On the phone, switch on "Disable permission monitoring" in the developer options. Trey then goes on by itself`: the phone shows that switch, and the page goes on without a press. After more than 4 s at the first one: `The phone may ask whether to install it.`
- Under that, the link `Use wireless debugging (Wi-Fi)` opens a small form: `Pair with code (first time)` with the address, the masked `6-digit code` and `Pair`, then `Connect endpoint` with the address and `Connect`. The result is said under it. The code is cleared as soon as it was sent.
- Under the numbered lines, only when that file is there: the link `Install it by hand? Show Trey.apk`, 12 ink2.
- At the end `One tap is left` / `The phone asks about device logs. Press Allow one-time access.` and in ink2 `USB debugging can be switched off again.` (over Wireless debugging, Trey runs `adb disconnect` for that address and says `Switch Wireless debugging off now. Trey does not need it any more.`, keeping the security-patch warning if older than `2026-05-01`); when something failed the button `Try again`. Opened again after it went well, the page begins anew.

## The bar at the phone's edge

The laptop's bar, turned by a quarter: it hangs from the left edge over every app, with the same shoulders, hairline, springs and colours. Sizes in dp, width x height, radius of the two outer corners, shoulder.

| State | Size | r | s | Content |
|---|---|---|---|---|
| rest | 7 x 80, in a 14 dp touch strip tight to the bezel | 6 | 4 | a 2 x 28 line: live when connected, ink3 when not, fail after an unseen failure |
| moving along | 10 x 92 | 8 | 5 | the same line |
| live | up to 248 x 56 | 22 | 8 | one thing that arrived, left or failed, or a short note |
| drop | 104 x 160 | 28 | 12 | laptop icon 28, `To laptop` |
| drop, finger over it | 120 x 176 | 28 | 12 | the same, hairline ink3 |
| open | 304 x what it holds, at most 62% of the screen in portrait and the full safe height (`floor - above`) in landscape, centred at 60% of the height (thumb height: `max(sideAt, 60%)` until carried elsewhere) | 28 | 12 | fixed header, scrollable middle (photos, things/copies, tools), fixed buttons |

`Size` in the settings: small 5 x 60 with a line of 22, medium as above, large 12 x 104 with a line of 3 x 40.

Behaviour:

- Default place: upper-left on the main display (`DEFAULT_DISPLAY`), the left edge (offset inwards by any left or right system-bar or display-cutout inset) with its centre at `22%` of the height: a safe berth above the arcs of the thumb's Back swipe. Older saved places in the old Back zone (around 40%) are moved there once, and a place the owner chose elsewhere is kept. The resting touch strip is only `14 dp` wide and tight to the bezel, so it takes little of the edge from other apps. The system Back gesture wins by default: there is no gesture exclusion unless the optional `Swipe to open` toggle is enabled, which excludes only the slim resting box, `13–17 dp` wide (`14 dp × 92 dp` at Medium; bar length + `12 dp`).
- **One tap** opens it by default (TalkBack click opens immediately). `Double-tap to open` (the first tap gives a `5 dp` nudge, `4 dp` while snoozed, and the second must follow within `350 ms`) and `Swipe to open` are optional: with `Swipe to open` on, pulling inwards past 48 dp (or 18 dp at >= 250 dp/s) also opens it. Closes on **Back**, on a touch anywhere else, on a swipe back to the edge, 1.5 s after something was sent from it and the last touch, and when the screen turns off.
- **Long-press to move.** Holding the bar for `>= 400 ms` (`max(400 ms, system long-press timeout)`) picks it up to move it; a normal tap or a pass of the Back swipe never does.
- **Move from anywhere.** A steep vertical slide along the edge (`>= 20 dp`, `dy > 2× |dx|`, committed after `180 ms`) OR holding for `>= 400 ms` (`max(400 ms, system long-press timeout)`) moves it immediately, preserving grab offset and flipping `Left`/`Right` past `min(40% width, 160 dp)` inward from the safe edge (with `75%` revert hysteresis); `ACTION_CANCEL` reverts without saving. The open panel is decoupled from the resting handle: it blooms at thumb height (`max(sideAt, 60%)`, centred, until carried elsewhere). Dragging its top grip / header carries the open panel (`panelAt`) vertically and can flip Left/Right live (`min(35% width, 140 dp)` travel, updating the shared edge without requiring a full-width drag on tablets), while the resting handle keeps its own vertical height (`sideAt`) and is not pulled down into the Back zone; when it closes the handle returns to its own place. A dedicated settings icon on the right opens Trey instead of hijacking the whole header.
- **Zero app interruption.** While the keyboard (`ime()`) is open, the bar glides above the keyboard (`min(saved, 30%)`), shrinks to `3 × 48 dp` at `45%` opacity, ignores text-only drags, and holds non-ringing arrival notes until typing ends (max 30 s). After 5 s idle in rest, the mint line dims to `45%`. Outward flick on the handle snoozes it for 10 min; outward swipe on a live note dismisses it (twice in 10 s mutes notes for 15 min).
- **Auto-hide until needed** (Ghost Mode, optional). At rest the bar is an invisible `1×1 px` untouchable window (`alpha = 0`, nothing drawn at the edge) that takes no touch at all. It wakes on a drag in progress, on an incoming item, from the `Trey Edge Bar` Quick Settings tile, or from `Open bar` in the notification, and goes back to sleep once it is idle.
- **Drag.** Any system drag starts as a slim `10 × 92 dp` peek; it grows to `104 × 160 dp` only after `150 ms` hover. What is let go shrinks and leaves through the edge.
- **Live** comes out of the edge for 3 s when something arrived from the laptop or failed, and for 1.2 s when something dropped on it reached the laptop. Tap opens what arrived (ignored for the first 350 ms), outward swipe dismisses (twice in 10 s mutes notes for 15 min), holding drags it into the app under it.
- While something moves, the line fills with ink from top to bottom, on ink3.
- What is copied on the phone and went to the laptop runs once along the line as a short light, 400 ms.
- **Stays away** while a full-screen app or a game is in front, in landscape on phones (`< 600 dp` shorter side; tablets and unfolded foldables with shorter side `>= 600 dp` keep the bar in landscape on the main display, while phones say `Turn the phone upright to open the bar` when opened from the tile or `Open bar`), over payment and bank apps (which one is in front Trey knows only while copying is allowed), on the lock screen, while Trey itself is open, and after `Hide the bar` in the notification until `Show the bar`.

Open, top to bottom, side padding 16 (the header at the top and `Clipboard` / `Files` at the bottom stay fixed while the middle section scrolls between them):

1. Header, 60 high: logo 24 as the connection light, laptop name (title medium), status in ink2. Drag grip and header carry the panel; the settings icon on the right opens Trey.
2. Only when something the owner wants is off: one line and `Allow`, height 48.
3. The phone's newest photos, videos and screenshots, also those that came with WhatsApp: tiles 84, radius 12, gap 8, so a fourth peeks in; scrolls sideways. One tap sends: the tile lifts, shrinks and leaves through the edge with a tick under the finger, and gets the tick badge.
4. What crossed, newest first, rows 56 high: well 40, name, status line as on the chips. Tap opens or copies it and closes the bar, holding it takes it out into any app that takes drops; the bar then makes itself small at once. Nothing yet: `Drag anything here. It lands on your laptop.`
5. `Clipboard` and `Files`, 48 high, next to each other, fill2; under each other when the text is larger than 1.3 times.

It grows downwards while it is open, so that nothing slides away under the finger.

## The phone app

- One screen. Edge to edge, dark status bar area merging into the bar. Page canvas `#080809` (`#141416 → #080809 → #0C0C0E` gradient when glass effects are on, solid `#080809` fallback). Dark only: it shares the same dark glass surface as the laptop.
- The top bar: dark glass (solid `#151518` fallback on low-RAM devices or with high-contrast text), bottom corners 32 dp, holds the logo 28 dp high as the connection light (as in the window on the laptop), laptop name (title large), settings button, and a sideways row of chips (58 dp high, radius 18, well 40).
- Under it: grid of the phone's photos and videos, 3 columns, 3 dp gaps, newest first. **One tap sends.** The tile lifts and flies up into the bar, then shows a tick badge. Long press selects several; the pill at the bottom turns into `Send 4` with a close button.
- Bottom capsule, dark glass (solid `#151518` fallback), 60 dp high, floating above the gesture area: `Clipboard`, `Files`. `Files` also offers `Send folder`: the folder goes as one ZIP.
- **Send as note.** Text can go to the laptop with `Send as note`: it lands on the laptop's bar as an item and leaves both clipboards alone.
- **Scan.** A document scan can have several pages: after each one `Add page`, `Retake` and `Send PDF`. All pages go as one PDF.
- **Quick Settings tiles**: `Send Clipboard`, `Trey Quiet`, `Trey Edge Bar`.
- **App shortcuts**, holding the icon in the launcher: `Send Clipboard`, `Last Photo`, `Scan Document`, `Quiet 15 min`.
- Sharing from any other app to Trey shows only a small black bar dropping from the top edge with the thumbnail and `On your laptop`, and goes away by itself.
- Permanent notification is the bar's third face: `Connected to MY-LAPTOP` (with `Paused by Android. Tap to allow again` under it when Android paused log access after a restart, so tapping the notification re-opens the one-time prompt directly), actions `Clipboard`, `Last photo` and `Hide the bar` (`Open bar` takes its place while `Auto-hide until needed` is on, unless `Quiet` shows `Resume`), short words because three have to fit beside each other. `Clipboard` reads at that moment what was copied; when nothing went, a toast says why. While something moves it shows progress.
- Under the bar at most one card asks for something, the first of these that is missing: stay connected, the bar at the edge, copying.
- While it rings: the card, the notification and the bar at the edge all say `Your laptop is looking for this phone` with `Stop`. Unlocking the phone stops it, too.
- Settings: `Copy here, paste on the laptop` (when paused after a restart, its second line says `Paused by Android. Tap to allow again` and opens the one-time prompt on tap; before set-up, `Needs Set up on the laptop once: press Set up in Trey.`), `Copy on the laptop, paste here`, `Save laptop pictures`, `Open links by themselves`, `My photos on the laptop`, `Codes on the laptop`, then `Bar at the edge` (with a live subtitle for what a tap does) and, while it is on: the `Left` / `Right` edge choice and `Auto-hide until needed` (always-visible subtitle: `Open it from the notification or the Trey Edge Bar tile.`); and only when `Auto-hide until needed` is off: the `Small` / `Medium` / `Large` size, `Double-tap to open` (always-visible subtitle: `Prevents accidental opens when holding the edge.`) and `Swipe to open` (shows its warning, `Back does not work on the strip the bar covers.`, when on). Then what the system must allow (including manufacturer background autostart guidance where applicable: `Auto launch`, `Background autostart`, `Autostart`, or `Never sleeping apps`), then the laptop. A switch whose thing cannot work yet says why in its second line.

## Motion

- Bar shape on the laptop: spring, response 0.38 s, damping 0.94 opening; response 0.34 s, damping 1.0 closing. Content fades with smoothstep easing and rises without pixel snapping. Shape and content never pop.
- Open bar on the phone: one spring (damping 0.92, stiffness 340) moves the shape and its content together; closing uses damping 1.0, stiffness 520. Its window stays ready between openings.
- Content on the laptop: fades in over 140 ms, starting 50 ms after the shape, rising 6 px. Fades out in 140 ms, retaining its vertical position if closing interrupts its entrance.
- Leaving through the edge: tile moves up past the edge in 260 ms, ease-in, shrinking to 72%, bar gives a 4 px bump. Arriving: comes down from the edge with the opening spring.
- Everything else: 120 to 180 ms, ease-out. When the system asks for reduced motion, cross-fade only.

## Words

Plain and short. Say where the thing is, not what the software did. No exclamation marks, no "successfully", no em dashes.

| Moment | Laptop | Phone |
|---|---|---|
| connected | `82%, Wi-Fi` / `82%, cable` / `82%, Tailscale` | laptop name |
| no photos from the phone | `82%, Wi-Fi, photos off on the phone` | |
| window, away | `It connects by itself` / `Same Wi-Fi or the cable is enough. What you drop here goes when the phone is back.` | |
| window, not allowed on the phone | `Photos are off on the phone` / `Allow photos for Trey there and they show up here.` | |
| window, switched off here | `Phone photos are switched off` / button `Show them` | |
| window, none yet | `No photos yet` / `New ones on the phone show up here by themselves.` | |
| window, first start | `Not on the phone yet? Set it up from here` | |
| to the window | `Open Trey` in the menu, `Open the window` on the button | |
| not connected | `Looking for it` | `Looking for MY-LAPTOP` |
| waiting item | `Goes when the phone is back` / `Comes when the phone is back` / `Goes once a phone is connected` | `Goes when the laptop is back` |
| waiting its turn | `Up next` | `Up next` |
| moving | `42%, 18 MB/s, 3 min` for a single file, `42%, 18 MB/s` for several | `42%, 18 MB/s` |
| arrived | `From phone, 2 min` | `From laptop, 2 min` |
| left | `On phone, 2 min` | `On laptop, 2 min` |
| drop | `Drop to send` + (`To <device>. ` when 2+ paired) + `3 files, 24 MB` / `2 folders` / `3 things` / `Link` | |
| drop, phone away | (`To <device>. ` when 2+ paired) + `3 files, 24 MB. Goes when the phone is back` | |
| live, arrived | `Saved. Drag it anywhere.` | |
| live, text | `Copied from phone` + its first line, `••••••••` when it is private | |
| live, left | `On your phone` (`Sent to <device>` / `Waiting for <device>` on send when 2+ paired) | `On your laptop` |
| live, link | `Link from your phone` (`Link from <device>` when 2+ paired) | |
| find | `Open Trey on your phone` / `It shows up here by itself when both are on the same Wi-Fi.` | `Open Trey on your laptop` / `The two find each other on the same Wi-Fi.` |
| connecting | `Connecting` | |
| find, forgotten | `The phone forgot this laptop` / `Open Trey there to connect again` | |
| find, new phone | `Connect this phone?` / `It does not know this laptop yet` | |
| compare | `Same number on your phone?` | `Same number on your laptop?` |
| buttons | `Yes, connect` / `No` | `Yes, connect` / `No` |
| gone | `No longer on the phone` | `Could not read this file` |
| full | `The phone is full` / `This disk is full` | `This phone is full` / `The laptop disk is full` |
| denied | `No photo access on the phone` | `Allow photos to see them here` |
| unseen failure, spoken | `something did not arrive` | |
| nothing to paste | `Nothing to paste` | |
| unreadable drop | `Could not read this` / `Save it as a file first` | |
| file is gone | `Moved or deleted` | |
| clipboard is busy | `Could not copy` / `Another app is using the clipboard` | |
| private text sent | `On the phone's clipboard` / `Could not send this` | |
| copied on the other one | `Copied from phone` + first line, picture or `••••••••` | the light along the line |
| code | `482 913` / `Demo Bank, Messages` (`<device>, Demo Bank, Messages` when 2+ paired), then `Copied` / `Paste it with Ctrl+V` | |
| screenshot on the phone | `Screenshot` / `Ready to paste`, or `Screenshot from your phone` / button `Copy` | |
| set-up not finished | button `Set up` | |
| the phone rings | `Ringing` / button `Stop` | `Your laptop is looking for this phone` / button `Stop` |
| copying needs set-up | `Needs Set up on the laptop` | `Copy here, paste on the laptop` / `Needs Set up on the laptop once: press Set up in Trey.` |
| copying paused after restart | | `Paused by Android. Tap to allow again` |
| it was refused a moment ago | | `Android asks again in a minute` |
| copying comes later | | `Arrives when you leave the app you copied in.` |
| the bar is not allowed | | `Bar at the edge` / `Drag things onto it from any app.` / button `Allow` |
| still not after that | | `Bar at the edge` / `Blocked by Android? Open App info, tap the three dots at the top, then Allow restricted settings. After that press Allow.` / buttons `App info`, `Allow` |
| drop on the phone | | `To laptop` / `Goes when the laptop is back` |

Relative time: `just now`, `2 min`, `3 h`, `yesterday`, then the date.

## Logo

Two links that hold each other: the wide one is the bar on the laptop, the upright one the phone. Together a T, and always connected.

- `design/logo.svg` is the app icon: white and live on black, corner 22 of 96. `design/wordmark.svg` is the name, with the logo as its T.
- All icons come from the numbers at the top of `tools/icons.py`. Small icons are drawn on whole pixels; below 24 pixels the links are two solid pieces, a bar and what drops out of it.
- One colour where the system wants one (notification, themed icon): the gaps where one link passes over the other keep it readable.
- Never on a colour, never with a gradient or a shadow. On white the bar is `#0B0C0D` and the phone's link `#16A765`.
