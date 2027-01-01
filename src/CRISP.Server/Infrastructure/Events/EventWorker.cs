using Microsoft.Extensions.Options;
using CRISP.Server.Common;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;

namespace CRISP.Server.Infrastructure.Events;

/// <summary>
/// Drains published events from the in-process channel and dispatches each one
/// to every registered <see cref="IEventHandler{TEvent}"/>. Handlers are
/// resolved per event from a fresh dependency injection scope, retried with
/// exponential backoff on failure, and isolated so one failing handler never
/// stops the worker or blocks the others.
/// </summary>
internal sealed class EventWorker(
    ChannelReader<BaseEvent> queue,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptions<EventWorkerOptions> options,
    ILogger<EventWorker> logger) : BackgroundService
{
    private readonly EventWorkerOptions _options = options.Value;

    // The runtime type of an event is only known when it is read off the
    // channel, but IEventHandler<TEvent> is generic. Cache one closed
    // DispatchToHandlersAsync<TEvent> MethodInfo per concrete event type so the
    // reflection cost is paid once per type rather than once per event.
    private static readonly ConcurrentDictionary<Type, MethodInfo> _dispatchers = new();

    private static readonly MethodInfo _dispatchDefinition = typeof(EventWorker)
        .GetMethod(nameof(DispatchToHandlersAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;

    // Cancelled when the host begins to stop: finish what is queued, then end. The stopping token of
    // BackgroundService comes later and means time is up.
    private readonly CancellationTokenSource _shutdownStarted = new();

    /// <summary>
    /// Dispatches events until the host shuts down and the queue is empty.
    /// </summary>
    /// <param name="stoppingToken">A token that is cancelled when the time to shut down has run out.</param>
    /// <returns>A task that completes when the background service stops.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                // Asked before emptying the queue, not after: an event published before the stop is
                // then certain to be seen, even one that arrives right after the last look.
                var isLastPass = _shutdownStarted.IsCancellationRequested;

                while (queue.TryRead(out var @event))
                    await DispatchAsync(@event, stoppingToken);

                if (isLastPass)
                    return;

                try
                {
                    await queue.WaitToReadAsync(_shutdownStarted.Token);
                }
                catch (OperationCanceledException)
                {
                    // Stopping. Go round once more for what came in meanwhile.
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Gives the queued events until the host's shutdown timeout to finish, then cancels the handlers.
    /// </summary>
    /// <remarks>
    /// The host stops its services in reverse order and the web server comes last in the list, so no
    /// request is still publishing by now. A handler may publish a follow-up; it is dispatched too.
    /// </remarks>
    /// <param name="cancellationToken">A token that is cancelled at the host's shutdown timeout.</param>
    /// <returns>A task that completes when the worker has stopped.</returns>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _shutdownStarted.CancelAsync();

        if (ExecuteTask is { } execution)
        {
            await execution.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!execution.IsCompleted)
                logger.LogError(
                    "Shutdown timed out while handling an event; {Count} more in the queue are lost.",
                    queue.Count);
        }

        await base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        // Cancelled but not disposed, as in the base class: StopAsync can still come after this.
        base.Dispose();
        _shutdownStarted.Cancel();
    }

    private Task DispatchAsync(BaseEvent @event, CancellationToken cancellationToken)
    {
        var dispatcher = _dispatchers.GetOrAdd(
            @event.GetType(),
            eventType => _dispatchDefinition.MakeGenericMethod(eventType));

        return (Task)dispatcher.Invoke(this, [@event, cancellationToken])!;
    }

    private async Task DispatchToHandlersAsync<TEvent>(TEvent @event, CancellationToken cancellationToken)
        where TEvent : BaseEvent
    {
        using var scope = scopeFactory.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IEventHandler<TEvent>>();

        foreach (var handler in handlers)
        {
            await InvokeWithRetryAsync(handler, @event, cancellationToken);
        }
    }

    private async Task InvokeWithRetryAsync<TEvent>(
        IEventHandler<TEvent> handler,
        TEvent @event,
        CancellationToken cancellationToken)
        where TEvent : BaseEvent
    {
        var handlerName = handler.GetType().Name;
        var eventName = typeof(TEvent).Name;

        for (var attempt = 1; attempt <= _options.MaxAttempts; attempt++)
        {
            try
            {
                await handler.HandleAsync(@event, cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (attempt == _options.MaxAttempts)
                {
                    logger.LogError(
                        ex,
                        "Handler {Handler} failed for event {Event} after {Attempts} attempts; event dropped.",
                        handlerName,
                        eventName,
                        attempt);
                    return;
                }

                var delay = _options.RetryBaseDelay * Math.Pow(2, attempt - 1);
                logger.LogWarning(
                    ex,
                    "Handler {Handler} failed for event {Event} on attempt {Attempt}; retrying in {Delay}.",
                    handlerName,
                    eventName,
                    attempt,
                    delay);

                await Task.Delay(delay, timeProvider, cancellationToken);
            }
        }
    }
}
