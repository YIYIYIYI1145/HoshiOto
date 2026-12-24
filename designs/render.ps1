param(
  [Parameter(Mandatory=$true)][string]$Html,
  [Parameter(Mandatory=$true)][string]$Png,
  [int]$Width = 1600,
  [int]$Height = 1000,
  [int]$Scale = 1
)
$ErrorActionPreference = 'Stop'
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$profileDir = Join-Path $root '.edge-render-profile'
if (-not (Test-Path $profileDir)) { New-Item -ItemType Directory -Path $profileDir | Out-Null }
$url = ([System.Uri](Resolve-Path $Html).Path).AbsoluteUri
$errLog = Join-Path $root 'shots\_render_err.log'
$outLog = Join-Path $root 'shots\_render_out.log'
$args = @(
  '--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run', '--disable-extensions',
  "--user-data-dir=$profileDir",
  "--window-size=$Width,$Height",
  "--force-device-scale-factor=$Scale",
  '--virtual-time-budget=4000',
  '--run-all-compositor-stages-before-draw',
  "--screenshot=$Png",
  $url
)
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath $edge -ArgumentList $args -PassThru -Wait -RedirectStandardError $errLog -RedirectStandardOutput $outLog
if (Test-Path $Png) {
  $f = Get-Item $Png
  Write-Host "rendered $($f.Name) ($($f.Length) bytes, $([math]::Round($sw.Elapsed.TotalSeconds,1))s) exit=$($p.ExitCode)"
} else {
  Write-Host "NO OUTPUT. exit=$($p.ExitCode)"; Get-Content $errLog -TotalCount 20
}
