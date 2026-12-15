using Autobots.Web.Services;
using Microsoft.AspNetCore.StaticFiles;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddControllersWithViews(options => options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<IApiClient, ApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<ISecurityApi, SecurityApi>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IBotApiClient, BotApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IRoutineApiClient, RoutineApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IIntegrationApiClient, IntegrationApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IModelApiClient, ModelApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IMessagingApiClient, MessagingApiClient>(client => client.BaseAddress = new Uri("https+http://api"));

// The browser cannot reach the API, so the web app forwards the SignalR hub. Web sockets keep every connection on one api instance.
builder.Services.AddReverseProxy()
    .LoadFromMemory(
        [new RouteConfig { RouteId = "hubs", ClusterId = "api", Match = new RouteMatch { Path = "/hubs/{**rest}" } }],
        [new ClusterConfig { ClusterId = "api", Destinations = new Dictionary<string, DestinationConfig> { ["api"] = new() { Address = "https+http://api" } } }])
    .AddServiceDiscoveryDestinationResolver();
builder.Services.AddHttpClient<IChatApiClient, ChatApiClient>(client => client.BaseAddress = new Uri("https+http://api"));

var app = builder.Build();

var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });
app.UseRouting();
app.UseAntiforgery();
app.MapDefaultEndpoints();
app.MapControllers();
app.MapReverseProxy();
app.Run();

// Lets the tests start the web app.
public partial class Program;
