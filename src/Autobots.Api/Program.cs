using Autobots.Serialization;
using Autobots.Agent;
using Autobots.Api.Bots;
using Autobots.Api.Groups;
using Autobots.Api.Admin;
using Autobots.Api.Chats;
using Autobots.Api.Devices;
using Autobots.Api.Computers;
using Autobots.Api.Integrations;
using Autobots.Api.Memory;
using Autobots.Api.Pages;
using Autobots.Api.Push;
using Autobots.Api.Screens;
using Autobots.Api.Skills;
using Autobots.Api.Tools;
using Autobots.Api.Routines;
using Autobots.Auth;
using Autobots.Data.Persistence;
using Autobots.Messaging;
using Autobots.Models;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddAutobotsDatabase();
builder.AddNpgsqlDbContext<AutobotsDbContext>("autobots", configureDbContextOptions: options =>
    options.UseSnakeCaseNamingConvention()
        .UseNpgsql(npgsql => npgsql.MigrationsAssembly(typeof(AutobotsDbContext).Assembly.GetName().Name)));
builder.Services.AddAutobotsAuth(builder.Configuration);
builder.Services.AddBots();
builder.Services.AddGroups();
builder.Services.AddModels();
builder.Services.AddAgent();
builder.Services.AddChats();
builder.Services.AddToolSettings();
builder.Services.AddIntegrationSettings();
builder.Services.AddRoutines();
builder.Services.AddScreens();
builder.Services.AddMessaging(builder.Configuration);

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapDefaultEndpoints();
app.MapGet("/ping", () => Reply.Ok(new { service = "api", time = DateTimeOffset.UtcNow }));
app.MapAutobotsAuth();
app.MapBots();
app.MapGroups();
app.MapModels();
app.MapChats();
app.MapTools();
app.MapIntegrations();
app.MapRoutines();
app.MapScreens();
app.MapComputers();
app.MapMemory();
app.MapSkills();
app.MapPages();
app.MapPush();
app.MapAdmin();
app.MapDeviceLogin();
app.MapMessaging();
app.Run();

/// <summary>Lets the integration tests start the API in memory.</summary>
public partial class Program;
