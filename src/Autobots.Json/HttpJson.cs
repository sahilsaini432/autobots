using System.Net.Http.Headers;
using System.Text;

namespace Autobots.Serialization;

/// <summary>Reads and writes Newtonsoft.Json bodies for <see cref="HttpClient"/> calls.</summary>
public static class HttpJson
{
    public static StringContent Content(object? value) =>
        new(Json.Serialize(value), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    public static async Task<T?> ReadJsonAsync<T>(this HttpContent content, CancellationToken cancellationToken = default) =>
        Json.Deserialize<T>(await content.ReadAsStringAsync(cancellationToken));

    public static Task<HttpResponseMessage> PostJsonAsync(this HttpClient client, string url, object? value, CancellationToken cancellationToken = default) =>
        client.PostAsync(url, Content(value), cancellationToken);

    public static Task<HttpResponseMessage> PutJsonAsync(this HttpClient client, string url, object? value, CancellationToken cancellationToken = default) =>
        client.PutAsync(url, Content(value), cancellationToken);

    public static Task<HttpResponseMessage> PatchJsonAsync(this HttpClient client, string url, object? value, CancellationToken cancellationToken = default) =>
        client.PatchAsync(url, Content(value), cancellationToken);

    public static async Task<T?> GetJsonAsync<T>(this HttpClient client, string url, CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadJsonAsync<T>(cancellationToken);
    }
}
