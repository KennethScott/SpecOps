# Running SpecOps on a Windows server

SpecOps runs as a Windows service and serves HTTPS itself. There's no IIS or .NET to install. Choose this over
[Docker](docker.md) when your scripts manage Windows computers: on a domain-joined server they can use PowerShell
remoting and the Windows admin modules directly.

You need 64-bit Windows Server 2019 or later (or Windows 10/11), a DNS name for SpecOps and a certificate for it.

## Install

1. **Certificate.** Get one for the name people will use, such as `specops.corp.local`, and put it in the computer's
   Personal store (`certlm.msc`), with its private key. A certificate from your internal CA (AD CS) is ideal, because
   domain-joined computers already trust it. Its subject must contain the name.
2. **Download** `SpecOps-<version>-win-x64.zip` from [Releases](https://github.com/KennethScott/SpecOps/releases).
   Right-click it > **Properties** > **Unblock**, then unzip it.
3. **Install**, in PowerShell as administrator, from the unzipped folder:

   ```powershell
   Set-ExecutionPolicy -Scope Process Bypass
   .\Install-SpecOps.ps1 -HostName specops.corp.local
   ```

4. **Sign-in.** Register SpecOps with your sign-in provider and fill in `C:\ProgramData\SpecOps\settings.json`. For
   Microsoft Entra ID, the redirect URI is `https://specops.corp.local/signin-microsoft`; the values are described in
   [Signing in the first time](docker.md#signing-in-the-first-time). Then:

   ```powershell
   Restart-Service SpecOps
   ```

5. Open `https://specops.corp.local`, sign in and copy your **sign-in ID** from the "waiting for approval" page. Put
   it in `Auth` > `BootstrapAdmins` in `settings.json`, restart the service and sign in again: you're an admin.

For another port, add `-Port 8443`. For a wildcard certificate, add `-CertificateSubject corp.local`.

| Where                           | What                                                                                     |
| ------------------------------- | ---------------------------------------------------------------------------------------- |
| `C:\Program Files\SpecOps`      | The app. Replaced by updates.                                                            |
| `C:\ProgramData\SpecOps`        | Settings, database, scripts, logs and keys. Only administrators and SpecOps can open it. |
| `C:\ProgramData\SpecOps-backup` | The data as it was before the last update, without logs and runs' output files.          |

`settings.json` takes any setting from [appsettings.json](../src/SpecOps.Web/appsettings.json). Python scripts need
Python 3 on the server, and Bash scripts need Git for Windows.

## Update

Unzip the new version and run its `.\Install-SpecOps.ps1` without parameters. It stops SpecOps, which cancels running
scripts, backs up the data, replaces the app and starts it again.

After **renewing the certificate**, run the script again as well: it lets SpecOps use the new private key.

## The account scripts run as

Scripts run as the service's account. By default that's `NT SERVICE\SpecOps`: it has few rights on the server, and on
the network it's the server's own computer account. To manage other computers, do one of these:

- **Use a stored credential.** Add a domain account under **Configure > Credentials**, and have scripts ask for it with
  a `[pscredential]` parameter. You can have different accounts for different scripts, such as one for workstations and
  one for servers. This is the simplest start.
- **Change the service's account**, ideally to a group managed service account (gMSA), whose password Windows looks
  after. In `services.msc`, open **SpecOps** > **Log On**, enter the account (`CORP\svc-specops$` with no password for
  a gMSA) and restart the service. Nothing else needs changing, but every script then has that account's rights.

Give accounts only the rights their scripts need. Don't use a Domain Admin: anyone who can edit a script could use it.

## Managing other computers

Scripts connect with PowerShell remoting (WinRM), which is built into Windows. It's on by default on Windows Server,
but **off on Windows 10 and 11**. To turn it on for workstations, make a Group Policy under **Computer Configuration >
Policies**:

1. **Administrative Templates > Windows Components > Windows Remote Management > WinRM Service > Allow remote server
   management through WinRM**: enabled, with `*` as the IPv4 filter.
2. **Windows Settings > Security Settings > System Services > Windows Remote Management**: Automatic.
3. **Windows Settings > Security Settings > Windows Defender Firewall > Inbound Rules**: allow the predefined
   **Windows Remote Management** rule for the Domain profile, and set its **Remote IP address** to the SpecOps server.

The account must be an administrator of the target computers. Group Policy can add it to their local Administrators
group (**Preferences > Control Panel Settings > Local Users and Groups**).

The **Remote computers** samples are a starting point: **Check a computer**, **Computer info** and **Restart a
service**. A script of your own can be this short:

```powershell
param(
    [Parameter(Mandatory)][string]$ComputerName,
    [Parameter(Mandatory)][pscredential]$Account
)
Invoke-Command -ComputerName $ComputerName -Credential $Account -ErrorAction Stop {
    Restart-Service Spooler -PassThru
}
```

- Use the computer's name, not its IP address: Windows can only check who it's talking to by name.
- A computer that's off, or away from the network and VPN, can't be reached.
- From inside `Invoke-Command`, a script can't go on to a third computer, such as a file share. Do that part from the
  SpecOps server instead.

## Backups

Back up `C:\ProgramData\SpecOps` with the service stopped. Windows encrypts the keys in it for this server, so stored
credentials can't be read from a copy. That also means that **after restoring to a different server, stored
credentials have to be entered again**; everything else carries over.

## Uninstall

`.\Uninstall-SpecOps.ps1` removes the service and the app, and keeps the data.

## If it doesn't start

Look in `C:\ProgramData\SpecOps\logs`, and in Event Viewer under **Windows Logs > Application** for errors from ".NET
Runtime". A mistake in `settings.json` is the usual cause.
