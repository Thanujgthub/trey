#!/usr/bin/env bash
# Runs Gradle for the Android project, one build at a time.
# Usage: tools/gradle.sh :app:assembleDebug
here=$(cd "$(dirname "$0")/.." && pwd)
parent=$(cd "$here/.." && pwd)
source "$here/tools/env.sh"
if [ -d "$parent/.tools" ]; then
  lock=$parent/.tools/gradle.lock
else
  mkdir -p "$here/android/.gradle"
  lock="$here/android/.gradle/build.lock"
fi
until mkdir "$lock" 2>/dev/null; do
  # A build never takes 15 minutes here; an older lock is a leftover.
  if [ -n "$(find "$lock" -maxdepth 0 -mmin +15 2>/dev/null)" ]; then rmdir "$lock" 2>/dev/null; fi
  sleep 1
done
trap 'rmdir "$lock" 2>/dev/null' EXIT
cd "$here/android" && ./gradlew --console=plain -q "$@"
