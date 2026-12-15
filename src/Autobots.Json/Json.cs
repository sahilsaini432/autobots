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
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        DateParseHandling = DateParseHandling.None,
    };
}
