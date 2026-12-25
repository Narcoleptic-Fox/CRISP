using CRISP.Core.Common;
using CRISP.Server.Common;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace CRISP.Server.Tests.Common;

/// <summary>
/// Validation belongs to the service, not to the route that happened to call it. These resolve
/// services the way a worker, an event handler or another service would: no HTTP request anywhere.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ServiceValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        register(services);
        services.AddServiceValidation();
        // After the services on purpose: Program registers validators after the features.
        services.AddScoped<IValidator<Do>, DoValidator>();
        services.AddScoped<IValidator<Do>, SecondDoValidator>();
        services.AddScoped<IValidator<Ask>, AskValidator>();
        services.AddScoped<IValidator<Make>, MakeValidator>();
        services.AddScoped<IValidator<Change>, ChangeValidator>();
        services.AddScoped<IValidator<Find>, FindValidator>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static ServiceProvider BuildAll(Calls calls) => Build(services => services
        .AddSingleton(calls)
        .AddScoped<ICommandService<Do>, Handler>()
        .AddScoped<ICommandService<Ask, string>, Handler>()
        .AddScoped<ICreateService<Make>, Handler>()
        .AddScoped<IModifyService<Change>, Handler>()
        .AddScoped<IQueryService<Find, string>, Handler>());

    /// <summary>One row per Core contract. A contract added to Core needs a wrapper and a row here.</summary>
    public static TheoryData<string> Contracts => ["command", "command with response", "create", "modify", "query"];

    private static async Task SendAsync(IServiceProvider provider, string contract, string name)
    {
        switch (contract)
        {
            case "command": await provider.GetRequiredService<ICommandService<Do>>().Send(new Do(name), Ct); break;
            case "command with response": await provider.GetRequiredService<ICommandService<Ask, string>>().Send(new Ask(name), Ct); break;
            case "create": await provider.GetRequiredService<ICreateService<Make>>().Send(new Make(name), Ct); break;
            case "modify": await provider.GetRequiredService<IModifyService<Change>>().Send(new Change(name), Ct); break;
            case "query": await provider.GetRequiredService<IQueryService<Find, string>>().Send(new Find(name), Ct); break;
            default: throw new ArgumentOutOfRangeException(nameof(contract), contract, null);
        }
    }

    [Theory]
    [MemberData(nameof(Contracts))]
    public async Task AnInvalidRequest_IsRejectedBeforeTheServiceRuns(string contract)
    {
        var calls = new Calls();
        await using var provider = BuildAll(calls);
        await using var scope = provider.CreateAsyncScope();

        var rejection = await Should.ThrowAsync<RejectedException>(() => SendAsync(scope.ServiceProvider, contract, ""));

        rejection.Reason.ShouldBe(RejectionReason.Invalid);
        rejection.Errors["Name"].ShouldContain("Name is required.");
        calls.Count.ShouldBe(0);
    }

    [Theory]
    [MemberData(nameof(Contracts))]
    public async Task AValidRequest_ReachesTheServiceOnce(string contract)
    {
        var calls = new Calls();
        await using var provider = BuildAll(calls);
        await using var scope = provider.CreateAsyncScope();

        await SendAsync(scope.ServiceProvider, contract, "Wrench");

        calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task EveryValidatorRuns_AndEachMessageIsReportedOnce()
    {
        await using var provider = BuildAll(new Calls());
        await using var scope = provider.CreateAsyncScope();

        var rejection = await Should.ThrowAsync<RejectedException>(() => SendAsync(scope.ServiceProvider, "command", ""));

        rejection.Errors["Name"].ShouldBe(["Name is required.", "Name must be a word."]);
    }

    // DeleteCommand is shared between features, so each one registers it under its own key.
    [Fact]
    public async Task AKeyedService_KeepsItsKeyAndIsValidated()
    {
        await using var provider = Build(services => services
            .AddKeyedScoped<IQueryService<Find, string>>("a", (_, key) => new Named((string)key!))
            .AddKeyedScoped<IQueryService<Find, string>>("b", (_, key) => new Named((string)key!)));
        await using var scope = provider.CreateAsyncScope();

        var a = scope.ServiceProvider.GetRequiredKeyedService<IQueryService<Find, string>>("a");
        var b = scope.ServiceProvider.GetRequiredKeyedService<IQueryService<Find, string>>("b");

        (await a.Send(new Find("x"), Ct)).ShouldBe("a");
        (await b.Send(new Find("x"), Ct)).ShouldBe("b");
        await Should.ThrowAsync<RejectedException>(async () => await a.Send(new Find(""), Ct));
        scope.ServiceProvider.GetService<IQueryService<Find, string>>().ShouldBeNull();
    }

    [Fact]
    public async Task LifetimeAndDisposal_StayWithTheContainer()
    {
        var calls = new Calls();
        await using var provider = BuildAll(calls);

        await using (var scope = provider.CreateAsyncScope())
        {
            var first = scope.ServiceProvider.GetRequiredService<ICommandService<Do>>();
            scope.ServiceProvider.GetRequiredService<ICommandService<Do>>().ShouldBeSameAs(first);
            calls.Disposed.ShouldBe(0);
        }

        calls.Disposed.ShouldBe(1);
    }

    [Fact]
    public async Task ARequestWithNoValidator_PassesThrough()
    {
        await using var provider = Build(services => services.AddScoped<ICommandService<Unchecked>, UncheckedHandler>());
        await using var scope = provider.CreateAsyncScope();

        await Should.NotThrowAsync(async () =>
            await scope.ServiceProvider.GetRequiredService<ICommandService<Unchecked>>().Send(new Unchecked(), Ct));
    }

    // Registered as itself or as an interface of its own, a service would be resolved without the
    // wrapper and nobody would notice. Refusing at startup is what makes the guarantee hold.
    [Theory]
    [InlineData(typeof(UncheckedHandler))]
    [InlineData(typeof(IOwnContract))]
    public void AServiceRegisteredUnderItsOwnType_IsRefusedAtStartup(Type serviceType)
    {
        var services = new ServiceCollection();
        services.AddScoped(serviceType, typeof(UncheckedHandler));

        Should.Throw<InvalidOperationException>(() => services.AddServiceValidation())
            .Message.ShouldContain("skip validation");
    }

    public sealed record Do(string Name) : ICommand;
    public sealed record Ask(string Name) : ICommand<string>;
    public sealed record Make(string Name) : CreateCommand;
    public sealed record Change(string Name) : ModifyCommand;
    public sealed record Find(string Name) : IQuery<string>;
    public sealed record Unchecked : ICommand;

    public interface IOwnContract : ICommandService<Unchecked>;

    private sealed class Calls
    {
        public int Count { get; set; }
        public int Disposed { get; set; }
    }

    private sealed class Handler(Calls calls) :
        ICommandService<Do>, ICommandService<Ask, string>, ICreateService<Make>, IModifyService<Change>,
        IQueryService<Find, string>, IDisposable
    {
        public ValueTask Send(Do command, CancellationToken cancellationToken = default) => Called();
        public ValueTask Send(Change command, CancellationToken cancellationToken = default) => Called();
        public async ValueTask<string> Send(Ask command, CancellationToken cancellationToken = default) { await Called(); return command.Name; }
        public async ValueTask<Guid> Send(Make command, CancellationToken cancellationToken = default) { await Called(); return Guid.NewGuid(); }
        public async ValueTask<string> Send(Find query, CancellationToken cancellationToken = default) { await Called(); return query.Name; }
        public void Dispose() => calls.Disposed++;

        private ValueTask Called()
        {
            calls.Count++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Named(string name) : IQueryService<Find, string>
    {
        public ValueTask<string> Send(Find query, CancellationToken cancellationToken = default) => ValueTask.FromResult(name);
    }

    private sealed class UncheckedHandler : IOwnContract
    {
        public ValueTask Send(Unchecked command, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class DoValidator : AbstractValidator<Do>
    {
        public DoValidator() => RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
    }

    private sealed class SecondDoValidator : AbstractValidator<Do>
    {
        public SecondDoValidator() => RuleFor(x => x.Name).Matches("^[A-Za-z]+$").WithMessage("Name must be a word.");
    }

    private sealed class AskValidator : AbstractValidator<Ask>
    {
        public AskValidator() => RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
    }

    private sealed class MakeValidator : AbstractValidator<Make>
    {
        public MakeValidator() => RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
    }

    private sealed class ChangeValidator : AbstractValidator<Change>
    {
        public ChangeValidator() => RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
    }

    private sealed class FindValidator : AbstractValidator<Find>
    {
        public FindValidator() => RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
    }
}
