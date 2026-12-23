<#
.SYNOPSIS
    Shows a remote computer's Windows version, uptime, signed-in user, memory and free disk space.
.NOTES
    Connects as the SpecOps service account. To use a stored credential instead, add a Credential parameter to the
    form (Configure > Scripts > Read from code).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ComputerName,

    [pscredential]$Credential
)

$target = @{ ComputerName = $ComputerName; ErrorAction = 'Stop' }
if ($Credential) {
    $target.Credential = $Credential
}

$info = Invoke-Command @target {
    $os = Get-CimInstance Win32_OperatingSystem
    $computer = Get-CimInstance Win32_ComputerSystem
    [pscustomobject]@{
        Computer       = $env:COMPUTERNAME
        Model          = "$($computer.Manufacturer) $($computer.Model)"
        Windows        = "$($os.Caption) ($($os.Version))"
        'Signed in'    = $computer.UserName
        'Last restart' = $os.LastBootUpTime
        'Memory (GB)'  = [math]::Round($computer.TotalPhysicalMemory / 1GB, 1)
    }
    Get-CimInstance Win32_LogicalDisk -Filter 'DriveType = 3' | ForEach-Object {
        [pscustomobject]@{
            Drive       = $_.DeviceID
            'Size (GB)' = [math]::Round($_.Size / 1GB, 1)
            'Free (GB)' = [math]::Round($_.FreeSpace / 1GB, 1)
        }
    }
}

$info | Where-Object Computer | Select-Object Computer, Model, Windows, 'Signed in', 'Last restart', 'Memory (GB)' | Format-List
$info | Where-Object Drive | Select-Object Drive, 'Size (GB)', 'Free (GB)' | Format-Table -AutoSize
