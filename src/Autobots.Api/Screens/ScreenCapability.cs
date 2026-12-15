using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Autobots.Api.Screens;

/// <summary>What a capability allows: the screen of one bot on one computer, with the control lease of a control capability.</summary>
public sealed record ScreenScope(Guid BotId, Guid ComputerId, string? ControlLeaseId);

/// <summary>The sealed content of a capability: the direct gateway URL of the screen and its scope.</summary>
public sealed record ScreenTarget(string Url, ScreenScope Scope);

/// <summary>A capability that opened: the policy it names and the target it carries.</summary>
public sealed record OpenedScreen(string Policy, ScreenTarget Target);

/// <summary>
/// The capability tokens of the screen routes. A token seals the direct gateway URL of one screen
/// with AES-GCM, so the browser never sees the URL and the VNC token inside it. The key is the
/// SHA-256 of the shared secret and the additional authenticated data names the policy and the
/// expiry, as the TypeScript stack does. The api seals and opens; the web app never sees the secret.
/// </summary>
public static partial class ScreenCapability
{
    /// <summary>A capability stays valid for this time.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex TokenPattern();

    /// <summary>
    /// Seals a gateway URL into the capability path of the screen route. The URL keeps its nested
    /// path parameter, so the web app maps the WebSocket to the VNC socket without the token.
    /// </summary>
    public static string Seal(string url, string secret, string policy, ScreenScope scope, DateTimeOffset now)
    {
        var expiresAt = now.Add(Ttl).ToUnixTimeMilliseconds();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Payload(url, scope));
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        var aad = Encoding.UTF8.GetBytes($"{policy}:{expiresAt}");
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var cipher = new byte[payload.Length];
        var tag = new byte[TagBytes];
        using (var gcm = new AesGcm(key, TagBytes))
        {
            gcm.Encrypt(nonce, payload, cipher, tag, aad);
        }

        var token = Base64Url([.. nonce, .. cipher, .. tag]);
        var viewOnly = policy == "control" ? "false" : "true";
        // noVNC reads these from the browser URL. The path keeps its socket inside the capability
        // route, so the nested VNC token stays sealed server-side.
        return $"/novnc/session/{policy}/{expiresAt}.{token}/embed.html?view_only={viewOnly}&path=websockify";
    }

    /// <summary>
    /// Opens the capability of a screen route path. The path has the shape
    /// <c>/novnc/session/{view|control}/{expiresAt}.{token}/{rest}</c>. Returns null when the
    /// capability is malformed, tampered with, or expired.
    /// </summary>
    public static OpenedScreen? Open(string policy, string capability, string secret, DateTimeOffset now)
    {
        if (policy is not ("view" or "control"))
        {
            return null;
        }

        var dot = capability.IndexOf('.');
        if (dot <= 0 || !long.TryParse(capability[..dot], out var expiresAt)
            || expiresAt <= now.ToUnixTimeMilliseconds()
            || !TokenPattern().IsMatch(capability[(dot + 1)..]))
        {
            return null;
        }

        try
        {
            var base64 = capability[(dot + 1)..].Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var sealedBytes = Convert.FromBase64String(base64);
            if (sealedBytes.Length <= NonceBytes + TagBytes)
            {
                return null;
            }

            var key = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
            var aad = Encoding.UTF8.GetBytes($"{policy}:{expiresAt}");
            var cipher = sealedBytes[NonceBytes..^TagBytes];
            var tag = sealedBytes[^TagBytes..];
            var payload = new byte[cipher.Length];
            using (var gcm = new AesGcm(key, TagBytes))
            {
                gcm.Decrypt(sealedBytes[..NonceBytes], cipher, tag, payload, aad);
            }

            var decoded = JsonSerializer.Deserialize<Payload>(payload, JsonOptions);
            if (decoded is null || !IsHttpUrl(decoded.Url))
            {
                return null;
            }

            return new OpenedScreen(policy, new ScreenTarget(decoded.Url, decoded.Scope));
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record Payload(string Url, ScreenScope Scope);
}
