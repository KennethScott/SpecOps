<#
.SYNOPSIS
    Removes the SpecOps service and app. Keeps its data in C:\ProgramData\SpecOps.
#>
#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$name = 'SpecOps'
$app = Join-Path $env:ProgramFiles $name
$exe = Join-Path $app 'SpecOps.Web.exe'

if (Get-Service $name -ErrorAction SilentlyContinue) {
    Stop-Service $name
    & sc.exe delete $name | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Couldn't remove the service (sc.exe delete returned $LASTEXITCODE)."
    }
}

Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule

# The script worker exits just after the service does.
$deadline = (Get-Date).AddSeconds(30)
while ((Get-Process SpecOps.Web -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe) -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
}

if (Test-Path $app) {
    Remove-Item $app -Recurse -Force
}

Write-Host "SpecOps is removed. Its data is still in $(Join-Path $env:ProgramData $name); delete that folder if you don't need it."
