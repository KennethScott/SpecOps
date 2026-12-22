<#
.SYNOPSIS
    Lists the choices for Process details' Process drop-down (its ChoicesFrom script).
.DESCRIPTION
    A choices script's output is the list: each object's Value (and optional Label), or each line of text
    ("value", or "value`tlabel"). It gets the run context ($SpecOps.User and so on) but no parameters.
#>
Get-Process |
    Group-Object ProcessName |
    Sort-Object Name |
    ForEach-Object {
        [pscustomobject]@{
            Value = $_.Name
            Label = if ($_.Count -gt 1) { "$($_.Name) ($($_.Count) running)" } else { $_.Name }
        }
    }
