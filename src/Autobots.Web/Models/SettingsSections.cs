namespace Autobots.Web.Models;

/// <summary>A page of the settings overlay, in nav order.</summary>
public sealed record SettingsSection(string Id, string Label, string Href, string Icon, string Description = "");

public static class SettingsSections
{
    public static readonly SettingsSection General = new("general", "General", "/settings", "settings");
    public static readonly SettingsSection Models = new("models", "Models", "/settings/models", "cpu", "Which LLMs your bots use.");
    public static readonly SettingsSection Computers = new("computers", "Computers", "/settings/computers", "monitor", "Where your bots run commands and open apps.");
    public static readonly SettingsSection Memory = new("memory", "Memory", "/settings/memory", "brain", "What your bots remember.");
    public static readonly SettingsSection Notifications = new("notifications", "Notifications", "/settings/notifications", "bell", "What sends a push to this account.");

    public static SettingsSection? Find(string id) => new[] { General, Models, Computers, Memory, Notifications }.FirstOrDefault(s => s.Id == id);
}
