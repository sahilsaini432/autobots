using System.Text.Json;

namespace Autobots.Models;

/// <summary>One Copilot model that a person can use. <see cref="UsesResponses"/> is true only when the model serves no <c>/chat/completions</c> endpoint.</summary>
internal sealed record CopilotModel(string Id, bool UsesResponses);

/// <summary>Filters the Copilot model list down to the models a person can use.</summary>
internal static class CopilotModels
{
    private const string ChatCompletions = "/chat/completions";
    private const string Responses = "/responses";

    /// <summary>Keeps the usable entries in the order the server gives them. A field with a wrong JSON type reads as absent.</summary>
    public static IReadOnlyList<CopilotModel> Parse(IReadOnlyList<JsonElement> items)
    {
        var models = new List<CopilotModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var modelId = id.GetString();
            // The first entry of an id claims it, so a duplicate never replaces the first.
            if (modelId is not { Length: > 0 } || !seen.Add(modelId) || !Usable(item, out var usesResponses))
            {
                continue;
            }

            models.Add(new CopilotModel(modelId, usesResponses));
        }

        return models;
    }

    private static bool Usable(JsonElement item, out bool usesResponses)
    {
        usesResponses = false;

        if (item.TryGetProperty("capabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() != "chat")
        {
            return false;
        }

        if (item.TryGetProperty("model_picker_enabled", out var picker) && picker.ValueKind == JsonValueKind.False)
        {
            return false;
        }

        if (item.TryGetProperty("policy", out var policy)
            && policy.ValueKind == JsonValueKind.Object
            && policy.TryGetProperty("state", out var state)
            && state.ValueKind == JsonValueKind.String
            && state.GetString() != "enabled")
        {
            return false;
        }

        if (!item.TryGetProperty("supported_endpoints", out var endpoints) || endpoints.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        var hasChat = false;
        var hasResponses = false;
        foreach (var endpoint in endpoints.EnumerateArray())
        {
            if (endpoint.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            switch (endpoint.GetString())
            {
                case ChatCompletions:
                    hasChat = true;
                    break;
                case Responses:
                    hasResponses = true;
                    break;
            }
        }

        if (!hasChat && !hasResponses)
        {
            return false;
        }

        usesResponses = hasResponses && !hasChat;
        return true;
    }
}
