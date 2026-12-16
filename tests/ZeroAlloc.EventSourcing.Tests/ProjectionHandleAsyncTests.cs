using AwesomeAssertions;
using System.Threading.Tasks.Sources;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.EventSourcing.Tests;

/// <summary>
/// Pins what <c>HandleAsync</c> and <c>FlushAsync</c> do when the work succeeds, throws or is
/// cancelled, so that returning a <see cref="ValueTask"/> directly (no async state machine) cannot
/// change what a caller sees: nothing throws synchronously, everything arrives in the returned task.
/// Also gates the completed path at exactly 0 B.
/// </summary>
public class ProjectionHandleAsyncTests
{
    private const int Iterations = 1_000;

    private static readonly EventEnvelope Envelope = new(
        new StreamId("s"), new StreamPosition(1), new object(), EventMetadata.New("E"));

    public enum Mode { Plain, Filtered, Batched }

    private static (Projection<int> Projection, CountingState State) Create(Mode mode, Exception? applyThrows = null, int batchSize = 2)
    {
        var state = new CountingState { ApplyThrows = applyThrows };
        Projection<int> projection = mode switch
        {
            Mode.Plain => new PlainProjection(state),
            Mode.Filtered => new FilteredTestProjection(state),
            _ => new BatchedTestProjection(state, batchSize),
        };
        return (projection, state);
    }

