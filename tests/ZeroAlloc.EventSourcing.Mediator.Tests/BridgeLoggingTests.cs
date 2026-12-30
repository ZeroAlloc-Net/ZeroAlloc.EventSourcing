using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.EventSourcing.Mediator.Tests;

#pragma warning disable MA0048 // the tests and their fakes sit together
#pragma warning disable CA1707 // test method names use underscores for readability

/// <summary>
/// Logging of <see cref="EventStoreMediatorBridge"/>: a skipped event costs nothing while Debug is
/// off, and the messages are unchanged when it is on.
/// </summary>
public sealed class BridgeLoggingTests
{
    private const int Iterations = 1_000;

    private static readonly EventEnvelope Skipped = new(
        new StreamId("users-1"), new StreamPosition(1), new PlainEvent("p"), EventMetadata.New("PlainEvent"));

    private static async Task<Func<EventEnvelope, CancellationToken, ValueTask>> StartAsync(
        INotificationDispatcher dispatcher, RecordingLogger logger)
    {
        var store = new CapturingStore();
        var bridge = new EventStoreMediatorBridge(store, dispatcher, logger, new StreamId("users-1"));
        await bridge.StartAsync(CancellationToken.None);
        return store.Handler!;
    }

    [Fact]
    public async Task SkippedEvent_WithDebugDisabled_DoesNotAllocate()
    {
        var logger = new RecordingLogger(LogLevel.Information);
        var handler = await StartAsync(new ThrowingDispatcher(), logger);

        // The handler completes synchronously for a skipped event; the budget is exact.
        AllocationGate.AssertBudget(
            0,
            Iterations,
            () =>
            {
                var task = handler(Skipped, CancellationToken.None);
                if (!task.IsCompletedSuccessfully)
                    throw new InvalidOperationException("The bridge handler did not complete synchronously.");
            },
            "EventStoreMediatorBridge skipping an event with Debug disabled");

        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SkippedEvent_WithDebugEnabled_LogsTheSameMessage()
    {
        var logger = new RecordingLogger(LogLevel.Debug);
        var handler = await StartAsync(new ThrowingDispatcher(), logger);

        await handler(Skipped, CancellationToken.None);

        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Debug);
        entry.Message.Should().Be(
            "Skipping non-notification event of type ZeroAlloc.EventSourcing.Mediator.Tests.PlainEvent on stream users-1");
        entry.Exception.Should().BeNull();
    }

    [Fact]
    public async Task HandlerFailure_LogsTheErrorWithTheException_AndDoesNotThrow()
    {
        var logger = new RecordingLogger(LogLevel.Error);
        var failure = new InvalidOperationException("handler failed");
        var handler = await StartAsync(new ThrowingDispatcher(failure), logger);
        var envelope = new EventEnvelope(
            new StreamId("users-1"), new StreamPosition(1), new UserCreated("u"), EventMetadata.New("UserCreated"));

        await handler(envelope, CancellationToken.None);

        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Exception.Should().BeSameAs(failure);
        entry.Message.Should().Be(
            "Mediator handler threw for event ZeroAlloc.EventSourcing.Mediator.Tests.UserCreated on stream users-1; swallowing to preserve subscription");
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class RecordingLogger(LogLevel minimum) : ILogger<EventStoreMediatorBridge>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
        }
    }

    private sealed class ThrowingDispatcher(Exception? failure = null) : INotificationDispatcher
    {
        public ValueTask DispatchAsync(object @event, CancellationToken ct)
            => failure is null ? throw new InvalidOperationException("must not be called") : throw failure;
    }

    private sealed class CapturingStore : IEventStore
    {
        public Func<EventEnvelope, CancellationToken, ValueTask>? Handler { get; private set; }

        public ValueTask<ZeroAlloc.Results.Result<AppendResult, StoreError>> AppendAsync(
            StreamId id, ReadOnlyMemory<object> events, StreamPosition expectedVersion, CancellationToken ct = default)
            => throw new NotSupportedException();

        public EventStreamReader ReadAsync(StreamId id, StreamPosition from = default, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<IEventSubscription> SubscribeAsync(
            StreamId id, StreamPosition from, Func<EventEnvelope, CancellationToken, ValueTask> handler, CancellationToken ct = default)
        {
            Handler = handler;
            return new ValueTask<IEventSubscription>(new NoOpSubscription());
        }
    }

    private sealed class NoOpSubscription : IEventSubscription
    {
        public bool IsRunning => true;

        public ValueTask StartAsync(CancellationToken ct = default) => default;

        public ValueTask DisposeAsync() => default;
    }
}
