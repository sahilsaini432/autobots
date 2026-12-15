using System.ClientModel;
using System.Net;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;

namespace Autobots.Models;

public sealed record ConnectionTestResult(bool Ok, string Message);

/// <summary>Sends one small chat request to prove that the address, the key and the model work.</summary>
public sealed class ConnectionTester(ModelProviders providers, IHttpClientFactory httpFactory)
{
    public const string HttpClientName = "model-providers";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task<ConnectionTestResult> TestAsync(string kind, ModelEndpoint endpoint, string? modelId, CancellationToken ct)
    {
        var provider = providers.Find(kind);
        if (provider is null)
        {
            return new(false, "This provider is not supported.");
        }

        if (string.IsNullOrWhiteSpace(modelId))
        {
            return new(false, "Choose a model to test.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var client = provider.CreateClient(endpoint, modelId, httpFactory.CreateClient(HttpClientName));
            await client.GetResponseAsync("Reply with OK.", new ChatOptions { MaxOutputTokens = 16 }, timeout.Token);
            return new(true, "The connection works.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, "The server did not answer in time.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new(false, Describe(e, endpoint));
        }
    }

    /// <summary>Turns a failure into one clear sentence. It never repeats the key.</summary>
    internal static string Describe(Exception error, ModelEndpoint endpoint)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            var status = e switch
            {
                ClientResultException c => c.Status,
                AnthropicApiException a => (int)a.StatusCode,
                _ => 0,
            };
            switch (status)
            {
                case 401 or 403:
                    return "The provider rejected the API key.";
                case 404:
                    return "The provider does not know this model or address.";
                case 429:
                    return "The provider is limiting requests. Try again later.";
                case >= 500:
                    return "The provider had an error. Try again later.";
                case > 0:
                    return $"The provider refused the request (status {status}).";
            }

            if (e is HttpRequestException or System.Net.Sockets.SocketException)
            {
                var host = Uri.TryCreate(endpoint.BaseUrl, UriKind.Absolute, out var uri) ? uri.Host : "the provider";
                return $"Cannot reach {host}. Check the address and that the server runs.";
            }
        }

        return "The test failed. Check the settings.";
    }
}
