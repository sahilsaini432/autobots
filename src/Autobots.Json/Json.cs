using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Autobots.Serialization;

/// <summary>The one place that sets how the product reads and writes JSON. It uses Newtonsoft.Json with camelCase names.</summary>
public static class Json
{
    public static JsonSerializerSettings Settings { get; } = CreateSettings();

    public static string Serialize(object? value) => JsonConvert.SerializeObject(value, Settings);

    public static T? Deserialize<T>(string text) => JsonConvert.DeserializeObject<T>(text, Settings);

    /// <summary>Reads text into a token tree. Dates stay as strings.</summary>
    public static JToken Parse(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
        return JToken.Load(reader);
    }

    private static JsonSerializerSettings CreateSettings() => new()
    {
        // The names of dictionary keys are data (a header, an environment variable), so they keep their case.
        ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false } },
        DateParseHandling = DateParseHandling.None,
    };
}
