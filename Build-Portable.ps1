#requires -Version 7
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$workspace = $PSScriptRoot
$artifacts = Join-Path $workspace '.artifacts'
$downloads = Join-Path $artifacts 'downloads'
$staging = Join-Path $artifacts ([guid]::NewGuid().ToString('N'))
$portable = Join-Path $staging 'MusicFactory'
$dist = Join-Path $workspace 'dist'
$null = New-Item -ItemType Directory -Force -Path $downloads, $portable, $dist

function Get-ReleaseAsset {
    param([string]$Url, [string]$Checksum, [string]$FallbackUrl)

    $name = Split-Path -Leaf $Url
    $cached = Join-Path $downloads $name
    if ((Test-Path -LiteralPath $cached) -and (Get-FileHash -LiteralPath $cached).Hash -eq $Checksum) {
        return $cached
    }

    Write-Host "下载 $name"
    $partial = Join-Path $staging $name
    try {
        Invoke-WebRequest -Uri $Url -OutFile $partial -TimeoutSec 120
    }
    catch {
        if (!$FallbackUrl) { throw }
        Invoke-WebRequest -Uri $FallbackUrl -OutFile $partial -TimeoutSec 120
    }
    if ((Get-FileHash -LiteralPath $partial).Hash -ne $Checksum) {
        throw "$name 的 SHA-256 校验失败。"
    }
    Move-Item -LiteralPath $partial -Destination $cached -Force
    return $cached
}

$ytDlp = Get-ReleaseAsset `
    'https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp.exe' `
    'f5389d3698ecde4ef06f4e6b1ce0294fe9ac1396228c8990b8d3416d6d177a7d'
$ncmZip = Get-ReleaseAsset `
    'https://github.com/taurusxin/ncmdump/releases/download/1.5.1/ncmdump-1.5.1-windows-amd64.zip' `
    'bb849221c06b8fdbff42aefb86baea9c07256568658d80f4be72a39a2a1632dc'
$ffmpegZip = Get-ReleaseAsset `
    'https://github.com/deadpoolMIX/music-factory/releases/download/v1.0.0/ffmpeg-n8.1.4-6-gb017be31ff-win64-lgpl-shared-8.1.zip' `
    '9ad71ca0c687150d5fd831acd5a775722d8824f531fbdb84e2bea47bf06fbb33' `
    'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-08-12-40/ffmpeg-n8.1.4-6-gb017be31ff-win64-lgpl-shared-8.1.zip'

dotnet publish (Join-Path $workspace 'MusicFactory.csproj') -c Release -r win-x64 --self-contained `
    -p:DebugType=None -p:DebugSymbols=false -p:SatelliteResourceLanguages=zh-Hans -o $portable
if ($LASTEXITCODE -ne 0) { throw ".NET 发布失败（$LASTEXITCODE）。" }

$tools = Join-Path $portable 'tools'
$ffmpegDir = Join-Path $tools 'ffmpeg'
$ncmDir = Join-Path $tools 'ncmdump'
$ytDir = Join-Path $tools 'yt-dlp'
$licenses = Join-Path $portable 'licenses'
$null = New-Item -ItemType Directory -Path $ffmpegDir, $ncmDir, $ytDir, $licenses
foreach ($file in @('LICENSE', 'NOTICE', 'ThirdPartyNotices.txt')) {
    Copy-Item -LiteralPath (Join-Path $portable '.playwright/package' $file) -Destination (Join-Path $licenses "Playwright-$file")
}
Copy-Item -LiteralPath (Join-Path $portable '.playwright/node/LICENSE') -Destination (Join-Path $licenses 'Playwright-Node-LICENSE')

$ffmpegUnpacked = Join-Path $staging 'ffmpeg'
Expand-Archive -LiteralPath $ffmpegZip -DestinationPath $ffmpegUnpacked
$ffmpegBin = (Get-ChildItem -LiteralPath $ffmpegUnpacked -Recurse -File -Filter 'ffmpeg.exe' |
    Select-Object -First 1).Directory
