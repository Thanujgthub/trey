# Dot-source this before building. Where a .tools folder lies beside the repository, it keeps every cache and temp file there, on that disk.
#   . tools\env.ps1
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$t = "$((Resolve-Path "$PSScriptRoot\..\..").Path.TrimEnd('\'))\.tools"
if (Test-Path "$t") {
    New-Item -ItemType Directory -Force "$t\tmp" | Out-Null
    $env:GRADLE_USER_HOME = "$t\gradle"
    $env:ANDROID_HOME = "$t\android-sdk"
    $env:ANDROID_SDK_ROOT = $env:ANDROID_HOME
    $env:ANDROID_USER_HOME = "$t\android-user"
    $env:ANDROID_AVD_HOME = "$t\avd"
    $env:NUGET_PACKAGES = "$t\nuget\packages"
    $env:NUGET_HTTP_CACHE_PATH = "$t\nuget\http"
    $env:NUGET_SCRATCH = "$t\tmp\nuget-scratch"
    $env:DOTNET_CLI_HOME = "$t\dotnet-home"
    $env:TMP = "$t\tmp"
    $env:TEMP = "$t\tmp"
    $env:JAVA_TOOL_OPTIONS = "-Djava.io.tmpdir=$($t.Replace('\', '/'))/tmp"
    $env:PATH = "$t\android-sdk\platform-tools;$t\android-sdk\emulator;$env:PATH"
} elseif (-not $env:ANDROID_HOME) {
    $env:ANDROID_HOME = if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { "$env:LOCALAPPDATA\Android\Sdk" }
}
