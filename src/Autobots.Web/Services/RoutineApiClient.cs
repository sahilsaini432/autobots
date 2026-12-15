using System.Net;
using Autobots.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Autobots.Web.Services;

/// <summary>Calls the routine API with the cookie session of the current browser request.</summary>
public sealed class RoutineApiClient(HttpClient http, IHttpContextAccessor accessor) : IRoutineApiClient
{
    private sealed record RoutineDto(Guid Id, Guid BotId, string Name, string Prompt, string Cron, bool Paused, Guid? ThreadId, DateTimeOffset? NextRunAt);

    public async Task<IReadOnlyList<RoutineInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, Path(spaceId), null, cancellationToken);
            var routines = response.IsSuccessStatusCode ? await response.Content.ReadJsonAsync<List<RoutineDto>>(cancellationToken) : null;
            return routines?.Select(r => new RoutineInfo(r.Id, r.BotId, r.Name, r.Prompt, r.Cron, r.Paused, r.ThreadId, r.NextRunAt)).ToList() ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return [];
        }
    }

    public Task<RoutineResult> CreateAsync(Guid spaceId, RoutineInput input, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, Path(spaceId), input, cancellationToken);

    public Task<RoutineResult> PauseAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, Path(spaceId, routineId) + "/pause", null, cancellationToken);

    public Task<RoutineResult> ResumeAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Post, Path(spaceId, routineId) + "/resume", null, cancellationToken);

    public Task<RoutineResult> DeleteAsync(Guid spaceId, Guid routineId, CancellationToken cancellationToken) =>
        CallAsync(HttpMethod.Delete, Path(spaceId, routineId), null, cancellationToken);

    private static string Path(Guid spaceId, Guid? routineId = null) => $"/api/spaces/{spaceId}/routines" + (routineId is { } id ? $"/{id}" : "");

    private async Task<RoutineResult> CallAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, body, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new RoutineResult(true, null);
        }

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new RoutineResult(false, "This routine is not available.", Missing: true);
        }

        return new RoutineResult(false, await ReadErrorAsync(response, cancellationToken));
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = HttpJson.Content(body);
        }

        var cookie = accessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrEmpty(cookie))
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return http.SendAsync(request, cancellationToken);
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var document = Json.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document["error"] is JValue { Type: JTokenType.String } error && (string?)error is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (JsonException)
        {
        }

        return "Something went wrong. Try again.";
    }
}
