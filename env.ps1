# Dot-source this before working on the repo:  . .\env.ps1
# Points the shell at the .NET SDK and NuGet cache on D: so nothing lands on C:.
$devRoot = Split-Path $PSScriptRoot -Parent            # D:\Dev
$env:DOTNET_ROOT = Join-Path $devRoot '.dotnet'
$env:DOTNET_CLI_HOME = Join-Path $devRoot '.dotnet-home'
$env:NUGET_PACKAGES = Join-Path $devRoot '.nuget\packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $devRoot '.nuget\http-cache'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $devRoot '.nuget\plugins-cache'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
if (-not ($env:PATH -split ';' | Where-Object { $_ -eq $env:DOTNET_ROOT })) {
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}
