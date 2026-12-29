#!/usr/bin/env bash
# Builds both sides for daily use, the phone first: the laptop brings the app it installs by cable.
#   dist/Trey.apk            the phone app to pass on by hand, without the notification listener
#   dist/App/phone/Trey.apk  the phone app the set-up by cable installs
#   dist/App/Trey.exe        the laptop bar
# Where a .tools folder lies beside the repository, the folder around both takes the place of dist/, and a running Trey is closed first; then the new one starts and shows its window.
# Both apps are signed with Keys/release.properties outside the repository, TREY_SIGNING_PROPS or TREY_STORE_FILE; without a key with the debug key.
# Usage: bash tools/build.sh [laptop|phone]   (the laptop app builds on Windows only; elsewhere the default is phone)
set -eo pipefail
source "$(dirname "$0")/env.sh"
root=$(cd "$(dirname "$0")/.." && pwd)
parent=$(cd "$root/.." && pwd)
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) only=${1:-both} ;;
  *)
    only=${1:-phone}
    if [ "$only" != phone ]; then
      echo "The laptop app builds on Windows only. Run: bash tools/build.sh phone" >&2
      exit 1
    fi ;;
esac
owner=
if [ -d "$parent/.tools" ]; then owner=1; fi
dist=$root/dist
if [ -n "$owner" ]; then dist=$parent; fi

if [ "$only" != laptop ]; then
  sign=()
  if [ -z "${TREY_STORE_FILE:-}" ] && [ -z "${TREY_SIGNING_PROPS:-}" ] && [ ! -f "$parent/Keys/release.properties" ]; then
    sign=(-Ptrey.debugSign)
  fi
  bash "$root/tools/gradle.sh" :app:assembleHand :app:assembleRelease "${sign[@]}"
  apk="$root/android/app/build/outputs/apk"
  mkdir -p "$dist/App/phone"
  cp "$apk/hand/app-hand.apk" "$dist/Trey.apk"
  cp "$apk/release/app-release.apk" "$dist/App/phone/Trey.apk"
  echo "Phone: $dist/Trey.apk and $dist/App/phone/Trey.apk"
fi

if [ "$only" != phone ] && [ -n "$owner" ]; then
  out=$dist/.scratch/publish
  rm -rf "$out"
  dotnet publish "$root/windows/Trey" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true \
    --nologo -v q -o "$(cygpath -w "$out")"
  # Its own adb, for the cable.
  mkdir "$out/adb"
  cp "$ANDROID_HOME"/platform-tools/{adb.exe,AdbWinApi.dll,AdbWinUsbApi.dll} "$out/adb/"
  [ -f "$ANDROID_HOME/platform-tools/NOTICE.txt" ] && cp "$ANDROID_HOME/platform-tools/NOTICE.txt" "$out/adb/"
  # Everything but the data folder and the phone app is replaced. Trey may be stopped at any time without losing anything.
  FROM=$(cygpath -w "$out") TO=$(cygpath -w "$dist/App") powershell -NoProfile -Command '
    $ErrorActionPreference = "Stop"
    # adb.exe goes on alone when Trey ends, and a file in use cannot be replaced.
    $running = @(Get-Process Trey, adb -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$env:TO\", "OrdinalIgnoreCase") })
    $running | Stop-Process -Force
    $running | ForEach-Object { $_.WaitForExit(5000) | Out-Null }
    robocopy $env:FROM $env:TO /MIR /XD data phone /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy failed" }
    # Through Explorer, not as a child of this shell: closing the program that runs this script would close Trey, too.
    Start-Process explorer.exe "`"$env:TO\Trey.exe`""
    exit 0'
  echo "Laptop: $dist/App/Trey.exe"
elif [ "$only" != phone ]; then
  # Over what is there, never emptied first: data in it holds the settings and the pairing of a Trey started from here.
  dotnet publish "$root/windows/Trey" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true \
    --nologo -v q -o "$dist/App"
  if [ -f "$ANDROID_HOME/platform-tools/adb.exe" ]; then
    mkdir -p "$dist/App/adb"
    cp "$ANDROID_HOME"/platform-tools/{adb.exe,AdbWinApi.dll,AdbWinUsbApi.dll} "$dist/App/adb/"
    [ -f "$ANDROID_HOME/platform-tools/NOTICE.txt" ] && cp "$ANDROID_HOME/platform-tools/NOTICE.txt" "$dist/App/adb/"
  fi
  echo "Laptop: $dist/App/Trey.exe"
fi
