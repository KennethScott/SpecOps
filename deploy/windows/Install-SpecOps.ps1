<#
.SYNOPSIS
    Installs SpecOps as a Windows service with HTTPS, or updates an existing installation.
.DESCRIPTION
    Run it from the unzipped download, in PowerShell as administrator. The app goes to C:\Program Files\SpecOps, and
    everything it keeps (settings, database, scripts, logs) to C:\ProgramData\SpecOps.

    To update, run the new version's script without parameters: it stops the service, backs up the data, replaces the
    app and starts it again. Settings are never changed. Run it again after renewing the certificate, too.
.PARAMETER HostName
    The name people will use, for example specops.corp.local. Needed the first time only.
.PARAMETER WindowsAdmin
    Turns on "Continue with Windows" and makes this account (CORP\name) the first administrator. Used the first time
    only. Without it, add a sign-in provider to settings.json afterwards.
.PARAMETER CertificateSubject
    Part of the certificate's subject, if it isn't the host name (for example corp.local for a *.corp.local
    certificate). The certificate must be in the computer's Personal store.
.PARAMETER Port
    The HTTPS port. Used the first time only; after that it's in settings.json.
.EXAMPLE
    .\Install-SpecOps.ps1 -HostName specops.corp.local -WindowsAdmin CORP\kim
#>
#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$')]
    [string]$HostName,

    [string]$WindowsAdmin,

    [string]$CertificateSubject = $HostName,

    [ValidateRange(1, 65535)]
    [int]$Port = 443
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$name = 'SpecOps'
# The service's own identity. Access is granted to it rather than to the account the service runs as, so the account
# can be changed (Services > SpecOps > Log On) without setting up permissions again.
$identity = "NT SERVICE\$name"
$source = Join-Path $PSScriptRoot 'app'
$app = Join-Path $env:ProgramFiles $name
$exe = Join-Path $app 'SpecOps.Web.exe'
$data = Join-Path $env:ProgramData $name
$backup = Join-Path $env:ProgramData "$name-backup"
$settingsFile = Join-Path $data 'settings.json'

function Invoke-Tool([string]$Tool, [string[]]$Arguments, [int]$HighestSuccess = 0) {
    $output = & $Tool @Arguments 2>&1
    if ($LASTEXITCODE -gt $HighestSuccess) {
        throw "$Tool $($Arguments -join ' ') failed ($LASTEXITCODE): $($output -join ' ')"
    }
}

function Protect-Folder([string]$Path, [string[]]$Grants) {
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    Invoke-Tool icacls.exe @($Path, '/setowner', '*S-1-5-32-544', '/T', '/C', '/Q')
    # Administrators and SYSTEM (by SID: their names depend on the Windows language), plus $Grants. Nobody else.
    $all = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F') + $Grants
    Invoke-Tool icacls.exe (@($Path, '/inheritance:r', '/grant:r') + $all + '/Q')
}

function Find-Certificate([string]$Subject) {
    # The choice Kestrel makes: valid, for servers, with a private key, and the one that expires last.
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('My', 'LocalMachine')
    $store.Open('ReadOnly')
    try {
        $store.Certificates.Find('FindBySubjectName', $Subject, $true) |
            Where-Object {
                $usage = $_.Extensions |
                    Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] }
                $_.HasPrivateKey -and
                    (-not $usage -or @($usage.EnhancedKeyUsages | ForEach-Object Value) -contains '1.3.6.1.5.5.7.3.1')
            } |
            Sort-Object NotAfter -Descending |
            Select-Object -First 1
    }
    finally {
        $store.Close()
    }
}

