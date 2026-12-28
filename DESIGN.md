# Trey design

Mode: Operate. Picture: `design/mockup` (states and proportions). When this text and the picture disagree, this text wins.

## Idea

A black bar hangs from the top edge of both screens. The top edge is the opening between the two devices: things leave **up through the edge** on one screen and come **down out of the edge** on the other. That is the only expressive motion in the product.

The bar itself has no colour. Colour comes from the owner's photos. Two exceptions: mint for the living connection (the small dot, the phone's link in the logo), coral when something failed.

On the laptop there are two ways in: the bar, which is always there, and the window, for whoever wants to see everything at once. The window is the phone app's screen in landscape: the same black bar on top, the phone's photos under it.

## Tokens

| Token | Value | Use |
|---|---|---|
| black | `#000000` | the bar, always solid, never blurred or translucent |
| ink | `#FFFFFF` | primary text, icons in use, primary button fill (its text is black) |
| ink2 | white 62% | secondary text |
| ink3 | white 46% | hints, idle dot ring. Never smaller than 11.5 |
| fill1 | white 8% | chips, wells |
| fill2 | white 12% | secondary buttons, hover on chips and icon buttons |
| fill3 | white 18% | pressed |
| line | white 13% | 1 px hairline around the bar so it reads on a black desktop |
| live | `#5FE3A1` | connected dot, tucked line, the phone's link in the logo. Nothing else |
| page | `#101113` | what lies under the bar: in the window and on the phone |
| fail | `#FF7A6B` | failure text and icon, dot and tucked line until the failure was seen. Nothing else |

Type. Windows: `Segoe UI Variable Text` (codes: `Segoe UI Variable Display`). Android: system font through the Material type scale. Numbers that change use tabular figures.

Windows sizes (DIP): title 13 semibold, chip title 12.5 medium, secondary 11.5 to 12 regular, code 44 semibold.

Radius: photo tile 12, chip 14, icon well 9, buttons fully round.

Icons: `design/icons/*.svg` (Lucide, ISC). Stroke 1.75 on the 24 grid, round caps. No emoji, no other icon set.

## The bar on Windows

Sizes in DIP, width x height, corner radius, shoulder (the concave curve where the bar meets the edge).

| State | Size | r | s | Content |
|---|---|---|---|---|
| tucked | 64 x 5 | 4 | 3 | a 26 x 2 line: live when connected, ink3 when not, fail after an unseen failure |
| rest | 104 x 28 | 13 | 7 | dot (fail after an unseen failure), phone icon 14, battery `82%` |
| live | 348 x 64 | 24 | 10 | one thing that moves, waits or just finished, or a short note |
| drop | 400 x 148 | 28 | 12 | drop target |
| open | 652 x 226 | 28 | 12 | header, photo strip, chips |
| open, no photos to show | 652 x 128 | 28 | 12 | header, chips |
| find | 420 x 138 | 28 | 12 | pairing, looking (182 with one phone, 56 more for each other). Also when the phone forgot this laptop, or the known one is away and one that does not know this laptop is found |
| compare | 420 x 186 | 28 | 12 | pairing, same number |
| settings | 460 x 344 | 28 | 12 | settings page (298 while not paired) |

Behaviour:

- Default place: top edge, centre of the primary screen. The owner can drag the bar sideways along the top edge, by the closed bar or by the header of the open one; the place is remembered.
- **Tucks** itself when the top edge of any window is under it, maximized or not, also behind a small window in front, so browser tabs stay clickable. **Hides** completely while a full-screen app is in front. Comes back by itself.
- Opens when the pointer rests on it for 160 ms, 400 ms while tucked, or at once on click. A pointer that only passes does not open it. Closes 400 ms after the pointer leaves.
- Never takes the keyboard by itself, only for typing an address and for a file dialog. It stays open as long as it has the keyboard, Escape closes it, and the app the owner was working in gets the keyboard back.
- Grows with Windows' text size, as far as the screen has room.
- Right-click anywhere on the bar gives Open Trey (the window), Settings and Quit, also while no phone is paired.
- Goes to **drop** the moment something is dragged over it, whatever state it was in.
- Goes to **live** by itself when a transfer starts while the bar is closed. Files sent together are one thing there, from the first to the last. Finished: stays 5 s for something that arrived (it can be dragged from there) or failed, 2 s for something that left.
- What is put on it while the phone is away shows in **live** for 5 s, with when it goes.
- A failure waits to be seen: dot and tucked line stay in fail until the bar is opened.
- Whatever it cannot do, it says for 3 s: in the header while it is open, else in **live** with a warning triangle.

Open bar, top to bottom:

1. Header, 48 high: dot, phone name, secondary text (`82%, Wi-Fi`), then icon buttons 32 round: paste to phone, add files, received folder, open the window, settings. Every icon button has a tooltip.
2. Photo strip: phone photos, newest first, tiles 92 x 92, gap 8, side padding 18, so a seventh peeks in; scrolls sideways with the wheel, the touchpad or a finger, more load as it scrolls. Video shows its length bottom right. Click opens, drag takes it into any app, right-click gives Open, Copy, Show in folder. When that takes longer than 250 ms, the tile goes under 45% black with the percentage on it, 13 semibold.
3. Chips, 48 high: things that crossed, newest first, both directions. Icon well 34 (thumbnail when there is one), name (a long file name is cut in the middle: `Final final real…27 (1).pdf`), one status line with a small arrow or tick. Click opens (text: copies again), drag works, right-click gives Open, Copy, Show in folder, Try again, Remove.
   More than three files sent in one move are one chip: `24 photos`, `7 of 24, 18 MB/s`, `3 of 24 failed`. Dragging or copying it takes all of them, cancelling it cancels the rest.
