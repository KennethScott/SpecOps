<#
.SYNOPSIS
    Checks whether a computer can be managed remotely: its name resolves, it answers, and it accepts PowerShell remoting.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ComputerName
)

try {
    $address = [System.Net.Dns]::GetHostAddresses($ComputerName)[0]
    Write-Output "Found $ComputerName at $address."
}
catch {
    Write-Error "No computer called '$ComputerName' was found. Check the spelling."
    return
}

if (Test-Connection -TargetName $ComputerName -Count 2 -Quiet) {
    Write-Output 'It answers ping.'
}
else {
    Write-Warning "It doesn't answer ping: it may be off, away from the network, or blocking ping."
}

try {
    Test-WSMan -ComputerName $ComputerName -ErrorAction Stop | Out-Null
    Write-Output 'It accepts PowerShell remoting, so scripts can run on it.'
}
catch {
    Write-Error "It doesn't accept PowerShell remoting: it may be off, or WinRM isn't enabled or allowed through its firewall."
}
