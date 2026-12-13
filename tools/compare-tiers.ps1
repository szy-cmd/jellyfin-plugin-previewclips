# Compares the three analysis tiers on the 'varied' films in tools\test-films.local.json and writes test-output\tier-comparison.md.
#   quick      = trickplay + keyframes only
#   finalists  = quick, then sound measured for ~18 candidate windows (the default for the plugin)
#   full       = sound for the whole film (old method, reads the entire file; reference only)
# Renders the finalists clip for each film so it can be watched.
param([Parameter(Mandatory)][string]$Database, [switch]$SkipFull)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. (Join-Path $repo 'env.ps1')
$cli = Join-Path $repo 'tools\PreviewClips.Cli\bin\Release\net10.0\previewclips.exe'
$out = Join-Path $repo 'test-output\tiers'
New-Item -ItemType Directory -Force $out | Out-Null

$filmsFile = Join-Path $PSScriptRoot 'test-films.local.json'
if (-not (Test-Path $filmsFile)) { throw "Create tools	est-films.local.json (see tools	est-films.example.json). It is git-ignored so your library paths stay private." }
$list = Get-Content $filmsFile -Raw | ConvertFrom-Json
$films = @($list.varied | ForEach-Object { @{ Name = $_.name; Item = $_.item; File = $_.file } })

function Fmt([double]$s) { [TimeSpan]::FromSeconds([math]::Round($s)).ToString('h\:mm\:ss') }
function Starts($file, $tag) {
    $base = [IO.Path]::GetFileNameWithoutExtension($file)
    (Get-Content -LiteralPath (Join-Path $out "$base.$tag.plan.json") -Raw | ConvertFrom-Json).Segments | ForEach-Object { [double]$_.Start }
}
function Scores($file, $tag) {
    $base = [IO.Path]::GetFileNameWithoutExtension($file)
    (Get-Content -LiteralPath (Join-Path $out "$base.$tag.plan.json") -Raw | ConvertFrom-Json).Segments | ForEach-Object { '{0:0.00}' -f [double]$_.Score }
}
function Agree($a, $b) { @($a | Where-Object { $x = $_; @($b | Where-Object { [math]::Abs($_ - $x) -lt 30 }).Count -gt 0 }).Count }

$rows = @()
$tiers = @('quick', 'finalists') + $(if ($SkipFull) { @() } else { @('full') })
$total = $films.Count * $tiers.Count
$done = 0
$clock = [Diagnostics.Stopwatch]::StartNew()
foreach ($f in $films) {
    Write-Host "=== $($f.Name)"
    $sizeGb = (Get-Item -LiteralPath $f.File).Length / 1GB
    $t = @{}
    $notes = @()
    foreach ($tier in $tiers) {
        $eta = if ($done) { [TimeSpan]::FromSeconds($clock.Elapsed.TotalSeconds / $done * ($total - $done)).ToString('mm\:ss') } else { '?' }
        Write-Progress -Activity 'Tier comparison' -Status ("Film {0}/{1}: {2} - {3}   (elapsed {4:mm\:ss}, ~{5} left)" -f ([array]::IndexOf($films, $f) + 1), $films.Count, $f.Name, $tier, $clock.Elapsed, $eta) -PercentComplete ([int](100 * $done / $total))
        $args = @($f.File, '--out', $out, '--db', $Database, '--item', $f.Item)
        if ($tier -ne 'full') { $args += "--$tier" }
        if ($tier -ne 'finalists') { $args += '--plan-only' }
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $log = & $cli @args 2>&1
        if ($LASTEXITCODE) { $log | Write-Host; throw "$tier failed for $($f.Name)" }
        $t[$tier] = $sw.Elapsed.TotalSeconds
        if ($tier -eq 'finalists') { $notes += $log | Where-Object { $_ -match 'note:' } | ForEach-Object { ($_ -replace '^\s*note:\s*', '').Trim() } }
        $log | Where-Object { $_ -match 'finalists:|loudness:|render:' } | Write-Host
        $done++
    }
    $q = Starts $f.File 'quick'; $fi = Starts $f.File 'finalists'
    $row = [ordered]@{
        Film = $f.Name; Size = '{0:0.0} GB' -f $sizeGb
        Quick = ($q | ForEach-Object { Fmt $_ }) -join ', '
        Finalists = ($fi | ForEach-Object { Fmt $_ }) -join ', '
        FinalistsTime = '{0:0.0} s' -f $t['finalists']
        Liveliness = (Scores $f.File 'finalists') -join ', '
        Clip = "tiers/" + [IO.Path]::GetFileNameWithoutExtension($f.File) + '.finalists-trailer.mp4'
        Notes = ($notes | Sort-Object -Unique) -join ' / '
    }
    if (-not $SkipFull) {
        $fu = Starts $f.File 'full'
        $row.Full = ($fu | ForEach-Object { Fmt $_ }) -join ', '
        $row.FullTime = '{0:0} s' -f $t['full']
        $row.Agree = '{0}/{1}' -f (Agree $fi $fu), $fu.Count
    }
    $rows += [pscustomobject]$row
}

Write-Progress -Activity 'Tier comparison' -Completed
$md = @('# Tier comparison', '', "Generated $(Get-Date -Format 'yyyy-MM-dd HH:mm'). Agree = finalist segments within 30 s of a full-analysis segment.", '')
if ($SkipFull) {
    $md += '| Film | Size | Picked moments | Liveliness (0-1, per moment) | Time (plan + render) | Notes |'
    $md += '|---|---|---|---|---|---|'
    foreach ($r in $rows) { $md += "| $($r.Film) | $($r.Size) | $($r.Finalists) | $($r.Liveliness) | $($r.FinalistsTime) | $($r.Notes) |" }
} else {
    $md += '| Film | Size | Quick | Finalists (default) | Finalists time | Full (reference) | Full time | Agree | Notes |'
    $md += '|---|---|---|---|---|---|---|---|---|'
    foreach ($r in $rows) { $md += "| $($r.Film) | $($r.Size) | $($r.Quick) | $($r.Finalists) | $($r.FinalistsTime) | $($r.Full) | $($r.FullTime) | $($r.Agree) | $($r.Notes) |" }
}
$md | Set-Content (Join-Path $repo 'test-output\tier-comparison.md') -Encoding utf8
$md | Write-Host
