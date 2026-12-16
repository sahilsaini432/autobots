using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

// Applies the migrations, then exits. The api and worker wait for this to finish.
var builder = Host.CreateApplicationBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddIdentityStoreOptions();
builder.AddNpgsqlDbContext<AutobotsDbContext>("autobots", configureDbContextOptions: options =>
    options.UseSnakeCaseNamingConvention()
        .UseNpgsql(npgsql => npgsql.MigrationsAssembly(typeof(AutobotsDbContext).Assembly.GetName().Name)));

using var host = builder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
    await db.Database.MigrateAsync();
    // An install that had accounts before the admin area gets its oldest account as admin.
    await FirstAdmin.ClaimAsync(db, CancellationToken.None);
}
