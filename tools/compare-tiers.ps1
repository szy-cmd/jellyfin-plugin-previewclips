# Compares the three analysis tiers on a set of films and writes test-output\tier-comparison.md.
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

$films = @(
    @{ Name = 'Quiet period drama (AV1/Opus)'; Item = 'E7765099-D6E3-5B88-9776-DEEEA87FBB78'; File = '<a film from your library>' },
    @{ Name = 'Horror with jump scares'; Item = '94CB774B-3363-8230-9629-3DFF60C19093'; File = '<a film from your library>' },
    @{ Name = 'Black-and-white classic (1946)'; Item = 'A79B26A0-737A-2D58-9837-BB51C6897824'; File = '<a film from your library>' },
    @{ Name = '3 h 14 m epic'; Item = '6FB469E1-AD12-C06B-C46B-4DE94E52CBCF'; File = '<a film from your library>' },
    @{ Name = 'Constant action (2 h 49 m)'; Item = '31DBACAB-D260-AE4C-5353-47CEA5AFABFF'; File = '<a film from your library>' },
    @{ Name = 'Animated musical (MP4, no keyframe data)'; Item = '79AF6B89-68BB-821C-2D2E-742E8EAEAE37'; File = '<a film from your library>' },
    @{ Name = 'Handheld, mostly quiet (MP4)'; Item = '25C5BF51-9DA0-B752-7133-0000611B0D35'; File = '<a film from your library>' },
    @{ Name = 'Dialogue-heavy rom-com'; Item = 'DC56678E-325E-6B94-A6A0-5FEFA227461D'; File = '<a film from your library>' },
    @{ Name = 'Anime thriller'; Item = '4BB50078-5760-44A0-A925-C55AB87D45FA'; File = '<a film from your library>' }
)

function Fmt([double]$s) { [TimeSpan]::FromSeconds([math]::Round($s)).ToString('h\:mm\:ss') }
function Starts($file, $tag) {
    $base = [IO.Path]::GetFileNameWithoutExtension($file)
    (Get-Content -LiteralPath (Join-Path $out "$base.$tag.plan.json") -Raw | ConvertFrom-Json).Segments | ForEach-Object { [double]$_.Start }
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
        $notes += $log | Where-Object { $_ -match 'note:' } | ForEach-Object { ($_ -replace '^\s*note:\s*', '').Trim() }
        $log | Where-Object { $_ -match 'finalists:|loudness:|render:' } | Write-Host
        $done++
    }
    $q = Starts $f.File 'quick'; $fi = Starts $f.File 'finalists'
    $row = [ordered]@{
        Film = $f.Name; Size = '{0:0.0} GB' -f $sizeGb
        Quick = ($q | ForEach-Object { Fmt $_ }) -join ', '
        Finalists = ($fi | ForEach-Object { Fmt $_ }) -join ', '
        FinalistsTime = '{0:0.0} s' -f $t['finalists']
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
$md += '| Film | Size | Quick | Finalists (default) | Finalists time | Full (reference) | Full time | Agree | Notes |'
$md += '|---|---|---|---|---|---|---|---|---|'
foreach ($r in $rows) { $md += "| $($r.Film) | $($r.Size) | $($r.Quick) | $($r.Finalists) | $($r.FinalistsTime) | $($r.Full) | $($r.FullTime) | $($r.Agree) | $($r.Notes) |" }
$md | Set-Content (Join-Path $repo 'test-output\tier-comparison.md') -Encoding utf8
$md | Write-Host
