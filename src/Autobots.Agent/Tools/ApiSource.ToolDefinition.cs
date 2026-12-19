namespace Autobots.Agent.Tools;

/// <summary>The text that the model reads for the tools of a GraphQL source.</summary>
public static class GraphQlDefinitions
{
    public const string ArgumentsSchema = """
        {
          "type": "object",
          "properties": {
            "query": { "type": "string", "description": "The GraphQL document to run." },
            "variables": { "type": "object", "description": "The values of the variables of the document." }
          },
          "required": ["query"]
        }
        """;

    public static string Query(string schema) => $"Run a GraphQL query. The schema is:\n{schema}";

    public static string Mutation(string schema) => $"Run a GraphQL mutation. This can change data. The schema is:\n{schema}";
}
