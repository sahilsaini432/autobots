using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Autobots.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace Autobots.Web.Tests;

public sealed partial class LongResilienceTests
{
    private sealed class CountingHandler : HttpMessageHandler
    {
        public Guid IntegrationId { get; set; }

        public bool ThrowTimeoutOnTest { get; set; }

        public int TestCalls { get; private set; }

        public int GitHubSkillCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (request.Method == HttpMethod.Post && path.EndsWith("/test", StringComparison.Ordinal))
            {
                TestCalls++;
                if (ThrowTimeoutOnTest)
                {
                    throw new TimeoutRejectedException(TimeSpan.FromMinutes(4));
                }

                return Task.FromResult(Json(HttpStatusCode.ServiceUnavailable, "{}"));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/skills/github", StringComparison.Ordinal))
            {
                GitHubSkillCalls++;
                return Task.FromResult(Json(HttpStatusCode.ServiceUnavailable, "{}"));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/capabilities", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, """{"domainSearch":false}"""));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/integrations", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, $$"""[{"id":"{{IntegrationId}}","name":"Demo","transport":"http","url":"https://example.com/mcp","command":null,"authorized":false,"botIds":[]}]"""));
            }

            return Task.FromResult(Json(HttpStatusCode.OK, "[]"));
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static WebApplicationFactory<Program> Factory(CountingHandler handler)
    {
        var spaceId = Guid.NewGuid();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddShellFakes();
                services.AddScoped<IApiClient>(_ => new FakeApiClient
                {
                    Me = new AccountInfo(Guid.NewGuid(), "a@example.com", "Ada"),
                    Spaces = [new SpaceInfo(spaceId, "Home", "personal", "owner")],
                });
                services.AddScoped<IBotApiClient>(_ => new FakeBotApiClient());
                services.AddHttpClient<IIntegrationApiClient, IntegrationApiClient>(client => client.BaseAddress = new Uri("https+http://api"))
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
                services.AddHttpClient<IKnowledgeApiClient, KnowledgeApiClient>(client => client.BaseAddress = new Uri("https+http://api"))
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
            }));
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    [Fact]
    public async Task A_test_that_gets_503_reaches_the_handler_once()
    {
        var handler = new CountingHandler { IntegrationId = Guid.NewGuid() };
        using var factory = Factory(handler);
        var client = Client(factory);

        using var response = await PostFormAsync(client, "/integrations", $"/integrations/{handler.IntegrationId}/test", []);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, handler.TestCalls);
    }

    [Fact]
    public async Task A_github_skill_import_that_gets_503_reaches_the_handler_once()
    {
        var handler = new CountingHandler { IntegrationId = Guid.NewGuid() };
        using var factory = Factory(handler);
        var client = Client(factory);

        using var response = await PostMultipartAsync(client, "/skills", "/skills/install", form => form.Add(new StringContent("owner/repo"), "source"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, handler.GitHubSkillCalls);
    }

    [Fact]
    public void The_long_clients_have_a_four_minute_limit_for_one_try_and_in_total()
    {
        var handler = new CountingHandler { IntegrationId = Guid.NewGuid() };
        using var factory = Factory(handler);
        var monitor = factory.Services.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>();

        foreach (var name in new[] { typeof(IIntegrationApiClient).Name + "-standard", typeof(IKnowledgeApiClient).Name + "-standard" })
        {
            var options = monitor.Get(name);
            Assert.Equal(TimeSpan.FromMinutes(4), options.AttemptTimeout.Timeout);
            Assert.Equal(TimeSpan.FromMinutes(4), options.TotalRequestTimeout.Timeout);
        }
    }

    [Fact]
    public async Task A_test_that_times_out_shows_the_timeout_text_and_not_404()
    {
        var handler = new CountingHandler { IntegrationId = Guid.NewGuid(), ThrowTimeoutOnTest = true };
        using var factory = Factory(handler);
        var client = Client(factory);

        using var response = await PostFormAsync(client, "/integrations", $"/integrations/{handler.IntegrationId}/test", []);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The server did not answer in time.", body, StringComparison.Ordinal);
        Assert.Equal(1, handler.TestCalls);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string tokenPage, string path, Dictionary<string, string> fields)
    {
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        fields["__RequestVerificationToken"] = TokenPattern().Match(body).Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<HttpResponseMessage> PostMultipartAsync(HttpClient client, string tokenPage, string path, Action<MultipartFormDataContent> addFields)
    {
        using var page = await client.GetAsync(tokenPage, TestContext.Current.CancellationToken);
        var body = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(TokenPattern().Match(body).Groups[1].Value), "__RequestVerificationToken");
        addFields(form);
        var cookie = page.Headers.GetValues("Set-Cookie").First(c => c.Contains(".AspNetCore.Antiforgery", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
