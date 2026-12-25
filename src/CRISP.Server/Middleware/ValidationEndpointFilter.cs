using CRISP.Server.Common;
using FluentValidation;

namespace CRISP.Server.Middleware;

/// <summary>
/// Validates all endpoint arguments that have registered FluentValidation validators.
/// </summary>
public sealed class ValidationEndpointFilter : IEndpointFilter
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ValidationEndpointFilter"/> class.
    /// </summary>
    /// <param name="serviceProvider">The service provider used to resolve validators.</param>
    /// <param name="logger">The logger for validation filter diagnostics.</param>
    public ValidationEndpointFilter(IServiceProvider serviceProvider, ILogger<ValidationEndpointFilter> logger)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Validates endpoint arguments before invoking the endpoint delegate.
    /// </summary>
    /// <param name="context">The endpoint invocation context.</param>
    /// <param name="next">The next endpoint filter delegate.</param>
    /// <returns>The endpoint result, or a validation problem result when validation fails.</returns>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.Arguments is null || context.Arguments.Count == 0)
            return await next(context);

        var errors = new Dictionary<string, string[]>();
        foreach (var argument in context.Arguments)
        {
            if (argument is null)
                continue;

            // Identifiers live in the URL, but binding puts them there after validation would have run.
            // Fill them first so a caller is not asked to repeat in the body what the route already
            // says — see RouteIdBinder.
            RouteIdBinder.Bind(argument, context.HttpContext.Request.RouteValues!);

            var validators = _serviceProvider
                .GetServices(typeof(IValidator<>).MakeGenericType(argument.GetType()))
                .Cast<IValidator>();

            foreach (var (property, messages) in await RequestValidation.FindErrorsAsync(
                argument, validators, context.HttpContext.RequestAborted))
            {
                errors[property] = errors.TryGetValue(property, out var earlier) ? [.. earlier, .. messages] : messages;
            }
        }

        if (errors.Count == 0)
            return await next(context);

        return Results.ValidationProblem(errors);
    }
}

/// <summary>
/// Extension to add validation to a group of minimal API endpoints.
/// </summary>
public static class ValidationEndpointFilterExtensions
{
    /// <summary>
    /// Adds validation for all endpoint arguments with registered validators.
    /// </summary>
    /// <param name="builder">The route group builder to configure.</param>
    /// <returns>The route group builder.</returns>
    public static RouteGroupBuilder WithValidation(this RouteGroupBuilder builder)
        => builder.AddEndpointFilter<ValidationEndpointFilter>();
}
