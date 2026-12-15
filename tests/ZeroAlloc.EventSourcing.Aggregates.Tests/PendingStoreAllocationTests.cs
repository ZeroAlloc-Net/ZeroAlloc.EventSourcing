using AwesomeAssertions;
using ZeroAlloc.EventSourcing;
using ZeroAlloc.EventSourcing.Aggregates;
using ZeroAlloc.EventSourcing.TestSupport;
using ZeroAlloc.Results;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.EventSourcing.Aggregates.Tests;

/// <summary>
/// What the repository and the snapshot decorator allocate when the store they call is still
/// pending, which every SQL store is. The existing gates use stores that complete at once, so they
/// never see the state machine boxes an <c>async ValueTask</c> allocates when it suspends.
/// </summary>
/// <remarks>
/// Each fake hands out tasks from reusable sources and allocates nothing itself. Each measured call
/// first completes what the previous call left pending, so pooled buffers are back and the figure
/// is the steady state. The aggregate is shared, so the consumer's own allocation is not counted.
/// The budgets pin today's figures. Every box is the default async builder's; a pooled builder
/// would remove them but changes behaviour for callers that block on a pending ValueTask, so it
/// waits for the next major.
/// </remarks>
public class PendingStoreAllocationTests
{
    private const int Iterations = 1_000;

    private static readonly StreamId Stream = new("order-pending");

