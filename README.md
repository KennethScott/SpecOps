# SpecOps

### Tactical Scripting

<img src="docs/images/banner.png" width="800">
<br/><br/>

SpecOps is a web app that hosts your **PowerShell 7**, **Python 3** and **Bash** scripts so other people, especially non-technical staff, can run
them safely. Admins add a script, describe its parameters, and decide who can run it. Users pick the script, fill in a
generated form, and watch the output live.

It runs on Linux (Docker) and Windows. It's built with .NET 11, Blazor and Tailwind, uses Microsoft Entra ID, Google,
any OpenID Connect provider or (on Windows servers) Windows accounts for sign-in, and keeps its data in SQLite.

> This is v2, a rebuild of the original app, currently in **beta**: please
> [report problems](https://github.com/KennethScott/SpecOps/issues). The v1 app (.NET 7, Windows and Active Directory only) is still
> available as [v1.2.2](https://github.com/KennethScott/SpecOps/releases/tag/V1.2.2).

## Features

- **Forms generated from parameters:** text, text area, number, range slider, date, time, date and time, email,
  password, drop-down, checkbox and stored credential, with required fields, min/max, regex patterns and suggestions.
  Drop-downs are searchable, can allow picking several choices, and can get their choices from a script that runs when
  the form opens (servers, groups, mailboxes).
- **Favorites and recently used scripts:** star the scripts you use most, and they're at the top of the page with the
  last few you ran.
- **Live output:** every PowerShell stream (output, errors, warnings, information, verbose, debug, progress) streams
  to the browser as it happens, and Python and Bash scripts get the same streams through a small helper. Refreshing the page or reconnecting loses nothing, and runs can be cancelled.
- **Results:** objects a script outputs are also shown as sortable, filterable tables and can be exported to CSV or JSON.
- **Schedules:** run a script every night, every Monday or on any cron schedule, and get a Teams, Slack or email alert
  when it fails.
- **API:** let another system, such as a ticketing system, start the scripts you choose and read the results.
- **Output files:** files a script writes to its run's output folder (a CSV report, a log bundle) can be downloaded
  from the run page, one at a time or all together as a zip.
- **Run history:** every run (who, when, parameters, status, output and results) is kept in the database, 90 days
  by default. Filter it to find, say, last night's failures.
- **Access control:** policies map roles and identity-provider groups to script categories. New users wait for an
  admin's approval unless their email domain is auto-approved.
- **Admin pages in the browser:** scripts, parameters, `.ps1`, `.py` and `.sh` code (Monaco editor), script file uploads,
  categories, policies, runspace profiles and credentials. Includes JSON import/export and version history with restore.
- **Script history:** every change to a script file is kept, with who made it. Compare versions side by side and restore
  any of them, even after the file was deleted.
- **Credential vault:** service-account passwords are stored encrypted, and scripts receive them as a `PSCredential`.
- **Terminal:** admins can run ad-hoc PowerShell, Python or Bash on the server. Every command is logged in full.
- **Audit log, log viewer and user management:** all in the app.
- **Script worker:** scripts run in a separate process, so a misbehaving script can't take the web app down.

## Screenshots

<p align="center">
  <img src="docs/images/run-output.png" width="800" alt="The Demo script's generated form and its live output">
  <br><sub>A script running: its generated form and every output stream, live.</sub>
</p>

<table>
  <tr>
    <td align="center" width="50%">
      <a href="docs/images/drop-down.png"><img src="docs/images/drop-down.png" alt="Picking processes from a searchable multi-select filled by a script"></a>
      <br><sub>A searchable drop-down filled by a script, with several choices picked</sub>
    </td>
    <td align="center" width="50%">
      <a href="docs/images/scripts.png"><img src="docs/images/scripts.png" alt="The scripts list"></a>
      <br><sub>The scripts each user can run, by category</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <a href="docs/images/script-editor.png"><img src="docs/images/script-editor.png" alt="Editing a Python script"></a>
      <br><sub>Editing a script's code in the browser</sub>
    </td>
    <td align="center" width="50%">
      <a href="docs/images/script-history.png"><img src="docs/images/script-history.png" alt="Comparing two versions of a script"></a>
      <br><sub>Every version of a script, to compare and restore</sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <a href="docs/images/schedules.png"><img src="docs/images/schedules.png" alt="The schedules list"></a>
      <br><sub>Scripts that run on a schedule</sub>
    </td>
    <td align="center" width="50%">
      <a href="docs/images/terminal.png"><img src="docs/images/terminal.png" alt="Running Bash in the Terminal"></a>
      <br><sub>Ad-hoc PowerShell, Python or Bash in the Terminal</sub>
    </td>
  </tr>
</table>

## Getting started

### Docker (recommended)

The image is on Docker Hub as [`kman0/specops`](https://hub.docker.com/r/kman0/specops), for amd64 and arm64.
`latest` is the newest build of `master`. You don't need to clone this repository:

```bash
curl -o .env https://raw.githubusercontent.com/KennethScott/SpecOps/master/.env.example
# Edit .env: uncomment a sign-in provider (Microsoft Entra ID, Google or OIDC) and set yourself as admin.
docker run -d --name specops --restart unless-stopped -p 8080:8080 -v specops-data:/data --env-file .env kman0/specops
```

Then open http://localhost:8080. On your own machine `localhost` works without HTTPS, because sign-in providers
accept localhost redirects. For a server, people need HTTPS: [compose.caddy.yaml](compose.caddy.yaml) adds it with
automatic certificates. Everything SpecOps keeps is in the `specops-data` volume, starter scripts included.

To update: `docker pull kman0/specops`, then remove and re-run the container. Your data stays in the volume.

Prefer Docker Compose? Clone the repository, `cp .env.example .env`, fill it in, and run `docker compose up -d`.

[docs/docker.md](docs/docker.md) covers sign-in, HTTPS (Caddy, your own certificates, or an existing proxy), adding
scripts, PowerShell modules and Python packages, backups, and reaching Active Directory through a Windows jump host.

### Windows server

The better choice when your scripts manage Windows computers, such as for a help desk. SpecOps installs as a Windows
service with HTTPS built in: download the zip from [Releases](https://github.com/KennethScott/SpecOps/releases) and
run its install script. [docs/windows.md](docs/windows.md) covers that, updates, service accounts and running scripts
on other computers.

### Develop

You need the .NET 11 SDK and Node.js 22+ (for the Tailwind and editor builds), plus Python 3 for Python scripts. Bash scripts on Windows use Git Bash.

```bash
dotnet run --project src/SpecOps.Web --launch-profile http
```

Open http://localhost:5065 and choose **Sign in as dev user** (Development only). The first start imports the sample
scripts in [samples/specops.json](samples/specops.json) (code in [samples/scripts](samples/scripts)); after that,
manage them under **Configure**.

Tests: `dotnet test` runs the unit, component and browser tests (see [docs/testing.md](docs/testing.md)). If you're
restyling, run `npm run watch:css` in `src/SpecOps.Web`.

## Signing in and users

Sign-in providers go under `Auth:Providers` in [appsettings.json](src/SpecOps.Web/appsettings.json). Providers without
a `ClientId` are ignored. Keep secrets in user-secrets or environment variables (for example
`Auth__Providers__Microsoft__ClientSecret`), never in the file.

| Setting                        | What it does                                                                                         |
| ------------------------------ | ---------------------------------------------------------------------------------------------------- |
| `Auth:BootstrapAdmins`         | People who get the Admin role when they sign in (first admin, lockout recovery).                     |
| `Auth:AutoApproveEmailDomains` | New users with a verified email in these domains skip the approval queue.                            |
| `AllowedTenantIds` (Entra)     | Only accept sign-ins from your tenant. Strongly recommended.                                         |
| `GroupsClaim`                  | The claim that carries group IDs, for policies that grant access by group.                           |
| `Auth:Windows`                 | **Continue with Windows**, on a server in an AD domain ([details](docs/windows.md#windows-sign-in)). |
| `Auth:DevSignIn`               | Adds **Sign in as dev user**. Development only; set in `appsettings.Development.json`.               |

Everyone else lands on a "waiting for approval" page. Admins approve people, assign roles and remove users on the
**Users** page.

## Configuration

SpecOps keeps everything in its data directory (`data` next to the app, `/data` in Docker): the database, logs,
Data Protection keys, `specops.json`, the scripts folder and runs' output files (`runs`). **Back up the whole
folder.**

Scripts, categories, policies, runspace profiles, schedules, credentials and runner settings live in the database, and admins
manage them under **Configure**. Every change is validated before it's saved, recorded in version history and applied
without a restart. On first start, SpecOps imports them from `specops.json`. After that the file only supplies
`ScriptsRoot`. You can import a `specops.json` again at any time under **Configure > Import & history**.

Script code stays in files in the scripts folder, and the database keeps every version of them. Open **History** on a script
or under **Configure > Script files** to compare versions or restore one. A restored file is exactly as it was, so signed
scripts stay signed. Files changed directly on the server get a version too, when someone next opens their history or
changes them in SpecOps. A script's form fields are part of the configuration, so those are restored under **Import &
history**.

Invalid `specops.json` or `Auth` settings stop the app at startup with a list of problems.

### Scripts

| Field             | Meaning                                                                                                       |
| ----------------- | ------------------------------------------------------------------------------------------------------------- |
| `Id`              | Unique id, used in the script's URL (`/scripts/{Id}`).                                                        |
| `Name`, `Summary` | What users see.                                                                                               |
| `CategoryId`      | The category the script belongs to; policies grant access by category.                                        |
| `Path`            | The `.ps1`, `.py` or `.sh` file, relative to `ScriptsRoot` (or absolute). The extension picks the language.   |
| `Parameters`      | The form fields (below).                                                                                      |
| `RunspaceProfile` | A warm runspace pool to run in (PowerShell only). Without one, every run gets a fresh, isolated runspace.     |
| `Platforms`       | `Windows`, `Linux` and/or `MacOS` (default: any). Scripts that can't run on this host are shown but disabled. |
| `TimeoutMinutes`  | Overrides `Runner:DefaultTimeout`.                                                                            |

### Parameters

For PowerShell, each parameter's `Name` must match the script's `param()` block; admins can also create the parameter
list from that block in the editor. Python scripts read them as `params.Name`, and Bash scripts as `$PARAM_Name`.

| Field                                 | Meaning                                                                                                                       |
| ------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------- |
| `Type`                                | `Text`, `TextArea`, `Number`, `Range`, `Date`, `Time`, `DateTime`, `Email`, `Password`, `Select`, `Checkbox` or `Credential`. |
| `Label`, `Description`, `Placeholder` | How the field is presented.                                                                                                   |
| `Required`, `Default`                 | Whether a value is needed, and the initial value.                                                                             |
| `Min`, `Max`, `Step`                  | For `Number` and `Range`. For a `Select` with `Multiple`, the fewest and most choices to pick.                                |
| `Pattern`                             | A regex the whole value must match (text-like types).                                                                         |
| `Options`                             | Choices for `Select` (`Value` and `Label`); for `Credential`, the stored credentials allowed.                                 |
| `ChoicesFrom`                         | For `Select`, instead of `Options`: a script that lists the choices (see [Choices from a script](#choices-from-a-script)).    |
| `Multiple`                            | For `Select`: pick any number of the choices (see [Picking several](#picking-several)).                                       |
| `Suggestions`                         | Values suggested as you type in free-text fields.                                                                             |
| `Sensitive`                           | Never log or store the value (always on for `Password`).                                                                      |

Values are validated on the server and passed to the script with their proper types: `Number` as `int` or `double`,
`Date` and `DateTime` as `DateTime`, `Time` as `TimeSpan`, `Checkbox` as `bool` (it works with `[switch]`), and
`Credential` as `PSCredential`. Python gets the equivalents: `int` or `float`, `datetime`, `time` (or `timedelta`),
`bool`, and a credential with `.username` and `.password`. Bash gets text: see [Bash scripts](#bash-scripts).

A `Select` is a searchable list: type to filter by label or value, use the arrow keys and Enter to pick, and Esc to
close. Long lists show the first 100 matches until you type more.

### Picking several

With `"Multiple": true`, users can pick any number of a `Select`'s choices (fixed `Options` or from `ChoicesFrom`).
They show as chips, and the list has **Select all** and **Clear**. `Min` and `Max` set how many must be picked, and
`Default` lists the initially chosen values one per line. Each choice is checked on the server.

| Language   | The script gets                                                      |
| ---------- | -------------------------------------------------------------------- |
| PowerShell | A string array: declare `[string[]]$Name`.                           |
| Python     | A list of strings: `for server in params.Servers:`.                  |
| Bash       | The choices one per line: `mapfile -t servers <<< "$PARAM_Servers"`. |

In PowerShell, `[ValidateSet(...)][string[]]$Name` becomes a multi-select when you create the parameters from the
`param()` block, and `[ValidateCount(1, 3)]` sets `Min` and `Max`. Run history shows the choices separated by commas.

### Choices from a script

A `Select` with `ChoicesFrom` gets its choices from a script (a path in the scripts folder, in any of the three
languages) that runs when the form opens. Each line it outputs is a choice: the value, or the value, a tab and a
label. Objects with a `Value` property (and optionally `Label`) work too, including Python `result()` rows.

```json
{ "Name": "Server", "Type": "Select", "Required": true, "ChoicesFrom": "ListServers.ps1" }
```

```powershell
# ListServers.ps1
Get-ADComputer -Filter 'OperatingSystem -like "*Server*"' | Sort-Object Name |
    ForEach-Object { [pscustomobject]@{ Value = $_.Name; Label = "$($_.Name) ($($_.Description))" } }
```

```bash
# list-slots.sh
echo "blue"
printf 'green\tGreen (live)\n'
```

The script gets the run context (`$SpecOps.User` and so on) but no parameters. PowerShell choices scripts use the
script's runspace profile, so they have the same modules. The drop-down shows "Loading…" while the script runs; if
the script fails or takes longer than 15 seconds, the field shows the error with **Retry**. Each user's list is reused
for 60 seconds, and the button next to the field lists the choices again. Both times are under **Configure >
Settings**. The server checks a submitted value against the list, so only a listed choice can be run with.
Choices scripts aren't runs: they're not in run history, and they don't count against a user's run limits. See
[samples/scripts/ListProcesses.ps1](samples/scripts/ListProcesses.ps1).

### Policies

A policy grants **categories** (or `*` for all) to **roles** (assigned on the Users page) and/or **groups** (from the
sign-in provider: Entra group object IDs, or `CORP\Help Desk` with Windows sign-in). Users only see
the scripts they're allowed to run. Members of the built-in **Admin** role can run everything and use the Configure, Terminal, Users, Logs and Audit pages.

### Runspace profiles

These are optional warm runspace pools, which make scripts start faster, especially ones that import large modules.
Each profile has `MinRunspaces`, `MaxRunspaces`, `Modules` to import and an optional `ExecutionPolicy` (Windows). Each
runspace is reset between runs, so variables, functions, aliases, modules and drives don't carry over. Environment
variables are process-wide and are not reset.

### Credentials

Admins store service accounts under **Configure > Credentials** instead of putting passwords in scripts.

- A script declares `[pscredential]$Account`, and its `Credential` parameter lists which stored credentials it may
  use. With just one, users aren't asked to choose.
- Passwords are encrypted with the app's Data Protection keys (`data/keys`) and are never shown again after saving.
- Passwords never appear in logs, run history or the audit log; runs show the account's user name.

Back up `data/keys` together with the database. Without the keys, stored passwords can't be decrypted and must be
entered again.

### Schedules

Admins can have a script run by itself, with saved parameter values: use **Schedule** on its page, or **Configure >
Schedules**. Pick a time in any time zone (daylight saving is taken care of), or write a cron expression. The list shows
each schedule's next run and how the last one went, with a link to all its runs, and **Run now** tries it out.

- Its runs are in run history as `Schedule: <name>`, where admins can see them. Scripts see that name
  as the user, too.
- A schedule can use any script, whoever set it up.
- If the previous run is still going, the new one is skipped.
- Schedules only run while SpecOps does. For each one you choose whether a time it missed is made up, once, when
  SpecOps starts again.
- Passwords and other sensitive values can't be saved in a schedule. Use a stored credential.

**Alerts:** when a scheduled run fails, finishes with errors or can't start, SpecOps can tell someone. Set this up in
the server's settings (environment variables, or `settings.json` on Windows), then use **Send a test alert** on the
Schedules page:

```json
"Alerts": {
  "SiteUrl": "https://specops.contoso.com",
  "WebhookUrl": "https://hooks.slack.com/services/...",
  "Email": { "Host": "smtp.contoso.com", "From": "specops@contoso.com", "To": ["servicedesk@contoso.com"] }
}
```

Either one is enough. `WebhookUrl` can be a Slack or Teams incoming webhook, or any address that accepts a JSON POST.
For a mail server that needs signing in, add `Port`, `UseTls`, `UserName` and `Password`. Alerts include the first few
error messages, so make sure scripts don't put secrets in them.

### API keys

Another system can start scripts with a key from **Configure > API keys**. Each key only runs the scripts chosen for it.
[docs/api.md](docs/api.md) has the calls and a PowerShell example.

### Runner settings

Admins change these under **Configure > Settings**. They're part of the configuration, so they're in version history
and in exports, and importing a file that has a `Runner` section replaces them. (Databases created before these moved
into the app keep using `SpecOps:Runner` from `specops.json` until an admin saves the Settings page.)

| Setting                   | Default      | Meaning                                                   |
| ------------------------- | ------------ | --------------------------------------------------------- |
| `MaxConcurrentRuns`       | 10           | Scripts running at once; further runs queue.              |
| `DefaultTimeout`          | 30 minutes   | Time limit for a run when the script doesn't set one.     |
| `MaxActiveRunsPerUser`    | 5            | Runs one user can have queued or running.                 |
| `MaxRunsPerMinutePerUser` | 20           | Runs one user can start per minute.                       |
| `HistoryRetention`        | 90 days      | How long run history is kept.                             |
| `MaxOutputRecords`        | 50,000       | Output lines kept per run.                                |
| `MaxResultRows`           | 10,000       | Objects kept per run for the Results view and export.     |
| `MaxOutputFilesMegabytes` | 100          | Output files a run can keep, in total.                    |
| `ChoicesTimeoutSeconds`   | 15           | Time limit for a script that lists a drop-down's choices. |
| `ChoicesCacheSeconds`     | 60           | How long each user's listed choices are reused.           |
| `OutputWidth`             | 160          | Console width used to format tables and lists.            |
| `ExecutionPolicy`         | RemoteSigned | PowerShell execution policy (Windows).                    |
| `Python`                  | `python3`    | The Python interpreter (`python` on Windows).             |
| `Bash`                    | `bash`       | The bash for `.sh` scripts (Git Bash on Windows).         |

## Writing scripts

Write ordinary PowerShell with a `param()` block (`[CmdletBinding()]` is fine). `$PSScriptRoot` works, so scripts can
load files next to them. Each stream is shown in its own style:

| PowerShell                                | Shown as    |
| ----------------------------------------- | ----------- |
| `Write-Output` (or just emitting objects) | Output      |
| `Write-Host`, `Write-Information`         | Information |
| `Write-Warning`                           | Warning     |
| `Write-Error`, exceptions                 | Error       |
| `Write-Verbose`                           | Verbose     |
| `Write-Debug`                             | Debug       |
| `Write-Progress`                          | Progress    |

SpecOps's own messages (starting, finished, cancelled) are shown as **System**.

Objects are formatted as they would be in a console, and are also captured as rows for the **Results** view and
export.

Every run's status follows from how the script ends. A terminating error fails the run, and non-terminating errors
finish it as "completed with errors".

Each script also gets a `$SpecOps` variable describing the run:

| Property              | Value                              |
| --------------------- | ---------------------------------- |
| `$SpecOps.RunId`      | The run's id (also in its URL).    |
| `$SpecOps.ScriptId`   | The script's id.                   |
| `$SpecOps.ScriptName` | The script's name.                 |
| `$SpecOps.User`       | Who started the run.               |
| `$SpecOps.ClientIp`   | The address they started it from.  |
| `$SpecOps.OutputPath` | The run's folder for output files. |

See [samples/scripts/Demo.ps1](samples/scripts/Demo.ps1) for every parameter type and output stream.

### Output files

Every run gets an empty output folder: `$SpecOps.OutputPath` in PowerShell, `context.output_dir` in Python and
`$SPECOPS_OUTPUT_DIR` in Bash. Whatever the script writes there, subfolders included, shows on the run page's
**Files** tab while the run is going and afterwards. Each file has a **Download** button, and **Download all** zips
them.

```powershell
Get-ADUser -Filter * | Export-Csv (Join-Path $SpecOps.OutputPath 'users.csv')
```

Files can be downloaded by the person who started the run and admins, always as a download (never opened in the
browser), and every download is audited. They're kept with the run and deleted with it, by retention or by an admin.
A run's files are limited to 100 MB in total (**Configure > Settings**); files past the limit are removed when the
run finishes, with a warning.

### Python scripts

A `.py` script runs as `python -u script.py` in its own process, in the script's folder. The `specops` module (always
importable) gives it the parameters, the run context and SpecOps's other streams:

```python
from specops import params, context, warning, error, progress, result

print(f"Resetting {params.UserName} for {context.user}")   # Output
warning("Account was locked")                              # also information, verbose, debug
progress("Resetting", "step 1 of 2", 50)
result([{"Name": params.UserName, "Locked": False}])        # rows for Results and export
```

| Python                                               | Shown as                                           |
| ---------------------------------------------------- | -------------------------------------------------- |
| `print()`, anything on stdout                        | Output                                             |
| stderr, including `logging` and tracebacks           | Information                                        |
| `warning()`, `verbose()`, `debug()`, `information()` | Their stream                                       |
| `error()`                                            | Error; the run finishes as "completed with errors" |
| `progress(activity, status, percent)`                | Progress                                           |
| `result(rows, type_name)`                            | Results (one table per `type_name`)                |

`context` has `run_id`, `script_id`, `script_name`, `user`, `client_ip` and `output_dir` (see
[Output files](#output-files)). A non-zero exit code, including an uncaught
exception, fails the run. Cancelling or timing out kills the process and anything it started. Packages come from the
interpreter's environment (in Docker, see [docs/docker.md](docs/docker.md#python-packages)). See
[samples/scripts/Demo.py](samples/scripts/Demo.py).

### Bash scripts

A `.sh` script runs as `bash script.sh` in its own process, in the script's folder. Parameters arrive as environment
variables named `PARAM_<Name>`, never as part of the command line, so a value like `$(rm -rf /)` is just text. Quote
them (`"$PARAM_Name"`) as you would any variable. `source specops.sh` (always on the `PATH`) adds SpecOps's other
streams:

```bash
set -euo pipefail
source specops.sh

echo "Resetting $PARAM_UserName for $SPECOPS_USER"   # Output
warning "Account was locked"                         # also information, verbose, debug
progress "Resetting" "step 1 of 2" 50
result Name "$PARAM_UserName" Locked false           # a row for Results and export
result "$(jq -c '.[0]' accounts.json)"               # ... or one JSON object per call
```

| Bash                                         | Shown as                                           |
| -------------------------------------------- | -------------------------------------------------- |
| `echo`, anything on stdout                   | Output                                             |
| stderr                                       | Information                                        |
| `warning`, `verbose`, `debug`, `information` | Their stream                                       |
| `error`                                      | Error; the run finishes as "completed with errors" |
| `progress ACTIVITY [STATUS] [PERCENT]`       | Progress                                           |
| `result [--type TYPE] NAME VALUE...`         | Results (one table per type)                       |

Every value is text: numbers as `42` or `0.5`, checkboxes as `true` or `false`, dates as `2026-12-20` and date-times
as `2026-12-20T14:30:00`, times as `14:30:00`, and a multi-select's choices one per line. Optional parameters left empty aren't set, so use `${PARAM_Name-}`
with `set -u`. A credential parameter sets `PARAM_<Name>_USERNAME` and `PARAM_<Name>_PASSWORD` (and `PARAM_<Name>`
to the user name). The run context is in `SPECOPS_USER`, `SPECOPS_CLIENT_IP`, `SPECOPS_RUN_ID`, `SPECOPS_SCRIPT_ID`,
`SPECOPS_SCRIPT_NAME` and `SPECOPS_OUTPUT_DIR` (see [Output files](#output-files)).

A non-zero exit code fails the run; cancelling or timing out kills the script and anything it started. Scripts saved
from the editor get Unix line endings. Uploads are stored as they are, so save them with LF line endings: bash
reads a Windows line ending as part of the command. On Windows, SpecOps uses Git Bash; set the Bash interpreter
under **Configure > Settings** to use another. It never uses System32's `bash.exe`, which runs scripts in WSL. See
[samples/scripts/Demo.sh](samples/scripts/Demo.sh).

## Runs and history

The **Runs** page lists your runs; admins see everyone's. Each run has its own page (`/runs/{id}`) with its
parameters, output, results and output files, live while it runs and from history afterwards. Only the person who
started a run and admins can open it.

Filter the list by status, script and age. Admins can also filter by person or ticket number, and by how runs were
started: by a person, a schedule or the API. The top of the page shows how many runs are in progress and how many failed
in the last 24 hours; click either to list them. A filtered list has its own address to bookmark or share (without the
person or ticket).

Finished runs are deleted automatically after the history retention period (**Configure > Settings**, 90 days by
default). Admins can also delete a run from its page, or
clear history from the Runs page (runs older than 90, 30 or 7 days, or every finished run). Queued and running runs are
never deleted, and deletions are recorded in the audit log.

## Terminal

Admins can run ad-hoc PowerShell, Python or Bash on the server from the **Terminal** page (Ctrl+Enter runs it). Every command is
written to the log and the audit log in full. Give the Admin role carefully: the Terminal can do anything the
SpecOps account can.

## Logs and audit

- **Logs:** daily log files are written to `data/logs` and kept for 30 days (`SpecOps:LogRetentionDays`). Admins can
  view and download them on the **Logs** page.
- **Audit:** the **Audit** page records sign-ins, approvals and role changes, script and Terminal runs,
  cancellations, run deletions, output file downloads, configuration and script file changes, credential and API key
  changes and log downloads.

## How scripts run

Scripts run in a separate **script worker** process, not in the web app. A script that crashes the process (for
example `[Environment]::Exit()` or a faulty native module), or leaks memory, fails only the runs active in that worker.
The web app keeps going, and the next run starts a new worker.

Python and Bash scripts are started by the worker as their own processes, so they're isolated from it as well.

The worker is the same app started with `--script-worker`, under the same account and environment, so scripts can
reach exactly what the SpecOps account can. Its log goes into the web app's log, and it exits when the web app stops.

**Run one instance.** Active runs live in the app's memory and the default database is SQLite, so SpecOps isn't
designed to run behind a load balancer with several instances.

## Credits

Thank you to [@keithbabinec](https://github.com/keithbabinec) for his work with hosted runspaces in his
[PowerShellHostedRunspaceStarterKits](https://github.com/keithbabinec/PowerShellHostedRunspaceStarterkits) project.
