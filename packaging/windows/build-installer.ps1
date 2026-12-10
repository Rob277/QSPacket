<#
.SYNOPSIS
    Builds the offline Windows installer for QSPacket.

.DESCRIPTION
    Assembles everything a station needs on a machine with no network, then asks
    Inno Setup to pack it:

      * the self-contained application (so no .NET install is needed),
      * the base assistant model, downloaded once and checked against the hash
        the app itself uses, so the file the installer carries is the same file
        Setup -> Models would download,
      * the Dire Wolf soundcard modem, with its CM108 PTT helper and data files.

    Sizes are large on purpose: the point of this installer is that nothing is
    fetched at install time. Use -SkipModel for a smaller package that downloads
    its model from inside the app instead.

.PARAMETER Version
    The version stamped into the program and the file name.

.EXAMPLE
    pwsh -File packaging/windows/build-installer.ps1 -Version 0.1.0-rc2
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Runtime = 'win-x64',
    [string]$ModelFile,
    # The smallest catalogued model travels inside the installer, so the download
    # a sysop makes stays small. The other models are offered on the installer's
    # model page and fetched on the first start of the program.
    [string]$ModelUrl = 'https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/9217f5db79a29953eb74d5343926648285ec7e67/qwen2.5-0.5b-instruct-q4_k_m.gguf',
    [string]$ModelSha = '74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db',
    [string]$BaseModelName = 'Qwen2.5 0.5B Instruct',
    [string]$DireWolfUrl = 'https://github.com/wb2osz/direwolf/releases/download/1.8.1/direwolf-1.8.1-a231971_x86_64.zip',
    [string]$DireWolfSha = '5389257646882f8c86cf598c1d403fd3400fa915ca70b1843cd61cc43656a1fa',
    [string]$DireWolfVersion = '1.8.1',
    [string]$Dotnet = '',
    [switch]$SkipModel
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $repo 'out'
$payload = Join-Path $out 'installer-payload'
$models = Join-Path $repo 'models'
New-Item -ItemType Directory -Force -Path $out, $models | Out-Null

function Get-Checked {
    param([string]$Url, [string]$Path, [string]$Sha256, [string]$What)

    if (-not (Test-Path $Path)) {
        Write-Host "Downloading $What ..."

        # curl.exe first: it ships with Windows 10 and later, follows the
        # redirects these hosts use, and does not depend on PowerShell's proxy
        # discovery, which refused a direct connection on a machine where curl
        # worked.
        $curl = Join-Path $env:SystemRoot 'System32\curl.exe'
        if (Test-Path $curl) {
            & $curl --fail --location --retry 3 --silent --show-error --output $Path $Url
            if ($LASTEXITCODE -ne 0) {
                if (Test-Path $Path) { Remove-Item $Path -Force }
                throw "Downloading $What failed with curl (exit $LASTEXITCODE)."
            }
        } else {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -Uri $Url -OutFile $Path -UseBasicParsing
        }
    }

    $actual = (Get-FileHash -Algorithm SHA256 -Path $Path).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256) {
        Remove-Item $Path -Force
        throw "$What does not match the hash this build pins ($actual, expected $Sha256). The file was removed."
    }

    Write-Host "  $What ok ($([math]::Round((Get-Item $Path).Length / 1MB)) MB, sha256 $($Sha256.Substring(0,12))...)"
}

# 1. The assistant model. The app looks for models\ beside the executable.
if ($SkipModel) {
    Write-Host 'No assistant model: this installer downloads one from Setup -> Models.'
    $modelIncluded = '0'
} else {
    if (-not $ModelFile) { $ModelFile = Join-Path $models 'qwen2.5-0.5b-instruct-q4_k_m.gguf' }
    Get-Checked -Url $ModelUrl -Path $ModelFile -Sha256 $ModelSha -What 'assistant model'
    $modelIncluded = '1'
}

# 2. Dire Wolf, the soundcard modem. Our app launches direwolf.exe and, for
#    CM108 GPIO PTT, direwolf launches cm108.exe beside it.
#
#    Kept in out\cache, not out: the workflow publishes out\*.zip as our own
#    artefacts, and the first run attached this third-party download to the
#    release beside them.
$cache = Join-Path $out 'cache'
New-Item -ItemType Directory -Force -Path $cache | Out-Null
$dwZip = Join-Path $cache "direwolf-$DireWolfVersion-win_x86_64.zip"
Get-Checked -Url $DireWolfUrl -Path $dwZip -Sha256 $DireWolfSha -What 'Dire Wolf'

