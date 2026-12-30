using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Autobots.Agent.Computers;

/// <summary>Settings of the supervisor connection. The host sets them in the <c>Sandbox</c> configuration section.</summary>
public sealed class SupervisorSandboxOptions
{
    /// <summary>The address of the supervisor, for example <c>http://127.0.0.1:7091</c>.</summary>
    public Uri SupervisorUrl { get; set; } = new("http://127.0.0.1:7091");

    /// <summary>The bearer token that the supervisor expects. The AppHost generates it and shares it.</summary>
    public string SupervisorToken { get; set; } = "";

    /// <summary>The images that the supervisor offers. The host gives the same <c>Sandbox:Image</c> setting to both.</summary>
    public IReadOnlyList<string> Images { get; set; } = [];
}

/// <summary>
/// A computer that the host-side supervisor makes and runs. The provider holds the HTTP client of
/// the supervisor: it sends the computer spec, the commands and the screen actions over HTTP. The
/// trace of the calling api continues into the computer, because the HttpClient carries the traceparent.
/// </summary>
public sealed class SupervisorSandboxProvider : ISandboxProvider, IScreenProvider, IDisposable
{
    public const string ProviderId = "docker";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public SupervisorSandboxProvider(SupervisorSandboxOptions options)
        : this(options, null)
    {
    }

    /// <summary>The test constructor: a stub handler stands in for the supervisor.</summary>
    public SupervisorSandboxProvider(SupervisorSandboxOptions options, HttpMessageHandler? handler)
    {
        Images = options.Images;
        _http = handler is null
            ? new HttpClient { BaseAddress = options.SupervisorUrl, Timeout = Timeout.InfiniteTimeSpan }
            : new HttpClient(handler) { BaseAddress = options.SupervisorUrl, Timeout = Timeout.InfiniteTimeSpan };

        // The supervisor refuses a request without the token. The AppHost shares the token with api and worker.
        if (!string.IsNullOrEmpty(options.SupervisorToken))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.SupervisorToken);
        }
    }

    public string Id => ProviderId;

    public IReadOnlyList<string> Images { get; }

    public async Task<string> EnsureRunningAsync(SandboxSpec spec, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync("/computers", new
        {
            computerId = spec.ComputerId,
            spaceId = spec.SpaceId,
            botId = spec.BotId,
            name = spec.Name,
            scope = spec.Scope,
            image = spec.Image,
        }, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return spec.Name;
    }

    public async Task<ExecResult> ExecAsync(string handle, IReadOnlyList<string> command, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync($"/computers/{Uri.EscapeDataString(handle)}/exec", new
        {
            command,
            environment,
            workingDirectory = (string?)null,
            timeoutMs = (int?)null,
        }, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<ExecDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The supervisor sent no command result.");
        return new ExecResult(result.ExitCode, result.Stdout, result.Stderr);
    }

    public async Task StopAsync(string handle, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsync($"/computers/{Uri.EscapeDataString(handle)}/stop", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteAsync(string handle, CancellationToken cancellationToken)
    {
        var response = await _http.DeleteAsync($"/computers/{Uri.EscapeDataString(handle)}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<BotScreen> EnsureScreenAsync(string handle, Guid botId, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync($"/computers/{Uri.EscapeDataString(handle)}/screens", new { botId }, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var screen = await response.Content.ReadFromJsonAsync<ScreenDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The supervisor sent no screen.");
        return new BotScreen(screen.ScreenId, screen.BotId, screen.Display, screen.State);
    }

    public async Task<IReadOnlyList<BotScreen>> ListScreensAsync(string handle, CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync($"/computers/{Uri.EscapeDataString(handle)}/screens", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var screens = await response.Content.ReadFromJsonAsync<ScreenDto[]>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The supervisor sent no screens.");
        return [.. screens.Select(s => new BotScreen(s.ScreenId, s.BotId, s.Display, s.State))];
    }

    public async Task<ScreenShot> ScreenshotAsync(string handle, string screenId, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsync($"/computers/{Uri.EscapeDataString(handle)}/screens/{Uri.EscapeDataString(screenId)}/screenshot", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var shot = await response.Content.ReadFromJsonAsync<ScreenshotDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The supervisor sent no screenshot.");
        return new ScreenShot(screenId, Convert.FromBase64String(shot.Image), shot.Width, shot.Height);
    }

    public async Task ActAsync(string handle, string screenId, ScreenInput action, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync($"/computers/{Uri.EscapeDataString(handle)}/screens/{Uri.EscapeDataString(screenId)}/action", new
        {
            kind = action.Kind,
            x = action.X,
            y = action.Y,
            button = action.Button,
            text = action.Text,
            key = action.Key,
            direction = action.Direction,
            amount = action.Amount,
        }, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<ScreenUrl> SetScreenModeAsync(string handle, string screenId, bool interactive, string? controlToken, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync($"/computers/{Uri.EscapeDataString(handle)}/screens/{Uri.EscapeDataString(screenId)}/mode", new
        {
            interactive,
            controlToken,
        }, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var mode = await response.Content.ReadFromJsonAsync<ModeDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The supervisor sent no screen URL.");
        return new ScreenUrl(mode.Url);
    }

    public async Task<ScreenUrl> OpenTerminalAsync(string handle, string screenId, string controlToken, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync($"/computers/{Uri.EscapeDataString(handle)}/screens/{Uri.EscapeDataString(screenId)}/terminal", new
        {
            controlToken,
        }, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var mode = await response.Content.ReadFromJsonAsync<ModeDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("The supervisor sent no shell URL.");
        return new ScreenUrl(mode.Url);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>A failed request carries the message of the supervisor, so the caller can show it.</summary>
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = TryReadError(body) ?? $"The supervisor answered {(int)response.StatusCode} {response.ReasonPhrase}.";
        throw new HttpRequestException(message, null, response.StatusCode);
    }

    private static string? TryReadError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ExecDto(int ExitCode, string Stdout, string Stderr);

    private sealed record ScreenDto(string ScreenId, Guid BotId, int Display, string State);

    private sealed record ScreenshotDto(string Image, int Width, int Height);

    private sealed record ModeDto(string Url);
}