function Grant-PrivateKey($Certificate) {
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if (-not $key) {
        $key = [Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($Certificate)
    }

    $file = $null
    if ($key -and $key.PSObject.Properties['Key']) {
        $file = 'Keys', 'RSA\MachineKeys', 'SystemKeys' |
            ForEach-Object { Join-Path $env:ProgramData "Microsoft\Crypto\$_\$($key.Key.UniqueName)" } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
            Select-Object -First 1
    }

    if ($file) {
        Invoke-Tool icacls.exe @($file, '/grant', "${identity}:R", '/Q')
    }
    else {
        Write-Warning ("Couldn't find the certificate's private key file. In certlm.msc, right-click the certificate > " +
            "All Tasks > Manage Private Keys, and give '$identity' Read access.")
    }
}

if (-not [Environment]::Is64BitProcess) {
    throw 'Run this in 64-bit PowerShell.'
}

if (-not (Test-Path (Join-Path $source 'SpecOps.Web.exe'))) {
    throw "The app folder isn't next to this script. Unzip the whole download and run the script from there."
}

# --- Check everything before changing anything ---------------------------------------------------------------------
$service = Get-Service $name -ErrorAction SilentlyContinue
$newSettings = -not (Test-Path $settingsFile)
if ($newSettings) {
    if (-not $HostName) {
        throw 'Give the name people will use: .\Install-SpecOps.ps1 -HostName specops.corp.local'
    }

    if ($WindowsAdmin) {
        try {
            # There and back, for the CORP\name form whichever way it was written.
            $sid = ([Security.Principal.NTAccount]$WindowsAdmin).Translate([Security.Principal.SecurityIdentifier])
            $WindowsAdmin = $sid.Translate([Security.Principal.NTAccount]).Value
        }
        catch {
            throw "There's no Windows account called '$WindowsAdmin'."
        }
    }
}
else {
    if ($PSBoundParameters.Count -gt 0) {
        Write-Warning "Keeping the settings in $settingsFile. Edit that file to change the host name, certificate or port."
    }

    # Windows PowerShell can't read JSON with comments, so leave out comment lines.
    $settings = (Get-Content $settingsFile | Where-Object { $_ -notmatch '^\s*//' }) -join "`n" | ConvertFrom-Json
    try {
        $https = $settings.Kestrel.Endpoints.Https
        $Port = ([uri]($https.Url -replace '//[*+]', '//localhost')).Port
        $CertificateSubject = $https.Certificate.Subject
    }
    catch {
        throw "$settingsFile has no Kestrel > Endpoints > Https with a Url and a Certificate Subject."
    }
}

$certificate = Find-Certificate $CertificateSubject
if (-not $certificate) {
    throw ("No usable certificate for '$CertificateSubject' in the computer's Personal store (certlm.msc). It must be " +
        'trusted by this computer, not expired, for server authentication, and have its private key.')
}

if (-not $service -or $service.Status -eq 'Stopped') {
    $listener = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($listener) {
        $owner = (Get-Process -Id $listener.OwningProcess).ProcessName
        throw "Port $Port is already used by '$owner' (System usually means IIS). Free it, or choose another port."
    }
}

# --- Stop and back up ----------------------------------------------------------------------------------------------
if ($service) {
    Write-Host 'Stopping SpecOps...'
    Stop-Service $name
    # The script worker exits just after the service does.
    $deadline = (Get-Date).AddSeconds(30)
    while (Get-Process SpecOps.Web -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe) {
        if ((Get-Date) -gt $deadline) {
            throw "SpecOps is still running from $app. End its SpecOps.Web processes and run this again."
        }

        Start-Sleep -Milliseconds 500
    }

    Write-Host "Backing up the data to $backup..."
    Protect-Folder $backup @()
    # Robocopy's exit codes up to 7 mean success.
    Invoke-Tool robocopy.exe @(
        $data, $backup, '/MIR', '/R:2', '/W:2', '/NFL', '/NDL', '/NP',
        '/XD', (Join-Path $data 'logs'), (Join-Path $data 'runs')
    ) 7
}

# --- Install -------------------------------------------------------------------------------------------------------
Write-Host "Copying the app to $app..."
Invoke-Tool robocopy.exe @($source, $app, '/MIR', '/R:5', '/W:2', '/NFL', '/NDL', '/NP') 7

if (-not $service) {
    $command = "`"$exe`" `"--SpecOps:DataDirectory=$data`" `"--SpecOps:SeedDirectory=$(Join-Path $app 'samples')`""
    New-Service $name -DisplayName $name -BinaryPathName $command -StartupType Automatic `
        -Description 'Runs PowerShell, Python and Bash scripts from web forms.' | Out-Null
    # A low-privilege account of its own; on the network it's this computer's account.
    Invoke-Tool sc.exe @('config', $name, 'obj=', $identity)
    Invoke-Tool sc.exe @('sidtype', $name, 'unrestricted')
    Invoke-Tool sc.exe @('failure', $name, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/60000')
}

Protect-Folder $data @("${identity}:(OI)(CI)M")
Grant-PrivateKey $certificate

if ($newSettings) {
    $json = @"
{
  "AllowedHosts": "$HostName",
  "Kestrel": {
    "Endpoints": {
      "Https": {
        "Url": "https://*:$Port",
        "Certificate": { "Subject": $(ConvertTo-Json $CertificateSubject), "Store": "My", "Location": "LocalMachine" }
      }
    }
  },
  "Auth": {
    "BootstrapAdmins": [$(if ($WindowsAdmin) { ConvertTo-Json $WindowsAdmin })],
    "Windows": { "Enabled": $(if ($WindowsAdmin) { 'true' } else { 'false' }) },
    "Providers": {
      "Microsoft": {
        "Authority": "https://login.microsoftonline.com/<tenant-id>/v2.0",
        "ClientId": "",
        "ClientSecret": "",
        "AllowedTenantIds": []
      }
    }
  }
}
"@
    [IO.File]::WriteAllText($settingsFile, $json)
}

Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -Name $name -DisplayName "$name (HTTPS)" -Direction Inbound -Protocol TCP -LocalPort $Port `
    -Program $exe -Profile Domain, Private -Action Allow | Out-Null

# --- Start ---------------------------------------------------------------------------------------------------------
Write-Host 'Starting SpecOps...'
$help = "Look in $data\logs and in Event Viewer > Windows Logs > Application."
try {
    Start-Service $name
}
catch {
    throw "SpecOps didn't start. $help $_"
}

$deadline = (Get-Date).AddSeconds(60)
while (-not (Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue)) {
    if ((Get-Service $name).Status -ne 'Running' -or (Get-Date) -gt $deadline) {
        throw "SpecOps didn't start. $help"
    }

    Start-Sleep -Milliseconds 500
}

if ($newSettings) {
    $address = "https://$HostName$(if ($Port -ne 443) { ":$Port" })"
    Write-Host "SpecOps is running at $address" -ForegroundColor Green
    if (-not $WindowsAdmin) {
        Write-Host "Next: add your sign-in provider to $settingsFile, then run: Restart-Service $name"
    }
    elseif (-not (Get-CimInstance Win32_ComputerSystem).PartOfDomain) {
        Write-Warning "This computer isn't in a domain, so Windows sign-in won't work yet. See docs/windows.md."
    }
    else {
        Write-Host "Sign in with Windows as $WindowsAdmin."
        if ($HostName -notin $env:COMPUTERNAME, [Net.Dns]::GetHostEntry('').HostName) {
            Write-Host "First, a domain administrator has to run: setspn -S HTTP/$HostName $env:COMPUTERNAME"
        }
    }
}
else {
    Write-Host 'SpecOps is running.' -ForegroundColor Green
}
