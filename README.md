<img src="design/logo.svg" width="88" alt="">

# Trey

One bar that lives on two screens. What you put on it on one of them is on the other, and what you copy on one you paste on the other. No account, no cloud, no cable needed. Only your two devices can read what crosses, and the originals cross: nothing is shrunk.

## Set it up

1. **Laptop:** start `Trey\App\Trey.exe`, later on simply "Trey" in the Start menu. Its window opens, and a small black bar appears at the top of the screen. The bar starts with Windows from then on (you can switch that off in the settings).
2. **Phone, with the cable:** press **Set up** in Trey's window (or Settings, **Set up the phone**) and do the three things it lists. It puts Trey on the phone, or a newer one over the old one, and allows what copying, the bar at the edge and the codes need. That takes a few seconds.
3. The two find each other over the cable or on the same Wi-Fi. Compare the number on both screens, press **Yes, connect** on both.
4. The phone asks whether Trey may read the device logs: **Allow one-time access**. That is how it notices what you copy in other apps. Android asks this again after every restart of the phone; the bar at the edge then says **Copying is off**, tap it.
5. On a realme phone, press **Auto launch** in Trey's settings on the phone and switch Trey on: without it the phone's system stops apps in the background.

Steps 1 to 3 and 5 happen once. After that the two connect by themselves: after a restart, in the morning, when you come home. USB debugging can be switched off again.

Without a cable: copy `Trey\Trey.apk` to the phone and tap it. Then what you copy on the phone needs a tap on **Clipboard**, and there are no codes.

## Use it

The logo is the light on both devices: the white part is your laptop, the green part your phone. Green means connected, grey means Trey is looking for it.

**On the laptop: the window**

- Start Trey by hand, or right click on the bar and **Open Trey**. It shows all photos of the phone, not only the newest.
- Click a photo to open it, drag it into any window to use it there.
- Drop anything anywhere on the window: it is on the phone. **Clipboard** (or Ctrl+V) sends what you copied, **Files** picks files.
- Close it when you are done. The bar stays, and with it the connection.

**On the laptop: the bar**

- Rest the mouse on it: it opens and shows the newest photos of the phone. They work as in the window.
- Drag files, folders, pictures, text or links onto it: they are on the phone.
- The buttons at the top right: recent clips (last 5, RAM only), quick note (type or dictate with Wispr Flow, press Enter to send without touching the clipboard), camera/scan on phone, send what you copied, add files, open the received folder, settings.
- Shortcuts: `Alt+Shift+S` sends selected Explorer files (or clipboard), `Alt+Shift+P` copies the newest phone photo, `Alt+Shift+T` opens the bar. Hold `Shift` while dragging a photo (or choose **Copy smaller**) for a smaller JPEG without GPS metadata.
- Pin up to 4 items on the holding shelf (or drop into **Pin here** on the bar) so they stay handy across apps.
- In Explorer: right click, Send to, Trey.
- Text and pictures you copy on the phone are on this clipboard: press Ctrl+V. A new screenshot or phone camera scan, too. Paste-injectors such as Wispr Flow are filtered so dictation does not bounce old clips back to the phone.
- Links sent with **Open on laptop / phone** open straight in the browser (or auto-open when enabled).
- Phone battery shows a mint bolt while charging and turns coral at 15% or lower; incoming calls can pause and resume laptop media automatically.
- Text and pictures you copy on the laptop can be pasted on the phone.
- A one-time code that arrives on the phone comes down from the bar. A click copies it (masked if Windows refuses screen-share protection).
- Right click on the bar: open the window, **Ring the phone**, **Quiet for 15 min / 1 hour**, **Take photo / Scan document**, settings, quit.
- Each of these has its switch in the settings (including **Follow the pointer** across monitors and opt-in **Control media and lock from phone**).
- The bar can be dragged left and right. It makes itself tiny in front of a maximized window and hides in full screen.

**On the phone**

