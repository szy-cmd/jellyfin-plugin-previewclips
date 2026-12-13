# Generates docs/prototype/data.js for the editor prototype from a CLI test run.
#   .\tools\make-prototype.ps1 -Movie <movie file> -Title "Example Film" -Year 2025 [-Tier full]
# data.js and media/ are local-only (frames from your library) and git-ignored.
# View with: python -m http.server 8765 -d docs/prototype  (or the 'prototype' launch config)
param(
    [Parameter(Mandatory)][string]$Movie,
    [Parameter(Mandatory)][string]$Title,
    [int]$Year,
    [string]$Tier = 'full'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$base = [IO.Path]::GetFileNameWithoutExtension($Movie)
$planPath = Join-Path $repo "test-output\$base.$Tier.plan.json"
$plan = Get-Content -LiteralPath $planPath -Raw | ConvertFrom-Json
$signals = Get-Content -LiteralPath (Join-Path $repo "test-output\$base.signals.json") -Raw | ConvertFrom-Json

$tpRoot = Join-Path (Split-Path $Movie -Parent) "$base.trickplay"
$tpDir = Get-ChildItem -LiteralPath $tpRoot -Directory | Sort-Object { [int]($_.Name -split ' - ')[0] } | Select-Object -First 1
$w, $grid = $tpDir.Name -split ' - '
$tx, $ty = $grid -split 'x'
# Copy tiles + clip next to the prototype so a local web server can serve them (git-ignored).
$media = Join-Path $repo 'docs\prototype\media'
Remove-Item $media -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force (Join-Path $media 'tiles') | Out-Null
Get-ChildItem -LiteralPath $tpDir.FullName -Filter '*.jpg' | Copy-Item -Destination (Join-Path $media 'tiles')
$tileUrl = 'media/tiles/{i}.jpg'

$clip = "$base.$Tier-trailer.mp4"
$clipFile = Get-Item -LiteralPath (Join-Path $repo "test-output\$clip")
Copy-Item -LiteralPath $clipFile.FullName (Join-Path $media 'clip.mp4')
$probe = & 'C:\Program Files\Jellyfin\Server\ffprobe.exe' -v error -select_streams v:0 -show_entries stream=codec_name,width,height,color_transfer -of csv=p=0 $Movie
$codec, $sw, $sh, $trc = $probe -split ','

$data = [ordered]@{
    title        = $Title
    year         = $Year
    durationSec  = $plan.DurationSeconds
    source       = "$($codec.ToUpper()) ${sw}$([char]0xD7)${sh}" + $(if ($trc -match '2084|b67') { ' HDR' } else { '' })
    status       = 'ready'
    thumb        = [ordered]@{ interval = $signals.ThumbIntervalSeconds; tilesX = [int]$tx; tilesY = [int]$ty; w = [int]$w; count = $signals.ThumbLuma.Count; tileUrl = $tileUrl }
    settings     = [ordered]@{ clipLength = 30; segments = 3; maxSegments = 8; skipStart = 180; spoilerPct = 45; minGap = 60; height = 720 }
    creditsStart = $plan.exclusions.CreditsStart
    introEnd     = $plan.exclusions.IntroEnd
    scoreStep    = $plan.ScoreStep
    score        = $plan.Score
    components   = $plan.Components
    autoSegments = @($plan.Segments | ForEach-Object { [ordered]@{ start = $_.Start; length = $_.Length; score = $_.Score } })
    clipUrl      = 'media/clip.mp4'
    clipInfo     = ('{0:0.0} MB ' + [char]0xB7 + ' 720p H.264') -f ($clipFile.Length / 1MB)
}
"window.PC_DATA = $($data | ConvertTo-Json -Depth 5 -Compress);" | Set-Content (Join-Path $repo 'docs\prototype\data.js') -Encoding utf8
Write-Host "docs/prototype/data.js written for $Title"
