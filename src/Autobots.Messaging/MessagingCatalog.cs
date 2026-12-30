using Autobots.Auth;

namespace Autobots.Messaging;

/// <param name="Name">The field name in a connect request. The JSON settings keep dictionary keys exactly as sent.</param>
/// <param name="Label">The name of the value, as the connect form shows it.</param>
/// <param name="Secret">True when the value is secret and the form hides it.</param>
public sealed record MessagingField(string Name, string Label, bool Secret, bool Optional = false);

/// <param name="Help">Text that tells where to get the values.</param>
public sealed record MessagingApp(string Id, string Label, string Help, IReadOnlyList<MessagingField> Fields, string? WebhookPath = null, string? WebhookHelp = null);

/// <summary>
/// The messaging apps that a bot can use. This is product data: a new app is a new row here and a new <see cref="IMessagingProvider"/>.
/// </summary>
public static class MessagingCatalog
{
    public const string Discord = "discord";
    public const string Teams = "teams";
    public const string GitHub = "github";

    public static readonly IReadOnlyList<MessagingApp> All =
    [
        new(Discord, "Discord", "Create an application in the Discord developer portal, add a bot and copy its token.", [new("token", "Bot token", true)]),
        new(Teams, "Microsoft Teams", "Install the Teams CLI and run teams app create --name \"My bot\" --messaging-mode socket. Copy the three values that it shows. Each bot needs its own Teams app.", [new("clientId", "Client ID", false), new("clientSecret", "Client secret", true), new("tenantId", "Tenant ID", false)]),
        new(GitHub, "GitHub",
            "Use a GitHub account for the bot and a token limited to its repositories, with Issues, Pull requests and Contents read/write access. Add the same token as the bot secret GH_TOKEN so it can push. For Enterprise Server, use GH_ENTERPRISE_TOKEN instead and set GH_HOST to its hostname. Anyone who comments on its assigned issues or pull requests can ask it to act; set risky tools to ask first.",
            [new("token", "Personal access token", true), new("webhookSecret", "Webhook secret", true), new("apiUrl", "Enterprise API URL", false, true)],
            "/api/bots/{botId}/messaging/github/webhook",
            "Add a repository or organization webhook using this URL, application/json and the secret above. Select Issues, Issue comments, Pull request reviews and Pull request review comments. Assign an issue to the bot account to start. GitHub does not retry failed deliveries; redeliver them from the webhook's Recent deliveries page."),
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
