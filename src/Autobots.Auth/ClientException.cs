namespace Autobots.Auth;

/// <summary>A refusal that the caller causes. Let it propagate. The API turns it into a problem response.</summary>
public abstract class ClientException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class NotFoundException(string message) : ClientException(message, 404);

public sealed class ForbiddenException(string message) : ClientException(message, 403);

public sealed class ConflictException(string message) : ClientException(message, 409);

public sealed class InvalidRequestException(string message) : ClientException(message, 400);
