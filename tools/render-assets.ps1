# Renders assets/*.svg to PNG with headless Edge (no extra tools needed).
#   .\tools\render-assets.ps1
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge not found.' }

$jobs = @(
    @{ Svg = 'banner.svg'; Png = 'logo.png'; W = 1280; H = 720 },      # plugin catalog image (16:9)
    @{ Svg = 'mark.svg'; Png = 'icon-512.png'; W = 512; H = 512 }       # square icon (README, social)
)
$tmp = Join-Path $env:TEMP 'pc-render'
New-Item -ItemType Directory -Force $tmp | Out-Null
foreach ($j in $jobs) {
    $svg = Join-Path $repo "assets\$($j.Svg)"
    $html = Join-Path $tmp ($j.Svg + '.html')
    $svgUri = ([Uri]$svg).AbsoluteUri
    "<!DOCTYPE html><html><body style='margin:0;background:transparent'><img src='$svgUri' width='$($j.W)' height='$($j.H)' style='display:block'></body></html>" | Set-Content $html -Encoding utf8
    $png = Join-Path $repo "assets\$($j.Png)"
    $profileDir = Join-Path $tmp 'profile'
    Remove-Item $png -ErrorAction SilentlyContinue
    $argList = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--default-background-color=00000000', "--user-data-dir=`"$profileDir`"", "--window-size=$($j.W),$($j.H)", "--screenshot=`"$png`"", ([Uri]$html).AbsoluteUri)
    Start-Process -FilePath $edge -ArgumentList $argList -Wait -WindowStyle Hidden
    for ($i = 0; $i -lt 50 -and -not (Test-Path $png); $i++) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path $png)) { throw "Render failed: $($j.Svg)" }
    Write-Host "assets/$($j.Png)  ($($j.W)x$($j.H))"
}
