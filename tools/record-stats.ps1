<#
.SYNOPSIS
Builds claudefm for Windows, runs it with --stats and commits the timing CSV to the stats branch of the clips
repository.

.EXAMPLE
.\tools\record-stats.ps1 [-Clips PATH] [-ClipsUrl URL] [claudefm arguments]
#>
param(
    [string] $Clips,
    [string] $ClipsUrl,
    [Parameter(ValueFromRemainingArguments = $true)] [string[]] $PlayerArgs = @()
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = Split-Path $PSScriptRoot -Parent
if (-not $Clips) { $Clips = Join-Path (Split-Path $Root -Parent) 'claudefm-clips' }
$Branch = 'stats'

function Invoke-Git {
    param([string] $Directory, [string[]] $Arguments)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $output = & git -C $Directory @Arguments 2>&1 | ForEach-Object { "$_" } }
    finally { $ErrorActionPreference = $previous }
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed in ${Directory}: $($output -join ' ')" }
    $output
}

function Test-GitRef {
    param([string] $Directory, [string] $Ref)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & git -C $Directory rev-parse --verify --quiet $Ref 2>&1 | Out-Null }
    finally { $ErrorActionPreference = $previous }
    $LASTEXITCODE -eq 0
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git is not installed or not on PATH' }

Push-Location $Root
try {
    Write-Host 'Building...'
    & (Join-Path $Root 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw "build.ps1 exited with code $LASTEXITCODE" }
} finally { Pop-Location }

$exe = Join-Path $Root 'dist\win-x64\claudefm.exe'
if (-not (Test-Path $exe)) { throw "$exe was not built" }

if (-not (Test-Path (Join-Path $Clips '.git'))) {
    if (-not $ClipsUrl) { throw "$Clips is not a git repository; pass -Clips PATH or -ClipsUrl URL" }
    Write-Host "Cloning $ClipsUrl to $Clips"
    Invoke-Git (Split-Path $Clips -Parent) @('clone', $ClipsUrl, (Split-Path $Clips -Leaf)) | Out-Null
}
if (Invoke-Git $Clips @('status', '--porcelain')) { throw "$Clips has uncommitted changes; commit or stash them first" }

$hasOrigin = [bool] (Invoke-Git $Clips @('remote') | Where-Object { $_ -eq 'origin' })
if ($hasOrigin) { Invoke-Git $Clips @('fetch', 'origin') | Out-Null }
$hasLocal = Test-GitRef $Clips "refs/heads/$Branch"
$hasRemote = Test-GitRef $Clips "refs/remotes/origin/$Branch"
if ($hasLocal) {
    Invoke-Git $Clips @('checkout', $Branch) | Out-Null
    if ($hasRemote) { Invoke-Git $Clips @('pull', '--ff-only', 'origin', $Branch) | Out-Null }
} elseif ($hasRemote) {
    Invoke-Git $Clips @('checkout', '-b', $Branch, '--track', "origin/$Branch") | Out-Null
} else {
    Invoke-Git $Clips @('checkout', '-b', $Branch) | Out-Null
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$name = "$($env:COMPUTERNAME)-$stamp"
$work = Join-Path ([IO.Path]::GetTempPath()) "$name.csv"
$size = $Host.UI.RawUI.WindowSize
$buffer = $Host.UI.RawUI.BufferSize
$cpu = try { (Get-CimInstance Win32_Processor | Select-Object -First 1).Name } catch { 'unknown' }
$info = @(
    "computer: $($env:COMPUTERNAME)",
    "date: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')",
    "window size: $($size.Width)x$($size.Height)",
    "buffer size: $($buffer.Width)x$($buffer.Height)",
    "os: $([Environment]::OSVersion.VersionString)",
    "powershell: $($PSVersionTable.PSVersion)",
    "cpu: $cpu",
    "logical processors: $([Environment]::ProcessorCount)",
    "WT_SESSION set: $([bool] $env:WT_SESSION)",
    "TERM_PROGRAM: $($env:TERM_PROGRAM)",
    "claudefm commit: $((Invoke-Git $Root @('rev-parse', '--short', 'HEAD')) -join '')",
    "player arguments: $($PlayerArgs -join ' ')"
)

Write-Host "Starting claudefm. Quit with q when done. Writing $work"
& $exe --stats $work @PlayerArgs
$code = $LASTEXITCODE
if (-not (Test-Path $work) -or (Get-Item $work).Length -eq 0) { throw "claudefm exited with code $code and wrote no statistics" }
if ($code -ne 0) { Write-Warning "claudefm exited with code $code" }

$dir = Join-Path $Clips 'stats'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
Move-Item $work (Join-Path $dir "$name.csv")
Set-Content -Path (Join-Path $dir "$name.txt") -Value $info -Encoding UTF8

Invoke-Git $Clips @('add', 'stats') | Out-Null
Invoke-Git $Clips @('commit', '-m', "Add stats $name") | Out-Null
if ($hasOrigin) {
    Invoke-Git $Clips @('push', '-u', 'origin', $Branch) | Out-Null
    Write-Host "Pushed stats/$name.csv and .txt to branch $Branch of $Clips."
} else {
    Write-Host "Committed stats/$name.csv and .txt to branch $Branch of $Clips."
}
