using CRISP.Core.Common;
using FluentValidation;
using FluentValidation.Results;

namespace CRISP.Server.Common;

/// <summary>
/// The one place a request is checked against its validators and the failures are grouped by
/// property. The service wrappers below and the REST endpoint filter both use it.
/// </summary>
internal static class RequestValidation
{
    /// <summary>
    /// Runs every validator and returns the messages for each property that failed, or an empty
    /// dictionary when the request is valid.
    /// </summary>
    public static async ValueTask<Dictionary<string, string[]>> FindErrorsAsync(
        object request,
        IEnumerable<IValidator> validators,
        CancellationToken cancellationToken)
    {
        var failures = new List<ValidationFailure>();
        foreach (var validator in validators)
        {
            // A fresh context per validator: a context collects failures, so sharing one would
            // report the first validator's failures again under the second.
            var result = await validator.ValidateAsync(new ValidationContext<object>(request), cancellationToken);
            failures.AddRange(result.Errors);
        }

        return failures
            .GroupBy(failure => failure.PropertyName)
            .ToDictionary(
                group => group.Key,
                group => group.Select(failure => failure.ErrorMessage).ToArray());
    }

    /// <summary>Throws <see cref="RejectedException"/> when any validator refuses the request.</summary>
    public static async ValueTask EnsureValidAsync<TRequest>(
        TRequest request,
        IEnumerable<IValidator<TRequest>> validators,
        CancellationToken cancellationToken)
        where TRequest : notnull
    {
        var errors = await FindErrorsAsync(request, validators, cancellationToken);
        if (errors.Count > 0)
            throw RejectedException.Invalid(errors);
    }
}

/// <summary>Validates a command before the wrapped service sees it.</summary>
internal class ValidatingCommandService<TCommand>(
    ICommandService<TCommand> inner,
    IEnumerable<IValidator<TCommand>> validators) : ICommandService<TCommand>
    where TCommand : ICommand
{
    public async ValueTask Send(TCommand command, CancellationToken cancellationToken = default)
    {
        await RequestValidation.EnsureValidAsync(command, validators, cancellationToken);
        await inner.Send(command, cancellationToken);
    }
}

/// <summary>Validates a command with a response before the wrapped service sees it.</summary>
internal class ValidatingCommandService<TCommand, TResponse>(
    ICommandService<TCommand, TResponse> inner,
    IEnumerable<IValidator<TCommand>> validators) : ICommandService<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    public async ValueTask<TResponse> Send(TCommand command, CancellationToken cancellationToken = default)
    {
        await RequestValidation.EnsureValidAsync(command, validators, cancellationToken);
        return await inner.Send(command, cancellationToken);
    }
}

/// <summary>Validates a create command before the wrapped service sees it.</summary>
internal sealed class ValidatingCreateService<TCreate>(
    ICreateService<TCreate> inner,
    IEnumerable<IValidator<TCreate>> validators)
    : ValidatingCommandService<TCreate, Guid>(inner, validators), ICreateService<TCreate>
    where TCreate : CreateCommand;

/// <summary>Validates a modify command before the wrapped service sees it.</summary>
internal sealed class ValidatingModifyService<TModify>(
    IModifyService<TModify> inner,
    IEnumerable<IValidator<TModify>> validators)
    : ValidatingCommandService<TModify>(inner, validators), IModifyService<TModify>
    where TModify : ModifyCommand;

/// <summary>Validates a query before the wrapped service sees it.</summary>
internal sealed class ValidatingQueryService<TQuery, TResponse>(
    IQueryService<TQuery, TResponse> inner,
    IEnumerable<IValidator<TQuery>> validators) : IQueryService<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
    where TResponse : class
{
    public async ValueTask<TResponse> Send(TQuery query, CancellationToken cancellationToken = default)
    {
        await RequestValidation.EnsureValidAsync(query, validators, cancellationToken);
        return await inner.Send(query, cancellationToken);
    }
}
