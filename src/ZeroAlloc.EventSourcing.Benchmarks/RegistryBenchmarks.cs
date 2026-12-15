using BenchmarkDotNet.Attributes;

namespace ZeroAlloc.EventSourcing.Benchmarks;

/// <summary>
/// The type registry lookups on the append and read paths: the dictionary pair the generator used to
/// emit against the switches it emits now. Both registries are hand-written copies of the emitted
/// shape, so the numbers compare the two lookup strategies, not generated source.
/// </summary>
[SimpleJob(warmupCount: 3, invocationCount: 5)]
[MemoryDiagnoser]
[Config(typeof(BenchmarkConfig))]
public class RegistryBenchmarks
{
    private readonly DictionaryRegistry _dictionary = new();
    private readonly SwitchRegistry _switch = new();
    private readonly string[] _names = ["OrderPlaced", "OrderShipped", "OrderCancelled"];
    private readonly Type[] _types = [typeof(OrderPlaced), typeof(OrderShipped), typeof(OrderCancelled)];

    /// <summary>Resolves the three names with the dictionary registry.</summary>
    [Benchmark(Baseline = true)]
    public int TryGetType_Dictionary()
    {
        var found = 0;
        foreach (var name in _names)
        {
            if (_dictionary.TryGetType(name, out _))
                found++;
        }

        return found;
    }

    /// <summary>Resolves the three names with the switch registry.</summary>
    [Benchmark]
    public int TryGetType_Switch()
    {
        var found = 0;
        foreach (var name in _names)
        {
            if (_switch.TryGetType(name, out _))
                found++;
        }

        return found;
    }

    /// <summary>Names the three types with the dictionary registry.</summary>
    [Benchmark]
    public int GetTypeName_Dictionary()
    {
        var length = 0;
        foreach (var type in _types)
            length += _dictionary.GetTypeName(type).Length;
        return length;
    }

    /// <summary>Names the three types with the switch registry.</summary>
    [Benchmark]
    public int GetTypeName_Switch()
    {
        var length = 0;
        foreach (var type in _types)
            length += _switch.GetTypeName(type).Length;
        return length;
    }

    private sealed record OrderPlaced;

    private sealed record OrderShipped;

    private sealed record OrderCancelled;

    private sealed class DictionaryRegistry : IEventTypeRegistry
    {
        private static readonly Dictionary<string, Type> ByName = new()
        {
            ["OrderPlaced"] = typeof(OrderPlaced),
            ["OrderShipped"] = typeof(OrderShipped),
            ["OrderCancelled"] = typeof(OrderCancelled),
        };

        private static readonly Dictionary<Type, string> ByType = new()
        {
            [typeof(OrderPlaced)] = "OrderPlaced",
            [typeof(OrderShipped)] = "OrderShipped",
            [typeof(OrderCancelled)] = "OrderCancelled",
        };

        public bool TryGetType(string eventType, out Type? type) => ByName.TryGetValue(eventType, out type);

        public string GetTypeName(Type type) => ByType.TryGetValue(type, out var name) ? name : type.Name;
    }

    private sealed class SwitchRegistry : IEventTypeRegistry
    {
        public bool TryGetType(string eventType, out Type? type)
        {
            ArgumentNullException.ThrowIfNull(eventType);
            switch (eventType)
            {
                case "OrderPlaced":
                    type = typeof(OrderPlaced);
                    return true;
                case "OrderShipped":
                    type = typeof(OrderShipped);
                    return true;
                case "OrderCancelled":
                    type = typeof(OrderCancelled);
                    return true;
                default:
                    type = null;
                    return false;
            }
        }

        public string GetTypeName(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            if (type == typeof(OrderPlaced))
                return "OrderPlaced";
            if (type == typeof(OrderShipped))
                return "OrderShipped";
            if (type == typeof(OrderCancelled))
                return "OrderCancelled";
            return type.Name;
        }
    }
}
