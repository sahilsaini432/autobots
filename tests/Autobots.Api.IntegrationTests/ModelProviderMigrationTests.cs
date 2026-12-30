using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Testcontainers.PostgreSql;

namespace Autobots.Api.IntegrationTests;

public sealed class ModelProviderMigrationTests
{
    private static DbContextOptions<AutobotsDbContext> RetryingOptions(string connectionString)
    {
        var options = DatabaseOptions.Configure(new DbContextOptionsBuilder<AutobotsDbContext>(), connectionString);
        options.UseNpgsql(npgsql => npgsql.EnableRetryOnFailure());
        return options.Options;
    }

    [Fact]
    public async Task Removed_provider_rows_convert_or_disappear()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        var options = RetryingOptions(postgres.GetConnectionString());

        Guid openrouterId, ollamaId, anthropicId, subscriptionId, copilotId, compatibleId;
        await using (var db = new AutobotsDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("ComputerNameUnique");
            var space = new Space { Name = "space" };
            db.Spaces.Add(space);
            var openrouter = new ModelConnection { SpaceId = space.Id, Name = "OpenRouter", Kind = "openrouter", EncryptedApiKey = "openrouter-secret" };
            var ollama = new ModelConnection { SpaceId = space.Id, Name = "Ollama", Kind = "ollama", BaseUrl = "http://my-ollama:1234/v1" };
            var anthropic = new ModelConnection { SpaceId = space.Id, Name = "Anthropic", Kind = "anthropic" };
            var subscription = new ModelConnection { SpaceId = space.Id, Name = "Claude", Kind = "anthropic-subscription", EncryptedApiKey = "claude-secret" };
            var copilot = new ModelConnection { SpaceId = space.Id, Name = "Copilot", Kind = "github-copilot", EncryptedApiKey = "copilot-secret" };
            var compatible = new ModelConnection { SpaceId = space.Id, Name = "Custom", Kind = "openai-compatible", BaseUrl = "https://example.com/v1" };
            db.ModelConnections.AddRange(openrouter, ollama, anthropic, subscription, copilot, compatible);
            db.ModelRoleAssignments.Add(new ModelRoleAssignment { SpaceId = space.Id, Role = "main", ModelConnectionId = anthropic.Id, ModelId = "claude" });
            await db.SaveChangesAsync();
            // The entity has columns of later migrations, so the row goes in with the columns of this one.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO bots (id, space_id, name, description, instructions, color, model_connection_id, model_id, created_at, updated_at)
                VALUES ({Guid.NewGuid()}, {space.Id}, 'bot', '', '', '', {anthropic.Id}, 'claude', now(), now())
                """);
            openrouterId = openrouter.Id;
            ollamaId = ollama.Id;
            anthropicId = anthropic.Id;
            subscriptionId = subscription.Id;
            copilotId = copilot.Id;
            compatibleId = compatible.Id;
        }

        await using (var db = new AutobotsDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        await using var read = new AutobotsDbContext(options);
        var converted = await read.ModelConnections.SingleAsync(c => c.Id == openrouterId);
        Assert.Equal("openai-compatible", converted.Kind);
        Assert.Equal("https://openrouter.ai/api/v1", converted.BaseUrl);
        Assert.Equal("openrouter-secret", converted.EncryptedApiKey);

        var local = await read.ModelConnections.SingleAsync(c => c.Id == ollamaId);
        Assert.Equal("openai-compatible", local.Kind);
        Assert.Equal("http://my-ollama:1234/v1", local.BaseUrl);

        Assert.Null(await read.ModelConnections.FirstOrDefaultAsync(c => c.Id == anthropicId));
        Assert.DoesNotContain(await read.ModelRoleAssignments.ToListAsync(), a => a.ModelConnectionId == anthropicId);
        var bot = await read.Bots.SingleAsync();
        Assert.Null(bot.ModelConnectionId);
        Assert.Null(bot.ModelId);

        var subscriptionRow = await read.ModelConnections.SingleAsync(c => c.Id == subscriptionId);
        Assert.Equal("anthropic-subscription", subscriptionRow.Kind);
        Assert.Equal("claude-secret", subscriptionRow.EncryptedApiKey);
        var copilotRow = await read.ModelConnections.SingleAsync(c => c.Id == copilotId);
        Assert.Equal("github-copilot", copilotRow.Kind);
        Assert.Equal("copilot-secret", copilotRow.EncryptedApiKey);
        var compatibleRow = await read.ModelConnections.SingleAsync(c => c.Id == compatibleId);
        Assert.Equal("openai-compatible", compatibleRow.Kind);
        Assert.Equal("https://example.com/v1", compatibleRow.BaseUrl);
        Assert.Equal(5, await read.ModelConnections.CountAsync());
    }
}