$dwRoot = Join-Path $cache 'direwolf-unpacked'
if (Test-Path $dwRoot) { Remove-Item $dwRoot -Recurse -Force }
Expand-Archive -Path $dwZip -DestinationPath $dwRoot -Force
$dwSource = Get-ChildItem -Path $dwRoot -Directory | Select-Object -First 1
if (-not $dwSource) { throw 'The Dire Wolf zip has no folder inside it.' }

# 3. Publish the application, self-contained.
# Find the SDK the project asks for. A machine can have an older dotnet on
# PATH beside the one that matches global.json, and "dotnet" alone would pick
# the wrong one.
if (-not $Dotnet) {
    $Dotnet = $env:DOTNET_PATH
}
if (-not $Dotnet -and $env:DOTNET_ROOT) {
    $candidate = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
    if (Test-Path $candidate) { $Dotnet = $candidate }
}
if (-not $Dotnet) {
    $local = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
    $Dotnet = if (Test-Path $local) { $local } else { 'dotnet' }
}
Write-Host "Using SDK: $Dotnet"

Write-Host "Publishing $Runtime ..."
if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
& $Dotnet publish (Join-Path $repo 'src/QSPacket.App/QSPacket.App.csproj') `
    -c Release -r $Runtime --self-contained true -o $payload `
    -p:Version=$Version --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

$exe = Join-Path $payload 'QSPacket.exe'
if (-not (Test-Path $exe)) { throw "No QSPacket.exe in $payload after publish." }

# 4. Put the modem and the model where the app expects them.
$dwTarget = Join-Path $payload 'direwolf'
New-Item -ItemType Directory -Force -Path $dwTarget | Out-Null
foreach ($item in @('direwolf.exe', 'cm108.exe', 'direwolf.conf', 'sdr.conf')) {
    Copy-Item (Join-Path $dwSource.FullName $item) $dwTarget -Force
}
Copy-Item (Join-Path $dwSource.FullName 'data') $dwTarget -Recurse -Force
Copy-Item (Join-Path $dwSource.FullName 'doc/LICENSE') $dwTarget -Force
# The licence and where its source comes from, because Dire Wolf is GPL-2.0.
@"
Dire Wolf $DireWolfVersion, built by John Langner WB2OSZ and others.
Licence: GNU GPL version 2 (see LICENSE in this folder).
Source:  https://github.com/wb2osz/direwolf/tree/$DireWolfVersion
Binary:  $DireWolfUrl
Bundled here so a station can be installed with no network.
"@ | Set-Content -Path (Join-Path $dwTarget 'BUNDLED.txt') -Encoding ASCII

if (-not $SkipModel) {
    $modelTarget = Join-Path $payload 'models'
    New-Item -ItemType Directory -Force -Path $modelTarget | Out-Null
    Copy-Item $ModelFile $modelTarget -Force
    $notice = Join-Path $repo 'models/MODEL-NOTICE.txt'
    if (Test-Path $notice) { Copy-Item $notice $modelTarget -Force }
}

# 5. Pack it. ISCC ships with Inno Setup 6.
$iscc = $env:ISCC_PATH
if (-not $iscc) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $iscc = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found. Set ISCC_PATH, or install it from https://jrsoftware.org/isdl.php.' }

$payloadMb = [math]::Round((Get-ChildItem $payload -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
Write-Host "Payload: $payloadMb MB (model included: $modelIncluded)"

# The file version is four numbers: "0.1.0-rc2" becomes 0.1.0.0.
$parts = @(($Version -replace '[^0-9.].*$', '') -split '\.' | Where-Object { $_ -ne '' })
while ($parts.Count -lt 4) { $parts += '0' }
$fileVersion = ($parts[0..3] -join '.')

& $iscc `
    "/DAppVersion=$Version" `
    "/DFileVersion=$fileVersion" `
    "/DBaseModelName=$BaseModelName" `
    "/DPayloadDir=$payload" `
    "/DOutputDir=$out" `
    "/DModelIncluded=$modelIncluded" `
    (Join-Path $PSScriptRoot 'qspacket.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }

$setup = Join-Path $out "qspacket-$Version-win-x64-setup.exe"
if (-not (Test-Path $setup)) { throw "No installer at $setup." }
Write-Host ("Installer: {0} ({1} MB)" -f $setup, [math]::Round((Get-Item $setup).Length / 1MB))
