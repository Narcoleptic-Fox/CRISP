using CRISP.Server.Common;
using FluentValidation;

namespace CRISP.Server.Middleware;

/// <summary>
/// Generic endpoint filter that resolves an IValidator&lt;T&gt; from DI
/// and validates the request body before the endpoint executes.
/// Returns 400 ProblemDetails with structured validation errors on failure.
/// </summary>
public sealed class ValidationEndpointFilter<T> : IEndpointFilter where T : class
{
    /// <summary>
    /// Validates the matching endpoint argument before invoking the endpoint delegate.
    /// </summary>
    /// <param name="context">The endpoint invocation context.</param>
    /// <param name="next">The next endpoint filter delegate.</param>
    /// <returns>The endpoint result, or a validation problem result when validation fails.</returns>
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        // Find the argument of type T in the endpoint parameters
        var argument = context.Arguments.OfType<T>().FirstOrDefault();
        if (argument is null)
            return await next(context);

        // Same route-id binding as the non-generic filter, so the two cannot disagree about
        // whether a caller has to repeat the id in the body.
        RouteIdBinder.Bind(argument, context.HttpContext.Request.RouteValues!);

        var errors = await RequestValidation.FindErrorsAsync(
            argument,
            context.HttpContext.RequestServices.GetServices<IValidator<T>>(),
            context.HttpContext.RequestAborted);

        return errors.Count == 0 ? await next(context) : Results.ValidationProblem(errors);
    }
}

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

        // Identifiers live in the URL, but binding puts them there after validation would have run.
        // Fill them first so a caller is not asked to repeat in the body what the route already
        // says — see RouteIdBinder.
        foreach (var argument in context.Arguments)
        {
            if (argument is not null)
                RouteIdBinder.Bind(argument, context.HttpContext.Request.RouteValues!);
        }

        var errors = new Dictionary<string, string[]>();
        foreach (var argument in context.Arguments)
        {
            if (argument is null)
                continue;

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
/// Extension to fluently add validation to minimal API endpoints.
/// Usage: .AddEndpointFilter&lt;ValidationEndpointFilter&lt;MyRequest&gt;&gt;()
/// Or:    .WithValidation&lt;MyRequest&gt;()
/// </summary>
public static class ValidationEndpointFilterExtensions
{
    /// <summary>
    /// Adds validation for a specific endpoint argument type.
    /// </summary>
    /// <typeparam name="T">The endpoint argument type to validate.</typeparam>
    /// <param name="builder">The route handler builder to configure.</param>
    /// <returns>The route handler builder.</returns>
    public static RouteHandlerBuilder WithValidation<T>(this RouteHandlerBuilder builder) where T : class
        => builder.AddEndpointFilter<ValidationEndpointFilter<T>>();

    /// <summary>
    /// Adds validation for all endpoint arguments with registered validators.
    /// </summary>
    /// <param name="builder">The route group builder to configure.</param>
    /// <returns>The route group builder.</returns>
    public static RouteGroupBuilder WithValidation(this RouteGroupBuilder builder)
        => builder.AddEndpointFilter<ValidationEndpointFilter>();
}
