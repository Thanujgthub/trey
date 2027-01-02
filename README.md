<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/wordmark-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/wordmark-light.svg" />
  <img src="docs/assets/wordmark-light.svg" alt="Trey" width="210" />
</picture>

# One bar across many devices.

**What you put on it reaches the device you pick. What you copy on one, you paste across your devices.**

Trey joins one Windows laptop and multiple Android phones, directly, over Wi-Fi, a cable or your own tunnel.<br />
No account, no cloud, no telemetry. The originals cross: nothing is shrunk unless you ask for it.

<a href="https://github.com/Thanujgthub/trey/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/Thanujgthub/trey?style=flat-square&amp;logo=github" /></a>
<a href="https://github.com/Thanujgthub/trey/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/Thanujgthub/trey?style=flat-square&amp;label=release&amp;color=16A765" /></a>
<a href="#get-started"><img alt="Platform: Windows 11 and Android 10 or newer" src="https://img.shields.io/badge/platform-Windows%2011%20%7C%20Android%2010%2B-0f172a?style=flat-square" /></a>
<a href="#architecture"><img alt="Stack: C# on .NET 10 and Kotlin" src="https://img.shields.io/badge/stack-C%23%20.NET%2010%20%7C%20Kotlin-512BD4?style=flat-square" /></a>
<a href="docs/PROTOCOL.md"><img alt="Pinned mutual TLS 1.3 or 1.2 with P-256 keys" src="https://img.shields.io/badge/pinned%20mTLS-1.3%20%2F%201.2%20%28P--256%29-16A765?style=flat-square" /></a>
<a href="https://github.com/Thanujgthub/trey/actions/workflows/ci.yml"><img alt="CI" src="https://img.shields.io/github/actions/workflow/status/Thanujgthub/trey/ci.yml?branch=main&amp;style=flat-square&amp;label=ci" /></a>
<a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-f4c430?style=flat-square" /></a>

<a href="https://github.com/Thanujgthub/trey/releases/tag/v1.5.1"><img alt="Download v1.5.1" src="https://img.shields.io/badge/Download%20v1.5.1-16A765?style=for-the-badge" height="40" /></a>
<a href="https://github.com/Thanujgthub/trey/releases/download/v1.5.1/Trey-Explainer.mp4"><img alt="Watch 2-min walkthrough" src="https://img.shields.io/badge/Watch%202--min%20walkthrough-0f172a?style=for-the-badge" height="40" /></a>
<a href="#get-started"><img alt="Get started" src="https://img.shields.io/badge/Get%20started-0f172a?style=for-the-badge" height="40" /></a>
<a href="docs/PROTOCOL.md"><img alt="Wire protocol" src="https://img.shields.io/badge/Wire%20protocol-0f172a?style=for-the-badge" height="40" /></a>

<br />

<img src="docs/assets/trey-promo-poster.png" alt="Trey across your devices: the black bar and the photo window on the laptop, the bar at the edge of the phone beside it." width="1000" />

<sub>On this page the laptop pictures are captures of Trey 1.4.0, before the dark glass of 1.5.0, and the phone screens are drawn from its design. All photos and names are made up.</sub>

</div>

## What Trey does

A photo you just took is already on the laptop's bar. Drag it out into the window where you need it. The phone can stay in your pocket.

- **Anything crosses, both ways.** Photos, videos, files, folders, links and text, at any size.
- **The clipboard is shared.** Copy text or a picture on one device and paste it on your laptop or other enabled phones.
- **Nothing gets lost.** Wi-Fi gone, laptop asleep, cable pulled: what was on its way waits and goes on where it stopped.
- **Your devices find each other.** You pair each phone once by comparing a six digit number. After that they connect by themselves.
- **It stays out of the way.** The bar makes itself tiny in front of a maximized window and hides in full screen.

### New in 1.5.1

- **The phone's bar on tablets, in landscape too.** It opens upright and sideways on tablets and unfolded foldables, and its middle scrolls between the fixed header and the **Clipboard** and **Files** buttons.
- **Clear with several devices.** With two or more paired, dropping and sending name their target (`To <device>`), and links and one-time codes arrive from every connected device. Each newly paired further device gets a readable `Received\<device name>` folder.
- **Wireless set-up cleans up after itself.** Trey disconnects `adb` when it is done, reminds you to switch **Wireless debugging** off, and warns when the phone's security patch is older than `2026-05-01`.
- **Copying back in one tap after a restart.** Tap **Paused by Android. Tap to allow again** and allow the one-time access, without a cable or debugging.
- **Autostart help for more phones.** Trey names the setting to switch on for Xiaomi, Redmi, POCO, vivo, iQOO and Samsung, beside realme, OPPO and OnePlus.

