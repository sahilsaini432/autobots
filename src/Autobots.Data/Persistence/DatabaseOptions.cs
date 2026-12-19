using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Data.Persistence;

public static class DatabaseOptions
{
    /// <summary>Identity reads its store schema version from the app services. Version 3 adds the passkey table.</summary>
    public static void ConfigureIdentityStore(StoreOptions stores) => stores.SchemaVersion = IdentitySchemaVersions.Version3;

    public static IServiceCollection AddIdentityStoreOptions(this IServiceCollection services)
    {
        services.Configure<IdentityOptions>(options => ConfigureIdentityStore(options.Stores));
        return services;
    }

    private static readonly ServiceProvider IdentityServices = new ServiceCollection()
        .AddIdentityStoreOptions()
        .BuildServiceProvider();

    /// <summary>The one place that sets Npgsql and snake_case names for the context.</summary>
    public static DbContextOptionsBuilder<AutobotsDbContext> Configure(DbContextOptionsBuilder<AutobotsDbContext> options, string connectionString)
    {
        // A context built outside the app (migrations tool, tests) has no app services, so give it the same schema version.
        options.UseApplicationServiceProvider(IdentityServices)
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(AutobotsDbContext).Assembly.GetName().Name))
            .UseSnakeCaseNamingConvention();
        return options;
    }
}
