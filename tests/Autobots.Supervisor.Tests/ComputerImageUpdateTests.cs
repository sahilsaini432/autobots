using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Autobots.Supervisor;
using Docker.DotNet;
using Microsoft.Extensions.Logging.Abstractions;

namespace Autobots.Supervisor.Tests;

public class ComputerImageUpdateTests
{
    [Fact]
    public async Task Refresh_keeps_running_computers_and_recreates_them_after_they_stop()
    {
        await using var docker = new FakeDocker();
        using var client = new DockerClientConfiguration(docker.Address).CreateClient();
        using var store = new ComputerStore(new SupervisorOptions { Images = ["computer:latest"] }, client);
        var spec = new ComputerCreateRequest(Guid.NewGuid(), Guid.NewGuid(), null, "computer", "team");

        await store.EnsureRunningAsync(spec, CancellationToken.None);
        var oldContainer = docker.ContainerId;
        var oldVolume = docker.Volume;

        var refresh = store.RefreshImagesAsync(NullLogger.Instance, CancellationToken.None);
        await docker.PullStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await store.EnsureRunningAsync(spec, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(oldContainer, docker.ContainerId);

        docker.CompletePull.TrySetResult();
        await refresh;
        await store.EnsureRunningAsync(spec, CancellationToken.None);
        Assert.Equal(oldContainer, docker.ContainerId);

        await store.StopAsync(spec.Name, CancellationToken.None);
        await Task.WhenAll(
            store.EnsureRunningAsync(spec, CancellationToken.None),
            store.EnsureRunningAsync(spec, CancellationToken.None));

        Assert.NotEqual(oldContainer, docker.ContainerId);
        Assert.Equal("image-new", docker.ContainerImage);
        Assert.Equal(oldVolume, docker.Volume);
        Assert.Equal(2, docker.Created);
    }

    [Fact]
    public async Task Failed_refresh_keeps_the_cached_image_usable()
    {
        await using var docker = new FakeDocker { FailPull = true };
        using var client = new DockerClientConfiguration(docker.Address).CreateClient();
        using var store = new ComputerStore(new SupervisorOptions { Images = ["computer:latest"] }, client);
        var spec = new ComputerCreateRequest(Guid.NewGuid(), Guid.NewGuid(), null, "computer", "team");

        var refresh = store.RefreshImagesAsync(NullLogger.Instance, CancellationToken.None);
        await docker.PullStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        docker.CompletePull.TrySetResult();
        await refresh;
        await store.EnsureRunningAsync(spec, CancellationToken.None);

        Assert.Equal("image-old", docker.ContainerImage);
    }

    [Fact]
    public async Task Missing_image_waits_for_the_startup_pull()
    {
        await using var docker = new FakeDocker { ImageAvailable = false };
        using var client = new DockerClientConfiguration(docker.Address).CreateClient();
        using var store = new ComputerStore(new SupervisorOptions { Images = ["computer:latest"] }, client);
        var spec = new ComputerCreateRequest(Guid.NewGuid(), Guid.NewGuid(), null, "computer", "team");

        var refresh = store.RefreshImagesAsync(NullLogger.Instance, CancellationToken.None);
        await docker.PullStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var start = store.EnsureRunningAsync(spec, CancellationToken.None);
        await docker.ImageInspected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(start.IsCompleted);

        docker.CompletePull.TrySetResult();
        await Task.WhenAll(refresh, start);
        Assert.Equal("image-new", docker.ContainerImage);
    }

    [Fact]
    public async Task Stopped_computer_can_restart_when_its_image_tag_is_missing()
    {
        await using var docker = new FakeDocker();
        using var client = new DockerClientConfiguration(docker.Address).CreateClient();
        using var store = new ComputerStore(new SupervisorOptions { Images = ["computer:latest"] }, client);
        var spec = new ComputerCreateRequest(Guid.NewGuid(), Guid.NewGuid(), null, "computer", "team");

        await store.EnsureRunningAsync(spec, CancellationToken.None);
        var original = docker.ContainerId;
        await store.StopAsync(spec.Name, CancellationToken.None);
        docker.ImageAvailable = false;
        await store.EnsureRunningAsync(spec, CancellationToken.None);

        Assert.Equal(original, docker.ContainerId);
        Assert.Equal(1, docker.Created);
    }

    [Fact]
    public async Task A_computer_uses_the_image_that_its_bot_was_made_with()
    {
        await using var docker = new FakeDocker();
        using var client = new DockerClientConfiguration(docker.Address).CreateClient();
        using var store = new ComputerStore(new SupervisorOptions { Images = ["computer:latest", "computer-basic:latest"] }, client);

        await store.EnsureRunningAsync(new ComputerCreateRequest(Guid.NewGuid(), Guid.NewGuid(), null, "computer", "private", "computer-basic:latest"), CancellationToken.None);

        Assert.Equal("computer-basic:latest", docker.CreatedFrom);
    }

    private sealed class FakeDocker : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stopping = new();
        private readonly Task _loop;
        private string _image = "image-old";
        private bool _running;
        private JsonElement _labels;

        public FakeDocker()
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Address = new Uri($"http://127.0.0.1:{port}");
            _loop = ListenAsync();
        }

