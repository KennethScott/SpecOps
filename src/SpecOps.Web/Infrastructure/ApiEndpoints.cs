using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Web.Auth;
using SpecOps.Web.Services;

namespace SpecOps.Web.Infrastructure;

/// <summary>The body of a request to start a run. A misspelled property is an error rather than ignored.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiStartRequest(
    IReadOnlyDictionary<string, JsonElement>? Parameters = null,
    string? RequestedBy = null,
    string? Reference = null
);

public sealed record ApiScript(
    string Id,
    string Name,
    string? Summary,
    string Category,
    bool Available,
    IReadOnlyList<ApiParameter> Parameters
);

/// <summary><c>Choices</c> is null for a drop-down whose choices come from a script.</summary>
public sealed record ApiParameter(
    string Name,
    string Label,
    string Type,
    string? Description,
    bool Required,
    bool Multiple,
    string? Default,
    double? Min,
    double? Max,
    string? Pattern,
    IReadOnlyList<ApiChoice>? Choices
);

public sealed record ApiChoice(string Value, string Label);

public sealed record ApiRunSummary(
    Guid Id,
    string ScriptId,
    string ScriptName,
    string Status,
    bool Finished,
    DateTimeOffset QueuedAt,
    string? RequestedBy,
    string? Reference
);

public sealed record ApiRun(
    Guid Id,
    string ScriptId,
    string ScriptName,
    string Status,
    bool Finished,
    DateTimeOffset QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    IReadOnlyDictionary<string, string> Parameters,
    string? RequestedBy,
    string? Reference,
    int ErrorCount,
    int WarningCount,
    int ResultCount,
    bool ResultsTruncated,
    IReadOnlyList<ApiFile> Files
);

public sealed record ApiFile(string Path, long Size);

public sealed record ApiOutputLine(long Sequence, DateTimeOffset Time, string Stream, string Text);

/// <summary>
/// The API other systems use to start scripts and read the results (docs/api.md). Calls go through
/// <see cref="ScriptService"/> like the pages do, so the same checks, limits and audit trail apply. An API key sees
/// only its own scripts and runs.
/// </summary>
public static class ApiEndpoints
{
    private const int MaxOriginLength = 100;

    public static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints
            .MapGroup("/api")
            .RequireAuthorization(AuthenticationSetup.ApiPolicy)
            .RequireRateLimiting(RateLimiting.ApiPolicy)
            // Errors stay plain API answers instead of the "page not found" page.
            .WithMetadata(new SkipStatusCodePagesAttribute());

