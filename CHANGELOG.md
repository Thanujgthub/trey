# Changelog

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
