# Changelog

## 1.5.1 (2027-01-02)

### Added
- Android: edge bar support in landscape on tablets and unfolded foldables (`>= 600 dp` shorter side), kept on the main display with left and right system-bar and cutout insets, fixed-dp `Left`/`Right` drag thresholds (`160 dp` closed handle, `140 dp` open header), full safe height in landscape, and a scrollable middle section between the fixed header and `Clipboard` / `Files` buttons. Phones in landscape explain `"Turn the phone upright to open the bar"` when opened from the tile or notification.
- Android: quiet `"Paused by Android. Tap to allow again"` hint in Settings and on the ongoing notification while connected, so one tap brings back Android's one-time log access prompt after a phone restart without a cable or debugging.
- Android: background autostart guidance in Settings and on the keep-alive card for Xiaomi, Redmi and POCO (`Background autostart`), vivo and iQOO (`Autostart`), and Samsung (`Never sleeping apps`), alongside realme, OPPO and OnePlus (`Auto launch`).
- Windows: wireless set-up runs `adb disconnect` for the wireless address when finished, reminds you to switch **Wireless debugging** off, and warns when the phone's Android security patch is older than `2026-05-01`.

### Changed
- Windows: additional paired devices now default to a readable `Received\<device name>` folder (`" (2)"` on collision) instead of `Received\<id>`, while existing folders and files stay untouched.
- Windows: when two or more devices are paired, dropping and sending name the target device (`To <device>`, `Sent to <device>`, `Waiting for <device>`).
- Windows: links (`Open on laptop`) and one-time codes arrive from every connected device (labeled with that device's name when two or more are paired), while camera-roll photos, screenshots and the bar list follow the selected device.
- Windows & Android: replaced cable-only set-up prompts with `"Needs Set up on the laptop"`, and hid `"Plug in the cable"` on the set-up page while already connected over Wireless debugging.
- CI & Release: pinned every external GitHub Action in `ci.yml` and `release.yml` to its verified 40-character commit SHA, and restructured `release.yml` into isolated `build` (no secrets), `sign` (`release` environment, `apksigner` with certificate SHA-256 verification and no repository script or Gradle execution) and `publish` (`contents: write`, draft release) jobs.
- Windows and Android versions are both `1.5.1` (Android `versionCode` `9`).

### Fixed
- Windows: phone set-up waits up to ~15 seconds for slow permission checks, retries transient ADB failures once, checks the device list twice before reporting a device gone, and logs failed set-up parts in fixed words without serials or names.
- Windows: persisted each pairing's Windows CNG key name in `identity.key` beside `identity.cer` (migrating existing folder-named keys in place), so moving or renaming Trey's folder keeps pairings intact and copied folders do not collide.
- Windows: camera-roll photos and videos saved on the laptop are marked with `Zone.Identifier` (`ZoneId=3`) and given a safe photo or video file extension matching their media type.
- Windows: closing the main window now unsubscribes `SettingsView` from `TreyHub.DevicesChanged`.
- Android: camera-roll photo and capture sends run on a dedicated executor so a large shared file does not delay them, and Quiet mode suppresses transfer-failure notifications.

## 1.5.0 (2027-01-02)

### Added
- Windows: multi-device ecosystem via `TreyHub` — keep multiple paired phones connected concurrently on a shared `AdbServer` (`5037`) with isolated `phones/<id>` folders, `Phones • <Name> ▾` switcher, per-device clipboard sharing toggles, loop-free text/image relay (5 s SHA-256 echo deduplication, secret/quiet filtering), and opt-in active-phone-scoped `Ctrl+V` `clipboard-pull` (off by default).
- Windows: explicit Android Wireless debugging pairing and connection in phone setup. Pairing codes use a masked field and are passed to `adb` over stdin, never command-line arguments.

### Fixed
- Windows: complete ADB command writes and clearer offline/authorization diagnostics during setup; invalid wireless input no longer clears another wireless action's busy state.
- Windows & Android: resolved audit issues across `Ear`, `PhoneServer`, `Notices`, `Actions`, `FolderZip`, `Handle`, `Hotkeys`, `MediaControl`, `ClipboardWatcher`, `SettingsView`, `SetupView`, `Island`, `Laptop`, `TreyEngine`, `PhoneSetup`, `AdbServer`, and `Theme`.
- Android: configured the internal `usbTest` build type to inherit release optimization (R8 minification, resource shrinking, and `isDebuggable = false`).

### Changed
- Android: unified edge-panel opening onto a single warm spring (`spring(0.92f, 340f)`) driving notch geometry and content emergence together, with critically damped closing (`spring(1f, 520f)`), replaced per-frame keyboard `wm.updateViewLayout` with `Handle.slideFrom`, synced `Notch`/`Theme` springs, added 120 ms cold-load thumbnail fade-ins, reused `Placed` on grid scroll, and animated `Copies ↔ Things` and Settings row expansions.
- Android: shared dark glass-style surfaces with solid fallbacks for low-memory devices and high-contrast text.
- Windows: dark glass-style surfaces, reflective borders and brighter opaque text, with opaque high-contrast fallbacks.
- Windows: the bar opens after 90 ms of hover in both normal and tucked states (previously 160 ms and 400 ms).
- Windows: smoother opening spring with less bounce, eased content fades and continuous content movement.
- Windows: gentler closing spring and a longer content fade, without a position jump when closing interrupts opening.
- Android: the bar, the app and the notification no longer keep asking about `Copying is off`. Run **Set up** again to allow log access after a restart.
- Windows and Android versions are both `1.5.0` (Android `versionCode` `8`).

## 1.4.1 (2026-12-30)

### Fixed
- Phone: the edge bar no longer fights Android's Back gesture. Its default place is now the upper-left, at `22%` of the height, above the arcs of the thumb's Back swipe. The previous 40% default is migrated once to 22%; any place you chose yourself is kept.
- Phone: the resting touch strip is only `14 dp` wide and tight to the bezel, so it takes far less of the edge from other apps.
- Phone: the open panel no longer drags the resting handle into the Back zone. Carrying the open panel by its header keeps the handle at its own vertical height, while flipping `Left`/`Right` updates the edge.

### Changed
- Phone: one tap opens the bar by default. `Double-tap to open` and `Swipe to open` are optional settings.
- Phone: long-press (`400 ms`) moves the bar.
- Phone: the open panel blooms at thumb height (`60%`, centred), decoupled from the resting handle.
- Phone: Back closes the open panel.
- Windows and Android versions are both `1.4.1`.

### Added
- Phone: `Auto-hide until needed` (Ghost Mode). At rest the bar is an invisible `1×1 px` untouchable window; it wakes on a drag, on incoming items, from the Quick Settings tile, or from **Open bar** in the notification.

## 1.4.0 (2026-12-29)

### Added
- Files are checked end to end with SHA-256 (`transfer-sha256`) when both sides are 1.4.0.
- Laptop: select several photos, and drag or copy them together.
- Laptop: drag text, links and recent clips out, as text or as a file.
- Laptop: time left while a single file moves.
- Phone: Quick Settings tiles and launcher shortcuts.
- Phone: Send as note, Send folder as ZIP, and scans with several pages as one PDF.
- Open source under the MIT License, with CI on GitHub Actions.

### Changed
- Received data is flushed to disk every 64 MiB, so less is lost after a cut.
- Builds work from any folder. Trey finds an installed `adb` on its own.
- Phone: Quiet mode also guards what the phone copies to the laptop.

### Fixed
- First pairing finds the phone on networks that swallow broadcasts, and hints at guest-network isolation.
- Connecting over a mobile hotspot or a tunnel.
- Set-up by cable says when `adb` is missing and where to get it, instead of waiting for the phone forever.

## 1.3.0 (2026-12-29)

- The bar at the phone's edge moves anywhere and stays out of the way of other apps and the keyboard.
- Pinned items, camera and document scan, links that open on the other device, quick notes, recent clips.
- Quiet mode, call state, and optional media and lock control of the laptop from the phone.
- Fixes for clipboard and network reliability.

## 1.2.1 (2026-12-28)

- Guidance when Android or realme blocks a permission.

## 1.2.0 (2026-12-28)

- A bar at the edge of the phone's screen.
- What you copy on the phone arrives on the laptop by itself.
- One-time codes, ringing the phone, pictures on both clipboards, set-up by cable.

## 1.1.0 (2026-12-28)

- A window on the laptop with all photos of the phone.
- A new logo that is also the connection light.

## 1.0.0 (2026-12-28)

- First version: photos, files, folders, text and links between a Windows laptop and an Android phone, over Wi-Fi or USB, with pinned TLS, six digit pairing and resumable transfers.
