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
   .\Install-SpecOps.ps1 -HostName specops.corp.local -WindowsAdmin CORP\yourname
   ```

   `-WindowsAdmin` lets people sign in with their Windows accounts, and makes you the first administrator. It needs a
   domain; see [Windows sign-in](#windows-sign-in). To use Entra ID, Google or another provider instead, leave it out
   and follow [Other sign-in providers](#other-sign-in-providers).

4. Open `https://specops.corp.local` and choose **Continue with Windows**.

For another port, add `-Port 8443`. For a wildcard certificate, add `-CertificateSubject corp.local`.

| Where                           | What                                                                                     |
| ------------------------------- | ---------------------------------------------------------------------------------------- |
| `C:\Program Files\SpecOps`      | The app. Replaced by updates.                                                            |
| `C:\ProgramData\SpecOps`        | Settings, database, scripts, logs and keys. Only administrators and SpecOps can open it. |
| `C:\ProgramData\SpecOps-backup` | The data as it was before the last update, without logs and runs' output files.          |

`settings.json` takes any setting from [appsettings.json](../src/SpecOps.Web/appsettings.json). Python scripts need
Python 3 on the server, and Bash scripts need Git for Windows.

## Windows sign-in

People choose **Continue with Windows** and are signed in as whoever they're logged on to Windows as. Someone new waits
for an administrator's approval, unless a policy names one of their groups.

**Groups.** In **Configure > Policies**, write AD groups as `CORP\Help Desk`. Members can then sign in and run that
policy's scripts straight away. Groups are read when someone signs in, so changes count from their next sign-in.

**What it needs:**

- **The server's name in AD.** If people use a name other than the server's own, a domain administrator has to register
  it, once: `setspn -S HTTP/specops.corp.local SERVERNAME`. If you change the account the service runs as, register the
  name to that account instead (`setspn -S HTTP/specops.corp.local CORP\svc-specops$`), after removing the old one with
  `setspn -D`.
- **Browsers that trust the site.** Otherwise people are asked for their Windows user name and password. In Group
  Policy, add `https://specops.corp.local` to the **Local intranet** zone (**Windows Components > Internet Explorer >
  Internet Control Panel > Security Page > Site to Zone Assignment List**, value `1`); Edge and Chrome use that too.

**"Windows couldn't confirm your account with Kerberos"** usually means the `setspn` step is missing, the address was an
IP address, or the computer isn't in the domain. Windows then falls back to NTLM, which SpecOps refuses because an
attacker inside the network can relay it to sign in as someone else. If you have no domain and accept that risk, set
`"AllowNtlm": true`.

To turn it on for an existing installation, set this in `C:\ProgramData\SpecOps\settings.json` and restart the service:

```json
"Auth": {
  "BootstrapAdmins": ["CORP\\yourname"],
  "Windows": { "Enabled": true }
}
```

Signing in with Windows only says who someone is. Scripts still run as [the service's
account](#the-account-scripts-run-as), or with a stored credential.

## Other sign-in providers

You can use these instead of Windows sign-in, or alongside it.

1. Register SpecOps with your provider and fill in `C:\ProgramData\SpecOps\settings.json`. For Microsoft Entra ID, the
   redirect URI is `https://specops.corp.local/signin-microsoft`; the values are described in [Signing in the first
   time](docker.md#signing-in-the-first-time).
2. Run `Restart-Service SpecOps`, sign in, and copy your **sign-in ID** from the "waiting for approval" page.
3. Put it in `Auth` > `BootstrapAdmins` in `settings.json`, restart the service and sign in again: you're an admin.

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
