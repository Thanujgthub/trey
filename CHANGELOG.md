# Changelog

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
