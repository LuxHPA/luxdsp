# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

#Requires -Version 7
<#
  Builds the Windows installers of LuxDSP, luxdsp-windows-x86_64.msi and luxdsp-windows-arm64.msi, in <Release>.
  Each installs the tray app published here, the server of luxdsp-windows-<arch>.zip from <Release> in server\, and
  the doc\ of that zip. The installers are not signed.

  Runs in PowerShell 7.

  Usage: deploy\windows\build-msi.ps1 -Sources <folder> -Work <folder> -Release <folder> -Version N.N.N [-Platforms x64,arm64]
    Sources  the folder with the clone of luxdsp
    Work     the folder of the tray publish, the installed files and the WiX build
    Release  the folder of the release files, which holds the server zips
    Version  the release version, which is also the version of the installer
#>
param(
    [Parameter(Mandatory)] [string] $Sources,
    [Parameter(Mandatory)] [string] $Work,
    [Parameter(Mandatory)] [string] $Release,
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version,
    [ValidateSet('x64', 'arm64')] [string[]] $Platforms = @('x64', 'arm64')
)
$ErrorActionPreference = 'Stop'

$repo = Join-Path (Resolve-Path $Sources) 'luxdsp'
New-Item -ItemType Directory -Force -Path $Work | Out-Null
$Work = (Resolve-Path $Work).Path
$Release = (Resolve-Path $Release).Path

foreach ($platform in $Platforms) {
    # The runtime identifier, the platform name of the release files and the WiX platform.
    switch ($platform) {
        'x64'   { $rid = 'win-x64';   $name = 'windows-x86_64'; $wix = 'x64' }
        'arm64' { $rid = 'win-arm64'; $name = 'windows-arm64';  $wix = 'ARM64' }
    }
    $archive = Join-Path $Release "luxdsp-$name.zip"
    if (-not (Test-Path $archive)) { throw "missing $archive" }

    # The files to install: tray\, server\ as in the zip, and doc\ taken out of it.
    $payload = Join-Path $Work "msi\$platform\payload"
    if (Test-Path $payload) { Remove-Item -Recurse -Force $payload }
    Expand-Archive -Path $archive -DestinationPath (Join-Path $payload 'server')
    Move-Item (Join-Path $payload 'server\doc') (Join-Path $payload 'doc')

    dotnet publish (Join-Path $repo 'LuxDsp.Tray\LuxDsp.Tray.csproj') -c Release -r $rid "-p:Version=$Version" `
        --artifacts-path (Join-Path $Work 'artifacts') -o (Join-Path $payload 'tray')
    if ($LASTEXITCODE -ne 0) { throw "tray publish failed for $rid" }

    # The WiX build keeps its intermediate and output files in the work folder.
    $out = Join-Path $Work "msi\$platform\out"
    dotnet build (Join-Path $repo 'deploy\windows\LuxDsp.Installer.wixproj') -c Release "-p:Platform=$wix" `
        "-p:ProductVersion=$Version" "-p:Payload=$payload" `
        "-p:BaseIntermediateOutputPath=$(Join-Path $Work "msi\$platform\obj")\" -o $out
    if ($LASTEXITCODE -ne 0) { throw "installer build failed for $platform" }
    Copy-Item (Join-Path $out 'luxdsp.msi') (Join-Path $Release "luxdsp-$name.msi") -Force
}
