<#
.SYNOPSIS
    Restarts a Windows service on a remote computer.
.NOTES
    Connects as the SpecOps service account. To use a stored credential instead, add a Credential parameter to the
    form (Configure > Scripts > Read from code).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ComputerName,

    [Parameter(Mandatory)]
    [string]$ServiceName,

    [pscredential]$Credential
)

$target = @{ ComputerName = $ComputerName; ErrorAction = 'Stop' }
if ($Credential) {
    $target.Credential = $Credential
}

$service = Invoke-Command @target {
    Restart-Service -Name $using:ServiceName -Force -ErrorAction Stop
    Get-Service -Name $using:ServiceName | Select-Object DisplayName, @{ Name = 'State'; Expression = { "$($_.Status)" } }
}
Write-Output "$($service.DisplayName) on $ComputerName is $($service.State.ToLowerInvariant())."
