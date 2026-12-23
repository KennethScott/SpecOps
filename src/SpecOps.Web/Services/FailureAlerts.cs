using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;

namespace SpecOps.Web.Services;

/// <summary>
/// Where alerts about failed scheduled runs go: the "Alerts" section of this server's settings (not the catalog, which
/// admins export and share: a webhook's address is a secret).
/// </summary>
public sealed class AlertSettings
{
    public const string SectionName = "Alerts";

    /// <summary>SpecOps's address, e.g. https://specops.contoso.com, so alerts can link to the run.</summary>
    public Uri? SiteUrl { get; set; }

    /// <summary>A Teams or Slack incoming webhook, or any address that accepts a JSON POST.</summary>
    public Uri? WebhookUrl { get; set; }

    public AlertEmailSettings Email { get; set; } = new();

    public bool IsConfigured => WebhookUrl is not null || Email.IsConfigured;
}

public sealed class AlertEmailSettings
{
    /// <summary>The mail server.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 25;

    /// <summary>Use STARTTLS (usually with port 587).</summary>
    public bool UseTls { get; set; }

    public string? UserName { get; set; }

    public string? Password { get; set; }

    public string? From { get; set; }

    public IList<string> To { get; init; } = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From) && To.Count > 0;
}

public sealed record FailureAlert(string Title, string Details, Guid? RunId)
{
    private const int MaxErrors = 3;

    public static FailureAlert NotStarted(ScheduleDefinition schedule, string problem)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return new($"Scheduled run couldn't start: {schedule.DisplayName}", problem, null);
    }

    public static FailureAlert Failed(ScheduleDefinition schedule, ScriptRun run)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(run);
        var outcome = run.Status switch
        {
            RunStatus.CompletedWithErrors => "It finished with errors.",
            RunStatus.TimedOut => "It ran out of time.",
            _ => "It failed.",
        };
        var errors = run.Snapshot()
            .Where(r => r.Stream == OutputKind.Error)
            .Take(MaxErrors)
            .Select(r => r.Text.Length > 500 ? $"{r.Text[..500]}…" : r.Text);
        return new(
            $"Scheduled run failed: {schedule.DisplayName}",
            string.Join('\n', errors.Prepend($"{run.ScriptName}: {outcome}")),
            run.Id
        );
    }
}

/// <summary>Sends alerts by webhook and email. Never throws: a failed alert is logged, and the run is in history.</summary>
public sealed partial class FailureAlerts(
    IOptionsMonitor<AlertSettings> settings,
    IHttpClientFactory http,
    ILogger<FailureAlerts> logger
)
{
    public const string HttpClientName = "alerts";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public bool IsConfigured => settings.CurrentValue.IsConfigured;

    /// <summary>Returns what went wrong, or null if everything configured was sent.</summary>
    public async Task<string?> SendAsync(FailureAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        var current = settings.CurrentValue;
        var link =
            alert.RunId is { } run && current.SiteUrl is { } site
                ? $"{site.AbsoluteUri.TrimEnd('/')}/runs/{run}"
                : null;
        var problems = new List<string>();
        if (current.WebhookUrl is { } webhook)
        {
            await TryAsync("webhook", () => PostAsync(webhook, alert, link));
        }

        if (current.Email.IsConfigured)
        {
            await TryAsync("email", () => MailAsync(current.Email, alert, link));
        }

        return problems.Count == 0 ? null : string.Join(" ", problems);

        async Task TryAsync(string kind, Func<Task> send)
        {
            try
            {
                await send();
            }
            catch (Exception ex)
                when (ex
                        is HttpRequestException
                            or SmtpException
                            or OperationCanceledException
                            or FormatException
                            or InvalidOperationException
                )
            {
                LogFailed(ex, kind, alert.Title);
                problems.Add($"The {kind} alert failed: {ex.Message}");
            }
        }
    }

    private async Task PostAsync(Uri address, FailureAlert alert, string? link)
    {
        using var client = http.CreateClient(HttpClientName);
        client.Timeout = Timeout;
        using var response = await client.PostAsJsonAsync(address, Payload(address, alert, link));
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Teams wants a card, Slack its own text field; anything else gets plain fields.</summary>
    internal static object Payload(Uri address, FailureAlert alert, string? link)
    {
        var text = string.Join('\n', new[] { alert.Title, alert.Details, link }.OfType<string>());
        if (IsHost("slack.com"))
        {
            return new { text };
        }

        if (!IsHost("logic.azure.com") && !IsHost("powerplatform.com") && !IsHost("webhook.office.com"))
        {
            return new
            {
                title = alert.Title,
                details = alert.Details,
                runId = alert.RunId,
                link,
                text,
            };
        }

        object[] body =
        [
            new
            {
                type = "TextBlock",
                text = alert.Title,
                weight = "Bolder",
                size = "Medium",
                wrap = true,
            },
            .. alert
                .Details.Split('\n')
                .Select(line => new
                {
                    type = "TextBlock",
                    text = line,
                    wrap = true,
                }),
        ];
        object[] actions = link is null
            ? []
            :
            [
                new
                {
                    type = "Action.OpenUrl",
                    title = "Open the run",
                    url = link,
                },
            ];
        return new
        {
            type = "message",
            attachments = new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    content = new
                    {
                        type = "AdaptiveCard",
                        version = "1.4",
                        body,
                        actions,
                    },
                },
            },
        };

        bool IsHost(string domain) =>
            address.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || address.Host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task MailAsync(AlertEmailSettings email, FailureAlert alert, string? link)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(email.From!),
            Subject = $"[SpecOps] {alert.Title}".ReplaceLineEndings(" "),
            Body = string.Join("\n\n", new[] { alert.Details, link }.OfType<string>()),
        };
        foreach (var to in email.To)
        {
            message.To.Add(to);
        }

        using var client = new SmtpClient(email.Host, email.Port) { EnableSsl = email.UseTls };
        if (!string.IsNullOrEmpty(email.UserName))
        {
            client.Credentials = new NetworkCredential(email.UserName, email.Password);
        }

        using var timeout = new CancellationTokenSource(Timeout);
        await client.SendMailAsync(message, timeout.Token);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The {Kind} alert '{Title}' couldn't be sent")]
    private partial void LogFailed(Exception ex, string kind, string title);
}
