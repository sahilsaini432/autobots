using Autobots.Serialization;
using System.Security.Claims;
using Autobots.Auth;
using Autobots.Auth.Spaces;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Autobots.Api.Chats;

public static class ChatExtensions
{
    public const string HubPath = "/hubs/chat";

    public static IServiceCollection AddChats(this IServiceCollection services)
    {
        services.AddSignalR().AddNewtonsoftJsonProtocol(options => options.PayloadSerializerSettings = Json.Settings);
        services.AddScoped<ISignalPublisher, PostgresSignalPublisher>();
        services.AddScoped<ChatService>();
        services.AddScoped<AttachmentStore>();
        services.AddSingleton<SignalListener>();
        services.AddHostedService(sp => sp.GetRequiredService<SignalListener>());
        return services;
    }

    /// <summary>Maps the chat routes under <c>/api/spaces/{id}</c> and the signal hub. Only members of the space may use the routes.</summary>
    public static IEndpointRouteBuilder MapChats(this IEndpointRouteBuilder app)
    {
        app.MapHub<ChatHub>(HubPath);

        var group = app.MapGroup("/api/spaces/{id:guid}")
            .RequireAuthorization(SpacePolicies.Member)
            .AddEndpointFilter(ClientErrors);

        group.MapGet("/threads", async (Guid id, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
            Reply.Ok(await service.ListAsync(id, AccountId(user), ct)));
        group.MapPost("/threads", async (Guid id, Body<ThreadRequest>? request, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
        {
            var thread = await service.CreateAsync(id, AccountId(user), request?.Value ?? new ThreadRequest(null), ct);
            return Reply.Created($"/api/spaces/{id}/threads/{thread.Id}", thread);
        });
        group.MapGet("/threads/{threadId:guid}", async (Guid id, Guid threadId, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
            Reply.Ok(await service.GetAsync(id, AccountId(user), threadId, ct)));
        group.MapPatch("/threads/{threadId:guid}", async (Guid id, Guid threadId, Body<ThreadRenameRequest> request, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
            Reply.Ok(await service.RenameAsync(id, AccountId(user), threadId, request.Value, ct)));
        group.MapDelete("/threads/{threadId:guid}", async (Guid id, Guid threadId, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, AccountId(user), threadId, ct);
            return Results.NoContent();
        });

        group.MapGet("/threads/{threadId:guid}/messages", async (Guid id, Guid threadId, int? afterSeq, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
            Reply.Ok(await service.MessagesAsync(id, AccountId(user), threadId, afterSeq ?? -1, ct)));
        group.MapPost("/threads/{threadId:guid}/messages", async (Guid id, Guid threadId, Body<MessageRequest> request, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
        {
            var (message, created) = await service.SendAsync(id, AccountId(user), threadId, request, ct);
            return created ? Reply.Created($"/api/spaces/{id}/threads/{threadId}/messages?afterSeq={message.Seq - 1}", message) : Reply.Ok(message);
        });

        group.MapGet("/threads/{threadId:guid}/run", async (Guid id, Guid threadId, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
            Reply.Ok(await service.RunStateAsync(id, AccountId(user), threadId, ct)));
        group.MapPost("/threads/{threadId:guid}/run/stop", async (Guid id, Guid threadId, ClaimsPrincipal user, ChatService service, CancellationToken ct) =>
        {
            await service.StopRunAsync(id, AccountId(user), threadId, ct);
            return Results.NoContent();
        });

        // The upload route reads the form itself, so the minimal API needs no antiforgery check. The API uses a bearer token or a cookie that the web app forwards.
        group.MapPost("/attachments", async (Guid id, HttpRequest request, AttachmentStore store, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                throw new InvalidRequestException("Send the file as a form upload.");
            }

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.Count > 0 ? form.Files[0] : throw new InvalidRequestException("The upload has no file.");
            await using var content = file.OpenReadStream();
            return Reply.Created("", await store.SaveAsync(id, file.FileName, file.ContentType, content, ct));
        }).DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(AttachmentStore.MaxBytes + 1024 * 1024));
        group.MapGet("/attachments/{attachmentId:guid}", async (Guid id, Guid attachmentId, ClaimsPrincipal user, HttpContext http, AttachmentStore store, CancellationToken ct) =>
        {
            var (attachment, content) = await store.OpenAsync(id, AccountId(user), attachmentId, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(content, attachment.ContentType, attachment.FileName);
        });
        return app;
    }

    private static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async ValueTask<object?> ClientErrors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (ClientException e)
        {
            return Reply.Json(new { error = e.Message }, e.StatusCode);
        }
    }
}
