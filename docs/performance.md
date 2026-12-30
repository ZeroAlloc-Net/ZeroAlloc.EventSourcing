# Performance & Benchmarks

The registry rows were measured on 2026-12-16 on a dedicated laptop, on AC power in the high
performance plan, with BenchmarkDotNet v0.15.8 on net10.0, the library's LTS framework:

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300)
12th Gen Intel Core i9-12900HK 2.50GHz, 1 CPU, 20 logical and 14 physical cores
.NET SDK 11.0.101
  net10.0 : .NET 10.0.16, X64 RyuJIT x86-64-v3
```

Every other table was measured on 2026-10-17, on the same CPU and OS, with .NET SDK 10.0.402 and
.NET 10.0.13.

> Allocations are exact. Speed is shown as same-run ratios; absolute timings are not published.

Most of these benchmarks measure one operation on its own and have nothing to compare against, so
they publish allocation only. Where a benchmark has a baseline, `Ratio` is each row's mean time
relative to it in the same run, and `Launch range` is the lowest and highest ratio of the three
launches. Source: [`src/ZeroAlloc.EventSourcing.Benchmarks`](https://github.com/ZeroAlloc-Net/ZeroAlloc.EventSourcing/tree/main/src/ZeroAlloc.EventSourcing.Benchmarks).

## Event Store Operations

Appends go through an adapter that stores nothing, so they measure `EventStore` itself: type
mapping, metadata and the hand-off of the raw events. Reads go through the in-memory adapter.

| Operation | net10.0 |
|---|---:|
| Append 1 event | 0 B |
| Append 10 events | 0 B |
| Read a 100-event stream | 12,216 B |
| Read 10 streams of 10 events | 21,360 B |

Read allocations include the in-memory adapter's snapshot of the stream. These figures were measured
with 1.x, which added a 96 B reader per read; since 2.0 the library's own share is 0 B, see
[Allocations](#allocations).

## Snapshot Storage

The in-memory snapshot store.

| Operation | net10.0 |
|---|---:|
| Write a snapshot | 184 B |
| Read a snapshot | 0 B |
| Write, then read | 192 B |

## Aggregate Loading & Replay

Loading an aggregate by replaying its stream from the in-memory adapter, with the System.Text.Json
serializer, so each event is deserialized.

| Stream length | net10.0 |
|---|---:|
| 10 events | 4,392 B |
| 100 events | 32,472 B |
| 1,000 events | 313,272 B |

About 310 B per replayed event.

## Projection Application

Re-measured 2026-12-16: the allocations are unchanged. The class has no baseline, so no time is published.

| Operation | net10.0 |
|---|---:|
| Apply one event | 112 B |
| Apply three events, dynamic dispatch | 224 B |
| Apply three events, typed dispatch | 224 B |

## Type registry lookups

`RegistryBenchmarks` compares the dictionary pair the generator used to emit with the switches it emits
now. Both registries are hand-written copies of the emitted shape, so the numbers compare the two
lookup strategies, not generated source. Each row resolves or names three types, and the ratio is
against the dictionary registry of the same lookup in the same run. Both lookups allocate 0 B.
Measured on 2026-12-16 as described at the top: three launches, not pinned to cores.

| Lookup, three types | Ratio to dictionary | Launch range | Allocated |
|---|---:|---:|---:|
| `TryGetType`, dictionary (baseline) | 1.00 | | 0 B |
| `TryGetType`, switch | 0.58 | 0.41–0.81 | 0 B |
| `GetTypeName`, dictionary (baseline) | 1.00 | | 0 B |
| `GetTypeName`, switch | 0.38 | 0.32–0.46 | 0 B |

These benchmarks run for a few hundred nanoseconds per call with a short job, and the timer reports
in steps of 10 ns, so the launch ranges are wide. Read the result as "the switch is faster, by
roughly a half to two thirds", not as a precise figure.

## Serialization

The System.Text.Json reflection serializer against `ZeroAllocEventSerializer` over a hand-wired
dispatcher, serializing and deserializing one small event. The baseline is reflection serialize.

| Method | net10.0 Ratio | net10.0 Launch range | Allocated |
|---|---:|---:|---:|
| Reflection_Serialize | 1.00 | | 64 B |
| Dispatcher_Serialize | 1.01 | 0.99–1.03 | 64 B |
| Reflection_Deserialize | 1.88 | 1.82–1.93 | 208 B |
| Dispatcher_Deserialize | 1.97 | 1.89–2.02 | 208 B |

Once System.Text.Json has cached its reflection metadata, both serializers cost the same within a
few percent and allocate the same. The dispatcher's value is that it needs no reflection, so it
works under NativeAOT and trimming.

## Stream consumers

`StreamConsumer` reading 10,000 events from the global stream of the in-memory adapter, with a
handler that does nothing.

| Variant | net10.0 |
|---|---:|
| Batch size 100 (default) | 3,427,360 B |
| Batch size 10 | 3,836,261 B |
| Batch size 1,000 | 3,570,600 B |
| Commit after every event | 3,902,568 B |
| Commit after every batch | 3,427,368 B |
| Resume from a checkpoint | 3,428,328 B |
| Read the position after consuming | 3,427,464 B |

About 350 B per event, including the in-memory adapter's copy of each batch. Until
[#547](https://github.com/ZeroAlloc-Net/ZeroAlloc.EventSourcing/issues/547) was fixed the adapter
re-read and sorted the whole store for every batch, so these figures were 245 MB per run at batch
size 100 and 2.4 GB at batch size 10.

## Kafka consumer

`KafkaManualPartitionConsumer` consuming N messages from a fake consumer that replays pre-built
messages, with a handler that does nothing. Every measured call consumes all N.

| Variant | N | net10.0 |
|---|---:|---:|
| Batch size 100, commit after batch | 100 | 47,536 B |
| | 1,000 | 466,360 B |
| | 10,000 | 4,654,600 B |
| Batch size 10, commit after batch | 10,000 | 5,073,001 B |
| Batch size 100, commit after each event | 10,000 | 5,209,000 B |
| Map one message to an `EventEnvelope` | 1 | 400 B |

About 465 B per message, of which mapping the message to an envelope is 400 B.

## Head-to-head vs hand-rolled SQLite event store

<!-- BENCH:START -->
_Last refreshed: 2026-10-17_

Correctness-matched comparison: both rows use the **same SQLite-in-memory connection** (different tables), both check the current stream version inside a transaction before INSERT, both run an ordered SELECT across the stream on read. Storage variance cancels out — the remaining delta is the cost of the `IEventStore` + `IEventStoreAdapter` + `IEventSerializer` + `IEventTypeRegistry` abstraction layer.

To isolate the abstraction overhead from real-world serialization cost (which both sides would pay equally in production), the ZA row uses a cached no-op serializer. The hand-rolled row similarly stores raw bytes without round-tripping JSON.

Each ZA row's ratio is against the hand-rolled row of the same operation in the same run.

| Operation | Framework | Hand-rolled | ZA.EventSourcing | Launch range | Allocated, hand-rolled → ZA |
|---|---|---:|---:|---:|---:|
| Append 1 event (transactional, OCC check) | net10.0 | 1.00 | **1.20** | 1.06–1.35 | 3,888 B → 4,688 B |
| Read 100-event stream (ordered) | net10.0 | 1.00 | **2.03** | 1.99–2.04 | 12,232 B → 25,632 B |

**Honest reading**: ZA.EventSourcing adds **a measurable abstraction tax** over a raw SQLite event store — about 20% time on append and about 2× on read. That tax buys you:

- Typed events through `IEventStore.AppendAsync<TEvent>` / `ReadAsync` (the hand-rolled version stores raw bytes the caller has to ser/deser themselves)
- Pluggable serialization through `IEventSerializer` (so you can swap System.Text.Json for MessagePack, protobuf, or your own zero-alloc serializer without touching the store)
- Optimistic concurrency through a typed `StreamPosition` API
- Composability with the rest of the ecosystem (`Aggregate<T>`, projections, snapshots, upcasters, dead-letter handling)

In production the dominant cost on both sides is the serializer + the SQL round-trip — at the millisecond scale of a real database both rows converge and this delta becomes invisible.
<!-- BENCH:END -->

## Allocations

What the library itself allocates, measured with allocation-free test doubles for the adapter, serializer and type registry. Each figure is an exact budget asserted by an `AllocationGate` test:

| Call | Library allocation | Test |
|---|---:|---|
| `EventStore.AppendAsync`, 1 to 64 events | 0 B | `EventStoreAllocationTests` |
| `AggregateRepository.SaveAsync` | 0 B | `AggregateRepositoryAllocationTests` |
| `EventStore.ReadAsync` and `ReadBatchAsync`, one full read of 1 or 100 events | 0 B | `EventStoreReadAllocationTests` |

`ReadAsync` returns the struct `EventStreamReader`, whose enumeration state is pooled per thread
([#512](https://github.com/ZeroAlloc-Net/ZeroAlloc.EventSourcing/issues/512)). In 1.x it returned
`IAsyncEnumerable<EventEnvelope>` and allocated a 96 B reader per call. Storage adapters and serializers
add their own allocations on top, as the SQLite numbers above show.

## Methodology

Each benchmark ran out of process in three launches of 6 warmup and 15 measured iterations, pinned
to two performance cores. To reproduce on one framework:

```bash
dotnet run -c Release --project src/ZeroAlloc.EventSourcing.Benchmarks -f net10.0 -- \
  --filter "*" --launchCount 3 --warmupCount 6 --iterationCount 15 --affinity 20
```

The benchmark classes declare short jobs so the manual CI run stays inside its time limit; the
counts on the command line override them.
