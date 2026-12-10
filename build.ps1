param([switch] $All)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$FFmpegTag = 'n9.1'
$FFmpegVersion = $FFmpegTag.TrimStart('n')
$Base = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest'
$Libs = 'avutil', 'swresample', 'swscale', 'avcodec', 'avformat'
$Tar = Join-Path $env:SystemRoot 'System32\tar.exe'

function Invoke-Native {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command exited with code $LASTEXITCODE" }
}

function New-TempDirectory {
    $path = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
    New-Item -ItemType Directory -Path $path | Out-Null
    $path
}

function Find-Library {
    param([string] $Root, [string] $Filter)
    $file = Get-ChildItem -Path $Root -Recurse -File -Filter $Filter | Select-Object -First 1
    if (-not $file) { throw "No $Filter in the FFmpeg archive" }
    $file
}

function Get-LinuxFFmpeg {
    $dest = 'native/linux-x64/ffmpeg'
    if ((Test-Path $dest) -and (Test-Path 'native/linux-x64/LICENSE.ffmpeg.txt')) { return }
    $tmp = New-TempDirectory
    try {
        $archive = Join-Path $tmp 'ffmpeg.tar.xz'
        Invoke-Native curl.exe '-fsSL', '-o', $archive, "$Base/ffmpeg-$FFmpegTag-latest-linux64-lgpl-shared-$FFmpegVersion.tar.xz"
        $members = @('*/LICENSE.txt') + ($Libs | ForEach-Object { "*/lib/lib$_.so.*.*.*" })
        Invoke-Native $Tar (@('-xf', $archive, '-C', $tmp) + $members)
        $files = $Libs | ForEach-Object { Find-Library $tmp "lib$_.so.*" }
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        foreach ($file in $files) {
            $soname = $file.Name -replace '^(lib[a-z]+\.so\.[0-9]+).*', '$1'
            Copy-Item -Path $file.FullName -Destination (Join-Path $dest $soname)
        }
        Copy-Item -Path (Find-Library $tmp 'LICENSE.txt').FullName -Destination 'native/linux-x64/LICENSE.ffmpeg.txt'
    }
    finally {
        Remove-Item -Recurse -Force -Path $tmp
    }
}

function Get-WindowsFFmpeg {
    $dest = 'native/win-x64/ffmpeg'
    if ((Test-Path $dest) -and (Test-Path 'native/win-x64/LICENSE.ffmpeg.txt')) { return }
    $tmp = New-TempDirectory
    try {
        $archive = Join-Path $tmp 'ffmpeg.zip'
        Invoke-Native curl.exe '-fsSL', '-o', $archive, "$Base/ffmpeg-$FFmpegTag-latest-win64-lgpl-shared-$FFmpegVersion.zip"
        Invoke-Native $Tar '-xf', $archive, '-C', $tmp
        $files = $Libs | ForEach-Object { Find-Library $tmp "$_-*.dll" }
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        foreach ($file in $files) {
            Copy-Item -Path $file.FullName -Destination $dest
        }
        Copy-Item -Path (Find-Library $tmp 'LICENSE.txt').FullName -Destination 'native/win-x64/LICENSE.ffmpeg.txt'
    }
    finally {
        Remove-Item -Recurse -Force -Path $tmp
    }
}

Push-Location $PSScriptRoot
try {
    $onLinux = (Test-Path variable:IsLinux) -and $IsLinux
    $rids = if ($All) { 'linux-x64', 'win-x64' } elseif ($onLinux) { 'linux-x64' } else { 'win-x64' }
    $outputs = @()

    foreach ($rid in $rids) {
        if ($rid -eq 'linux-x64') {
            Get-LinuxFFmpeg
            $outputs += 'dist/linux-x64/claudefm'
        }
        else {
            Get-WindowsFFmpeg
            $outputs += 'dist/win-x64/claudefm.exe'
        }
        $publish = 'publish', 'src/ClaudeFm.csproj', '-c', 'Release', '-r', $rid, '-o', "dist/$rid", '--nologo', '-v', 'q'
        if ($env:VERSION) { $publish += "-p:Version=$env:VERSION" }
        Invoke-Native dotnet $publish
        Copy-Item -Path 'LICENSE', 'THIRD-PARTY.md', "native/$rid/LICENSE.ffmpeg.txt" -Destination "dist/$rid"
    }

    $extracted = Join-Path ([IO.Path]::GetTempPath()) '.net\claudefm'
    if (Test-Path $extracted) { Remove-Item -Recurse -Force -Path $extracted }

    Get-Item $outputs |
        Select-Object FullName, @{ Name = 'MB'; Expression = { [math]::Round($_.Length / 1MB, 1) } }
}
finally {
    Pop-Location
}
