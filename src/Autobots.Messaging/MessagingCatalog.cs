using Autobots.Auth;

namespace Autobots.Messaging;

/// <param name="Name">The field name in a connect request. The JSON settings keep dictionary keys exactly as sent.</param>
/// <param name="Label">The name of the value, as the connect form shows it.</param>
/// <param name="Secret">True when the value is secret and the form hides it.</param>
public sealed record MessagingField(string Name, string Label, bool Secret);

/// <param name="Help">Text that tells where to get the values.</param>
public sealed record MessagingApp(string Id, string Label, string Help, IReadOnlyList<MessagingField> Fields);

/// <summary>
/// The messaging apps that a bot can use. This is product data: a new app is a new row here and a new <see cref="IMessagingProvider"/>.
/// </summary>
public static class MessagingCatalog
{
    public const string Discord = "discord";
    public const string Teams = "teams";

    public static readonly IReadOnlyList<MessagingApp> All =
    [
        new(Discord, "Discord", "Create an application in the Discord developer portal, add a bot and copy its token.", [new("token", "Bot token", true)]),
        new(Teams, "Microsoft Teams", "Install the Teams CLI and run teams app create --name \"My bot\" --messaging-mode socket. Copy the three values that it shows. Each bot needs its own Teams app.", [new("clientId", "Client ID", false), new("clientSecret", "Client secret", true), new("tenantId", "Tenant ID", false)]),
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
