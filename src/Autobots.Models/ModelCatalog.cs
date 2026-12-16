namespace Autobots.Models;

/// <summary>
/// A hosted provider that speaks the OpenAI chat protocol. A row is product data: the connection stores the row id as its kind,
/// and <see cref="ModelProviders"/> maps it to the protocol and the address.
/// </summary>
/// <param name="BaseUrlEditable">True for a server the person runs or routes themselves, such as Ollama. The address is a starting point.</param>
/// <param name="Popular">The place in the short list that the UI shows first. Rows without it follow by name.</param>
internal sealed record ModelCatalogRow(string Id, string Label, string BaseUrl, bool BaseUrlEditable = false, int? Popular = null, string? RecommendedModel = null);

internal static class ModelCatalog
{
    public static readonly IReadOnlyList<ModelCatalogRow> Rows =
    [
        new("openai", "OpenAI", "https://api.openai.com/v1", Popular: 2, RecommendedModel: "gpt-6-luna"),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", Popular: 3, RecommendedModel: "anthropic/claude-haiku-5.5"),
        new("google", "Google", "https://generativelanguage.googleapis.com/v1beta/openai", Popular: 4, RecommendedModel: "gemini-4-hydrogen"),
        new("groq", "Groq", "https://api.groq.com/openai/v1", RecommendedModel: "openai/gpt-oss-120b"),
        new("xai", "xAI", "https://api.x.ai/v1"),
        new("deepseek", "DeepSeek", "https://api.deepseek.com", RecommendedModel: "deepseek-flash"),
        new("mistral", "Mistral", "https://api.mistral.ai/v1"),
        new("cerebras", "Cerebras", "https://api.cerebras.ai/v1"),
        new("minimax", "MiniMax", "https://api.minimax.io/v1", RecommendedModel: "MiniMax-M3"),
        new("cloudflare-workers-ai", "Cloudflare Workers AI", "https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1", BaseUrlEditable: true, RecommendedModel: "@cf/openai/gpt-oss-20b"),
        new("huggingface", "Hugging Face", "https://router.huggingface.co/v1"),
        new("zai", "Z.ai", "https://api.z.ai/api/paas/v4"),
        new("together", "Together", "https://api.together.xyz/v1"),
        new("fireworks", "Fireworks", "https://api.fireworks.ai/inference/v1"),
        new("ollama", "Ollama", "http://localhost:11434/v1", BaseUrlEditable: true),
        new("vllm", "vLLM", "http://localhost:8000/v1", BaseUrlEditable: true),
    ];
}