    [Fact]
    public async Task AggregateRepository_LoadAsync_WithAPendingStore_AllocatesOnlyItsStateMachineBox()
    {
        var pending = new PendingOperations();
        var store = new PendingEventStore(pending, appendResult: null);
        var aggregate = new Order();
        var repo = new AggregateRepository<Order, OrderId>(store, () => aggregate, _ => Stream);
        var id = new OrderId(Guid.NewGuid());
        var last = default(ValueTask<Result<Order, StoreError>>);

        // Budget 240 B: LoadAsync suspends once, on the first MoveNextAsync of the stream, and
        // allocates the box of its own state machine. The stream is empty.
        AllocationGate.AssertBudget(
            240,
            Iterations,
            () =>
            {
                pending.CompletePending();
                last = repo.LoadAsync(id);
                if (last.IsCompleted)
                    throw new InvalidOperationException("LoadAsync did not suspend on a pending store.");
            },
            "AggregateRepository.LoadAsync with a pending store");

        pending.CompletePending();
        (await last).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task AggregateRepository_SaveAsync_WithAPendingStore_AllocatesOnlyItsStateMachineBox()
    {
        var pending = new PendingOperations();
        var appended = Result<AppendResult, StoreError>.Success(new AppendResult(Stream, new StreamPosition(1)));
        var store = new PendingEventStore(pending, appended);
        var repo = new AggregateRepository<Order, OrderId>(store, () => new Order(), _ => Stream);
        var id = new OrderId(Guid.NewGuid());
        var order = new Order();
        order.SetId(id);
        var placed = new OrderPlacedEvent("ORD-1", 1m);
        var last = default(ValueTask<Result<AppendResult, StoreError>>);

        // Budget 240 B: SaveAsync suspends on the store's append and allocates its state machine box.
        AllocationGate.AssertBudget(
            240,
            Iterations,
            () =>
            {
                pending.CompletePending();
                order.Record(placed);
                last = repo.SaveAsync(order, id);
                if (last.IsCompleted)
                    throw new InvalidOperationException("SaveAsync did not suspend on a pending store.");
            },
            "AggregateRepository.SaveAsync with a pending store");

        pending.CompletePending();
        (await last).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SnapshotDecorator_LoadAsync_WithPendingStores_AllocatesOnlyItsStateMachineBoxes()
    {
        var pending = new PendingOperations();
        var store = new PendingEventStore(pending, appendResult: null);
        var snapshots = new PendingSnapshotStore(pending, new OrderState(), new StreamPosition(1));
        var aggregate = new Order();
        var decorator = new SnapshotCachingRepositoryDecorator<Order, OrderId, OrderState>(
            new UnusedRepository(),
            snapshots,
            SnapshotLoadingStrategy.TrustSnapshot,
            static (_, _, _) => { },
            store,
            _ => Stream,
            () => aggregate);
        var id = new OrderId(Guid.NewGuid());
        var last = default(ValueTask<Result<Order, StoreError>>);

        // Budget 600 B: LoadAsync suspends in the replay of the events after the snapshot, and the
        // replay helper suspends on the stream's first MoveNextAsync, so both async methods allocate
        // a state machine box. The snapshot read is pending too, on the same box as LoadAsync.
        AllocationGate.AssertBudget(
            600,
            Iterations,
            () =>
            {
                pending.CompletePending();
                last = decorator.LoadAsync(id);
                if (last.IsCompleted)
                    throw new InvalidOperationException("LoadAsync did not suspend on a pending store.");
            },
            "SnapshotCachingRepositoryDecorator.LoadAsync with pending stores");

        pending.CompletePending();
        (await last).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SnapshotDecorator_SaveAsync_WithPendingStores_AllocatesOnlyItsStateMachineBox()
    {
        var pending = new PendingOperations();
        var appended = Result<AppendResult, StoreError>.Success(new AppendResult(Stream, new StreamPosition(1)));
        var inner = new PendingRepository(pending, appended);
        var snapshots = new PendingSnapshotStore(pending, new OrderState(), new StreamPosition(1));
        var decorator = new SnapshotCachingRepositoryDecorator<Order, OrderId, OrderState>(
            inner,
            snapshots,
            SnapshotLoadingStrategy.IgnoreSnapshot,
            static (_, _, _) => { },
            streamIdFactory: _ => Stream,
            snapshotPolicy: SnapshotPolicy.Always,
            extractState: static _ => default);
        var id = new OrderId(Guid.NewGuid());
        var order = new Order();
        var last = default(ValueTask<Result<AppendResult, StoreError>>);

        // Budget 360 B: one state machine box for SaveAsync, which suspends three times: on the inner
        // save, the snapshot read and the snapshot write. The read is the one ES9 would skip.
        AllocationGate.AssertBudget(
            360,
            Iterations,
            () =>
            {
                pending.CompletePending();
                last = decorator.SaveAsync(order, id);
                if (last.IsCompleted)
                    throw new InvalidOperationException("SaveAsync did not suspend on a pending store.");
            },
            "SnapshotCachingRepositoryDecorator.SaveAsync with pending stores");

        pending.CompletePending();
        (await last).IsSuccess.Should().BeTrue();
        snapshots.Writes.Should().BeGreaterThan(0);
    }

    private sealed class PendingEventStore(PendingOperations pending, Result<AppendResult, StoreError>? appendResult) : IEventStore
    {
        private readonly PendingSource<Result<AppendResult, StoreError>> _append = pending.Add(appendResult ?? default);
        private readonly PendingEvents _events = new(pending);

        public ValueTask<Result<AppendResult, StoreError>> AppendAsync(
            StreamId id, ReadOnlyMemory<object> events, StreamPosition expectedVersion, CancellationToken ct = default)
            => _append.Start();

        public EventStreamReader ReadAsync(StreamId id, StreamPosition from = default, CancellationToken ct = default)
            => new(_events);

        public ValueTask<IEventSubscription> SubscribeAsync(
            StreamId id, StreamPosition from, Func<EventEnvelope, CancellationToken, ValueTask> handler, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    // One enumerator, reused: its first MoveNextAsync is pending and ends the (empty) stream.
    private sealed class PendingEvents : IAsyncEnumerable<EventEnvelope>, IAsyncEnumerator<EventEnvelope>
    {
        private readonly PendingSource<bool> _moveNext;

        public PendingEvents(PendingOperations pending) => _moveNext = pending.Add(false);

        public EventEnvelope Current => default;

        public IAsyncEnumerator<EventEnvelope> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;

        public ValueTask<bool> MoveNextAsync() => _moveNext.Start();

        public ValueTask DisposeAsync() => default;
    }

    private sealed class PendingSnapshotStore(PendingOperations pending, OrderState state, StreamPosition position) : ISnapshotStore<OrderState>
    {
        private readonly PendingSource<(StreamPosition Position, OrderState State)?> _read = pending.Add<(StreamPosition Position, OrderState State)?>((position, state));
        private readonly PendingSource<bool> _write = pending.Add(true);

        public int Writes { get; private set; }

        public ValueTask<(StreamPosition Position, OrderState State)?> ReadAsync(StreamId streamId, CancellationToken ct = default)
            => _read.Start();

        public ValueTask WriteAsync(StreamId streamId, StreamPosition position, OrderState state, CancellationToken ct = default)
        {
            Writes++;
            return _write.StartVoid();
        }
    }

    private sealed class PendingRepository(PendingOperations pending, Result<AppendResult, StoreError> appended) : IAggregateRepository<Order, OrderId>
    {
        private readonly PendingSource<Result<AppendResult, StoreError>> _save = pending.Add(appended);

        public ValueTask<Result<Order, StoreError>> LoadAsync(OrderId id, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<Result<AppendResult, StoreError>> SaveAsync(Order aggregate, OrderId id, CancellationToken ct = default)
            => _save.Start();
    }

    private sealed class UnusedRepository : IAggregateRepository<Order, OrderId>
    {
        public ValueTask<Result<Order, StoreError>> LoadAsync(OrderId id, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<Result<AppendResult, StoreError>> SaveAsync(Order aggregate, OrderId id, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
