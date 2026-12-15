using System.Reflection;
using Microsoft.AspNetCore.Http;

namespace Autobots.Serialization;

/// <summary>
/// A request body that endpoints read with Newtonsoft.Json. Declare a handler parameter as <c>Body&lt;T&gt;</c> for a required body
/// or <c>Body&lt;T&gt;?</c> for an optional one. A body that is not valid JSON gives a 400 reply.
/// </summary>
public sealed class Body<T>(T value) : IBindableFromHttpContext<Body<T>>
{
    public T Value { get; } = value;

    public static implicit operator T(Body<T> body) => body.Value;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "ASP.NET Core requires a static BindAsync on the bound type.")]
    public static async ValueTask<Body<T>?> BindAsync(HttpContext context, ParameterInfo parameter)
    {
        string text;
        using (var reader = new StreamReader(context.Request.Body))
        {
            text = await reader.ReadToEndAsync(context.RequestAborted);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return Json.Deserialize<T>(text) is { } value ? new Body<T>(value) : null;
        }
        catch (Newtonsoft.Json.JsonException)
        {
            throw new BadHttpRequestException("The request body is not valid JSON.");
        }
    }
}
