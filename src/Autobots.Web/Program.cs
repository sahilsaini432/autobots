using Autobots.Web.Services;
using Microsoft.AspNetCore.StaticFiles;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddControllersWithViews(options => options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<IApiClient, ApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<ISecurityApi, SecurityApi>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IBotApiClient, BotApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IGroupApiClient, GroupApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IRoutineApiClient, RoutineApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IIntegrationApiClient, IntegrationApiClient>(client => client.BaseAddress = new Uri("https+http://api")).AddLongResilienceHandler();
builder.Services.AddHttpClient<IModelApiClient, ModelApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IMessagingApiClient, MessagingApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IDeviceApiClient, DeviceApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IAdminApiClient, AdminApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<INotificationApiClient, NotificationApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IPageApiClient, PageApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IKnowledgeApiClient, KnowledgeApiClient>(client => client.BaseAddress = new Uri("https+http://api")).AddLongResilienceHandler();
// The first start of a computer can download its image, so these clients wait longer.
builder.Services.AddHttpClient<IComputerApiClient, ComputerApiClient>(client => client.BaseAddress = new Uri("https+http://api")).AddLongResilienceHandler();
builder.Services.AddHttpClient<IScreenApiClient, ScreenApiClient>(client => client.BaseAddress = new Uri("https+http://api")).AddLongResilienceHandler();
builder.Services.AddHttpClient<IScreenTargetApi, ScreenTargetApi>(client => client.BaseAddress = new Uri("https+http://api"));
// The screen proxy forwards pages and WebSockets itself, one destination per request, so it uses
// the forwarder client directly instead of the routed proxy.
builder.Services.AddSingleton(_ => new HttpMessageInvoker(new SocketsHttpHandler()));
builder.Services.AddScoped<ScreenProxy>();

// The browser cannot reach the API, so the web app forwards the SignalR hub. Web sockets keep every connection on one api instance.
// The CLI also reaches the API through the web app. That route needs an Authorization header and drops cookies, so a page
// on another site cannot use the cookie session of a browser through it. The device sign-in of the CLI needs no header.
IReadOnlyList<IReadOnlyDictionary<string, string>> noCookies = [new Dictionary<string, string> { ["RequestHeaderRemove"] = "Cookie" }];
builder.Services.AddReverseProxy()
    .LoadFromMemory(
        [
            new RouteConfig { RouteId = "hubs", ClusterId = "api", Match = new RouteMatch { Path = "/hubs/{**rest}" } },
            new RouteConfig
            {
                RouteId = "api",
                ClusterId = "api",
                Match = new RouteMatch { Path = "/api/{**rest}", Headers = [new RouteHeader { Name = "Authorization", Mode = HeaderMatchMode.Exists }] },
                Transforms = noCookies,
            },
            new RouteConfig { RouteId = "device", ClusterId = "api", Match = new RouteMatch { Path = "/api/auth/device/{action:regex(^(start|token)$)}" }, Transforms = noCookies },
            new RouteConfig
            {
                RouteId = "github-webhook",
                ClusterId = "api",
                Match = new RouteMatch { Path = "/api/bots/{botId:guid}/messaging/github/webhook", Methods = ["POST"] },
                Transforms = noCookies,
            },
        ],
        [new ClusterConfig { ClusterId = "api", HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromMinutes(5) }, Destinations = new Dictionary<string, DestinationConfig> { ["api"] = new() { Address = "https+http://api" } } }])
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
// The screen routes forward to the gateway of a computer, one destination per request, after the
// API checks the capability. The catch-all carries the noVNC module subpaths of the embed page.
app.Map("/novnc/session/{policy}/{capability}/{**rest}", async (HttpContext http, ScreenProxy proxy) => await proxy.HandleAsync(http));
app.MapReverseProxy();
app.Run();

// Lets the tests start the web app.
public partial class Program;
