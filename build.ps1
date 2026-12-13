<#
.SYNOPSIS
  Builds the plugin and packages a release zip (+ optional manifest update).

.EXAMPLE
  .\build.ps1                         # Release build + zip with version from the csproj
  .\build.ps1 -Version 0.2.0.0        # build a specific version
  .\build.ps1 -Version 0.2.0.0 -UpdateManifest -Changelog "Adds editor" -SourceUrl https://github.com/<owner>/<repo>/releases/download/v0.2.0.0/preview-clips_0.2.0.0.zip
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Configuration = 'Release',
    [switch]$UpdateManifest,
    [string]$Changelog = '',
    [string]$SourceUrl = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Local machine: use the SDK on D:. CI: the runner already has dotnet on PATH.
$envScript = Join-Path $PSScriptRoot 'env.ps1'
if (-not $env:CI -and (Test-Path (Join-Path (Split-Path $PSScriptRoot -Parent) '.dotnet\dotnet.exe'))) { . $envScript }

$project = Join-Path $PSScriptRoot 'src\Jellyfin.Plugin.PreviewClips\Jellyfin.Plugin.PreviewClips.csproj'
$targetAbi = '12.2.0.0'
$guid = 'dbf81048-4d10-43f7-b164-f7dbd0718f30'

if (-not $Version) {
    $Version = ([xml](Get-Content $project)).Project.PropertyGroup.AssemblyVersion | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3.4 (got '$Version')" }

$out = Join-Path $PSScriptRoot "artifacts\bin\$Version"
$dist = Join-Path $PSScriptRoot 'artifacts\dist'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out, $dist | Out-Null

dotnet publish $project -c $Configuration -o $out "-p:AssemblyVersion=$Version" "-p:FileVersion=$Version" --nologo
if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }

# Ship only our own assembly (+ pdb). Jellyfin provides everything else.
$pkg = Join-Path $out 'pkg'
New-Item -ItemType Directory -Force $pkg | Out-Null
$assemblies = @('Jellyfin.Plugin.PreviewClips.dll', 'Jellyfin.Plugin.PreviewClips.Core.dll')
foreach ($a in $assemblies) {
    Copy-Item (Join-Path $out $a) $pkg
    Copy-Item (Join-Path $out ([IO.Path]::ChangeExtension($a, '.pdb'))) $pkg -ErrorAction SilentlyContinue
}

# Catalog image, shown on the Plugins page for manual installs.
Copy-Item (Join-Path $PSScriptRoot 'assets\logo.png') $pkg

# meta.json lets a manual (unzip-into-plugins-folder) install work too.
$meta = [ordered]@{
    category    = 'Metadata'
    changelog   = $Changelog
    description = 'Makes short preview clips (local trailers) from your own movies.'
    guid        = $guid
    name        = 'Preview Clips'
    overview    = 'Local trailers from your own footage'
    owner       = 'szy-cmd'
    targetAbi   = $targetAbi
    timestamp   = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    version     = $Version
    status      = 'Active'
    autoUpdate  = $true
    assemblies  = $assemblies
    imagePath   = 'logo.png'
}
# No byte-order mark: Jellyfin can't parse meta.json with one and silently replaces it (losing the logo).
[IO.File]::WriteAllText((Join-Path $pkg 'meta.json'), ($meta | ConvertTo-Json), [Text.UTF8Encoding]::new($false))

$zip = Join-Path $dist "preview-clips_$Version.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $pkg '*') -DestinationPath $zip
$md5 = (Get-FileHash $zip -Algorithm MD5).Hash.ToLowerInvariant()
Write-Host "Built $zip  (md5 $md5)"

if ($UpdateManifest) {
    if (-not $SourceUrl) { throw '-UpdateManifest needs -SourceUrl (the release asset URL).' }
    $manifestPath = Join-Path $PSScriptRoot 'manifest.json'
    $manifest = @(Get-Content $manifestPath -Raw | ConvertFrom-Json)
    $plugin = $manifest | Where-Object { $_.guid -eq $guid }
    $entry = [pscustomobject][ordered]@{
        version   = $Version
        changelog = $Changelog
        targetAbi = $targetAbi
        sourceUrl = $SourceUrl
        checksum  = $md5
        timestamp = $meta.timestamp
    }
    $plugin.versions = @($entry) + @($plugin.versions | Where-Object { $_.version -ne $Version })
    ConvertTo-Json -InputObject $manifest -Depth 10 | Set-Content $manifestPath -Encoding utf8
    Write-Host "manifest.json updated to $Version"
}
