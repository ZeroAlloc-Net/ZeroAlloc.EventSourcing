using AwesomeAssertions;
using ZeroAlloc.EventSourcing;
using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.EventSourcing.Aggregates.Tests;

/// <summary>
/// The generated registry looks event types up through compiled switches. These tests pin the
/// behaviour the dictionaries it replaced had: hits, the miss result and the argument checks.
/// </summary>
public class GeneratedEventTypeRegistryTests
{
    private readonly OrderEventTypeRegistry _registry = new();

    [Theory]
    [InlineData("OrderPlacedEvent", typeof(OrderPlacedEvent))]
    [InlineData("OrderShippedEvent", typeof(OrderShippedEvent))]
    public void TryGetType_KnownName_ReturnsTheType(string name, Type expected)
    {
        _registry.TryGetType(name, out var type).Should().BeTrue();
        type.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Unknown")]
    [InlineData("orderplacedevent")]
    [InlineData("OrderPlacedEvent ")]
    public void TryGetType_UnknownName_ReturnsFalseAndNull(string name)
    {
        _registry.TryGetType(name, out var type).Should().BeFalse();
        type.Should().BeNull();
    }

    [Fact]
    public void TryGetType_NullName_Throws()
    {
        var act = () => _registry.TryGetType(null!, out _);

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(typeof(OrderPlacedEvent), "OrderPlacedEvent")]
    [InlineData(typeof(OrderShippedEvent), "OrderShippedEvent")]
    public void GetTypeName_KnownType_ReturnsTheRegisteredName(Type type, string expected)
        => _registry.GetTypeName(type).Should().Be(expected);

    [Fact]
    public void GetTypeName_UnknownType_FallsBackToTheTypeName()
        => _registry.GetTypeName(typeof(string)).Should().Be("String");

    [Fact]
    public void GetTypeName_NullType_Throws()
    {
        var act = () => _registry.GetTypeName(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        var name = new string("OrderShippedEvent".AsSpan());
        var known = typeof(OrderShippedEvent);

        AllocationGate.AssertBudget(0, 1_000, () => _registry.TryGetType(name, out _), "generated registry TryGetType");
        AllocationGate.AssertBudget(0, 1_000, () => _registry.GetTypeName(known), "generated registry GetTypeName");
    }
}
