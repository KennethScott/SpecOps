using Microsoft.Extensions.Hosting.WindowsServices;
using Serilog;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;
using SpecOps.Web.Auth;
using SpecOps.Web.Components;
using SpecOps.Web.Infrastructure;
using SpecOps.Web.Services;

if (args is [ScriptWorkerSetup.Argument, var pipeName])
{
    await ScriptWorkerSetup.RunAsync(pipeName);
    return;
}

// Windows services start in System32, so find appsettings.json and wwwroot next to the app instead.
var builder = WebApplication.CreateBuilder(
    new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
    }
);

// Does nothing unless Windows started the app as a service.
builder.Services.AddWindowsService(o => o.ServiceName = "SpecOps");
builder.AddSpecOpsHosting();
builder.AddSpecOpsAuthentication();
builder.Services.AddSpecOpsRateLimiting();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IScriptCatalog, ConfigurationScriptCatalog>();
builder.Services.AddSingleton<ISpecOpsAuthorizer, SpecOpsAuthorizer>();
builder.Services.AddSingleton<RunHistory>();
builder.Services.AddSingleton<IRunHistory>(sp => sp.GetRequiredService<RunHistory>());
builder.Services.AddSingleton(ScriptWorkerSetup.Command());
builder.Services.AddSingleton(sp => new RunOutputs(
    Path.Combine(sp.GetRequiredService<SpecOpsPaths>().DataDirectory, "runs")
));
builder.Services.AddSingleton<IScriptRunner, ScriptRunner>();
builder.Services.AddSingleton<RunFiles>();
builder.Services.AddSingleton<ChoiceLists>();
builder.Services.AddSingleton<ScriptService>();
builder.Services.AddSingleton<FavoriteScripts>();
builder.Services.AddSingleton<CatalogAdmin>();
builder.Services.AddSingleton<ScriptFileHistory>();
builder.Services.AddSingleton<ScriptFiles>();
builder.Services.AddSingleton<LogFiles>();
builder.Services.AddSingleton<UserAdmin>();
builder.Services.AddSingleton<CredentialVault>();
builder.Services.AddSingleton<ApiKeys>();
builder.Services.Configure<AlertSettings>(builder.Configuration.GetSection(AlertSettings.SectionName));

// No request logging: a webhook's address is a secret.
builder.Services.AddHttpClient(FailureAlerts.HttpClientName).RemoveAllLoggers();
builder.Services.AddSingleton<FailureAlerts>();
builder.Services.AddSingleton<Scheduler>();
builder.Services.AddHostedService<ScriptRunnerLifetime>();

// After the runner's: hosted services stop in reverse order, so nothing new starts while runs are being stopped.
builder.Services.AddHostedService(services => services.GetRequiredService<Scheduler>());
builder.Services.AddHostedService<RunHistoryCleanup>();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// A bad request to an endpoint (a missing form or antiforgery token) is a 400 in every environment. Development's
// default throws instead, which logs a misleading 500 with a stack trace before the 400 goes out.
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);

var app = builder.Build();

app.UseForwardedHeaders();
if (app.Configuration["PathBase"] is { Length: > 0 } pathBase)
{
    app.UsePathBase(pathBase);
}

// CSP, HSTS (HTTPS only), frame/content-type/referrer/permissions headers.
app.UseSpecOpsSecurityHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (app.Configuration.GetValue("HttpsRedirection", true))
{
    app.UseHttpsRedirection();
}

app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous();
app.MapHealthChecks("/healthz").AllowAnonymous();
app.MapAccountEndpoints();
app.MapLogEndpoints();
app.MapRunFileEndpoints();
app.MapApiEndpoints();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.InitializeSpecOpsAsync();
await app.RunAsync();
