<#
.SYNOPSIS
    Shows the processes with a given name. The Process drop-down is filled by ListProcesses.ps1 when the form opens.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Name
)

Get-Process -Name $Name |
    Sort-Object Id |
    Select-Object Id, ProcessName,
        @{ Name = 'CPU (s)'; Expression = { [math]::Round($_.CPU, 1) } },
        @{ Name = 'Memory (MB)'; Expression = { [math]::Round($_.WorkingSet64 / 1MB, 1) } },
        StartTime
