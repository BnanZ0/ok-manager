namespace ScriptManager.Core.Services;

/// <summary>
/// Orders queued items so that once a child session is active (either already connected or started
/// by the first child-session item in the queue), all remaining items that require a child session
/// run consecutively before non-child-session items. This lets the queue start the child session
/// at most once and reuse it across all child-session items while preserving relative card order
/// within each group.
/// </summary>
public static class QueueExecutionOrder
{
    public static IReadOnlyList<T> Order<T>(
        IReadOnlyList<T> items,
        Func<T, bool> requiresChildSession,
        bool childSessionAlreadyActive = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(requiresChildSession);

        if (items.Count <= 1)
            return items.ToList();

        var firstChildIndex = -1;
        if (childSessionAlreadyActive)
        {
            firstChildIndex = 0;
        }
        else
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (requiresChildSession(items[i]))
                {
                    firstChildIndex = i;
                    break;
                }
            }
        }

        if (firstChildIndex < 0)
            return items.ToList();

        var result = new List<T>(items.Count);

        // Preserve card order for everything before the child session starts.
        for (var i = 0; i < firstChildIndex; i++)
        {
            result.Add(items[i]);
        }

        // Once the child session is active, prioritize all remaining child-session items.
        var deferred = new List<T>();
        for (var i = firstChildIndex; i < items.Count; i++)
        {
            if (requiresChildSession(items[i]))
                result.Add(items[i]);
            else
                deferred.Add(items[i]);
        }

        result.AddRange(deferred);
        return result;
    }
}
