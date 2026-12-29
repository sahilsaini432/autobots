using System.Net;
using Autobots.Serialization;

namespace Autobots.Web.Services;

/// <summary>Calls the group API with the cookie session of the current browser request.</summary>
public sealed class GroupApiClient(HttpClient http, IHttpContextAccessor accessor) : IGroupApiClient
{
    private sealed record GroupDto(Guid Id, string Name, Guid? LeadBotId, List<Guid> BotIds, DateTimeOffset CreatedAt);

    public async Task<IReadOnlyList<GroupInfo>> ListAsync(Guid spaceId, CancellationToken cancellationToken) =>
        (await ApiCalls.ReadAsync<List<GroupDto>>(http, accessor, Path(spaceId), cancellationToken))?
            .Select(ToInfo).ToList() ?? [];

    public async Task<GroupResult> GetAsync(Guid spaceId, Guid groupId, CancellationToken cancellationToken)
    {
        using var response = await ApiCalls.SendAsync(http, accessor, HttpMethod.Get, Path(spaceId, groupId), null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<GroupResult> CreateAsync(Guid spaceId, GroupInput input, CancellationToken cancellationToken)
    {
        using var response = await ApiCalls.SendAsync(http, accessor, HttpMethod.Post, Path(spaceId), input, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<GroupResult> UpdateAsync(Guid spaceId, Guid groupId, GroupInput input, CancellationToken cancellationToken)
    {
        using var response = await ApiCalls.SendAsync(http, accessor, HttpMethod.Put, Path(spaceId, groupId), input, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    public async Task<GroupResult> DeleteAsync(Guid spaceId, Guid groupId, CancellationToken cancellationToken)
    {
        using var response = await ApiCalls.SendAsync(http, accessor, HttpMethod.Delete, Path(spaceId, groupId), null, cancellationToken);
        return await ToResultAsync(response, cancellationToken);
    }

    private static string Path(Guid spaceId, Guid? groupId = null) => $"/api/spaces/{spaceId}/groups" + (groupId is { } id ? $"/{id}" : "");

    private static GroupInfo ToInfo(GroupDto group) => new(group.Id, group.Name, group.LeadBotId, group.BotIds);

    private static async Task<GroupResult> ToResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            var group = response.StatusCode == HttpStatusCode.NoContent
                ? null
                : await response.Content.ReadJsonAsync<GroupDto>(cancellationToken);
            return new GroupResult(true, null, group is null ? null : ToInfo(group));
        }

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new GroupResult(false, "This group is not available.", Missing: true);
        }

        return new GroupResult(false, await ApiCalls.ReadErrorAsync(response, cancellationToken));
    }
}
