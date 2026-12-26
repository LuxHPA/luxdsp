# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

#Requires -Version 7
<#
  Builds the Windows installers of LuxDSP, luxdsp-windows-x86_64.msi and luxdsp-windows-arm64.msi, in <Release>, with
  packaging\windows\build-msi.ps1 of luxdesign.

  Usage: deploy\windows\build-msi.ps1 -Sources <folder> -Work <folder> -Release <folder> -Version N.N.N [-Platforms x64,arm64]
    Sources  the folder with the clones of luxdsp and luxdesign
    The others are those of that script.
#>
param(
    [Parameter(Mandatory)] [string] $Sources,
    [Parameter(Mandatory)] [string] $Work,
    [Parameter(Mandatory)] [string] $Release,
    [Parameter(Mandatory)] [string] $Version,
    [string[]] $Platforms = @('x64', 'arm64')
)
& (Join-Path $Sources 'luxdesign' 'packaging' 'windows' 'build-msi.ps1') -Product luxdsp -Sources $Sources -Work $Work `
    -Release $Release -Version $Version -Platforms $Platforms
