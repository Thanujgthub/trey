# Source this before building. Where a .tools folder lies beside the repository, it keeps every cache and temp file there, on that disk.
#   source tools/env.sh
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export MSBUILDDISABLENODEREUSE=1
_T="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)/.tools"
if [ -d "$_T" ]; then
  mkdir -p "$_T/tmp"
  export PATH="$_T/android-sdk/platform-tools:$_T/android-sdk/emulator:$PATH"
  export TMP="$_T/tmp"
  # On Windows the programs behind these are Windows programs.
  if command -v cygpath >/dev/null 2>&1; then
    TMP="$(cygpath -w "$_T/tmp")"
    _T=$(cygpath -m "$_T")
  fi
  export TEMP="$TMP"
  export GRADLE_USER_HOME="$_T/gradle"
  export ANDROID_HOME="$_T/android-sdk"
  export ANDROID_SDK_ROOT="$ANDROID_HOME"
  export ANDROID_USER_HOME="$_T/android-user"
  export ANDROID_AVD_HOME="$_T/avd"
  export NUGET_PACKAGES="$_T/nuget/packages"
  export NUGET_HTTP_CACHE_PATH="$_T/nuget/http"
  export NUGET_SCRATCH="$_T/tmp/nuget-scratch"
  export DOTNET_CLI_HOME="$_T/dotnet-home"
  export JAVA_TOOL_OPTIONS="-Djava.io.tmpdir=$_T/tmp"
elif [ -z "${ANDROID_HOME:-}" ]; then
  if [ -n "${ANDROID_SDK_ROOT:-}" ]; then
    export ANDROID_HOME="$ANDROID_SDK_ROOT"
  elif [ -n "${LOCALAPPDATA:-}" ]; then
    export ANDROID_HOME="$LOCALAPPDATA/Android/Sdk"
  else
    export ANDROID_HOME="$HOME/Android/Sdk"
  fi
fi
unset _T