        api.MapGet("/scripts", ListScripts);
        api.MapPost("/scripts/{scriptId}/runs", StartAsync).WithMetadata(new RequestSizeLimitAttribute(1024 * 1024));
        api.MapGet("/runs", ListRunsAsync);
        api.MapGet("/runs/{runId:guid}", GetRunAsync);
        api.MapGet("/runs/{runId:guid}/output", GetOutputAsync);
        api.MapGet("/runs/{runId:guid}/results", GetResultsAsync);
        api.MapGet("/runs/{runId:guid}/files/{**path}", RunFileEndpoints.DownloadAsync);
        api.MapPost("/runs/{runId:guid}/cancel", CancelAsync);
        api.Map("/{**rest}", () => Problem(StatusCodes.Status404NotFound, "There's no such API call."));
        return endpoints;
    }

    private static Ok<IEnumerable<ApiScript>> ListScripts(ScriptService scripts, HttpContext context) =>
        TypedResults.Ok(
            scripts
                .GetVisibleScripts(context.User)
                .SelectMany(c => c.Scripts.Select(s => ToApi(s, c.Category.DisplayName)))
        );

    private static async Task<IResult> StartAsync(
        string scriptId,
        ScriptService scripts,
        RunFiles files,
        HttpContext context
    )
    {
        var (request, problem) = await ReadAsync(context);
        if (request is null)
        {
            return problem!;
        }

        if (!IsValidOrigin(request.RequestedBy) || !IsValidOrigin(request.Reference))
        {
            return Problem(
                StatusCodes.Status400BadRequest,
                $"requestedBy and reference must be one line of up to {MaxOriginLength} characters."
            );
        }

        var input = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Not found, or not for this key? Starting it below says so, and audits it.
        var script = scripts.GetScript(context.User, scriptId);
        // Like the form: a parameter that's left out has its default. Send null or "" to leave it blank.
        foreach (var parameter in script?.Parameters ?? [])
        {
            input[parameter.Name] = parameter.InitialValue;
        }

        foreach (var (name, value) in request.Parameters ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal))
        {
            var multiple = script?.Parameters.Any(p => p.IsMultiSelect && IsNamed(p, name)) == true;
            if (TryReadValue(value, multiple, out var text))
            {
                input[name] = text;
            }
            else
            {
                errors[name] = multiple
                    ? "Send a list of text values."
                    : "Send text, a number, true or false, not a list or an object.";
            }
        }

        if (errors.Count > 0)
        {
            return Problem(StartRunResult.Invalid(errors));
        }

        var result = await scripts.StartScriptAsync(
            context.User,
            scriptId,
            input,
            context.ClientIp(),
            new RunOrigin(Blank(request.RequestedBy), Blank(request.Reference))
        );
        return result.Run is { } run
            ? TypedResults.Accepted($"{context.Request.PathBase}/api/runs/{run.Id}", ToApi(run.ToSnapshot(), files))
            : Problem(result);
    }

    private static async Task<IResult> ListRunsAsync(ScriptService scripts, HttpContext context) =>
        TypedResults.Ok(
            (await scripts.GetRunsAsync(context.User, 100)).Select(r => new ApiRunSummary(
                r.Id,
                r.ScriptId,
                r.ScriptName,
                r.Status.ToString(),
                r.IsFinished,
                r.QueuedAt,
                r.RequestedBy,
                r.Reference
            ))
        );

    private static async Task<IResult> GetRunAsync(
        Guid runId,
        ScriptService scripts,
        RunFiles files,
        HttpContext context
    ) =>
        await scripts.FindRunAsync(context.User, runId) is { } run
            ? TypedResults.Ok(ToApi(run.ToSnapshot(), files))
            : RunNotFound();

    /// <summary>The run's output so far; <paramref name="after"/> skips lines already read (by sequence).</summary>
    private static async Task<IResult> GetOutputAsync(
        Guid runId,
        ScriptService scripts,
        HttpContext context,
        long after = 0
    ) =>
        await scripts.FindRunAsync(context.User, runId) is { } run
            ? TypedResults.Ok(
                run.Snapshot()
                    .Where(r => r.Sequence > after)
                    .Select(r => new ApiOutputLine(r.Sequence, r.Timestamp, r.Stream.ToString(), r.Text))
            )
            : RunNotFound();

    /// <summary>The objects the script output, as JSON objects with text values.</summary>
    private static async Task<IResult> GetResultsAsync(Guid runId, ScriptService scripts, HttpContext context)
    {
        if (await scripts.FindRunAsync(context.User, runId) is not { } run)
        {
            return RunNotFound();
        }

        return TypedResults.Ok(run.Results().Select(ToObject));

        static Dictionary<string, string?> ToObject(ResultRow row)
        {
            var result = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (column, value) in row.Columns.Zip(row.Values))
            {
                result[column] = value;
            }

            return result;
        }
    }

    private static async Task<IResult> CancelAsync(Guid runId, ScriptService scripts, HttpContext context)
    {
        if (await scripts.FindRunAsync(context.User, runId) is null)
        {
            return RunNotFound();
        }

        return await scripts.CancelAsync(context.User, runId)
            ? TypedResults.Accepted($"{context.Request.PathBase}/api/runs/{runId}")
            : Problem(StatusCodes.Status409Conflict, "The run has already finished.");
    }

    private static async Task<(ApiStartRequest? Request, IResult? Problem)> ReadAsync(HttpContext context)
    {
        if (
            context.Request.ContentLength == 0
            || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == false
        )
        {
            return (new ApiStartRequest(), null);
        }

        if (!context.Request.HasJsonContentType())
        {
            return (
                null,
                Problem(
                    StatusCodes.Status415UnsupportedMediaType,
                    "Send JSON, with the header 'Content-Type: application/json'."
                )
            );
        }

        try
        {
            return await context.Request.ReadFromJsonAsync<ApiStartRequest>(context.RequestAborted) is { } request
                ? (request, null)
                : (new ApiStartRequest(), null);
        }
        catch (JsonException)
        {
            return (
                null,
                Problem(
                    StatusCodes.Status400BadRequest,
                    "The body isn't valid. Send a JSON object with 'parameters', 'requestedBy' and 'reference' (all optional)."
                )
            );
        }
        catch (BadHttpRequestException ex)
        {
            return (null, Problem(ex.StatusCode, "The request couldn't be read. It can be up to 1 MB."));
        }
    }

    /// <summary>A JSON value as the form would send it (a multi-select has one choice per line).</summary>
    private static bool TryReadValue(JsonElement value, bool multiple, out string? text)
    {
        text = null;
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.String:
                text = value.GetString();
                return true;
            case JsonValueKind.Number:
                text = value.GetRawText();
                return true;
            case JsonValueKind.True:
                text = "true";
                return true;
            case JsonValueKind.False:
                text = "false";
                return true;
            case JsonValueKind.Array when multiple:
                var items = new List<string>();
                foreach (var item in value.EnumerateArray())
                {
                    if (!TryReadValue(item, multiple: false, out var choice) || choice is null)
                    {
                        return false;
                    }

                    items.Add(choice);
                }

                text = ScriptParameterDefinition.JoinValues(items);
                return true;
            default:
                return false;
        }
    }

    private static bool IsNamed(ScriptParameterDefinition parameter, string name) =>
        string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase);

    // One line only: these go in the log.
    private static bool IsValidOrigin(string? value) =>
        value is null || (value.Length <= MaxOriginLength && !value.Any(char.IsControl));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ApiScript ToApi(ScriptDefinition script, string category) =>
        new(
            script.Id,
            script.Name,
            script.Summary,
            category,
            script.IsSupportedOnHost,
            [
                .. script.Parameters.Select(p => new ApiParameter(
                    p.Name,
                    p.DisplayLabel,
                    p.Type.ToString(),
                    p.Description,
                    p.Required,
                    p.IsMultiSelect,
                    p.IsSensitive ? null : p.InitialValue,
                    p.Min,
                    p.Max,
                    p.Pattern,
                    p.Type is ParameterType.Select or ParameterType.Credential && !p.HasDynamicChoices
                        ? [.. p.Options.Select(o => new ApiChoice(o.Value, o.DisplayLabel))]
                        : null
                )),
            ]
        );

    private static ApiRun ToApi(RunSnapshot run, RunFiles files) =>
        new(
            run.Id,
            run.ScriptId,
            run.ScriptName,
            run.Status.ToString(),
            run.EndedAt is not null,
            run.QueuedAt,
            run.StartedAt,
            run.EndedAt,
            run.Parameters,
            run.RequestedBy,
            run.Reference,
            run.ErrorCount,
            run.WarningCount,
            run.Results.Count,
            run.ResultsTruncated,
            [.. files.List(run.Id).Select(f => new ApiFile(f.Path, f.Size))]
        );

    private static ProblemHttpResult RunNotFound() =>
        Problem(StatusCodes.Status404NotFound, "There's no such run, or this API key didn't start it.");

    private static ProblemHttpResult Problem(int status, string detail) =>
        TypedResults.Problem(detail, statusCode: status);

    private static ProblemHttpResult Problem(StartRunResult result) =>
        TypedResults.Problem(
            result.Error,
            statusCode: result.Failure switch
            {
                StartFailure.NotFound => StatusCodes.Status404NotFound,
                StartFailure.Invalid => StatusCodes.Status400BadRequest,
                StartFailure.Refused => StatusCodes.Status429TooManyRequests,
                _ => StatusCodes.Status409Conflict,
            },
            extensions: result.FieldErrors.Count == 0
                ? null
                : new Dictionary<string, object?>(StringComparer.Ordinal) { ["errors"] = result.FieldErrors }
        );
}
