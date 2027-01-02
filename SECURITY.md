# Security

## Supported versions

| Version | Supported |
|---|---|
| 1.5.x | yes |
| older | no |

## Report a vulnerability

Use [Private Vulnerability Reporting](https://github.com/Thanujgthub/trey/security/advisories/new). Do not open a public issue for a security problem.

Say which version, which phone and which APK, and how to reproduce it. Leave out personal data, pairing data and keys.

## Security model

- **Pinned mutual TLS (TLS 1.3 / 1.2).** Both devices present their own certificate. Each side stores the SHA-256 of the other's SubjectPublicKeyInfo and checks it after every handshake. Certificate names, issuers and dates are not used.
- **Pairing.** The owner compares a six digit number on both screens (short authentication string). The laptop commits to its random nonce first, so a machine in the middle cannot search for a matching number. Do not confirm numbers that differ.
- **No cloud.** No account, no server of ours, no telemetry. Your laptop and paired phones talk directly: over Wi-Fi, hotspot, USB, or a network you set up yourself such as Tailscale.
- **Listening side.** Only the phone listens (TCP and UDP, port 28739 or the next free one up to 28747). Until the phone has accepted a laptop's pin it takes frames of at most 4 KiB. It keeps at most 16 connections that have said nothing yet, and closes each after 10 s.
- **No `AccessibilityService`.** Trey does not use one. Set-up over USB cable or Android Wireless debugging can grant other sensitive permissions: reading the device log (to notice a copy and which app is in front), drawing over other apps, and, in the `release` APK, reading notifications. For Wireless debugging, the 6-digit pairing code is piped to `adb pair` over stdin (never command-line arguments, and never logged or saved), wireless ADB is never treated as a USB cable lane, Trey runs `adb disconnect` for the wireless endpoint as soon as set-up finishes (telling the owner to switch Wireless debugging off), and set-up warns when the phone's Android security patch is older than `2026-05-01` (recommending a USB cable instead).
- **Local storage and received media.** Each device's private key stays in the Windows key store (CNG, not exportable, with its key name stored in `identity.key` beside `identity.cer`) or the Android Keystore. Additional paired phones keep isolated state under `data/phones/<id>` and default received files to `Received/<device name>` (`" (2)"` on collision; legacy `Received/<id>` folders remain supported), with clipboard sharing off by default until enabled (and private/secret copies stay between the original phone and Windows). Received files and camera-roll photos or videos fetched or saved on Windows are marked with `Zone.Identifier` (`ZoneId=3`), and kept camera-roll media enforces a safe photo or video file extension matching its media type. Settings, history and thumbnails are **not** encrypted by Trey: anyone who can read your user account's files on the laptop can read them. Android backup is switched off for Trey.
- **Forget.** `Forget` removes the pairing on both sides, and the laptop deletes the phone pictures it kept. If the other device is out of reach, press `Forget` on it, too. Files you received stay.

Full details: [docs/PROTOCOL.md](docs/PROTOCOL.md).

## The two APKs

| APK | What it is |
|---|---|
| `release` (cable) | What set-up (by USB cable or Wireless debugging) installs. Has the notification listener, for one-time codes and call state. |
| `hand` | For installing from a file manager. The notification listener is removed, so it cannot read notifications. |

## What is not signed

Official Android release APKs (`release` and `hand`) are built unsigned in an unprivileged CI job without signing secrets, then signed and verified against the pinned release certificate SHA-256 digest using `apksigner` inside an isolated `sign` job in GitHub's `release` environment (without repository script checkout or Gradle execution, and with `contents: write` limited to the separate `publish` job).

`Trey.exe` on Windows is **unsigned**: there is no Authenticode certificate, so Windows SmartScreen warns about it. Download only from this repository's releases and compare with `SHA256SUMS.txt`. The checksums show that a download is intact, not who made it. If you prefer, build from source.
