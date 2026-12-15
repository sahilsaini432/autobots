using Autobots.Serialization;
using Newtonsoft.Json.Linq;

namespace Autobots.Api.IntegrationTests;

/// <summary>Short reads of a response body, which fail the test at once when a property is missing.</summary>
internal static class JsonTestExtensions
{
    public static async Task<JToken> ReadTokenAsync(this HttpContent content, CancellationToken cancellationToken = default) =>
        await content.ReadJsonAsync<JToken>(cancellationToken) ?? throw new InvalidOperationException("The body is empty.");

    public static async Task<JToken> GetTokenAsync(this HttpClient client, string url, CancellationToken cancellationToken = default) =>
        await client.GetJsonAsync<JToken>(url, cancellationToken) ?? throw new InvalidOperationException("The body is empty.");

    public static JToken Prop(this JToken token, string name) =>
        token[name] ?? throw new InvalidOperationException($"The JSON has no property '{name}'.");

    public static JToken At(this JToken token, int index) =>
        token[index] ?? throw new InvalidOperationException($"The JSON has no item {index}.");

    public static bool Has(this JToken token, string name) => token[name] is not null;

    public static string? Str(this JToken token) => token.Value<string>();

    public static bool Bool(this JToken token) => token.Value<bool>();

    public static int Int(this JToken token) => token.Value<int>();

    public static Guid Guid(this JToken token) => System.Guid.Parse(token.Value<string>()!);

    public static IEnumerable<JToken> Items(this JToken token) => token.Children();
}
