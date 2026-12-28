<img src="design/logo.svg" width="88" alt="">

# Trey

One bar that lives on two screens. What you put on it on the laptop is on the phone, what you tap on the phone is on the laptop. No account, no cloud, no cable needed. Only your two devices can read what crosses, and the originals cross: nothing is shrunk.

## Set it up

1. **Laptop:** start `Trey\App\Trey.exe`, later on simply "Trey" in the Start menu. Its window opens, and a small black bar appears at the top of the screen. The bar starts with Windows from then on (you can switch that off in the settings).
2. **Phone:** install `Trey\Trey.apk`. Copy it to the phone and tap it, or with the cable and USB debugging on: `.tools\android-sdk\platform-tools\adb.exe install Trey\Trey.apk`.
3. Open Trey on both. They find each other on the same Wi-Fi, or over the cable. Compare the number on both screens, press **Yes, connect** on both.
4. On the phone, allow photos and press **Allow** on the card "Keep it connected". On a realme phone also press **Auto launch** there and switch Trey on: without it the phone's system stops apps in the background. It is also in Trey's settings on the phone.

This happens once. After that the two connect by themselves: after a restart, in the morning, when you come home.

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
- The buttons at the top right: open the window, send what you copied, add files, open the received folder, settings.
- In Explorer: right click, Send to, Trey.
- Text you copy on the laptop can be pasted on the phone (settings: "Copy here, paste on phone").
- The bar can be dragged left and right. It makes itself tiny in front of a maximized window and hides in full screen. Right click on it: open the window, settings, quit.

**On the phone**

- Tap a photo: it is on the laptop. Hold one to pick several.
- **Clipboard** sends what you copied, **Files** any file.
- In any other app: Share, then Trey.
- The notification has two buttons: send the clipboard, send the last photo.

Things from the phone land in `Trey\Received`. Things from the laptop land in the gallery (album "Trey") or in `Download/Trey`.

Wi-Fi gone, laptop asleep, cable pulled, phone restarted: whatever was on its way waits and goes on where it stopped.

## When something is off

| You see | Do |
|---|---|
| "Looking for it" for longer than a minute | Same Wi-Fi on both? Guest networks often keep devices apart: use the phone's hotspot or the cable. On Android 17 "Nearby devices" must be allowed for Trey in the phone's settings. |
| "The phone forgot this laptop" or "Connect this phone?" | Open Trey on the phone, press **Connect** on the bar and compare the number as in step 3. |
| "Update Trey on both" | The two versions do not fit together. Install both from the same build. |
| It connects only while Trey is open on the phone | Do step 4 again. |
| It stopped after months in which you never opened Trey on the phone | Android put it to sleep. Open it, and switch off "Manage app if unused" in the phone's settings for Trey. |

With [Tailscale](https://tailscale.com) on both devices it also works when they are not in the same place.

## What is where

| Folder | What | |
|---|---|---|
| `Trey\App` | the laptop app; `data` in it holds its settings and its half of the connection | |
| `Trey\Received` | what came from the phone | can be changed in the settings |
| `Trey\Trey.apk` | the phone app | |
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
