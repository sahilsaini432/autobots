using System.Net;
using System.Text;
using Autobots.Agent.Computers;

namespace Autobots.Supervisor.Tests;

public class SupervisorSandboxProviderTests
{
    private static readonly SupervisorSandboxOptions Options = new()
    {
        SupervisorUrl = new Uri("http://supervisor.test"),
        SupervisorToken = "secret",
    };

    [Fact]
    public async Task EnsureRunning_posts_the_computer_spec_and_returns_the_name()
    {
        using var stub = new StubHandler();
        stub.Responder = _ => Json(HttpStatusCode.OK, """{"name":"sandbox-bot-1","state":"running"}""");
        using var provider = new SupervisorSandboxProvider(Options, stub);

        var name = await provider.EnsureRunningAsync(Spec(), CancellationToken.None);

        Assert.Equal("sandbox-bot-1", name);
        var request = stub.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/computers", request.RequestUri!.AbsolutePath);
        AssertBearer(request);
        Assert.Contains("\"computerId\":\"11111111-1111-1111-1111-111111111111\"", stub.Bodies.Single());
        Assert.Contains("\"name\":\"sandbox-bot-1\"", stub.Bodies.Single());
        Assert.Contains("\"scope\":\"team\"", stub.Bodies.Single());
        Assert.Contains("\"image\":\"computer-basic:latest\"", stub.Bodies.Single());
    }

    [Fact]
    public async Task Exec_posts_the_command_and_maps_the_result()
    {
        using var stub = new StubHandler();
        stub.Responder = _ => Json(HttpStatusCode.OK, """{"exitCode":0,"stdout":"hi","stderr":""}""");
        using var provider = new SupervisorSandboxProvider(Options, stub);

        var result = await provider.ExecAsync("sandbox-bot-1", ["echo", "hi"], null, CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hi", result.Output);
        Assert.Equal("", result.Error);
        var request = stub.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/computers/sandbox-bot-1/exec", request.RequestUri!.AbsolutePath);
        Assert.Contains("\"command\":[\"echo\",\"hi\"]", stub.Bodies.Single());
    }

    [Fact]
    public async Task Stop_and_delete_call_the_right_endpoints()
    {
        using var stub = new StubHandler();
        stub.Responder = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        using var provider = new SupervisorSandboxProvider(Options, stub);

        await provider.StopAsync("sandbox-bot-1", CancellationToken.None);
        await provider.DeleteAsync("sandbox-bot-1", CancellationToken.None);

        Assert.Equal(HttpMethod.Post, stub.Requests[0].Method);
        Assert.Equal("/computers/sandbox-bot-1/stop", stub.Requests[0].RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Delete, stub.Requests[1].Method);
        Assert.Equal("/computers/sandbox-bot-1", stub.Requests[1].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task A_refusal_carries_the_message_of_the_supervisor()
    {
        using var stub = new StubHandler();
        stub.Responder = _ => Json(HttpStatusCode.Conflict, """{"error":"All 4 Team Computer screens are in use"}""");
        using var provider = new SupervisorSandboxProvider(Options, stub);

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.ExecAsync("sandbox-bot-1", ["true"], null, CancellationToken.None));

        Assert.Equal("All 4 Team Computer screens are in use", error.Message);
    }

    [Fact]
    public async Task Every_request_carries_the_bearer_token()
    {
        using var stub = new StubHandler();
        stub.Responder = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        using var provider = new SupervisorSandboxProvider(Options, stub);

        await provider.StopAsync("sandbox-bot-1", CancellationToken.None);

        AssertBearer(stub.Requests.Single());
    }

    private static SandboxSpec Spec() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        null,
        "sandbox-bot-1",
        "team",
        "computer-basic:latest");

    private static void AssertBearer(HttpRequestMessage request)
    {
        var header = request.Headers.Authorization;
        Assert.NotNull(header);
        Assert.Equal("Bearer", header!.Scheme);
        Assert.Equal("secret", header.Parameter);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string?> Bodies { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            return Responder(request);
        }
    }
}
