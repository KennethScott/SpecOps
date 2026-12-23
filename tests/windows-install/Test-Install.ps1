<#
.SYNOPSIS
    Installs, updates and uninstalls the package built by deploy/windows/Build-Package.ps1, checking each step.
.DESCRIPTION
    For CI (.github/workflows/windows.yml). It installs a service, trusts a test certificate and edits the hosts file,
    so it only runs on a throwaway machine.
#>
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'

if (-not $env:CI) {
    throw 'This changes the machine it runs on, so it only runs in CI.'
}

$package = Resolve-Path "$PSScriptRoot/../../artifacts/windows/SpecOps"
$data = "$env:ProgramData\SpecOps"
$address = 'https://specops.test:8443'

function Assert-That([bool]$Condition, [string]$What) {
    if (-not $Condition) {
        throw "FAILED: $What"
    }

    Write-Host "ok: $What" -ForegroundColor Green
}

# Windows PowerShell, because that's what every server has.
function Invoke-Script([string]$Name, [string[]]$Arguments) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$package\$Name" @Arguments
    Assert-That ($LASTEXITCODE -eq 0) "$Name $Arguments"
}

function Assert-Healthy {
    # The start waits for the port, so the first answer should already be good. This also checks the certificate.
    $response = Invoke-WebRequest "$address/healthz" -TimeoutSec 30
    Assert-That ($response.Content -eq 'Healthy') "$address/healthz answers over trusted HTTPS"
}

$certificate = New-SelfSignedCertificate -DnsName specops.test -CertStoreLocation Cert:\LocalMachine\My
$file = New-TemporaryFile
Export-Certificate -Cert $certificate -FilePath $file | Out-Null
Import-Certificate $file -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
Add-Content "$env:SystemRoot\System32\drivers\etc\hosts" "`n127.0.0.1 specops.test"

# The browser signs in as whoever is logged on, without a password. curl needs an account with one.
$admin = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$account = "$env:COMPUTERNAME\specops-tester"
$password = "Aa1!$([guid]::NewGuid().ToString('N').Substring(0, 16))"
New-LocalUser specops-tester -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null

try {
    # --- Install ---
    Invoke-Script Install-SpecOps.ps1 @('-HostName', 'specops.test', '-Port', '8443', '-WindowsAdmin', $admin)
    Assert-Healthy
    $service = Get-CimInstance Win32_Service -Filter "Name = 'SpecOps'"
    Assert-That ($service.StartName -eq 'NT SERVICE\SpecOps') 'the service has its own low-privilege account'
    $readers = (Get-Acl $data).Access.IdentityReference.Value | Sort-Object -Unique
    Assert-That (($readers -join ',') -eq 'BUILTIN\Administrators,NT AUTHORITY\SYSTEM,NT SERVICE\SpecOps') `
        "only administrators and the service can open the data folder ($($readers -join ', '))"

    # --- Sign in with Windows. There's no domain here, so that's NTLM: refused, until it's allowed. Windows only lets a
    # computer sign in to itself by its own names, hence localhost. ---
    $settings = Get-Content "$data\settings.json" -Raw | ConvertFrom-Json
    $settings.AllowedHosts = 'specops.test;localhost'
    $settings | ConvertTo-Json -Depth 10 | Set-Content "$data\settings.json"
    Restart-Service SpecOps
    Start-Sleep -Seconds 5
    $login = 'https://localhost:8443/account/windows-login'
    $refused = & curl.exe -sk --http1.1 --negotiate -u "${account}:$password" -o NUL -w '%{http_code} %{redirect_url}' $login
    Assert-That ($refused -match '^302 .*error=ntlm') "NTLM is refused by default ($refused)"

    $settings.Auth.Windows | Add-Member AllowNtlm $true
    $settings | ConvertTo-Json -Depth 10 | Set-Content "$data\settings.json"
    Restart-Service SpecOps
    Start-Sleep -Seconds 5
    dotnet run "$PSScriptRoot/SignInWithWindows.cs" -- https://localhost:8443 $admin
    Assert-That ($LASTEXITCODE -eq 0) 'the -WindowsAdmin account can sign in with Windows, as an administrator'

    # --- Run a script, as the installed service. Dev sign-in needs the Development environment. ---
    $environment = @('ASPNETCORE_ENVIRONMENT=Development', "SpecOps__ConfigFile=$data\specops.json")
    New-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Services\SpecOps -Name Environment -PropertyType MultiString `
        -Value $environment | Out-Null
    Restart-Service SpecOps
    $output = dotnet run "$PSScriptRoot/RunScript.cs" -- $address `
        '"account: $(whoami)"; "services: $((Get-Service).Count -gt 10)"; "wsman: $((Get-Command Test-WSMan).Name)"' |
        Out-String
    Write-Host $output
    Assert-That ($LASTEXITCODE -eq 0 -and $output -match 'account: nt service\\specops') 'scripts run as the service account'
    Assert-That ($output -match 'services: True' -and $output -match 'wsman: Test-WSMan') 'PowerShell modules are included'
    $keys = Get-ChildItem "$data\keys\*.xml" | Get-Content -Raw
    Assert-That ("$keys" -match 'DpapiXmlDecryptor' -and "$keys" -notmatch '<masterKey') 'Windows encrypts the key files'

    # --- Update ---
    $before = Get-Content "$data\settings.json" -Raw
    Invoke-Script Install-SpecOps.ps1 @()
    Assert-Healthy
    Assert-That ((Get-Content "$data\settings.json" -Raw) -eq $before) 'an update keeps the settings'
    Assert-That (Test-Path "$env:ProgramData\SpecOps-backup\specops.db") 'an update backs up the database'

    # --- Uninstall ---
    Invoke-Script Uninstall-SpecOps.ps1 @()
    Assert-That (-not (Get-Service SpecOps -ErrorAction SilentlyContinue)) 'the service is gone'
    Assert-That (-not (Test-Path "$env:ProgramFiles\SpecOps")) 'the app is gone'
    Assert-That (Test-Path "$data\specops.db") 'the data is kept'
}
catch {
    Get-Content "$data\logs\*.log" -Tail 40 -ErrorAction SilentlyContinue | Write-Host
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 2 } -MaxEvents 5 -ErrorAction SilentlyContinue |
        Format-List TimeCreated, ProviderName, Message | Out-String | Write-Host
    throw
}
