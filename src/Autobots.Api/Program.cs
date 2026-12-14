using Autobots.Api.Bots;
using Autobots.Auth;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddAutobotsDatabase();
builder.AddNpgsqlDbContext<AutobotsDbContext>("autobots", configureDbContextOptions: options =>
    options.UseSnakeCaseNamingConvention()
        .UseNpgsql(npgsql => npgsql.MigrationsAssembly(typeof(AutobotsDbContext).Assembly.GetName().Name)));
builder.Services.AddAutobotsAuth(builder.Configuration);
builder.Services.AddBots();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapGet("/ping", () => Results.Ok(new { service = "api", time = DateTimeOffset.UtcNow }));
app.MapAutobotsAuth();
app.MapBots();
app.Run();

/// <summary>Lets the integration tests start the API in memory.</summary>
public partial class Program;
