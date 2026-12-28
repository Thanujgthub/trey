#!/usr/bin/env bash
# Builds both sides for daily use:
#   Trey\App\Trey.exe   the laptop bar; a running one is closed first and started again
#   Trey\Trey.apk       the phone app, signed with Keys
# Usage: bash /trey/Code/tools/build.sh [laptop|phone]
set -eo pipefail
source "$(dirname "$0")/env.sh"
only=${1:-both}

if [ "$only" != phone ]; then
  out=.scratch/publish
  rm -rf "$out"
  dotnet publish /trey/Code/windows/Trey -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true \
    --nologo -v q -o '.scratch\publish'
  # Its own adb, for the cable.
  mkdir "$out/adb"
  cp "$ANDROID_HOME"/platform-tools/{adb.exe,AdbWinApi.dll,AdbWinUsbApi.dll,NOTICE.txt} "$out/adb/"
  # Everything but the data folder is replaced. Trey may be stopped at any time without losing anything.
  powershell -NoProfile -Command '
    $ErrorActionPreference = "Stop"
    # adb.exe goes on alone when Trey ends, and a file in use cannot be replaced.
    $running = @(Get-Process Trey, adb -ErrorAction SilentlyContinue | Where-Object Path -like "Trey\App\*")
    $running | Stop-Process -Force
    $running | ForEach-Object { $_.WaitForExit(5000) | Out-Null }
    robocopy .scratch\publish Trey\App /MIR /XD data /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy failed" }
    # Not as a child of this shell: closing the program that runs this script would close Trey, too.
    Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = "Trey\App\Trey.exe --background" } | Out-Null
    exit 0'
  echo "Laptop: Trey\\App\\Trey.exe"
fi

if [ "$only" != laptop ]; then
  bash "$(dirname "$0")/gradle.sh" :app:assembleRelease
  cp /trey/Code/android/app/build/outputs/apk/release/app-release.apk /trey/Trey.apk
  echo "Phone: Trey\\Trey.apk"
fi
