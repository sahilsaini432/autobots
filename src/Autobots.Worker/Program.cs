using Autobots.Agent;
using Autobots.Agent.Routines;
using Autobots.Data.Persistence;
using Autobots.Messaging;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;

// A web host, so the worker can answer /health and /alive for Aspire.
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddAutobotsDatabase();
builder.Services.AddIdentityStoreOptions();
builder.AddNpgsqlDbContext<AutobotsDbContext>("autobots", configureDbContextOptions: options =>
    options.UseSnakeCaseNamingConvention()
        .UseNpgsql(npgsql => npgsql.MigrationsAssembly(typeof(AutobotsDbContext).Assembly.GetName().Name)));
// The model roles need the same key ring as the api, and the key ring lives in the database.
builder.Services.AddModels();
builder.Services.AddAgent();
builder.Services.AddAgentRecovery();
builder.Services.AddRoutineScheduler();
builder.Services.AddMessaging(builder.Configuration);
builder.Services.AddMessagingHost();

var app = builder.Build();
app.MapDefaultEndpoints();
app.Run();
