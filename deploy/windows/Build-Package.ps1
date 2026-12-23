<#
.SYNOPSIS
    Builds the Windows download: a self-contained app plus the install scripts, zipped into artifacts\windows.
.EXAMPLE
    ./deploy/windows/Build-Package.ps1 -Version 2.0.0
#>
[CmdletBinding()]
param([string]$Version = '0.0.0-local')

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot/../.."
$output = "$repo/artifacts/windows"
$package = "$output/SpecOps"

if (Test-Path $output) {
    Remove-Item $output -Recurse -Force
}

dotnet publish "$repo/src/SpecOps.Web" --configuration Release --runtime win-x64 --self-contained `
    --output "$package/app" "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) {
    throw 'dotnet publish failed.'
}

# Starter configuration and scripts, copied into the data folder on first start.
New-Item -ItemType Directory "$package/app/samples" | Out-Null
Copy-Item "$repo/samples/specops.json", "$repo/samples/scripts" "$package/app/samples" -Recurse
Copy-Item "$PSScriptRoot/Install-SpecOps.ps1", "$PSScriptRoot/Uninstall-SpecOps.ps1", "$repo/LICENSE" $package

Compress-Archive $package "$output/SpecOps-$Version-win-x64.zip"
Get-Item "$output/*.zip"
