using Autobots.Web.Services;

namespace Autobots.Web.Models;

/// <param name="NewKey">Set only on the response that creates a key. The page shows the secret once.</param>
public sealed record SettingsPage(
    IReadOnlyList<ApiKeyItem> ApiKeys,
    IReadOnlyList<PasskeyItem> Passkeys,
    NewApiKey? NewKey = null,
    string? Error = null,
    ComputerSettingsInfo? Computers = null,
    NotificationSettingsInfo? Notifications = null,
    bool IsAdmin = false);
