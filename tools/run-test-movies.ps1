# Renders quick + full clips for the reference test movies listed in tools\test-films.local.json into test-output\ (on D:).
# Keyframes and intro/credits segments come from a COPY of jellyfin.db (pass -Database).
param([Parameter(Mandatory)][string]$Database, [string[]]$Tiers = @('quick', 'full'))
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $repo 'env.ps1')
$cli = Join-Path $repo 'tools\PreviewClips.Cli\bin\Release\net10.0\previewclips.exe'
$out = Join-Path $repo 'test-output'
$filmsFile = Join-Path $PSScriptRoot 'test-films.local.json'
if (-not (Test-Path $filmsFile)) { throw "Create tools	est-films.local.json (see tools	est-films.example.json). It is git-ignored so your library paths stay private." }
$films = Get-Content $filmsFile -Raw | ConvertFrom-Json
$movies = @($films.reference | ForEach-Object { @{ File = $_.file; Item = $_.item } })
$n = 0
foreach ($m in $movies) {
    $n++
    Write-Progress -Activity 'Test renders' -Status "Movie $n/$($movies.Count): $(Split-Path $m.File -Leaf)" -PercentComplete ([int](100 * ($n - 1) / $movies.Count))
    Write-Host "=== $(Split-Path $m.File -Leaf)"
    foreach ($tier in $Tiers) {
        [string[]]$tierArgs = if ($tier -eq 'full') { @() } else { @("--$tier") }
        & $cli $m.File --out $out --db $Database --item $m.Item @tierArgs
        if ($LASTEXITCODE) { throw "$tier failed" }
    }
}
Write-Progress -Activity 'Test renders' -Completed
