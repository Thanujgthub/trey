# Product

<!-- impeccable:product-schema 1 -->

## Platform

adaptive

## Stack

Delegated by the owner ("you do whatever you want"). Windows: C# / .NET 10 / WPF. Phone: Kotlin / Jetpack Compose, native Android. No Electron, no server, no account.

## Users

The owner: one person with one Windows 11 laptop and one Android phone (realme GT 6T). They move photos, videos, files, links and copied text between the two many times a day and today they send them to themselves on WhatsApp.

## Product Purpose

Trey is one bar that lives on both screens. What you put on it on one device is on the other. Success: getting a photo from phone to laptop takes one move, needs no account and no internet, and the two devices reconnect by themselves without being asked.

## Positioning

Not a "send to" tool. The laptop bar already shows the newest phone photos, live, so a photo can be dragged out on the laptop without touching the phone. The phone listens and the laptop dials, so Windows never asks for firewall or administrator rights.

## Operating Context

Both devices on the same home Wi-Fi (2.4 GHz, a "Public" network profile in Windows), or joined by USB cable, phone hotspot, or Tailscale. The laptop often has maximized windows, so the bar must step aside. The owner also runs Openbar, parked on the right edge.

## Capabilities and Constraints

- Photos, videos, any file, folders, text and links, both directions, any size, resumable.
- Nothing is stored on drive C by default. App, data and received files live under `Trey`.
- One phone is paired with one laptop.
- Everything is encrypted and only the paired pair can talk.
- Undecided: iPhone support, more than two devices, transfer over the open internet without Tailscale.

## Brand Commitments

- Name: Trey.
- Binding reference from the owner: "It should look like Openbar: showing all the things neatly and minimally."

## Evidence on Hand

No users, numbers or testimonials exist. Do not invent any.

## Product Principles

1. Zero steps beats one step. Show it before it is asked for.
2. Never lose a transfer. Wait, resume, finish; say plainly when something cannot finish.
3. Stay out of the way until needed.
4. Private by construction: no cloud, no account, no telemetry.

## Accessibility & Inclusion

Text contrast at least 4.5:1, 48 dp touch targets on the phone, system font size respected, reduced motion respected on both.

_Assumption note: written from the owner's request without an interview, because the owner asked for the work to run to completion without stopping._