- Copy something in any app, press Ctrl+V on the laptop.
- **The bar at the edge** stays out of your way: Android's Back swipe wins by default (double-tap opens the bar; optional **Swipe to open** restores edge swipe). While the keyboard is open, it glides above Gboard, shrinks, and dims.
- Move it from anywhere: slide up/down directly or hold briefly on the closed bar (also crosses edges), **or** drag the open bar's header grip vertically or across edges. Outward flick snoozes it for 10 min; outward swipe on a note dismisses it.
- Open the bar for recent photos, pinned items (up to 4), **More** (**Copies**, **Camera**, **Scan**, **Quiet 15 min / 1 h**), 1-tap Share / Save on arrived images, optional laptop media/lock controls, **Clipboard**, and **Files**.
- It goes away over payment and bank apps, full screen, landscape, and during Quiet mode. Foreground-app hiding stays active whenever the edge bar is on and device logs are allowed, even if clipboard sync is switched off. If it ever stays over one of your bank apps, that app is not on Trey's list yet.
- In Trey itself: tap a photo and it is on the laptop. Hold one to pick several.
- In any other app: Share, then Trey.
- The notification has three buttons: send the clipboard, send the last photo, hide the bar.

Things from the phone land in `Trey\Received`. Things from the laptop land in the gallery (album "Trey") or in `Download/Trey`.

Wi-Fi gone, laptop asleep, cable pulled, phone restarted: whatever was on its way waits and goes on where it stopped.

## When something is off

| You see | Do |
|---|---|
| "Looking for it" for longer than a minute | Same Wi-Fi on both? Guest networks often keep devices apart: use the phone's hotspot or the cable. On Android 17 "Nearby devices" must be allowed for Trey in the phone's settings. |
| "The phone forgot this laptop" or "Connect this phone?" | Open Trey on the phone, press **Connect** on the bar and compare the number as in step 3. |
| "Update Trey on both" | The two versions do not fit together. Install both from the same build. |
| It connects only while Trey is open on the phone | Do step 5 again. |
| "Copying is off" | Tap it, then **Allow one-time access**. Refused by mistake? Android asks again after a minute. |
| "Needs the set-up by cable" | Press **Set up** in Trey's window. |
| The set-up says: switch on "Disable permission monitoring" | Only realme, OnePlus and OPPO have it. The phone shows the switch, newer versions call it "Disable system optimisation". Trey goes on by itself once it is on. Afterwards it can go off again: what was allowed stays. |
| "App was denied access" on the phone | Android does that to an app that came as a file. The set-up by cable does not need this page. Without a cable: press **App info** on Trey's card, the three dots at the top, **Allow restricted settings**, then **Allow** on the card. |
| The phone says "Trey pasted from your clipboard" at every copy | That is Android telling you that it works. It can be switched off in the phone's settings: search for "clipboard access". |
| The bar is not at the phone's edge | A payment app, full screen or landscape is in front, or it is hidden: **Show the bar** in the notification. |
| It stopped after months in which you never opened Trey on the phone | Android put it to sleep. Open it, and switch off "Manage app if unused" in the phone's settings for Trey. |

With [Tailscale](https://tailscale.com) on both devices it also works when they are not in the same place.

## What is where

| Folder | What | |
|---|---|---|
| `Trey\App` | the laptop app; `data` in it holds its settings and its half of the connection | |
| `Trey\Received` | what came from the phone | can be changed in the settings |
| `Trey\App\phone\Trey.apk` | the phone app that the set-up by cable installs | |
| `Trey\Trey.apk` | the phone app for installing by hand: without the codes, because Android warns of apps that read notifications | |
| `Keys` | the key that signs the phone app | **keep it**: without it a new version cannot replace the installed one |
| `Trey\Code` | this source | |
| `.tools` | Android build tools and caches | can be deleted, building needs them again |

On drive C there is only what Windows itself needs: the start entry in the registry and the "Trey" shortcuts in the Start menu and in the Send to menu.

## Change it

```
bash /trey/Code/tools/build.sh            both, ready to use
bash /trey/Code/tools/build.sh laptop     only the laptop app
bash /trey/Code/tools/build.sh phone      only the phone app
```

Tests: `dotnet test windows/Trey.Core.Tests` and `tools/gradle.sh :core:test`, after `source tools/env.sh`, which keeps every cache on drive D.

- [How the two talk](docs/PROTOCOL.md): change it there first, then in `windows/Trey.Core` and `android/core`.
- [How it looks and behaves](DESIGN.md). The logo is in `design`, all icons come from `tools/icons.py`.
- [What it is for](PRODUCT.md)
- `windows/FakeLaptop` is the laptop side without a window, `android/core/src/test/.../fake` the phone side without a phone: for trying one side alone.
