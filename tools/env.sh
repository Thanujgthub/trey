# Source this before building. Keeps every cache and temp file on disk D.
#   source /trey/Code/tools/env.sh
_T='.tools'
export GRADLE_USER_HOME="$_T/gradle"
export ANDROID_HOME="$_T/android-sdk"
export ANDROID_SDK_ROOT="$ANDROID_HOME"
export ANDROID_USER_HOME="$_T/android-user"
export ANDROID_AVD_HOME="$_T/avd"
export NUGET_PACKAGES="$_T/nuget/packages"
export NUGET_HTTP_CACHE_PATH="$_T/nuget/http"
export NUGET_SCRATCH="$_T/tmp/nuget-scratch"
export DOTNET_CLI_HOME="$_T/dotnet-home"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export MSBUILDDISABLENODEREUSE=1
export TMP='.tools\tmp'
export TEMP="$TMP"
export JAVA_TOOL_OPTIONS='-Djava.io.tmpdir=.tools/tmp'
export PATH=".tools/android-sdk/platform-tools:.tools/android-sdk/emulator:$PATH"
unset _T
