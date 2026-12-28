#!/usr/bin/env bash
# Runs Gradle for the Android project with all caches on D, one build at a time.
# Usage: tools/gradle.sh :app:assembleDebug
here=$(cd "$(dirname "$0")/.." && pwd)
source "$here/tools/env.sh"
lock=.tools/gradle.lock
until mkdir "$lock" 2>/dev/null; do
  # A build never takes 15 minutes here; an older lock is a leftover.
  if [ -n "$(find "$lock" -maxdepth 0 -mmin +15 2>/dev/null)" ]; then rmdir "$lock" 2>/dev/null; fi
  sleep 1
done
trap 'rmdir "$lock" 2>/dev/null' EXIT
cd "$here/android" && ./gradlew --console=plain -q "$@"