    public static TheoryData<Mode> Modes => new() { Mode.Plain, Mode.Filtered, Mode.Batched };

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task HandleAsync_AppliesTheEvent_AndCompletesSynchronously(Mode mode)
    {
        var (projection, state) = Create(mode);

        var task = projection.HandleAsync(Envelope);

        task.IsCompletedSuccessfully.Should().BeTrue();
        await task;
        projection.Current.Should().Be(1);
        state.Applied.Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task HandleAsync_WithACancelledToken_ReturnsACanceledTask_AndDoesNotApply(Mode mode)
    {
        var (projection, state) = Create(mode);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var task = projection.HandleAsync(Envelope, cts.Token);

        task.IsCanceled.Should().BeTrue();
        var act = async () => await task;
        var thrown = (await act.Should().ThrowAsync<OperationCanceledException>()).Which;
        thrown.CancellationToken.Should().Be(cts.Token);
        state.Applied.Should().Be(0);
        projection.Current.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task HandleAsync_WhenApplyThrows_ReturnsAFaultedTask_WithTheSameException(Mode mode)
    {
        var boom = new InvalidOperationException("apply failed");
        var (projection, _) = Create(mode, boom);

        var task = projection.HandleAsync(Envelope);

        task.IsFaulted.Should().BeTrue();
        var act = async () => await task;
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(boom);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task HandleAsync_WhenApplyThrowsOperationCanceled_ReturnsACanceledTask_KeepingTheInstance(Mode mode)
    {
        var cancelled = new OperationCanceledException("apply cancelled");
        var (projection, _) = Create(mode, cancelled);

        var task = projection.HandleAsync(Envelope);

        task.IsCanceled.Should().BeTrue();
        var act = async () => await task;
        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(cancelled);
    }

    [Fact]
    public async Task Batched_FlushesWhenTheBatchIsFull_AndFlushAsyncFlushesTheRest()
    {
        var (projection, state) = Create(Mode.Batched, batchSize: 2);
        var batched = (BatchedTestProjection)projection;

        await batched.HandleAsync(Envelope);
        state.Flushed.Should().BeEmpty();
        await batched.HandleAsync(Envelope);
        state.Flushed.Should().Equal(2);
        await batched.HandleAsync(Envelope);
        state.Flushed.Should().Equal(2);
        await batched.FlushAsync();
        state.Flushed.Should().Equal(2, 1);
        await batched.FlushAsync();
        state.Flushed.Should().Equal(2, 1);
    }

    [Fact]
    public async Task Batched_FlushAsync_WithACancelledToken_ReturnsACanceledTask()
    {
        var (projection, state) = Create(Mode.Batched, batchSize: 5);
        var batched = (BatchedTestProjection)projection;
        await batched.HandleAsync(Envelope);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var task = batched.FlushAsync(cts.Token);

        task.IsCanceled.Should().BeTrue();
        state.Flushed.Should().BeEmpty();
    }

    [Fact]
    public async Task Batched_WhenTheFlushThrowsSynchronously_ReturnsAFaultedTask_AndKeepsTheBatch()
    {
        var boom = new InvalidOperationException("flush failed");
        var (projection, state) = Create(Mode.Batched, batchSize: 1);
        var batched = (BatchedTestProjection)projection;
        state.FlushThrows = boom;

        var task = batched.HandleAsync(Envelope);

        task.IsFaulted.Should().BeTrue();
        var act = async () => await task;
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(boom);

        // The batch was not cleared, so the next flush sees the event again.
        state.FlushThrows = null;
        await batched.FlushAsync();
        state.Flushed.Should().Equal(1);
    }

    [Fact]
    public async Task Batched_WhenTheFlushSuspends_CompletesWhenItDoes_AndClearsTheBatchAfterwards()
    {
        var (projection, state) = Create(Mode.Batched, batchSize: 1);
        var batched = (BatchedTestProjection)projection;
        var gate = new TaskCompletionSource();
        state.FlushGate = gate;

        var task = batched.HandleAsync(Envelope);

        task.IsCompleted.Should().BeFalse();
        gate.SetResult();
        await task;
        state.Flushed.Should().Equal(1);

        // Cleared once the flush finished: a second flush has nothing left to send.
        state.FlushGate = null;
        await batched.FlushAsync();
        state.Flushed.Should().Equal(1);
    }

    [Fact]
    public async Task Batched_WhenTheFlushFaultsAsynchronously_ReturnsAFaultedTask_AndKeepsTheBatch()
    {
        var boom = new InvalidOperationException("flush failed later");
        var (projection, state) = Create(Mode.Batched, batchSize: 1);
        var batched = (BatchedTestProjection)projection;
        var gate = new TaskCompletionSource();
        state.FlushGate = gate;

        var task = batched.HandleAsync(Envelope);
        gate.SetException(boom);

        var act = async () => await task;
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(boom);

        state.FlushGate = null;
        await batched.FlushAsync();
        state.Flushed.Should().Equal(1);
    }

    [Fact]
    public async Task Batched_WhenTheFlushCompletesThroughAValueTaskSource_ConsumesItsResult()
    {
        // A pooled IValueTaskSource is recycled in GetResult; a completed one that is dropped
        // unconsumed is never returned to its pool.
        var (projection, state) = Create(Mode.Batched, batchSize: 1);
        var batched = (BatchedTestProjection)projection;
        var source = new CompletedSource();
        state.FlushSource = source;

        await batched.HandleAsync(Envelope);
        source.GetResultCalls.Should().Be(1);

        await batched.FlushAsync();
        source.GetResultCalls.Should().Be(1, "the batch was cleared, so there is nothing left to flush");
    }

    [Fact]
    public async Task Batched_WhenTheFlushFaultsThroughACompletedValueTaskSource_ReturnsAFaultedTask_AndKeepsTheBatch()
    {
        var boom = new InvalidOperationException("flush failed");
        var (projection, state) = Create(Mode.Batched, batchSize: 1);
        var batched = (BatchedTestProjection)projection;
        var source = new CompletedSource { Failure = boom };
        state.FlushSource = source;

        var task = batched.HandleAsync(Envelope);
        var act = async () => await task;
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(boom);
        source.GetResultCalls.Should().Be(1);

        state.FlushSource = null;
        await batched.FlushAsync();
        state.Flushed.Should().Equal(1);
    }

    private sealed class CompletedSource : IValueTaskSource
    {
        public int GetResultCalls { get; private set; }
        public Exception? Failure { get; set; }

        public ValueTask AsValueTask() => new(this, 0);

        public void GetResult(short token)
        {
            GetResultCalls++;
            if (Failure is { } ex)
                throw ex;
        }

        public ValueTaskSourceStatus GetStatus(short token)
            => Failure is null ? ValueTaskSourceStatus.Succeeded : ValueTaskSourceStatus.Faulted;

        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => continuation(state);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void HandleAsync_OnTheCompletedPath_DoesNotAllocate(Mode mode)
    {
        // Batch size 1: every event is buffered and flushed, so the batched projection runs its whole
        // path, including the synchronous flush. Apply, the filter and the flush allocate nothing;
        // every byte counted would be the library.
        var (projection, state) = Create(mode, batchSize: 1);
        state.RecordFlushes = false;

        AllocationGate.AssertBudget(
            0,
            Iterations,
            () =>
            {
                var task = projection.HandleAsync(Envelope);
                if (!task.IsCompletedSuccessfully)
                    throw new InvalidOperationException("HandleAsync did not complete synchronously.");
            },
            $"{mode} projection HandleAsync");
    }

    private sealed class CountingState
    {
        public int Applied { get; set; }
        public Exception? ApplyThrows { get; set; }
        public Exception? FlushThrows { get; set; }
        public TaskCompletionSource? FlushGate { get; set; }
        public CompletedSource? FlushSource { get; set; }
        public List<int> Flushed { get; } = [];
        public bool RecordFlushes { get; set; } = true;
    }

    private sealed class PlainProjection(CountingState state) : Projection<int>
    {
        protected override int Apply(int current, EventEnvelope @event)
        {
            if (state.ApplyThrows is { } ex)
                throw ex;
            state.Applied++;
            return current + 1;
        }
    }

    private sealed class FilteredTestProjection(CountingState state) : FilteredProjection<int>
    {
        protected override bool IncludeEvent(EventEnvelope @event) => true;

        protected override int Apply(int current, EventEnvelope @event)
        {
            if (state.ApplyThrows is { } ex)
                throw ex;
            state.Applied++;
            return current + 1;
        }
    }

    private sealed class BatchedTestProjection(CountingState state, int batchSize) : BatchedProjection<int>(batchSize)
    {
        protected override bool IncludeEvent(EventEnvelope @event) => true;

        protected override int Apply(int current, EventEnvelope @event)
        {
            if (state.ApplyThrows is { } ex)
                throw ex;
            state.Applied++;
            return current + 1;
        }

        protected override ValueTask FlushBatchAsync(IReadOnlyList<EventEnvelope> batch, CancellationToken ct = default)
        {
            if (state.FlushThrows is { } ex)
                throw ex;
            if (state.FlushSource is { } source)
                return source.AsValueTask();
            if (state.FlushGate is { } gate)
                return new ValueTask(FlushLater(gate.Task, batch.Count));
            if (state.RecordFlushes)
                state.Flushed.Add(batch.Count);
            return default;
        }

        private async Task FlushLater(Task gate, int count)
        {
            await gate.ConfigureAwait(false);
            state.Flushed.Add(count);
        }
    }
}
