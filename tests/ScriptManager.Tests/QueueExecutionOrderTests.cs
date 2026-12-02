using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class QueueExecutionOrderTests
{
    private sealed record Item(string Id, bool NeedsChildSession);

    [Fact]
    public void Order_PrioritizesOtherChildSessionItemsOnceChildSessionStarts()
    {
        var items = new[]
        {
            new Item("m7a", true),
            new Item("maa", false),
            new Item("okww", true),
            new Item("bettergi", true)
        };

        var ordered = QueueExecutionOrder.Order(items, i => i.NeedsChildSession);

        Assert.Equal(new[] { "m7a", "okww", "bettergi", "maa" }, ordered.Select(i => i.Id));
    }

    [Fact]
    public void Order_PreservesPrefixBeforeFirstChildSessionItem()
    {
        var items = new[]
        {
            new Item("maa-1", false),
            new Item("m7a", true),
            new Item("maa-2", false),
            new Item("okww", true),
            new Item("maa-3", false)
        };

        var ordered = QueueExecutionOrder.Order(items, i => i.NeedsChildSession);

        Assert.Equal(new[] { "maa-1", "m7a", "okww", "maa-2", "maa-3" }, ordered.Select(i => i.Id));
    }

    [Fact]
    public void Order_PrioritizesAllChildSessionItemsImmediatelyWhenChildSessionAlreadyActive()
    {
        var items = new[]
        {
            new Item("maa-1", false),
            new Item("m7a", true),
            new Item("maa-2", false),
            new Item("okww", true)
        };

        var ordered = QueueExecutionOrder.Order(items, i => i.NeedsChildSession, childSessionAlreadyActive: true);

        Assert.Equal(new[] { "m7a", "okww", "maa-1", "maa-2" }, ordered.Select(i => i.Id));
    }

    [Fact]
    public void Order_LeavesOrderUnchangedWhenNoChildSessionItems()
    {
        var items = new[]
        {
            new Item("maa-1", false),
            new Item("maa-2", false)
        };

        var ordered = QueueExecutionOrder.Order(items, i => i.NeedsChildSession);

        Assert.Equal(new[] { "maa-1", "maa-2" }, ordered.Select(i => i.Id));
    }

    [Fact]
    public void Order_LeavesOrderUnchangedWhenAlreadyContiguous()
    {
        var items = new[]
        {
            new Item("m7a", true),
            new Item("okww", true),
            new Item("bettergi", true),
            new Item("maa", false)
        };

        var ordered = QueueExecutionOrder.Order(items, i => i.NeedsChildSession);

        Assert.Equal(new[] { "m7a", "okww", "bettergi", "maa" }, ordered.Select(i => i.Id));
    }
}
