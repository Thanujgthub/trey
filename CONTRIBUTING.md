# Contributing to Trey

Bug reports, phone compatibility reports and small focused pull requests are welcome. For a larger change, open an issue first. Security problems go to [private reporting](SECURITY.md), not to issues. Everyone follows the [Code of Conduct](CODE_OF_CONDUCT.md).

## You need

- Windows 11
- Git Bash
- JDK 17
- .NET 10 SDK
- Android SDK with platform 36. `ANDROID_HOME` defaults to `%LOCALAPPDATA%\Android\Sdk`.

## Build

```sh
bash tools/build.sh          # both
bash tools/build.sh laptop   # only the laptop app
bash tools/build.sh phone    # only the phone app
```

The result is in `dist/`:

| File | What |
|---|---|
| `dist/App/Trey.exe` | the laptop app |
| `dist/App/phone/Trey.apk` | the `release` phone app that the set-up by cable installs |
| `dist/Trey.apk` | the `hand` phone app, without the notification listener |

Without your own signing key the APKs are signed with the debug key. Android will not install them over a build signed with another key: uninstall that one first. To use your own key, set `TREY_STORE_FILE`, `TREY_STORE_PASSWORD`, `TREY_KEY_ALIAS` and `TREY_KEY_PASSWORD`. Never commit a key or a password.

## Test and lint

```sh
source tools/env.sh
dotnet build windows/Trey.slnx -c Release   # warnings are errors
dotnet test windows/Trey.Core.Tests
bash tools/gradle.sh :core:test
bash tools/gradle.sh :app:lintDebug
```

To try one side alone: `windows/FakeLaptop` is the laptop without a window, `android/core/src/test/.../fake` is the phone without a phone.

## Style and principles

- Follow the code around your change. LF line ends (`.gitattributes` does it).
- The protocol changes in [docs/PROTOCOL.md](docs/PROTOCOL.md) first, then in `windows/Trey.Core` and `android/core`. Stay compatible with older peers.
- How it looks and behaves: [DESIGN.md](DESIGN.md). What it is for: [PRODUCT.md](PRODUCT.md).
- No `AccessibilityService`. No cloud, account or telemetry. A new permission needs a very good reason.
- No bloat: no new dependency where the platform or a few lines do it, no feature or option nobody asked for.

## Pull request checklist

- [ ] One subject, described in plain words
- [ ] Build, tests and lint pass
- [ ] Tried on a real phone if it touches the phone, with the phone, Android version and APK named
- [ ] No personal data, addresses, keys or local paths
- [ ] No new permission and no `AccessibilityService`
- [ ] Docs and `CHANGELOG.md` updated if behaviour changed

Your contribution is under the [MIT License](LICENSE).
