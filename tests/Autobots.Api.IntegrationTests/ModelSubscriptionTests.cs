using System.Net;
using System.Security.Claims;
using System.Text;
using Autobots.Api.Chats;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Autobots.Api.IntegrationTests;

public sealed class ModelSubscriptionTests
{
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Caller(Guid accountId) : HubCallerContext
    {
        public override string ConnectionId => "connection";
        public override string? UserIdentifier => accountId.ToString();
        public override ClaimsPrincipal User { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, accountId.ToString())]));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class Groups : IGroupManager
    {
        public List<string> Joined { get; } = [];
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Joined.Add(groupName);
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static DbContextOptions<AutobotsDbContext> RetryingOptions(string connectionString)
    {
        var options = DatabaseOptions.Configure(new DbContextOptionsBuilder<AutobotsDbContext>(), connectionString);
        options.UseNpgsql(npgsql => npgsql.EnableRetryOnFailure());
        return options.Options;
    }

    [Fact]
    public async Task Claude_sign_in_is_owned_and_encrypted_and_concurrent_resolution_refreshes_once()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var options = RetryingOptions(postgres.GetConnectionString());
        await using var db = new AutobotsDbContext(options);
        await db.Database.MigrateAsync();
        var owner = new Account { UserName = "owner" };
        var other = new Account { UserName = "other" };
        db.Users.AddRange(owner, other);
        await db.SaveChangesAsync();

        var calls = 0;
        var oauth = new SubscriptionOAuth(new Factory(new Handler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            Interlocked.Increment(ref calls);
            return body.Contains("authorization_code", StringComparison.Ordinal)
                ? Json("""{"access_token":"initial-secret","refresh_token":"refresh-secret","expires_in":60}""")
                : Json("""{"access_token":"new-secret","refresh_token":"new-refresh-secret","expires_in":3600}""");
        })));
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        using var root = new ServiceCollection().BuildServiceProvider();
        using var worker = new ModelSignInWorker(root.GetRequiredService<IServiceScopeFactory>(), NullLogger<ModelSignInWorker>.Instance);
        var service = new ModelSignInService(db, secrets, oauth, worker);
        var started = await service.StartAsync(owner.Id, new(SubscriptionOAuth.Claude, "Claude", "m"), default);
        var login = Guid.Parse(started.LoginId);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetAsync(other.Id, login, default));
        await Assert.ThrowsAsync<NotFoundException>(() => service.CompleteAsync(other.Id, login, new("code"), default));

        var saved = await service.CompleteAsync(owner.Id, login, new("code"), default);
        Assert.Equal("connected", saved.Status);
        Assert.NotNull(saved.Connection);
        var connectionId = Guid.Parse(saved.Connection.Id);
        var connection = await db.ModelConnections.SingleAsync(c => c.Id == connectionId);
        Assert.DoesNotContain("initial-secret", connection.EncryptedApiKey!);
        Assert.DoesNotContain("refresh-secret", connection.EncryptedApiKey!);
        Assert.DoesNotContain("initial-secret", System.Text.Json.JsonSerializer.Serialize(saved));

        async Task<ModelEndpoint> ResolveAsync()
        {
            await using var context = new AutobotsDbContext(options);
            var row = await context.ModelConnections.SingleAsync(c => c.Id == connectionId);
            return await new SubscriptionCredentials(context, secrets, oauth).ResolveAsync(row, default);
        }

        var results = await Task.WhenAll(ResolveAsync(), ResolveAsync());
        Assert.All(results, result => Assert.Equal("new-secret", result.ApiKey));
        Assert.Equal(2, calls);
        await db.Entry(connection).ReloadAsync();
        Assert.DoesNotContain("new-refresh-secret", connection.EncryptedApiKey!);
    }

    [Fact]
    public async Task Copilot_device_authorization_completes_in_background_and_notifies_owner()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var options = RetryingOptions(postgres.GetConnectionString());
        await using (var setup = new AutobotsDbContext(options))
        {
            await setup.Database.MigrateAsync();
        }

        var polls = 0;
        var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsolutePath;
            return Task.FromResult(url switch
            {
                "/login/device/code" => Json("""{"device_code":"device-secret","user_code":"ABCD-1234","interval":1,"expires_in":900}"""),
                "/login/oauth/access_token" => Interlocked.Increment(ref polls) == 1
                    ? Json("""{"error":"authorization_pending"}""")
                    : Json("""{"access_token":"github-secret"}"""),
                "/copilot_internal/v2/token" => Json($$"""{"token":"copilot-secret","expires_at":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}"""),
                _ => throw new InvalidOperationException(),
            });
        });
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddScoped<AutobotsDbContext>();
        services.AddSingleton(secrets);
        services.AddSingleton<IHttpClientFactory>(new Factory(handler));
        services.AddScoped<SubscriptionOAuth>();
        services.AddScoped<ModelSignInService>();
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<ModelSignInWorker>>(NullLogger<ModelSignInWorker>.Instance);
        services.AddSingleton<ModelSignInWorker>();
        await using var root = services.BuildServiceProvider();
        var worker = root.GetRequiredService<ModelSignInWorker>();
        await worker.StartAsync(default);

        await using var listener = new NpgsqlConnection(postgres.GetConnectionString());
        await listener.OpenAsync();
        await using (var listen = new NpgsqlCommand("LISTEN autobots_signals", listener))
        {
            await listen.ExecuteNonQueryAsync();
        }

        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
        var owner = new Account { UserName = "owner" };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<ModelSignInService>();
        var started = await service.StartAsync(owner.Id, new(SubscriptionOAuth.Copilot, "Copilot", "m"), default);
        Assert.Equal("ABCD-1234", started.UserCode);
        Assert.DoesNotContain("device-secret", System.Text.Json.JsonSerializer.Serialize(started));
        var login = Guid.Parse(started.LoginId);
        Assert.Equal("pending", (await service.GetAsync(owner.Id, login, default)).Status);
        var groups = new Groups();
        var hub = new ChatHub(db) { Context = new Caller(owner.Id), Groups = groups };
        var ownTopic = ModelSignInService.Topic(owner.Id, login);
        await hub.Subscribe(ownTopic);
        Assert.Equal([ownTopic], groups.Joined);
        await Assert.ThrowsAsync<HubException>(() => hub.Subscribe(ModelSignInService.Topic(owner.Id, Guid.NewGuid())));
        await Assert.ThrowsAsync<HubException>(() => hub.Subscribe(ownTopic.ToUpperInvariant()));
        var stranger = Guid.NewGuid();
        hub.Context = new Caller(stranger);
        await Assert.ThrowsAsync<HubException>(() => hub.Subscribe(ownTopic));
        await Assert.ThrowsAsync<HubException>(() => hub.Subscribe(ModelSignInService.Topic(stranger, login)));
        string? topic = null;
        listener.Notification += (_, e) => topic = e.Payload;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await listener.WaitAsync(timeout.Token);
        Assert.Equal(ModelSignInService.Topic(owner.Id, login), topic);
        var result = await service.GetAsync(owner.Id, login, default);
        Assert.Equal("connected", result.Status);
        Assert.NotNull(result.Connection);
        var row = await db.ModelConnections.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(result.Connection.Id));
        Assert.DoesNotContain("github-secret", row.EncryptedApiKey!);
        Assert.DoesNotContain("copilot-secret", row.EncryptedApiKey!);
        Assert.Equal(2, polls);
        await worker.StopAsync(default);
    }

    [Fact]
    public async Task Expired_enterprise_credential_refreshes_at_the_company_host()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var options = RetryingOptions(postgres.GetConnectionString());
        await using var db = new AutobotsDbContext(options);
        await db.Database.MigrateAsync();
        var owner = new Account { UserName = "owner" };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var credential = new SubscriptionCredential("old-secret", "github-secret", DateTimeOffset.UtcNow.AddMinutes(-1), "company.ghe.com");
        var connection = new ModelConnection
        {
            AccountId = owner.Id,
            Name = "Copilot",
            Kind = SubscriptionOAuth.Copilot,
            EncryptedApiKey = secrets.Protect(System.Text.Json.JsonSerializer.Serialize(credential)),
        };
        db.ModelConnections.Add(connection);
        await db.SaveChangesAsync();

        string? host = null;
        var oauth = new SubscriptionOAuth(new Factory(new Handler(request =>
        {
            host = request.RequestUri!.Host;
            return Task.FromResult(Json($$"""{"token":"enterprise-secret","expires_at":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}"""));
        })));

        await using var context = new AutobotsDbContext(options);
        var row = await context.ModelConnections.SingleAsync(c => c.Id == connection.Id);
        var endpoint = await new SubscriptionCredentials(context, secrets, oauth).ResolveAsync(row, default);
        Assert.Equal("api.company.ghe.com", host);
        Assert.Equal("https://copilot-api.company.ghe.com", endpoint.BaseUrl);
        Assert.Equal("enterprise-secret", endpoint.ApiKey);

        // The refresh keeps the company address so the next refresh also uses it.
        await using var fresh = new AutobotsDbContext(options);
        var saved = await fresh.ModelConnections.AsNoTracking().SingleAsync(c => c.Id == connection.Id);
        var stored = System.Text.Json.JsonSerializer.Deserialize<SubscriptionCredential>(secrets.Unprotect(saved.EncryptedApiKey!))!;
        Assert.Equal("company.ghe.com", stored.EnterpriseDomain);
        Assert.Equal("enterprise-secret", stored.Access);
    }

    [Fact]
    public async Task Sign_in_without_a_name_uses_the_provider_label()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var options = RetryingOptions(postgres.GetConnectionString());
        await using var db = new AutobotsDbContext(options);
        await db.Database.MigrateAsync();
        var owner = new Account { UserName = "owner" };
        db.Users.Add(owner);
        await db.SaveChangesAsync();

        var oauth = new SubscriptionOAuth(new Factory(new Handler(request =>
            Task.FromResult(request.RequestUri!.AbsolutePath == "/login/device/code"
                ? Json("""{"device_code":"device-secret","user_code":"ABCD-1234","interval":1,"expires_in":900}""")
                : throw new InvalidOperationException()))));
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        using var root = new ServiceCollection().BuildServiceProvider();
        using var worker = new ModelSignInWorker(root.GetRequiredService<IServiceScopeFactory>(), NullLogger<ModelSignInWorker>.Instance);
        var service = new ModelSignInService(db, secrets, oauth, worker);

        await service.StartAsync(owner.Id, new(SubscriptionOAuth.Claude, null, null), default);
        await service.StartAsync(owner.Id, new(SubscriptionOAuth.Copilot, null, null), default);
        await service.StartAsync(owner.Id, new(SubscriptionOAuth.Copilot, null, null, "company.ghe.com"), default);

        var rows = await db.ModelSignIns.AsNoTracking().ToListAsync();
        Assert.Equal(SubscriptionOAuth.ClaudeLabel, rows.Single(r => r.Provider == SubscriptionOAuth.Claude).Name);
        var plain = rows.Single(r => r.VerificationUri == "https://github.com/login/device");
        Assert.Equal(SubscriptionOAuth.CopilotLabel, plain.Name);
        var enterprise = rows.Single(r => r.VerificationUri == "https://company.ghe.com/login/device");
        Assert.Equal("GitHub Copilot (company.ghe.com)", enterprise.Name);
    }
}
