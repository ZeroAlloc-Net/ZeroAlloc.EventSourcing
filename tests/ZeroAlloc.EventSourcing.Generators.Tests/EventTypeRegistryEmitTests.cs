using AwesomeAssertions;

namespace ZeroAlloc.EventSourcing.Generators.Tests;

/// <summary>The generated registry resolves names and types through switches, not dictionaries.</summary>
public class EventTypeRegistryEmitTests
{
    private const string Source = """
        using ZeroAlloc.EventSourcing.Aggregates;
        namespace Shop;

        public readonly record struct OrderId(System.Guid Value);
        public record OrderPlaced(string Customer);
        public record OrderShipped();
        public struct OrderState : IAggregateState<OrderState>
        {
            public static OrderState Initial => default;
            internal OrderState Apply(OrderPlaced e) => this;
            internal OrderState Apply(OrderShipped e) => this;
        }
        public sealed partial class Order : Aggregate<OrderId, OrderState>
        {
            public void Place() => Raise(new OrderPlaced("c"));
        }
        """;

    [Fact]
    public void Registry_UsesSwitchesAndNoDictionaries()
    {
        var run = GeneratorHarness.Run(Source);

        run.Exceptions.Should().BeEmpty();
        run.Errors.Should().BeEmpty();
        var registry = run.Source("Shop.OrderEventTypeRegistry.g.cs");
        registry.Should().NotContain("Dictionary");
        registry.Should().Contain("switch (eventType)");
        registry.Should().Contain("case \"OrderPlaced\":");
        registry.Should().Contain("type = typeof(Shop.OrderPlaced);");
        registry.Should().Contain("if (type == typeof(Shop.OrderShipped))");
        registry.Should().Contain("return \"OrderShipped\";");
        registry.Should().Contain("return type.Name;");
        registry.Should().Contain("ArgumentNullException.ThrowIfNull(eventType);");
        registry.Should().Contain("ArgumentNullException.ThrowIfNull(type);");
    }

    [Fact]
    public void TwoEventsWithTheSameShortName_StillCompile_AndTheLastOneWins()
    {
        var run = GeneratorHarness.Run("""
            using ZeroAlloc.EventSourcing.Aggregates;
            namespace Shop;

            public readonly record struct OrderId(System.Guid Value);
            public struct OrderState : IAggregateState<OrderState>
            {
                public static OrderState Initial => default;
                internal OrderState Apply(V1.Placed e) => this;
                internal OrderState Apply(V2.Placed e) => this;
            }
            public sealed partial class Order : Aggregate<OrderId, OrderState> { }
            """, """
            namespace Shop.V1 { public record Placed(); }
            namespace Shop.V2 { public record Placed(); }
            """);

        run.Exceptions.Should().BeEmpty();
        run.Errors.Should().BeEmpty();
        var registry = run.Source("Shop.OrderEventTypeRegistry.g.cs");
        registry.Split("case \"Placed\":").Length.Should().Be(2);
        registry.Should().Contain("typeof(Shop.V2.Placed);");
        registry.Should().Contain("if (type == typeof(Shop.V1.Placed))");
        registry.Should().Contain("if (type == typeof(Shop.V2.Placed))");
    }
}
