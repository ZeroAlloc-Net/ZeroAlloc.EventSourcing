using AwesomeAssertions;
using ZeroAlloc.EventSourcing;
using ZeroAlloc.EventSourcing.Aggregates;
using ZeroAlloc.EventSourcing.InMemory;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.EventSourcing.Aggregates.Tests;

/// <summary>
/// Gates behind the claims in docs/performance/characteristics.md: replaying events into a struct
/// state allocates nothing, and neither does reading a snapshot from the in-memory store.
/// </summary>
public class ReplayAllocationTests
{
    private const int Iterations = 1_000;

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void ApplyHistoric_ThroughTheGeneratedDispatch_DoesNotAllocate(int eventCount)
    {
        // The events exist before the measurement, as events read from a store do: only the replay is
        // measured. The generated ApplyEvent switches on the event type; the struct state is copied.
        var events = new object[eventCount];
        for (var i = 0; i < events.Length; i++)
            events[i] = i % 2 == 0 ? new OrderPlacedEvent("ORD-1", 1m) : new OrderShippedEvent("TRACK-1");
        IAggregate order = new Order();

        AllocationGate.AssertBudget(
            0,
            Iterations,
            () =>
            {
                for (var i = 0; i < events.Length; i++)
                    order.ApplyHistoric(events[i], new StreamPosition(i + 1));
            },
            $"replaying {eventCount} events through ApplyHistoric");

        ((Order)order).State.IsShipped.Should().Be(eventCount > 1);
    }

    [Fact]
    public async Task InMemorySnapshotStore_ReadAsync_OfAnExistingSnapshot_DoesNotAllocate()
    {
        var store = new InMemorySnapshotStore<OrderState>();
        var stream = new StreamId("order-snapshot");
        await store.WriteAsync(stream, new StreamPosition(5), default);
        var found = true;

        AllocationGate.AssertBudgetValueTask(
            0,
            Iterations,
            () =>
            {
                var read = store.ReadAsync(stream);
                found &= read.IsCompletedSuccessfully;
                return read;
            },
            "InMemorySnapshotStore.ReadAsync of an existing snapshot");

        found.Should().BeTrue();
        (await store.ReadAsync(stream))!.Value.Position.Value.Should().Be(5);
    }

    [Fact]
    public void InMemorySnapshotStore_ReadAsync_OfAMissingSnapshot_DoesNotAllocate()
    {
        var store = new InMemorySnapshotStore<OrderState>();
        var stream = new StreamId("order-none");

        AllocationGate.AssertBudgetValueTask(
            0,
            Iterations,
            () => store.ReadAsync(stream),
            "InMemorySnapshotStore.ReadAsync of a missing snapshot");
    }
}
