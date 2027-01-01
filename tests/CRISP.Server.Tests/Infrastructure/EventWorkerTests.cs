using CRISP.Server.Common;
using CRISP.Server.Infrastructure.Events;
using CRISP.Server.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace CRISP.Server.Tests.Infrastructure;

/// <summary>
/// An event is published after its change was saved, so losing one leaves the change without its
/// side effects and nobody is told.
/// </summary>
[Trait("Category", "Unit")]
[SuppressMessage(
    "xUnit",
    "xUnit1069",
    Justification = "Every test passes Ct, which is TestContext.Current.CancellationToken; the analyzer only sees a direct reference."
)]
public sealed class EventWorkerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ConcurrentQueue<int> _handled = new();
    private readonly ConcurrentQueue<string> _log = new();
    private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The first event holds the worker, so everything published after it is still queued at shutdown.
    private ServiceProvider Build() =>
        new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(new QueueLogger(_log)))
            .AddSingleton(TimeProvider.System)
            .AddEventInfrastructure(new ConfigurationBuilder().Build())
            .AddScoped<IEventHandler<Numbered>>(provider => new Handler(async (number, token) =>
            {
                _firstStarted.TrySetResult();
                await _release.Task.WaitAsync(token);
                _handled.Enqueue(number);
                if (number == 1)
                    await provider.GetRequiredService<IEventPublisher>().Publish(new Numbered(100), token);
            }))
            .BuildServiceProvider();

    private async Task<IHostedService> StartWithQueuedEventsAsync(ServiceProvider provider)
    {
        var worker = provider.GetServices<IHostedService>().Single();
        await worker.StartAsync(Ct);
        var publisher = provider.GetRequiredService<IEventPublisher>();
        for (var number = 1; number <= 5; number++)
            await publisher.Publish(new Numbered(number), Ct);
        await _firstStarted.Task.WaitAsync(Ct);
        return worker;
    }

    [Fact(Timeout = 30_000)]
    public async Task Stopping_FinishesTheQueue_IncludingAFollowUp()
    {
        await using var provider = Build();
        var worker = await StartWithQueuedEventsAsync(provider);

        var stopping = worker.StopAsync(Ct);
        _release.SetResult();
        await stopping;

        _handled.ShouldBe([1, 2, 3, 4, 5, 100]);
    }

    [Fact(Timeout = 30_000)]
    public async Task Stopping_GivesUpAtTheTimeout_AndSaysHowManyWereLost()
    {
        await using var provider = Build();
        var worker = await StartWithQueuedEventsAsync(provider);

        await worker.StopAsync(new CancellationToken(canceled: true));

        _handled.ShouldBeEmpty();
        _log.ShouldContain(line => line.StartsWith("Error:") && line.Contains("4 more in the queue are lost"));
    }

    [Fact(Timeout = 30_000)]
    public async Task ACallerWhoHasGone_DoesNotStopTheEvent()
    {
        await using var provider = Build();
        _release.SetResult();
        var worker = provider.GetServices<IHostedService>().Single();
        await worker.StartAsync(Ct);

        await provider.GetRequiredService<IEventPublisher>().Publish(new Numbered(7), new CancellationToken(canceled: true));
        await worker.StopAsync(Ct);

        _handled.ShouldBe([7]);
    }

    // An idle worker looks in the queue and then waits. Here the event and the stop both arrive between
    // the two, which is where an event used to be lost.
    [Fact(Timeout = 30_000)]
    public async Task AnEventPublishedJustAfterTheLastLook_IsHandled()
    {
        await using var provider = Build();
        _release.SetResult();
        var publisher = provider.GetRequiredService<EventPublisher>();
        var started = new TaskCompletionSource();
        var stopping = new TaskCompletionSource<Task>();
        EventWorker worker = null!;
        var queue = new QueueWithGap(publisher.Reader, () =>
        {
            started.Task.Wait(Ct);
            publisher.Publish(new Numbered(2)).AsTask().Wait(Ct);
            stopping.SetResult(worker.StopAsync(Ct));
        });
        worker = ActivatorUtilities.CreateInstance<EventWorker>(provider, queue);

        await worker.StartAsync(Ct);
        started.SetResult();
        await await stopping.Task.WaitAsync(Ct);

        _handled.ShouldBe([2]);
    }

    // A host can be disposed while something else is still stopping it; the integration tests' host is.
    [Fact(Timeout = 30_000)]
    public async Task Disposing_EndsTheWorker_AndStoppingItAfterwardsIsHarmless()
    {
        await using var provider = Build();
        _release.SetResult();
        var worker = (EventWorker)await StartWithQueuedEventsAsync(provider);
        while (_handled.Count < 6)
            await Task.Delay(10, Ct);

        worker.Dispose();

        await worker.ExecuteTask.ShouldNotBeNull().WaitAsync(Ct);
        await worker.StopAsync(Ct);
    }

    /// <summary>Runs an action right after the first time the queue is found empty.</summary>
    private sealed class QueueWithGap(ChannelReader<BaseEvent> queue, Action inTheGap) : ChannelReader<BaseEvent>
    {
        private bool _done;

        public override bool TryRead([MaybeNullWhen(false)] out BaseEvent item)
        {
            if (queue.TryRead(out item))
                return true;

            if (!_done)
            {
                _done = true;
                inTheGap();
            }

            return false;
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            queue.WaitToReadAsync(cancellationToken);
    }

    private sealed record Numbered(int Number) : BaseEvent;

    private sealed class Handler(Func<int, CancellationToken, Task> handle) : IEventHandler<Numbered>
    {
        public async ValueTask HandleAsync(Numbered @event, CancellationToken cancellationToken = default) =>
            await handle(@event.Number, cancellationToken);
    }
}
