using CRISP.Core.Common;

namespace CRISP.Server.Common;

/// <summary>
/// Puts validation around every registered command and query service, so a request is checked
/// whoever sends it: an endpoint, a background worker, an event handler or another service.
/// </summary>
public static class ServiceValidationExtensions
{
    private static readonly Dictionary<Type, Type> Wrappers = new()
    {
        [typeof(ICommandService<>)] = typeof(ValidatingCommandService<>),
        [typeof(ICommandService<,>)] = typeof(ValidatingCommandService<,>),
        [typeof(ICreateService<>)] = typeof(ValidatingCreateService<>),
        [typeof(IModifyService<>)] = typeof(ValidatingModifyService<>),
        [typeof(IQueryService<,>)] = typeof(ValidatingQueryService<,>),
    };

    /// <summary>
    /// Wraps every command and query service registered so far. Call it once, after the last one
    /// is registered; <c>AddFeatures</c> does.
    /// </summary>
    /// <param name="services">The service collection to change.</param>
    /// <returns>The same service collection.</returns>
    /// <exception cref="InvalidOperationException">
    /// A service is registered under a type other than the Core contract, where it would silently
    /// skip validation.
    /// </exception>
    public static IServiceCollection AddServiceValidation(this IServiceCollection services)
    {
        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            var contract = descriptor.ServiceType;

            if (!contract.IsGenericType || !Wrappers.TryGetValue(contract.GetGenericTypeDefinition(), out var wrapper))
            {
                if (contract.GetInterfaces().Any(IsContract))
                {
                    throw new InvalidOperationException(
                        $"{contract} is registered under its own type, so its requests would skip validation. " +
                        "Register it as the Core contract it implements, such as ICreateService<T>.");
                }

                continue;
            }

            // The original moves to a private key instead of being built inside the wrapper's
            // factory, so the container still creates it, checks its scope and disposes it.
            var innerKey = new object();
            var wrapperType = wrapper.MakeGenericType(contract.GetGenericArguments());
            var createWrapper = ActivatorUtilities.CreateFactory(wrapperType, [contract]);

            services[index] = ServiceDescriptor.DescribeKeyed(
                contract,
                descriptor.ServiceKey,
                (provider, _) => createWrapper(provider, [provider.GetRequiredKeyedService(contract, innerKey)]),
                descriptor.Lifetime);
            services.Add(MoveToKey(descriptor, innerKey));
        }

        return services;
    }

    private static bool IsContract(Type type) =>
        type.IsGenericType && Wrappers.ContainsKey(type.GetGenericTypeDefinition());

    private static ServiceDescriptor MoveToKey(ServiceDescriptor descriptor, object key)
    {
        var originalKey = descriptor.ServiceKey;
        var (instance, type, factory) = descriptor.IsKeyedService
            ? (descriptor.KeyedImplementationInstance, descriptor.KeyedImplementationType, descriptor.KeyedImplementationFactory)
            : (descriptor.ImplementationInstance, descriptor.ImplementationType,
                descriptor.ImplementationFactory is { } unkeyed ? (provider, _) => unkeyed(provider) : null);

        if (instance is not null)
            return new ServiceDescriptor(descriptor.ServiceType, key, instance);

        return type is not null
            ? ServiceDescriptor.DescribeKeyed(descriptor.ServiceType, key, type, descriptor.Lifetime)
            : ServiceDescriptor.DescribeKeyed(
                descriptor.ServiceType, key, (provider, _) => factory!(provider, originalKey), descriptor.Lifetime);
    }
}
