using System.Security.Cryptography;
using System.Text.Json;
using Autobots.Supervisor;
using Docker.DotNet;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

// The request handlers bind and return the records of the protocol through the source-generated
// context, so the binary carries no reflection serializer.
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolver = SupervisorJsonContext.Default);

var options = SupervisorOptions.From(builder.Configuration);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ComputerStore>();
builder.Services.AddSingleton<LimitWatcher>();
builder.Services.AddSingleton<ExecService>();
builder.Services.AddSingleton<EgressProbe>();
builder.Services.AddSingleton<ScreenService>();
builder.Services.AddHostedService<IdleScreenCloser>();

// The AppHost gives the endpoint URLs. A standalone run binds the supervisor host and port.
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls($"http://{options.Host}:{options.Port}");
}

var app = builder.Build();
app.MapDefaultEndpoints();

// A request without the token never reaches the supervisor. The health endpoints stay open,
// as they are for every Autobots service.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path.StartsWithSegments("/health") || path.StartsWithSegments("/alive"))
    {
        await next();
        return;
    }

    var header = context.Request.Headers.Authorization.ToString();
    const string prefix = "Bearer ";
    if (!header.StartsWith(prefix, StringComparison.Ordinal)
        || options.Token.Length == 0
        || !CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(header[prefix.Length..]),
            System.Text.Encoding.UTF8.GetBytes(options.Token)))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next();
});

// The errors of the supervisor carry a plain message, so the caller can show it.
var errorLogger = app.Logger;
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerPathFeature>()?.Error;
    var (status, message) = error switch
    {
        ScreenLimitException limit => (StatusCodes.Status409Conflict, limit.Message),
        ScreenRequestException request => (StatusCodes.Status400BadRequest, request.Message),
        KeyNotFoundException notFound => (StatusCodes.Status404NotFound, notFound.Message),
        DockerContainerNotFoundException => (StatusCodes.Status404NotFound, "The computer was not found."),
        InvalidOperationException invalid => (StatusCodes.Status500InternalServerError, invalid.Message),
        _ => (StatusCodes.Status500InternalServerError, "The supervisor failed to handle the request."),
    };

    errorLogger.LogError(error, "The supervisor failed a request: {Message}", message);
    context.Response.StatusCode = status;
    context.Response.ContentType = "application/json";
    await JsonSerializer.SerializeAsync(context.Response.Body, new ErrorResponse(message), SupervisorJsonContext.Default.ErrorResponse, context.RequestAborted);
}));

// The computers. The AppHost calls these when a bot needs a computer.
app.MapPost("/computers", async (ComputerCreateRequest request, ComputerStore store, EgressProbe egress, CancellationToken cancellationToken) =>
{
    if (!egress.AllowsCreate)
    {
        return Results.Json(new ErrorResponse(egress.Report()), SupervisorJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status403Forbidden);
    }

    var state = await store.EnsureRunningAsync(request, cancellationToken);
    return Results.Json(new ComputerInfo(request.Name, state), SupervisorJsonContext.Default.ComputerInfo);
});

app.MapGet("/computers/{name}", async (string name, ComputerStore store, CancellationToken cancellationToken) =>
{
    var state = await store.StateAsync(name, cancellationToken);
    return state == "missing"
        ? Results.NotFound()
        : Results.Json(new ComputerInfo(name, state), SupervisorJsonContext.Default.ComputerInfo);
});

app.MapPost("/computers/{name}/stop", async (string name, ComputerStore store, CancellationToken cancellationToken) =>
{
    await store.StopAsync(name, cancellationToken);
    return Results.NoContent();
});

app.MapDelete("/computers/{name}", async (string name, ComputerStore store, CancellationToken cancellationToken) =>
{
    await store.DeleteAsync(name, cancellationToken);
    return Results.NoContent();
});

app.MapPost("/computers/{name}/exec", async (string name, ExecRequest request, ExecService exec, CancellationToken cancellationToken) =>
{
    if (request.Command.Count == 0)
    {
        return Results.Json(new ErrorResponse("The command is empty."), SupervisorJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status400BadRequest);
    }

    return Results.Json(await exec.ExecAsync(name, request, cancellationToken), SupervisorJsonContext.Default.ExecResponse);
});

// The screens of a computer: one bot, one X display, one browser profile.
app.MapPost("/computers/{name}/screens", async (string name, ScreenEnsureRequest request, ScreenService screens, CancellationToken cancellationToken) =>
    Results.Json(await screens.EnsureAsync(name, request.BotId, cancellationToken), SupervisorJsonContext.Default.ScreenInfo));

app.MapGet("/computers/{name}/screens", async (string name, ScreenService screens, CancellationToken cancellationToken) =>
    Results.Json([.. await screens.ListAsync(name, cancellationToken)], SupervisorJsonContext.Default.ScreenInfoArray));

app.MapDelete("/computers/{name}/screens/{screenId}", async (string name, string screenId, ScreenService screens, CancellationToken cancellationToken) =>
{
    await screens.ReleaseAsync(name, screenId, cancellationToken);
    return Results.NoContent();
});

app.MapPost("/computers/{name}/screens/{screenId}/screenshot", async (string name, string screenId, ScreenService screens, CancellationToken cancellationToken) =>
    Results.Json(await screens.ScreenshotAsync(name, screenId, cancellationToken), SupervisorJsonContext.Default.ScreenshotResponse));

// Puts a screen into view mode or into control mode and returns its URL with the capability token.
app.MapPost("/computers/{name}/screens/{screenId}/mode", async (string name, string screenId, ScreenModeRequest request, ScreenService screens, CancellationToken cancellationToken) =>
    Results.Json(await screens.ModeAsync(name, screenId, request, cancellationToken), SupervisorJsonContext.Default.ScreenModeResponse));

// Starts a shell for the holder of the control token and returns its gateway URL.
app.MapPost("/computers/{name}/screens/{screenId}/terminal", async (string name, string screenId, ScreenTerminalRequest request, ScreenService screens, CancellationToken cancellationToken) =>
    Results.Json(await screens.TerminalAsync(name, screenId, request.ControlToken, cancellationToken), SupervisorJsonContext.Default.ScreenModeResponse));



app.MapPost("/computers/{name}/screens/{screenId}/action", async (string name, string screenId, ScreenActionRequest action, ScreenService screens, CancellationToken cancellationToken) =>
{
    await screens.ActAsync(name, screenId, action, cancellationToken);
    return Results.NoContent();
});

// Refresh the images in the background. Existing computers keep running while they download.
_ = app.Services.GetRequiredService<ComputerStore>().RefreshImagesAsync(app.Logger, app.Lifetime.ApplicationStopping);

// The egress probe runs without blocking the start, as in the TypeScript supervisor.
_ = app.Services.GetRequiredService<EgressProbe>().EnsureAsync(app.Lifetime.ApplicationStopping);

if (options.Token.Length == 0)
{
    app.Logger.LogWarning("The supervisor has no token. Every request is refused. Set SANDBOX_SUPERVISOR_TOKEN.");
}

app.Run();
