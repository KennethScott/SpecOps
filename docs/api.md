# API

Other systems, such as a ticketing system, can start scripts and read the results. That's all the API does: it can't
change scripts, users or settings, and it can't use the Terminal.

## Create a key

The API is off until an admin adds a key under **Configure > API keys**.

- **Give each system its own key**, named after it ("ServiceNow"). Its runs show that name, and you can turn one off
  without affecting the others. Keys belong to systems, not people, so they keep working when someone leaves.
- **Choose its scripts.** It can't run or see any others, and scripts you add later aren't included.
- **Copy the key when it's shown.** SpecOps only keeps a hash of it, so it can't be shown again.
- **Keys expire**, after a year at most. **Replace** gives a system a new key and keeps its settings; the old one stops
  working at once.
- **Allowed addresses** limits where a key works from. If SpecOps is behind a proxy, set `Proxy:KnownProxies` first (see
  [docker.md](docker.md#other-options)), or every caller has the proxy's address.

Treat a key like a password. Whoever has it can do whatever its scripts can do, including with the stored credentials
they use, so only choose the scripts that system needs.

## Example

Start a script, wait for it to finish and read the results, in PowerShell:

```powershell
$specops = 'https://specops.contoso.com/api'
$headers = @{ Authorization = "Bearer $env:SPECOPS_API_KEY" }

$body = @{
    parameters  = @{ ComputerName = 'PC-0142'; ServiceName = 'Spooler' }
    requestedBy = 'jsmith'
    reference   = 'INC0012345'
} | ConvertTo-Json

$run = Invoke-RestMethod "$specops/scripts/restart-remote-service/runs" -Method Post -Headers $headers `
    -ContentType 'application/json' -Body $body

while (-not $run.finished) {
    Start-Sleep -Seconds 2
    $run = Invoke-RestMethod "$specops/runs/$($run.id)" -Headers $headers
}

$run.status
(Invoke-RestMethod "$specops/runs/$($run.id)/output" -Headers $headers).text
```

## Calls

Send the key with every call, over HTTPS: `Authorization: Bearer <key>`.

| Call                          | What it does                                                                  |
| ----------------------------- | ----------------------------------------------------------------------------- |
| `GET /api/scripts`            | The scripts this key can run, with their parameters.                          |
| `POST /api/scripts/{id}/runs` | Starts a script. Answers `202` at once, with the run.                         |
| `GET /api/runs`               | This key's last 100 runs, newest first.                                       |
| `GET /api/runs/{id}`          | One run: status, parameters, error and warning counts, and its output files.  |
| `GET /api/runs/{id}/output`   | The output lines so far. `?after={sequence}` returns only the lines after it. |
| `GET /api/runs/{id}/results`  | The objects the script output. All values are text.                           |
| `GET /api/runs/{id}/files/…`  | Downloads an output file, by its `path` in the run.                           |
| `POST /api/runs/{id}/cancel`  | Cancels a run that hasn't finished.                                           |

A key only sees the runs it started. `finished` turns true when a run ends; `status` is then `Succeeded`,
`CompletedWithErrors`, `Failed`, `Cancelled`, `TimedOut` or `Interrupted` (SpecOps stopped while it ran).

### Starting a script

Everything in the body is optional:

- **`parameters`:** values by parameter name. They're checked like the form's. A parameter you leave out gets its
  default; send `null` to leave it blank. For a drop-down that allows several choices, send a list. Dates are
  `yyyy-MM-dd`.
- **`requestedBy`:** who it's for. It's shown with the run and in the audit log ("API: ServiceNow, for jsmith"), but
  SpecOps can't check it, so it never decides what's allowed.
- **`reference`:** your own reference, such as a ticket number.

### Errors

Errors are JSON, with the reason in `detail`. When parameters are wrong, `errors` says what's wrong with each one.

| Status | Meaning                                                                                                 |
| ------ | ------------------------------------------------------------------------------------------------------- |
| `400`  | Something in the body is wrong.                                                                         |
| `401`  | The key is missing, wrong, expired, turned off or used from another address, or wasn't sent over HTTPS. |
| `404`  | No such script or run, or this key can't use it.                                                        |
| `409`  | The script can't run on this server, or the run to cancel has already finished.                         |
| `429`  | Too many calls or runs. Wait a little and try again (see `Retry-After`, if there is one).               |

A key can make 300 calls a minute. Starting runs has the same limits as for a person: 5 at once and 20 a minute, unless
you changed `SpecOps:Runner`.
