<#
.SYNOPSIS
    Shows the processes with the chosen names. The Processes list is filled by ListProcesses.ps1 when the form opens,
    and any number of them can be picked.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string[]]$Name
)

Get-Process -Name $Name |
    Sort-Object Id |
    Select-Object Id, ProcessName,
        @{ Name = 'CPU (s)'; Expression = { [math]::Round($_.CPU, 1) } },
        @{ Name = 'Memory (MB)'; Expression = { [math]::Round($_.WorkingSet64 / 1MB, 1) } },
        StartTime