        public Uri Address { get; }
        public TaskCompletionSource PullStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CompletePull { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ImageInspected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailPull { get; init; }
        public bool ImageAvailable { get; set; } = true;
        public string? ContainerId { get; private set; }
        public string? ContainerImage { get; private set; }
        public string? CreatedFrom { get; private set; }
        public string? Volume { get; private set; }
        public int Created { get; private set; }

        private async Task ListenAsync()
        {
            try
            {
                while (!_stopping.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stopping.Token);
                    _ = RespondAsync(client);
                }
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
            }
        }

        private async Task RespondAsync(TcpClient client)
        {
            using var connection = client;
            await using var stream = client.GetStream();
            var header = new List<byte>();
            var buffer = new byte[1];
            while (await stream.ReadAsync(buffer) == 1)
            {
                header.Add(buffer[0]);
                if (header.Count >= 4 && header[^4] == '\r' && header[^3] == '\n' && header[^2] == '\r' && header[^1] == '\n')
                {
                    break;
                }
            }

            var lines = Encoding.ASCII.GetString([.. header]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            var request = lines[0].Split(' ');
            var method = request[0];
            var path = request[1].Split('?')[0];
            var contentLength = lines.Skip(1).FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            var bodyBytes = new byte[contentLength is null ? 0 : int.Parse(contentLength["Content-Length:".Length..], System.Globalization.CultureInfo.InvariantCulture)];
            await stream.ReadExactlyAsync(bodyBytes);
            var versionEnd = path.IndexOf('/', 1);
            if (path.StartsWith("/v", StringComparison.Ordinal) && versionEnd > 0)
            {
                path = path[versionEnd..];
            }

            object? result = null;
            var status = 200;
            if (method == "POST" && path == "/images/create")
            {
                PullStarted.TrySetResult();
                await CompletePull.Task;
                var message = FailPull ? """{"error":"registry unavailable"}""" : """{"status":"downloaded"}""";
                if (!FailPull)
                {
                    _image = "image-new";
                    ImageAvailable = true;
                }

                await WriteAsync(stream, 200, message + "\n");
                return;
            }

            if (method == "GET" && path.StartsWith("/images/", StringComparison.Ordinal))
            {
                ImageInspected.TrySetResult();
                if (!ImageAvailable)
                {
                    status = 404;
                    result = new { message = "image not found" };
                }
                else
                {
                    result = new { Id = _image };
                }
            }
            else if (method == "GET" && path.StartsWith("/containers/", StringComparison.Ordinal))
            {
                if (ContainerId is null)
                {
                    status = 404;
                    result = new { message = "not found" };
                }
                else
                {
                    result = new { Id = ContainerId, Image = ContainerImage, State = new { Running = _running }, Config = new { Labels = _labels } };
                }
            }
            else if (method == "POST" && path == "/containers/create")
            {
                using var body = JsonDocument.Parse(bodyBytes);
                _labels = body.RootElement.GetProperty("Labels").Clone();
                Volume = body.RootElement.GetProperty("HostConfig").GetProperty("Binds")[0].GetString();
                ContainerImage = _image;
                CreatedFrom = body.RootElement.GetProperty("Image").GetString();
                ContainerId = $"container-{++Created}";
                result = new { Id = ContainerId, Warnings = Array.Empty<string>() };
                status = 201;
            }
            else if (method == "DELETE" && path.StartsWith("/containers/", StringComparison.Ordinal))
            {
                ContainerId = null;
                ContainerImage = null;
                status = 204;
            }
            else if (method == "POST" && path.EndsWith("/start", StringComparison.Ordinal))
            {
                _running = true;
                status = 204;
            }
            else if (method == "POST" && path.EndsWith("/stop", StringComparison.Ordinal))
            {
                _running = false;
                status = 204;
            }
            else
            {
                status = 404;
                result = new { message = $"Unexpected request: {method} {path}" };
            }

            await WriteAsync(stream, status, result is null ? "" : JsonSerializer.Serialize(result));
        }

        private static async Task WriteAsync(NetworkStream stream, int status, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Response\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header);
            await stream.WriteAsync(bytes);
        }

        public async ValueTask DisposeAsync()
        {
            CompletePull.TrySetResult();
            await _stopping.CancelAsync();
            _listener.Stop();
            await _loop;
            _stopping.Dispose();
        }
    }
}
