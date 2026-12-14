namespace Autobots.Web.Models;

/// <summary>Values that a sign-in or sign-up page shows again after a failed submit. The password is never sent back.</summary>
public sealed record AuthPage(string? Email = null, string? Name = null, string? Error = null);
