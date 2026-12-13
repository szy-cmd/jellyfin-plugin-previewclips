# Renders quick + full clips for the three reference test movies into test-output\ (on D:).
# Keyframes and intro/credits segments come from a COPY of jellyfin.db (pass -Database).
param([Parameter(Mandatory)][string]$Database)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $repo 'env.ps1')
$cli = Join-Path $repo 'tools\PreviewClips.Cli\bin\Release\net10.0\previewclips.exe'
$out = Join-Path $repo 'test-output'
$movies = @(
    @{ File = '<a film from your library>'; Item = '691ECBA1-A75B-A062-6F15-08F3D2009ADA' },
    @{ File = '<a film from your library>'; Item = '917BBEF6-84F5-5236-E52C-23D518C53D28' },
    @{ File = '<a film from your library>'; Item = '44EDD595-6CB9-CCF9-B97E-4BCB6C8D72DB' }
)
$n = 0
foreach ($m in $movies) {
    $n++
    Write-Progress -Activity 'Test renders' -Status "Movie $n/$($movies.Count): $(Split-Path $m.File -Leaf)" -PercentComplete ([int](100 * ($n - 1) / $movies.Count))
    Write-Host "=== $(Split-Path $m.File -Leaf)"
    & $cli $m.File --out $out --db $Database --item $m.Item --quick
    if ($LASTEXITCODE) { throw "quick failed" }
    & $cli $m.File --out $out --db $Database --item $m.Item
    if ($LASTEXITCODE) { throw "full failed" }
}
Write-Progress -Activity 'Test renders' -Completed
