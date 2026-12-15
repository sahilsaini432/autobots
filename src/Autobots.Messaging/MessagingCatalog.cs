using Autobots.Auth;

namespace Autobots.Messaging;

/// <param name="CredentialLabel">The name of the credential, as the connect form shows it.</param>
/// <param name="Help">One sentence that tells where to get the credential.</param>
public sealed record MessagingApp(string Id, string Label, string CredentialLabel, string Help);

/// <summary>
/// The messaging apps that a bot can use. This is product data: a new app is a new row here and a new <see cref="IMessagingProvider"/>.
/// </summary>
public static class MessagingCatalog
{
    public const string Discord = "discord";

    public static readonly IReadOnlyList<MessagingApp> All =
    [
        new(Discord, "Discord", "Bot token", "Create an application in the Discord developer portal, add a bot and copy its token."),
    ];

    public static MessagingApp Find(string? id) =>
        All.FirstOrDefault(a => a.Id == id) ?? throw new InvalidRequestException("This messaging app is not supported.");
}

/// <summary>Finds the provider of an app by its id.</summary>
public sealed class MessagingProviders(IEnumerable<IMessagingProvider> providers)
{
    public IMessagingProvider Get(string id) =>
        providers.FirstOrDefault(p => p.Id == id) ?? throw new InvalidRequestException("This messaging app is not supported.");
}