Get-ChildItem -LiteralPath $ffmpegBin.FullName -File | Where-Object {
    $_.Name -in 'ffmpeg.exe', 'ffprobe.exe' -or $_.Extension -eq '.dll'
} | Copy-Item -Destination $ffmpegDir
Get-ChildItem -LiteralPath $ffmpegBin.Parent.FullName -File | Where-Object Name -Match '^(LICENSE|COPYING)' |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licenses "FFmpeg-$($_.Name)") }

$ncmUnpacked = Join-Path $staging 'ncmdump'
Expand-Archive -LiteralPath $ncmZip -DestinationPath $ncmUnpacked
$ncmFiles = Get-ChildItem -LiteralPath $ncmUnpacked -Recurse -File | Where-Object {
    $_.Name -eq 'ncmdump.exe' -or $_.Extension -eq '.dll'
}
$ncmFiles | Copy-Item -Destination $ncmDir
Copy-Item -LiteralPath $ytDlp -Destination (Join-Path $ytDir 'yt-dlp.exe')

$licenseUrls = @{
    'ncmdump-MIT.txt' = 'https://raw.githubusercontent.com/taurusxin/ncmdump/1.5.1/LICENSE.txt'
    'TagLibSharp-COPYING.txt' = 'https://raw.githubusercontent.com/mono/taglib-sharp/TaglibSharp-2.3.0.0/COPYING'
    'yt-dlp-Unlicense.txt' = 'https://raw.githubusercontent.com/yt-dlp/yt-dlp/2026.10.26/LICENSE'
    'yt-dlp-GPL-3.0.txt' = 'https://www.gnu.org/licenses/gpl-3.0.txt'
}
foreach ($name in $licenseUrls.Keys) {
    $cached = Join-Path $downloads $name
    if (!(Test-Path -LiteralPath $cached)) {
        Invoke-WebRequest -Uri $licenseUrls[$name] -OutFile $cached -TimeoutSec 30
    }
    Copy-Item -LiteralPath $cached -Destination $licenses
}

$assets = Get-Content -LiteralPath (Join-Path $workspace 'obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($dependency in $assets.project.frameworks.Values.downloadDependencies) {
    $packageName = $dependency.name
    if ($packageName -notin 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') {
        continue
    }
    $version = ($dependency.version.Trim('[', ']') -split ',')[0].Trim()
    foreach ($folder in $assets.packageFolders.Keys) {
        $package = Join-Path $folder ($packageName.ToLowerInvariant()) $version
        if (Test-Path -LiteralPath $package) {
            Get-ChildItem -LiteralPath $package -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES)' |
                ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licenses "$packageName-$($_.Name)")
                }
            break
        }
    }
}

Copy-Item -LiteralPath (Join-Path $workspace 'README.md') -Destination $portable
Copy-Item -LiteralPath (Join-Path $workspace 'assets') -Destination $portable -Recurse
$output = Join-Path $dist 'MusicFactory'
$previous = Join-Path $staging 'PreviousMusicFactory'
foreach ($path in @($dist, $artifacts, $staging, $portable, $output)) {
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "发布路径须为普通目录。$path"
        }
    }
}

$hadPrevious = Test-Path -LiteralPath $output -PathType Container
if ($hadPrevious) {
    [IO.Directory]::Move($output, $previous)
}
try {
    [IO.Directory]::Move($portable, $output)
}
catch {
    if ($hadPrevious) {
        [IO.Directory]::Move($previous, $output)
    }
    throw
}

$oldZip = Join-Path $dist 'MusicFactory-win-x64.zip'
if (Test-Path -LiteralPath $oldZip -PathType Leaf) {
    Move-Item -LiteralPath $oldZip -Destination $staging
}
Get-Item -LiteralPath (Join-Path $output 'MusicFactory.exe') | Select-Object FullName, Length
