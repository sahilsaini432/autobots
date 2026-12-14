using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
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

    public string? SkipReason { get; private set; }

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
        _factory = new WebApplicationFactory<Program>();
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

    /// <summary>A client with its own cookie jar and no session.</summary>
    public HttpClient CreateClient()
    {
        Assert.SkipUnless(SkipReason is null, SkipReason ?? "");
        return _factory!.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _factory?.Dispose();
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
