# Product

## Platform

adaptive

## Stack

Windows: C# / .NET 10 / WPF. Phone: Kotlin / Jetpack Compose, native Android. No Electron, no server, no account.

## Users

People who regularly move photos, videos, files, links and copied text between a Windows 11 laptop and one or more Android phones, and today send them to themselves on WhatsApp.

## Product Purpose

Trey is one bar that lives across your Windows laptop and Android phones. What you put on it reaches the device you pick, and copies sync across enabled devices. Success: getting a photo from phone to laptop takes one move, needs no account and no internet, and paired devices reconnect by themselves without being asked.

## Positioning

Not a "send to" tool. The laptop bar already shows the newest phone photos, live, so a photo can be dragged out on the laptop without touching the phone. The phone listens and the laptop dials, so Windows never asks for firewall or administrator rights.

## Operating Context

Your laptop and phones on the same home Wi-Fi (2.4 GHz, a "Public" network profile in Windows), or joined by USB cable, phone hotspot, or Tailscale. The laptop often has maximized windows, so the bar must step aside. Other edge bars may already be parked on a screen edge.

## Capabilities and Constraints

- Photos, videos, any file, folders, text and links, both directions, any size, resumable.
- App, data and received files stay together where Trey is unpacked, so nothing of them lands on drive C unless Trey does.
- One Windows laptop can pair with multiple Android phones concurrently (`TreyHub`), with per-device clipboard sharing and loop-free text/image relay.
- All paired traffic in transit is encrypted with pinned mutual TLS (TLS 1.3 / 1.2) and only the paired devices can talk.
- Undecided: iPhone support, transfer over the open internet without Tailscale.

## Brand Commitments

- Name: Trey.
- Visual reference: Openbar. Show all the things neatly and minimally.

## Evidence on Hand

No users, numbers or testimonials exist. Do not invent any.

## Product Principles

1. Zero steps beats one step. Show it before it is asked for.
2. Never lose a transfer. Wait, resume, finish; say plainly when something cannot finish.
3. Stay out of the way until needed.
4. Private by construction: no cloud, no account, no telemetry.

## Accessibility & Inclusion

Text contrast at least 4.5:1, 48 dp touch targets on the phone, system font size respected, reduced motion respected on both.
