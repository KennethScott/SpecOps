using System.Globalization;
using SpecOps.Web.Services;

namespace SpecOps.Web.Infrastructure;

public static class RunFileEndpoints
{
    /// <summary>
    /// GET /runs/{id}/files/{path}: one of a run's output files. GET /runs/{id}/files.zip: all of them. For whoever
    /// can see the run (its owner and admins), audited, and always as a download: a script's .html or .svg must never
    /// render as a SpecOps page.
    /// </summary>
    public static IEndpointRouteBuilder MapRunFileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/runs/{runId:guid}/files.zip", DownloadAllAsync).RequireAuthorization();
        endpoints.MapGet("/runs/{runId:guid}/files/{**path}", DownloadAsync).RequireAuthorization();
        return endpoints;
    }

    internal static async Task<IResult> DownloadAsync(
        Guid runId,
        string path,
        ScriptService scripts,
        RunFiles files,
        AuditLog audit,
        HttpContext context
    )
    {
        if (await scripts.FindRunAsync(context.User, runId) is not { } run || files.Open(runId, path) is not { } stream)
        {
            return TypedResults.NotFound();
        }

        await audit.RecordAsync(
            context.User,
            AuditActions.RunFileDownloaded,
            $"{run.ScriptId} {runId}",
            path,
            context.ClientIp()
        );
        return TypedResults.Stream(stream, "application/octet-stream", Path.GetFileName(path));
    }

    private static async Task<IResult> DownloadAllAsync(
        Guid runId,
        ScriptService scripts,
        RunFiles files,
        AuditLog audit,
        HttpContext context
    )
    {
        if (await scripts.FindRunAsync(context.User, runId) is not { } run || files.List(runId).Count == 0)
        {
            return TypedResults.NotFound();
        }

        await audit.RecordAsync(
            context.User,
            AuditActions.RunFileDownloaded,
            $"{run.ScriptId} {runId}",
            "all files (zip)",
            context.ClientIp()
        );
        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"{run.ScriptId}-{run.QueuedAt.ToLocalTime():yyyyMMdd-HHmmss}-files.zip"
        );
        return TypedResults.Stream(
            stream => files.WriteZipAsync(runId, stream, context.RequestAborted),
            "application/zip",
            name
        );
    }
}