4. Nothing crossed yet: `Drop anything here. It lands on your phone.` in ink2, centred in the chip row.

## The window on Windows

A normal window with Windows' own title bar, black, with the small logo and `Trey`. 1040 x 700 at first (never larger than the screen has room), at least 640 x 480, in the middle of the screen. Page background under it all, the bar on top of the page.

- Opens when Trey is started by hand, also while it already runs, and from the bar (menu, button). Not when it starts with Windows, and not when a start only hands over files. There is one: opening it again brings it to the front.
- Closing it leaves the bar. Nothing of the window stays in memory.
- The bar on top: black, as wide as the window, bottom corners 28, side padding 28. It is one object that grows and shrinks with what it holds (240 ms, ease-out), over the photos, which do not move.

| The window shows | The bar holds | Under it |
|---|---|---|
| home | header, chips; 154 high | photos |
| away | header, chips | `It connects by itself` |
| settings | the settings page of the bar, in the middle; 372 high (326 while not paired) | photos |
| first start, no phone paired | the logo 84 high, then the pairing panel; 88% of the page's height. Only the settings button top right | nothing |
| the phone forgot this laptop, or one that does not know it is found | header, chips | the pairing panel, also for comparing the number |

- Header, 48 high: the logo 36 high, phone name 20 semibold (Display), status line 12.5 ink2 under it, the same words as in the bar's header. Right: buttons `Clipboard` and `Files` 36 high with icon and word, then received folder and settings as icon buttons 36 round. `Clipboard` only while connected. When the page is narrower than 620, the two lose their words.
- **The logo is the connection light.** The phone's link is live while connected and ink3 while not. In the logo of the first start it is always live.
- Chips: the same row as in the bar.
- Photos: the same tiles as in the bar, in a grid: as many columns as fit with tiles of at least 148, at least 3, gap 8, side padding 28, 20 under the bar. The grid scrolls up and down under the round corners of the bar, more load as it scrolls. A slim scrollbar (6 wide, fill3, ink3 under the pointer) in the right margin.
- The pairing panel is the bar's, 1.2 times as large.
- Nothing to show: one line 17 semibold (Display), one line 13 ink2, sometimes one button, in the middle of the page.
- Anything can be dropped anywhere on the window: the page goes under 80% black, in the middle a well 560 x 250, radius 28, `#1B1C1E`, with the drop panel's icon and words. Ctrl+V does what `Clipboard` does.
- What the bar would say in its header, the window says in its status line. Escape leaves the settings.
- Keyboard: Tab goes through the bar, then to the photos as one stop. Arrows, Page Up, Page Down, Home and End go from photo to photo, and the one that has the keyboard is never under the bar.
- While the window is the one in front, it asks to compare the number, not the bar.
- A maximized window or one at the top edge makes the bar tuck itself, like any other window.

## The phone app

- One screen. Edge to edge, black status bar area merging into the bar. Page background `#101113`. Dark only: it is the same black object as on the laptop.
- The bar: black, bottom corners 32 dp, holds the logo 28 dp high as the connection light (as in the window on the laptop), laptop name (title large), settings button, and a sideways row of chips (58 dp high, radius 18, well 40).
- Under it: grid of the phone's photos and videos, 3 columns, 3 dp gaps, newest first. **One tap sends.** The tile lifts and flies up into the bar, then shows a tick badge. Long press selects several; the pill at the bottom turns into `Send 4` with a close button.
- Bottom pill, black, 60 dp high, floating above the gesture area: `Clipboard`, `Files`.
- Sharing from any other app to Trey shows only a small black bar dropping from the top edge with the thumbnail and `On your laptop`, and goes away by itself.
- Permanent notification is the bar's third face: `Connected to MY-LAPTOP`, actions `Send clipboard` and `Send last photo`. While something moves it shows progress.

## Motion

- Bar shape: spring, response 0.34 s, damping 0.86 opening; response 0.26 s, damping 1.0 closing. Shape and content never pop.
- Content: fades in over 140 ms, starting 50 ms after the shape, rising 6 px. Fades out in 80 ms.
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
| window, first start | `Not on the phone yet? Show Trey.apk` (only when that file is there) | |
| to the window | `Open Trey` in the menu, `Open the window` on the button | |
| not connected | `Looking for it` | `Looking for MY-LAPTOP` |
| waiting item | `Goes when the phone is back` / `Comes when the phone is back` / `Goes once a phone is connected` | `Goes when the laptop is back` |
| waiting its turn | `Up next` | `Up next` |
| moving | `42%, 18 MB/s` | `42%, 18 MB/s` |
| arrived | `From phone, 2 min` | `From laptop, 2 min` |
| left | `On phone, 2 min` | `On laptop, 2 min` |
| drop | `Drop to send` + `3 files, 24 MB` / `2 folders` / `3 things` / `Link` | |
| drop, phone away | `3 files, 24 MB. Goes when the phone is back` | |
| live, arrived | `Saved. Drag it anywhere.` | |
| live, text | `Copied from phone` + its first line, `••••••••` when it is private | |
| live, left | `On your phone` | `On your laptop` |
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

Relative time: `just now`, `2 min`, `3 h`, `yesterday`, then the date.

## Logo

Two links that hold each other: the wide one is the bar on the laptop, the upright one the phone. Together a T, and always connected.

- `design/logo.svg` is the app icon: white and live on black, corner 22 of 96. `design/wordmark.svg` is the name, with the logo as its T.
- All icons come from the numbers at the top of `tools/icons.py`. Small icons are drawn on whole pixels; below 24 pixels the links are two solid pieces, a bar and what drops out of it.
- One colour where the system wants one (notification, themed icon): the gaps where one link passes over the other keep it readable.
- Never on a colour, never with a gradient or a shadow. On white the bar is `#0B0C0D` and the phone's link `#16A765`.
