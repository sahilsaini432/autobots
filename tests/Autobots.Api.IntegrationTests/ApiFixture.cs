using Autobots.Agent;
using Autobots.Agent.Computers;
using Autobots.Agent.Integrations;
using Autobots.Agent.Skills;
using Autobots.Agent.Tools;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Autobots.Api.IntegrationTests;

/// <summary>
/// Starts a real Postgres in Docker and the API in memory. If Docker is not available,
/// <see cref="SkipReason"/> says why and each test skips itself.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _postgres;
    private WebApplicationFactory<Program>? _factory;
    private string? _dataDir;

    public string? SkipReason { get; private set; }

    /// <summary>The model of every api instance. A test sets <see cref="FakeModel.Script"/> to say what the model answers.</summary>
    public FakeModel Model { get; } = new();

    /// <summary>The computer of every api instance. It runs in memory.</summary>
    internal FakeSandbox Sandbox { get; } = new();

    /// <summary>Short timings, so a stopped run is noticed in milliseconds and a partial reply is written at each token.</summary>
    public static RunOptions FastRuns() => new() { FlushInterval = TimeSpan.Zero, HeartbeatInterval = TimeSpan.FromMilliseconds(200) };

    private WebApplicationFactory<Program> NewInstance() => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IChatClientFactory>(Model);
            services.AddSingleton(FastRuns());
            services.AddSingleton(new SandboxHost(Sandbox));
            // The tests count the computer starts, so a new bot starts none unless a test asks for it.
            services.AddSingleton(new ComputerOptions { StartOnCreate = false });
            services.AddSingleton(new McpOptions
            {
                AllowStdio = true,
                OAuthRedirectBase = "http://web.test",
                ConnectTimeout = TimeSpan.FromSeconds(20),
                OAuthTimeout = TimeSpan.FromSeconds(30),
                // Public search stays off in tests. ExtensionTests point it at a local fake server.
                RegistryUrl = "",
            });
            services.AddSingleton(new SkillOptions { PublicSearch = false });
            // The test pages run on this machine, so the fetch tool may reach loopback.
            services.AddSingleton(new WebToolOptions { AllowPrivateNetworks = true });
        }));

    /// <summary>The connection string of the test database. Tests read it to check what is stored.</summary>
    public string ConnectionString { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        try
        {
            _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _postgres.StartAsync();
        }
        catch (Exception e)
        {
            SkipReason = $"Docker is not available for Testcontainers: {e.Message}";
            return;
        }

        var connectionString = ConnectionString = _postgres.GetConnectionString();
        var options = DatabaseOptions.Configure(new DbContextOptionsBuilder<AutobotsDbContext>(), connectionString).Options;
        await using (var db = new AutobotsDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        // Aspire reads the connection string while the builder is created, so use an environment variable.
        Environment.SetEnvironmentVariable("ConnectionStrings__autobots", connectionString);
        _dataDir = Directory.CreateTempSubdirectory("autobots-test-").FullName;
        Environment.SetEnvironmentVariable("DATA_DIR", _dataDir);
        // The screen endpoints seal and open the capability tokens with this secret.
        Environment.SetEnvironmentVariable("SCREEN_PROXY_SECRET", "test-screen-secret");
        _factory = NewInstance();
    }

    /// <summary>The services of the running API. Tests use them to call server code directly.</summary>
    public IServiceProvider Services
    {
        get
        {
            Assert.SkipUnless(SkipReason is null, SkipReason ?? "");
            return _factory!.Services;
        }
    }

    /// <summary>The first app instance. Use <see cref="StartSecondInstance"/> for a second api process on the same database.</summary>
    public WebApplicationFactory<Program> Instance
    {
        get
        {
            Assert.SkipUnless(SkipReason is null, SkipReason ?? "");
            return _factory!;
        }
    }

    /// <summary>Starts another app instance on the same database. The caller disposes it.</summary>
    public WebApplicationFactory<Program> StartSecondInstance()
    {
        Assert.SkipUnless(SkipReason is null, SkipReason ?? "");
        var second = NewInstance();
        second.CreateClient().Dispose();
        return second;
    }

    /// <summary>A client with its own cookie jar and no session.</summary>
    public HttpClient CreateClient()
    {
        Assert.SkipUnless(SkipReason is null, SkipReason ?? "");
        return _factory!.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _factory?.Dispose();
        if (_dataDir is not null)
        {
            Directory.Delete(_dataDir, recursive: true);
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiTestGroup : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
