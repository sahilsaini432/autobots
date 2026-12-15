using System.Text;
using Microsoft.AspNetCore.Http;

namespace Autobots.Serialization;

/// <summary>The replacements for <c>Results.Ok</c>, <c>Results.Created</c> and <c>Results.Json</c>. They write the body with Newtonsoft.Json.</summary>
public static class Reply
{
    public static IResult Ok(object? value) => new JsonResult(value, StatusCodes.Status200OK);

    public static IResult Created(string location, object? value) => new JsonResult(value, StatusCodes.Status201Created, location);

    public static IResult Json(object? value, int statusCode) => new JsonResult(value, statusCode);

    public static IResult BadRequest(object? value) => Json(value, StatusCodes.Status400BadRequest);

    public static IResult NotFound(object? value) => Json(value, StatusCodes.Status404NotFound);

    public static IResult Conflict(object? value) => Json(value, StatusCodes.Status409Conflict);

    private sealed class JsonResult(object? value, int statusCode, string? location = null) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
            response.StatusCode = statusCode;
            if (location is not null)
            {
                response.Headers.Location = location;
            }

            response.ContentType = "application/json; charset=utf-8";
            await response.WriteAsync(Autobots.Serialization.Json.Serialize(value), Encoding.UTF8, httpContext.RequestAborted);
        }
    }
}
