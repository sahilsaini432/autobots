using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Autobots.Web.Services;

/// <summary>Sets long limits for calls that take time. The standard handler stops such calls too early.</summary>
public static class LongHttpClient
{
    public static IHttpClientBuilder AddLongResilienceHandler(this IHttpClientBuilder builder)
    {
        builder.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromMinutes(5));
#pragma warning disable EXTEXP0001 // The standard handler stops long calls too early. This line removes it for these clients.
        builder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        builder.AddStandardResilienceHandler(options =>
        {
            options.AttemptTimeout.Timeout = TimeSpan.FromMinutes(4);
            options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(4);
            options.Retry.DisableForUnsafeHttpMethods();
            options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(8);
        });
        return builder;
    }
}
