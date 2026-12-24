$root = $PSScriptRoot

# Keep every cache/tool file inside this folder.
if (-not $env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME = Join-Path $root 'buildtools\dotnet-home' }
$env:NUGET_PACKAGES               = Join-Path $root 'buildtools\nuget-packages'
if (-not $env:NUGET_HTTP_CACHE_PATH) { $env:NUGET_HTTP_CACHE_PATH = Join-Path $root 'buildtools\nuget-http-cache' }
$env:NUGET_PLUGINS_CACHE_PATH     = Join-Path $root 'buildtools\nuget-plugins-cache'
$env:DOTNET_CLI_TELEMETRY_OPTOUT  = '1'
$env:DOTNET_NOLOGO                = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = '0'
$env:MSBUILDDISABLENODEREUSE = '1'

$env:UseSharedCompilation = 'false'
