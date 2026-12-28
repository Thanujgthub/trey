#!/usr/bin/env bash
# Builds both sides for daily use, the phone first: the laptop brings the app it installs by cable.
#   Trey\Trey.apk            the phone app to pass on by hand, without the notification listener
#   Trey\App\phone\Trey.apk  the phone app the set-up by cable installs
#   Trey\App\Trey.exe        the laptop bar; a running one is closed first; then it starts and shows its window
# Both apps are signed with Keys.
# Usage: bash tools/build.sh [laptop|phone]
set -eo pipefail
source "$(dirname "$0")/env.sh"
root=$(cd "$(dirname "$0")/.." && pwd)
only=${1:-both}

if [ "$only" != laptop ]; then
  bash "$root/tools/gradle.sh" :app:assembleHand :app:assembleRelease
  apk="$root/android/app/build/outputs/apk"
  mkdir -p /trey/App/phone
  cp "$apk/hand/app-hand.apk" /trey/Trey.apk
  cp "$apk/release/app-release.apk" /trey/App/phone/Trey.apk
  echo "Phone: Trey\\Trey.apk and Trey\\App\\phone\\Trey.apk"
fi

if [ "$only" != phone ]; then
  out=.scratch/publish
  rm -rf "$out"
  dotnet publish "$root/windows/Trey" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true \
    --nologo -v q -o '.scratch\publish'
  # Its own adb, for the cable.
  mkdir "$out/adb"
  cp "$ANDROID_HOME"/platform-tools/{adb.exe,AdbWinApi.dll,AdbWinUsbApi.dll,NOTICE.txt} "$out/adb/"
  # Everything but the data folder and the phone app is replaced. Trey may be stopped at any time without losing anything.
  powershell -NoProfile -Command '
    $ErrorActionPreference = "Stop"
    # adb.exe goes on alone when Trey ends, and a file in use cannot be replaced.
    $running = @(Get-Process Trey, adb -ErrorAction SilentlyContinue | Where-Object Path -like "Trey\App\*")
    $running | Stop-Process -Force
    $running | ForEach-Object { $_.WaitForExit(5000) | Out-Null }
    robocopy .scratch\publish Trey\App /MIR /XD data phone /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy failed" }
    # Through Explorer, not as a child of this shell: closing the program that runs this script would close Trey, too.
    Start-Process explorer.exe Trey\App\Trey.exe
    exit 0'
  echo "Laptop: Trey\\App\\Trey.exe"
fi
