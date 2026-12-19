using System.Security.Claims;
using Autobots.Data.Persistence;
using Autobots.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Chats;

/// <summary>
/// Clients join a topic group and get a content-free <c>changed</c> signal when it changes.
/// After a signal the client reads the data again over the normal API.
/// </summary>
[Authorize]
public sealed class ChatHub(AutobotsDbContext db) : Hub
{
    /// <summary>Joins a topic belonging to the current account.</summary>
    public async Task Subscribe(string topic)
    {
        if (!Guid.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
            || !await MayJoinAsync(topic, accountId))
        {
            throw new HubException("This topic is not available.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, topic);
    }

    public Task Unsubscribe(string topic) => Groups.RemoveFromGroupAsync(Context.ConnectionId, topic);

    private async Task<bool> MayJoinAsync(string topic, Guid accountId)
    {
        var ct = Context.ConnectionAborted;
        var parts = topic.Split(':');
        if (parts is ["thread", var thread] && Guid.TryParse(thread, out var threadId) && topic == ChatTopics.Thread(threadId))
        {
            return await db.Threads.AnyAsync(t => t.Id == threadId && t.AccountId == accountId, ct);
        }

        if (parts is ["threads", var space, var account]
            && Guid.TryParse(space, out var spaceId) && Guid.TryParse(account, out var topicAccount)
            && topic == ChatTopics.Threads(spaceId, topicAccount) && topicAccount == accountId)
        {
            return await db.SpaceMembers.AnyAsync(m => m.SpaceId == spaceId && m.AccountId == accountId, ct);
        }

        if (parts is ["model-sign-in", var owner, var login]
            && Guid.TryParse(owner, out var topicOwner) && Guid.TryParse(login, out var loginId)
            && topicOwner == accountId && topic == ModelSignInService.Topic(topicOwner, loginId))
        {
            return await db.ModelSignIns.AnyAsync(s => s.Id == loginId && s.AccountId == accountId, ct);
        }

        return false;
    }
}
