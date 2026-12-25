using CRISP.Server.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace CRISP.Server.Middleware;

/// <summary>
/// Global exception handler that maps exceptions to RFC 7807 ProblemDetails responses.
/// Never leaks stack traces or internal details in non-development environments.
/// </summary>
public sealed class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IHostEnvironment environment) : IExceptionHandler
{
    /// <summary>
    /// Handles an unhandled exception and writes a ProblemDetails response.
    /// </summary>
    /// <param name="httpContext">The current HTTP context.</param>
    /// <param name="exception">The exception to handle.</param>
    /// <param name="cancellationToken">A token that cancels response writing.</param>
    /// <returns><c>true</c> when the exception was handled.</returns>
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (statusCode, title, isExpected) = MapException(exception, httpContext.RequestAborted.IsCancellationRequested);

        // A rejection is the application working as designed, so it is not an error to alert on.
        if (exception is RejectedException refused)
        {
            logger.LogInformation("Request rejected as {Reason}: {Message}", refused.Reason, refused.Message);
        }
        else
        {
            logger.LogError(exception,
                "Unhandled exception {ExceptionType}: {Message}",
                exception.GetType().Name,
                exception.Message);
        }

        var problemDetails = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Instance = httpContext.Request.Path,
            Type = $"https://httpstatuses.com/{statusCode}",
        };

        // A RejectedException carries a message written for the person who caused it — which name
        // is already taken, which record is missing — and the client shows it verbatim. Withholding
        // it outside development left the user a bare "Conflict" and no way to act on it.
        //
        // Everything else keeps its generic title: EF Core and LINQ throw InvalidOperationException and
        // friends with text that names entities, keys and internals.
        if (isExpected || environment.IsDevelopment())
        {
            problemDetails.Detail = exception.Message;
        }

        // The same per-property shape the endpoint filter returns, so a client reads one format
        // whether the filter or the service refused the request.
        if (exception is RejectedException { Errors.Count: > 0 } invalid)
        {
            problemDetails.Extensions["errors"] = invalid.Errors;
        }

        // Stack traces stay development-only regardless: they describe the server, never the request.
        if (environment.IsDevelopment())
        {
            problemDetails.Extensions["stackTrace"] = exception.StackTrace;
        }

        problemDetails.Extensions["traceId"] = httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = statusCode;
        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken);

        return true;
    }

    /// <summary>
    /// Maps an exception to its status, title, and whether its message is fit to return.
    /// </summary>
    /// <remarks>
    /// RejectedException is how a service refuses a request it understands, and its message is
    /// authored as user-facing text. Any other exception is a fault in this server and answers 500,
    /// whatever its type suggests: an untranslatable LINQ query throws InvalidOperationException, and
    /// calling that a 409 blames the caller and hides the fault from anything that watches for 5xx.
    /// The two exceptions are a request ASP.NET Core could not read, and a caller who has gone away.
    /// </remarks>
    private static (int StatusCode, string Title, bool IsExpected) MapException(Exception exception, bool callerIsGone) => exception switch
    {
        RejectedException { Reason: RejectionReason.Invalid } => (StatusCodes.Status400BadRequest, "Bad Request", true),
        RejectedException { Reason: RejectionReason.Forbidden } => (StatusCodes.Status403Forbidden, "Forbidden", true),
        RejectedException { Reason: RejectionReason.NotFound } => (StatusCodes.Status404NotFound, "Not Found", true),
        RejectedException { Reason: RejectionReason.Conflict } => (StatusCodes.Status409Conflict, "Conflict", true),
        BadHttpRequestException unreadable => (unreadable.StatusCode, "Bad Request", false),
        OperationCanceledException when callerIsGone => (499, "Client Closed Request", false),
        _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred", false),
    };
}