And from 1.5:

- **Several phones at once.** Every paired phone keeps its own connection, settings and folders. Switch with **Phones • \<Name\> ▾** in the laptop's settings; the others stay connected.
- **A clipboard across phones.** What you copy on one phone reaches the laptop and every other phone you enabled, once and without loops. Private copies and quiet phones are left out.
- **Set up with or without a cable.** USB debugging or Android's Wireless debugging: both install Trey on the phone and allow what it needs.
- **Dark glass, tuned for 120 Hz.** Tinted surfaces with a fine bright rim and opaque text, and solid ones where contrast or memory asks for it. The laptop's bar opens after 90 ms, and the phone's bar grows out of its edge with its content.

Since 1.4, every file is also [checked end to end](#1-the-laptop-bar), and the phone's bar [leaves the Back swipe alone](#4-the-bar-at-the-phones-edge).

### Several phones, one laptop

Open **Settings** on the laptop and press **Phones • \<Name\> ▾** at the top right. **Pair another phone** adds one, and a click on a phone selects it.

| | What happens |
|---|---|
| The selected phone | The bar shows its camera-roll photos, screenshots, item list and battery. What you drop or send goes to it (named `To <device>`, `Sent to <device>` and `Waiting for <device>` when two or more devices are paired), and optional `Ctrl+V` clipboard fetch targets it when enabled. |
| The other phones | They stay connected. What they send is saved in their own folder and is on the bar when you select them. **Links (`Open on laptop`) and one-time codes arrive from every connected device**, labeled with that device's name when two or more devices are paired. |
| Clipboard sharing | On for the first phone, off for each further one until you choose **Turn on clipboard sharing** in the same menu. |
| Relay | A text or picture copied on one enabled phone goes to the laptop and the other enabled phones. The same content within 5 seconds is passed on only once, so copies do not go round in circles. |
| Private copies and quiet | A copy marked private goes from its phone to Windows and no further. A phone in quiet mode neither gives nor takes. |
| Calls | A call on any connected phone pauses the laptop's music. It goes on once no phone is in a call. |

There is no iPhone, Mac or Linux version.

**On this page:** [Showcases](#showcases) · [Comparison](#how-it-compares) · [Get started](#get-started) · [Architecture](#architecture) · [Wire protocol](#wire-protocol-v1) · [Troubleshooting](#phones-and-troubleshooting) · [Security](#security-and-privacy)

## Showcases

### 1. The laptop bar

<img src="docs/assets/showcase-win-bar-states.png" alt="The states of the laptop bar: tucked away, at rest, charging, battery low, open with the newest phone photos and the time left of a video, ready for a drop, several files on their way, and a saved photo." width="1000" />

Rest the mouse on the bar for 90 ms and it opens with the newest photos of the selected phone. Drop files, folders, pictures, text or links on it and they are on the phone.

- **Open after 90 ms.** At rest and tucked away alike (before: 160 and 400 ms). A pointer that only passes does not open it, and an animation that is interrupted goes on from where it is.
- **Dark glass, readable text.** A dark tint with a bright rim, and text that is always opaque. In a Windows contrast theme the bar is solid black with a white outline.
- **Your phones, one bar.** **Phones • \<Name\> ▾** in the settings chooses whose photos you see and where files go. When two or more devices are paired, dropping and sending name the target device (`To <device>`, `Sent to <device>`, `Waiting for <device>`). The [other phones stay connected](#several-phones-one-laptop).
- **Checked end to end.** When both sides run 1.4.0 or newer, every file is compared by SHA-256 (`transfer-sha256`) before it counts as arrived. A resumed file is checked from its first byte, not only the part that came later.
- **Safe on disk.** The laptop flushes what it receives to the disk with `Flush(true)` every 64 MiB, so a power cut costs little of a large file.
- **Time left.** While a single file moves, the bar shows percent, speed and time left, such as `42%, 18 MB/s, 3 min`. Short transfers show no time, because it would be gone before you read it.
- **Calls.** Music on the laptop pauses for a call on any connected phone and goes on once the last call is over. This needs the `release` APK and has its switch in the settings.
- **Battery.** The bar shows the selected phone's battery, with a bolt while it charges and in coral at 15% or lower.

### 2. The laptop window

<img src="docs/assets/showcase-win-window.png" alt="Trey's window on the laptop: the bar with the latest items on top, all photos of the phone in a grid under it." width="1000" />

The window shows all photos of the selected phone, not only the newest. Drop anything anywhere on it to send it. Its settings hold the same **Phones • \<Name\> ▾** menu as the bar.

| You want | Do |
|---|---|
| Select several photos | `Ctrl+Click` for single ones, `Shift+Click` for a range |
| Copy them | `Ctrl+C`, then paste into a folder or a chat |
| Drag them out together | Drag any one of the selected photos |
| A smaller copy without location | Hold `Shift` while dragging, or choose **Copy smaller**: a JPEG of at most 1600 px without EXIF or GPS data |
| Send what you copied | `Ctrl+V` in the window, or **Paste to phone** |

### 3. Shelf, clips and notes

<img src="docs/assets/showcase-win-power-tools.png" alt="The tools of the laptop bar: the holding shelf with a pinned item, the last five clips, a quick note, and Open on phone." width="1000" />

- **Holding shelf.** Pin up to four things on the bar, or drop them on **Pin here**. They stay at hand while you switch between windows.
- **Copied lately.** The last five clips, kept in memory only. They are gone when Trey closes and are never written to disk.
- **Drag text out.** Drag a text, a link or a clip from the bar into an editor and it lands as plain text. Drag it into a folder and it becomes a `.txt` or `.url` file.
- **Quick note.** Type or dictate a note and press `Enter`. It goes to the other device without touching either clipboard. Text that Wispr Flow puts on the clipboard to paste it does not travel to the phone.
- **Open on phone.** One click opens a link in the browser of the phone. **Open on laptop** does the same the other way.
- **Camera and scan.** Ask the phone for a photo or a document scan from the laptop. A scan has up to 30 pages and arrives as one PDF, ready to paste.

| Shortcut | What it does |
|---|---|
| `Alt+Shift+S` | Sends the files selected in Explorer, or the clipboard |
| `Alt+Shift+P` | Copies the newest phone photo |
| `Alt+Shift+T` | Opens the bar |
| `Ctrl+V` in any app (optional) | Fetches a new copy from the selected phone first, if there is one, then pastes |

**Fetch phone clipboard with Ctrl+V** is an **optional** switch (off by default). It requires **Copy on phone, paste here** and **Shortcuts in every app** enabled, Trey 1.5.0 or newer on the phone set up with USB or Wireless debugging, and clipboard sharing enabled for that phone. It does not ask the phone within 5 s of a copy on the laptop, never brings back a clip the two already exchanged (the last 16), pastes copied files as always, and leaves elevated/admin windows untouched.

### 4. The bar at the phone's edge

<img src="docs/assets/showcase-phone-edge.png" alt="Three phone screens: the bar resting at the edge over another app, a photo being dragged onto it, and the open bar with photos and tools." width="1000" />

The same bar rests on the side of the phone, over every app.

**How it moves and looks, new in 1.5.0**

- **One warm spring.** The notch and its content grow together on a single spring. The panel stays ready after its first opening, so the next one does not start from an empty window.
- **Tuned for 120 Hz.** The resting bar follows the refresh rate of your screen. Thumbnails that are not loaded yet fade in over 120 ms.
- **Glides clear of the keyboard.** When you type, the bar slides up inside one larger window, which is not laid out again for every frame.
- **Dark glass.** The open panel, the app's header and its floating capsules are tinted glass. They turn solid by themselves on phones with little memory and when Android's high-contrast text is on.

**Out of the way of Android's Back swipe, since 1.4.1**

- **Upper-left safe berth.** It starts at 22% of the height, above where the thumb's Back swipe arcs, in a slim 14 dp strip tight to the bezel (respecting left and right system-bar and cutout insets). Phones that still had it in the old place are moved once.
- **One tap opens it.** `Double-tap to open` and `Swipe to open` are there if you prefer them. Hold it for 400 ms to move it up, down or to the other side (capped at `160 dp` of inward travel for the handle and `140 dp` for the open header, so wide screens flip sides easily).
- **Thumb-height bloom.** The open bar blooms around 60% of the height, within reach of the thumb, with its header fixed at the top, `Clipboard` and `Files` fixed at the bottom, and the middle scrolling between them. Drag its header to move the open bar's vertical height; the resting handle keeps its own vertical height and is never pulled into the Back zone. Dragging the header across to the other side flips `Left`/`Right` and updates the edge.
- **Tablets and foldables in landscape.** Devices whose shorter side is `>= 600 dp` keep the edge bar in landscape too, using the full safe height between system bars on the main display. Phones (`< 600 dp` shorter side) hide it in landscape and say `"Turn the phone upright to open the bar"` if you ask for it from the tile or notification.
- **Back closes it.** The Back gesture or button closes an open bar instead of leaving the app.
- **Auto-hide until needed (Ghost Mode).** At rest the bar is an invisible `1×1 px` window that cannot be touched (nothing is drawn at the edge). It wakes when you drag something, when something arrives, from the `Trey Edge Bar` tile, or from **Open bar** in the notification.

Flick it outward to hide it for ten minutes.

- **Quick Settings tiles.** `Send Clipboard` sends what you copied, `Trey Quiet` is silent for 15 minutes, `Trey Edge Bar` shows or hides the bar, or opens the panel directly while `Auto-hide until needed` is on.
- **Launcher shortcuts.** Hold Trey's icon for the clipboard, the last photo, a document scan or 15 quiet minutes.
- **Send as note.** From the bar, from the share sheet, or from the menu Android shows for selected text.
- **Send folder.** Pick a folder on the phone and it arrives on the laptop as one ZIP, packed as a stream so that memory stays small.
- **From any app.** Share, then Trey.

The bar stays on the main display and goes away over payment and bank apps, in full screen, and in landscape on phones (`< 600 dp` shorter side). If it ever stays over one of your bank apps, that app is not on Trey's list yet: please [report it](https://github.com/Thanujgthub/trey/issues/new/choose).

### 5. Codes and quiet

<img src="docs/assets/showcase-privacy-otp.png" alt="A one-time code from the phone on the laptop bar, a copied password shown as dots, a phone screenshot ready to paste, an incoming call, and Trey's settings." width="1000" />

- **One-time codes.** A code that arrives on any connected phone comes down from the laptop's bar (labeled with that device's name when two or more devices are paired). One click copies it. Only the digits and the sender cross, never the message.
- **Not in a shared screen.** While a code is visible, the bar is excluded from screen sharing and recording with `WDA_EXCLUDEFROMCAPTURE`. If Windows refuses that, the code is masked. A copied code stays out of the Windows clipboard history and its cloud sync.
- **Quiet mode.** For 15 minutes or an hour nothing pops up, and the clipboard is guarded in both directions: the phone does not take in what you copy on the laptop, and does not hand out what you copy on it.
- **No `AccessibilityService`.** Trey does not use one, so it cannot read or press what is on your screen.

## How it compares

| | Trey | Windows Phone Link | LocalSend | KDE Connect | Self-chat in a messenger |
|---|---|---|---|---|---|
| Account | None | Microsoft account | None | None | The messenger's account |
| Path of your files | Directly between your laptop and phones | Same Wi-Fi for drag and drop | Local network | Local network, or a VPN | Servers of the messenger |
| Multiple phones at once | Yes: all stay connected, each with its own folders, and the clipboard is relayed between those you enable, without loops | Several can be linked, you choose the device in its settings | Yes, you pick the recipients when you send | Yes, you pair each device | Wherever you are signed in |
| Newest phone photos on the laptop by themselves | Yes, on the bar | Yes, in its app | No, you send them | By browsing the phone's storage | No, you send them |
| Shared clipboard | Text and pictures, both ways | On selected phones | No sync | Text only. From Android 10 on, the phone's side needs a tap or a permission set by `adb` | No |
| Large files | Any size, folders too | Drag and drop up to 512 MB per file, no folders | Files and folders | Files | Limited by the messenger, photos are often shrunk |
| Goes on after a cut | Yes, from the same byte | Not documented | Requested, not in yet | Not documented | Differs |
| Calls and messages of the phone on the laptop | One-time codes, and music pauses for calls | Yes, and apps on some phones | No | Yes | No |
| Systems | Windows 11 and Android 10 or newer | Windows, Android and iPhone | Windows, macOS, Linux, Android, iOS | Linux first, also Windows, macOS, Android, iOS | Nearly all |
| Open source | Yes, MIT | No | Yes | Yes | Mostly no |

<sub>As of January 2027. Sources: Microsoft on <a href="https://support.microsoft.com/help/4539429">moving content</a>, <a href="https://support.microsoft.com/help/4531293">requirements</a> and <a href="https://support.microsoft.com/help/4577184">several devices</a>, the <a href="https://github.com/localsend/localsend">LocalSend repository</a>, and the <a href="https://userbase.kde.org/KDEConnect">KDE Connect handbook</a>. Something wrong or out of date? Open an issue.</sub>

Choose Phone Link if you want to answer messages and calls on the laptop, LocalSend if you send files between many devices, and KDE Connect if your computer runs Linux. Choose Trey if you move things between your laptop and phones all day.

## Get started

You need a laptop with Windows 11 and a phone with Android 10 or newer. To set it up you need either a USB cable or, from Android 11 on, only Wi-Fi.

### Option A: the ready-made release

**1. Laptop.** Download `Trey-v1.5.1-win-x64.zip` from the [release page](https://github.com/Thanujgthub/trey/releases/tag/v1.5.1). It brings its own .NET, so there is nothing else to install. Extract it to a folder of your choice, so that you have for example `C:\Tools\Trey\Trey.exe`, and run `Trey.exe`. A small black bar appears at the top of the screen and starts with Windows from then on.

`Trey.exe` is not signed, so SmartScreen warns about it. Compare the download with `SHA256SUMS.txt` from the same release:

```powershell
Get-FileHash .\Trey-v1.5.1-win-x64.zip -Algorithm SHA256
```

**2. `adb`, for the set-up.** Both ways of step 3 use it. `adb.exe` comes from Google and is **not** in the ZIP. Trey uses the first one it finds:

- an `adb` server that already runs on `127.0.0.1:5037` (for pairing or connecting over Wireless debugging, Trey also needs an `adb.exe` from one of the locations below)
- `adb\adb.exe` beside `Trey.exe`
- `ANDROID_HOME` or `ANDROID_SDK_ROOT`
- `%LOCALAPPDATA%\Android\Sdk\platform-tools`
- `PATH`

If there is none, **Set up** says so and has a button to Google's official [Platform-Tools download](https://developer.android.com/tools/releases/platform-tools). Unpack it and put its files into a folder `adb` beside `Trey.exe`.

**3. Phone.** Switch on the developer options: in the phone's settings open **About device**, **Version**, and tap the version number seven times. Press **Set up** in Trey's window, then choose one way:

**With a USB cable**

1. Switch on **USB debugging** in the developer options and plug in the cable.
2. Press **Allow** when the phone asks whether this laptop may do that.

**With Wireless debugging, without a cable** (Android 11 or newer)

1. Put both devices on the same Wi-Fi and switch on **Wireless debugging** in the developer options.
2. In Trey, press **Use wireless debugging (Wi-Fi)**. On the phone, open **Wireless debugging** and choose **Pair device with pairing code**.
3. Under **Pair with code (first time)**, enter the IP address and port from that dialog and the 6-digit code, then press **Pair**. The code field is masked.
4. Close the dialog on the phone. Under **Connect endpoint**, enter the **IP address & Port** from the main Wireless debugging page, then press **Connect**. This port is usually a different one.

Trey hands the code to `adb` over its standard input, never on a command line, and does not save it. Once connected over Wireless debugging, the cable step on the set-up page is omitted. If the device's Android security patch is older than `2026-05-01`, Trey warns you during set-up and recommends a USB cable instead.

**Then, either way,** press **Set up** once the phone's name appears. Trey installs itself on the phone and allows what copying, the bar at the edge and the codes need. If the phone is offline or has not allowed the laptop yet, the page says so.

**4. Pair.** Compare the number on both screens and press **Yes, connect** on both.

<img src="docs/assets/showcase-setup-pairing.png" alt="Set up on the laptop, and the same six digit number on the laptop and on the phone." width="1000" />

**5. Copying.** The phone asks whether Trey may read the device logs: press **Allow one-time access**. That is how it notices that you copied something in another app. After a restart of the phone, Android pauses that one-time access and Trey quietly shows `"Paused by Android. Tap to allow again"` under **Copy here, paste on the laptop** in Settings and on the ongoing notification: one tap brings Android's prompt back without a cable or debugging. Until then, one tap on **Clipboard** on the phone still sends what you copied.

**Switch Wireless debugging off right after wireless set-up** (Trey automatically runs `adb disconnect` for that address when set-up finishes). USB debugging can be switched off again too; Trey's own Wi-Fi connection uses neither. To clear every computer your phone has ever trusted for debugging, use **Revoke debugging authorizations** (and under **Wireless debugging**, forget paired computers) in **Developer options**.

**6. More phones.** In Trey's settings, open **Phones • \<Name\> ▾**, press **Pair another phone** and repeat steps 3 to 5. Then [turn on clipboard sharing](#several-phones-one-laptop) for it if you want it.

#### Which phone app?

There are two APKs of the same version. **Set up** picks the right one for you, by cable or over Wireless debugging.

| | Set up (`release`) | Manual (`hand`) |
|---|---|---|
| File on the release page | `Trey-v1.5.1-cable-release.apk`, also in the ZIP | `Trey-v1.5.1-hand.apk` |
| How it gets on the phone | **Set up** installs it from `phone\Trey.apk` in the ZIP | You copy it to the phone and tap it |
| Needs `adb` | Yes, with USB debugging or Wireless debugging, once | No |
| Photos, files, folders, links, notes, scans | Yes | Yes |
| Laptop clipboard to phone | By itself | By itself |
| Phone clipboard to laptop | By itself | One tap on **Clipboard** |
| Bar at the edge | Allowed by the set-up | You allow it, on some phones after **Allow restricted settings** |
| One-time codes, pause for calls | Yes | No, it has no notification listener |

#### Where things land

| What | Where |
|---|---|
| From the first phone | The folder `Received` beside Trey's folder, for example `C:\Tools\Received` |
| From each further phone | `<Received>\<device name>` (`" (2)"` on collision), inside the `Received` folder you chose for the first phone, for example `C:\Tools\Received\Pixel 9`. It follows when you change that folder, while any existing folders and files (including older `<Received>\<id>` folders) stay untouched. |
| From the laptop | The gallery, album "Trey", or `Download/Trey` |
| Settings and the laptop's half of the pairing | `data` in Trey's folder for the first phone, `data\phones\<id>` for each further one. Each pairing's private key stays in the Windows key store and its key name is kept in `identity.key` beside `identity.cer`, so moving or renaming Trey's folder keeps pairings intact from this version onward. |

You can change the folder for received files in the settings, for each phone on its own. Moving or renaming Trey's folder leaves your stored `Received` folder at its full path until you change it in Settings, and a further phone with a folder of its own stays there.

### Option B: build from source

You need JDK 17, the .NET 10 SDK, the Android SDK with Platform 36, and Git Bash. `ANDROID_HOME` defaults to `%LOCALAPPDATA%\Android\Sdk`.

```bash
git clone https://github.com/Thanujgthub/trey.git
cd trey
bash tools/build.sh            # both (on Linux: the phone app only)
bash tools/build.sh laptop     # only the laptop app
bash tools/build.sh phone      # only the phone app
```

| Result | What it is |
|---|---|
| `dist/App/Trey.exe` | The laptop app, with `adb` beside it if your Android SDK has it |
| `dist/App/phone/Trey.apk` | The `release` APK that **Set up** installs |
| `dist/Trey.apk` | The `hand` APK |

Without a key of your own the APKs carry the debug key. Android does not install them over a build with another key: uninstall that one first. [CONTRIBUTING.md](CONTRIBUTING.md) says how to use your own key.

> [!WARNING]
> **Owner workspace mode.** If a folder `.tools` lies beside the repository (`../.tools`), `tools/build.sh` does not write to `dist/`. It keeps all caches in `../.tools`, closes a running Trey, and mirrors the new build into `../App`. Everything in `../App` except `data` and `phone` is **deleted**. Without a `../.tools` folder none of this happens.

**Tests**

```bash
source tools/env.sh
dotnet build windows/Trey.slnx -c Release
dotnet test windows/Trey.Core.Tests
bash tools/gradle.sh :core:test
bash tools/gradle.sh :app:lintDebug
```

**One side alone.** `FakeLaptop` is the real laptop engine without a window, `fake-phone.jar` the real phone engine without a phone. Together they pair and move files on one machine:

```bash
bash tools/gradle.sh :core:fakePhoneJar
java -jar android/core/build/libs/fake-phone.jar --port 28739 --pair --state dist/try/phone --out dist/try/on-phone
```

```bash
dotnet run --project windows/FakeLaptop -- --data dist/try/laptop --out dist/try/on-laptop --only 127.0.0.1:28739 --yes
```

Then type these into `FakeLaptop`, one per line:

```text
pair 127.0.0.1:28739
send README.md
quit
```

Both print one JSON event per line. With `--yes` and `--pair` they agree to the pairing by themselves, and they print copied text, so use them for tests only.

## Architecture

The phone listens and the laptop dials, always. Windows blocks incoming connections on public networks and wants an administrator to change that. Outgoing ones work, so Trey needs neither a firewall rule nor administrator rights.

```mermaid
flowchart LR
  subgraph laptop["Laptop: Windows 11"]
    shell["Bar and window (WPF, .NET 10)"]
    hub["TreyHub: selected phone, clipboard relay, calls"]
    first["Trey.Core engine for the first phone"]
    more["Trey.Core engine for each further phone"]
    setup["Set-up page, with WirelessAdb"]
    adb["One shared AdbServer (port 5037)"]
    disk["Received files and settings, one place per phone"]
    shell --> hub
    hub --> first
    hub --> more
    shell --> setup
    setup --> adb
    first --> disk
    more --> disk
  end
  subgraph phones["Phones: Android 10 or newer"]
    phoneA["First phone: core listener (port 28739)"]
    phoneB["Further phone: core listener (port 28739)"]
    appA["Bar at the edge, app and gallery"]
    appB["Bar at the edge, app and gallery"]
    phoneA --> appA
    phoneB --> appB
  end
  first <-->|"pinned mTLS: 1 link, up to 4 pipes"| phoneA
  more <-->|"pinned mTLS: 1 link, up to 4 pipes"| phoneB
  adb -.->|"USB: set-up and cable path"| phones
  adb -.->|"Wireless debugging: set-up only"| phones
```

`TreyHub` runs one `Trey.Core` engine for each phone, all at the same time. Each engine has its own key, pairing, queue and folders, so a slow or absent phone does not hold up another one. The hub decides which phone the bar shows, relays the clipboard between the enabled ones and watches for calls on all of them. All engines share one `AdbServer`.

For each phone, one link stays open for messages. File bytes run over separate pipes, so a photo does not wait behind a film. Each new pipe takes the best way that works now: cable, then local network, then remote. Wireless debugging installs and sets up the phone app; it never counts as a cable and carries none of your files.

### Pinned mutual TLS

```mermaid
sequenceDiagram
  participant L as Laptop
  participant P as Phone
  Note over L,P: Pairing, once
  L->>P: TLS 1.3 or 1.2, both show an ECDSA P-256 certificate
  L->>P: open as pair, commit = SHA-256(nonceL)
  P->>L: nonceP
  L->>P: nonceL
  Note over P: checks nonceL against the commitment
  Note over L,P: Both show six digits made from both pins and both nonces
  L->>P: yes
  P->>L: yes
  Note over L,P: Each side stores the SPKI SHA-256 pin of the other
  Note over L,P: Every connection after that
  L->>P: TLS handshake, both check the pin
  L->>P: open as link, features with transfer-sha256
  P->>L: welcome
  Note over L,P: A file from the laptop, continued
  L->>P: put, name, size, hash = sha256
  P->>L: go, offset, prefixSha256
  L->>P: the bytes from offset on
  L->>P: done, sha256 of the whole file
  P->>L: saved
```

The six digits are a short authentication string. The laptop commits to its nonce before it sees the phone's, so a machine in the middle cannot search for a pair of numbers that match.

### Wire protocol v1

| Part | Rule |
|---|---|
| Port | TCP and UDP `28739`. If it is taken, the next free one up to `28747`. |
| Identity | One P-256 key and self-signed certificate per device. The pin is the SHA-256 of its SubjectPublicKeyInfo. Names, issuers and dates are ignored. |
| Frames | 4 bytes of length, big-endian, then one JSON object in UTF-8 |
| Frame limits | 4 MiB, and 4 KiB to the phone until it has accepted the laptop's pin |
| Before `open` | The phone keeps at most 16 connections that have said nothing, and closes each after 10 s |
| Pipes | At most 4 at a time. At most 3 carry something with more than 16 MiB left, the fourth is for small things. |
| Resume | From the byte offset the receiver holds. `prefixSha256` proves that both mean the same bytes, `done` carries the hash of the whole file. |
| Older versions | Extensions such as `transfer-sha256` are used only when both sides name them in `features` |
| Finding the phone | In parallel: cable, the last 8 known addresses, broadcast, default gateways. While the laptop looks, the rounds are 3 s apart, and 10 s apart after two minutes. |
| Subnet sweep | Only if the rest finds nothing within a second: at most a `/22` around the laptop, 32 addresses at a time, 400 ms each. At most every 30 s, every 10 min once the laptop has been idle for 2 min, and at once after a network change. |
| First pairing | After 2 empty broadcast rounds the laptop asks the gateways and the subnet by unicast, because some networks swallow broadcasts |
| Windows Mobile Hotspot | Works although its adapter has no gateway (`0`), because there the laptop is the gateway of the phone |
| Tailscale | A link over a tunnel stays up when the local network changes. New pipes move to a better way as soon as there is one. |

The full contract, with a test vector for the pairing code, is in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Phones and troubleshooting

Some makers add rules of their own to Android:

| Phone | What to do |
|---|---|
| realme, OnePlus, OPPO | The set-up, by cable or Wireless debugging, needs **Disable permission monitoring** in the developer options (newer versions: "Disable system optimisation"). The phone shows the switch and Trey goes on once it is on. Afterwards it can go off again. Also press **Auto launch** in Trey's settings on the phone and switch Trey on, so the system does not stop it in the background. |
| Xiaomi, Redmi, POCO | Press **Background autostart** in Trey's settings on the phone and turn it on. |
| vivo, iQOO | Press **Autostart** in Trey's settings on the phone and allow Trey. |
| Samsung | Press **Never sleeping apps** in Trey's settings on the phone to keep Trey out of sleeping apps (or set Battery to Unrestricted). |
| Android 17 | "Nearby devices" must be allowed for Trey |
| Other makers | If Trey stops in the background, allow it to run there in the battery settings, then tell us with a [phone report](https://github.com/Thanujgthub/trey/issues/new/choose) |

| You see | Do |
|---|---|
| "Looking for it" for longer than a minute | Are both on the same Wi-Fi? Guest networks often keep devices apart: use the phone's hotspot or the cable. |
| "The phone forgot this laptop" or "Connect this phone?" | Open Trey on the phone, press **Connect** on the bar and compare the number |
| "Update Trey on both" | The two versions do not fit together. Install both from the same release. |
| "Paused by Android. Tap to allow again" / copies don't arrive after reboot | Android pauses the one-time log access at every restart. Tap `"Paused by Android. Tap to allow again"` on Trey's ongoing notification or under **Copy here, paste on the laptop** in Trey's phone settings and press **Allow one-time access** (no cable or debugging needed), or tap **Clipboard** on the phone for a single copy. `Ctrl+V` on the laptop (when **Fetch phone clipboard with Ctrl+V** is enabled) can also fetch it from a phone set up with Trey 1.5.0 or newer. |
| "Needs Set up on the laptop" | Press **Set up** in Trey's window. USB debugging and Wireless debugging both work for it. |
| "Phone is offline" in the set-up | Plug the cable in again, or switch Wireless debugging off and on and press **Connect** again |
| Wireless debugging pairs but does not connect | Use the port from the main Wireless debugging page, not the one from the pairing dialog. See step 3 of [Option A](#option-a-the-ready-made-release). |
| Copies from a second phone do not arrive | Select it in **Phones • \<Name\> ▾** and choose **Turn on clipboard sharing** |
| "The set-up needs adb from Google" | See step 2 of [Option A](#option-a-the-ready-made-release) |
| "App was denied access" on the phone | Android does that to an app that came as a file. Press **App info** on Trey's card, the three dots at the top, **Allow restricted settings**, then **Allow** on the card. |
| "Trey pasted from your clipboard" at every copy | That is Android telling you that it works. Search the phone's settings for "clipboard access" to switch it off. |
| The bar is not at the phone's edge | A payment app, full screen, or landscape on a phone (`< 600 dp` shorter side; tablets keep the bar in landscape on the main display, while phones say `"Turn the phone upright to open the bar"`) is in front, or it is hidden: press **Show the bar** in the notification (**Open bar** while `Auto-hide until needed` is on) |
| It stopped after months in which you never opened Trey on the phone | Android put it to sleep. Open it, and switch off "Manage app if unused" in the phone's settings for Trey. |

Not in the same place? With [Tailscale](https://tailscale.com) on your devices Trey works there, too.

## Security and privacy

- **No server of ours.** Your devices talk directly to each other and to nobody else. There is no account and no telemetry.
- **Pinned on both sides.** Only your paired laptop and paired phones can talk. A certificate from anyone else is refused.
- **Phones stay apart.** Each further phone has its own pairing key and folders, and its clipboard is shared only after you turn that on.
- **Said plainly.** Settings, history and thumbnails on the laptop are not encrypted by Trey. Whoever can read your user account's files can read them.
- **Sensitive permissions.** The set-up, by cable or Wireless debugging, allows reading the device log, drawing over other apps and, in the `release` APK, reading notifications. The log is read for two things: that something was copied, and which app is in front. Nothing of it is kept or sent.

The whole model, and how to report a problem in private, is in [SECURITY.md](SECURITY.md).

## Documentation and community

| Read | For |
|---|---|
| [docs/PROTOCOL.md](docs/PROTOCOL.md) | How your devices talk |
| [DESIGN.md](DESIGN.md) | How Trey looks and behaves |
| [docs/GLASS-UI.md](docs/GLASS-UI.md) | Dark glass surfaces, motion, and high-contrast or low-RAM fallbacks |
| [PRODUCT.md](PRODUCT.md) | What it is for, and what it is not |
| [CHANGELOG.md](CHANGELOG.md) | What changed in each version |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Build, test and send a change |
| [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) | How we treat each other |
| [SECURITY.md](SECURITY.md) | The security model and private reports |
| [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) | Licences of the work Trey builds on |

Reports about phones we have not tried help the most. [Open an issue](https://github.com/Thanujgthub/trey/issues/new/choose) and pick the phone report.

## Star history

<a href="https://www.star-history.com/?repos=Thanujgthub%2Ftrey&amp;type=date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=Thanujgthub/trey&amp;type=date&amp;theme=dark&amp;legend=top-left" />
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=Thanujgthub/trey&amp;type=date&amp;legend=top-left" />
    <img alt="Star history of Trey" src="https://api.star-history.com/chart?repos=Thanujgthub/trey&amp;type=date&amp;legend=top-left" />
  </picture>
</a>

## License

[MIT](LICENSE). The icons are from Lucide and Feather, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
