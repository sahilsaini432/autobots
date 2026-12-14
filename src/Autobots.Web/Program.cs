using Autobots.Web.Services;
using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddControllersWithViews(options => options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<IApiClient, ApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<ISecurityApi, SecurityApi>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IBotApiClient, BotApiClient>(client => client.BaseAddress = new Uri("https+http://api"));
builder.Services.AddHttpClient<IModelApiClient, ModelApiClient>(client => client.BaseAddress = new Uri("https+http://api"));

var app = builder.Build();

var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });
app.UseRouting();
app.UseAntiforgery();
app.MapDefaultEndpoints();
app.MapControllers();
app.Run();

// Lets the tests start the web app.
public partial class Program;
