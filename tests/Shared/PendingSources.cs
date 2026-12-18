using System.Threading.Tasks.Sources;

namespace ZeroAlloc.EventSourcing.TestSupport;

/// <summary>An operation a fake has handed out as a pending task and not completed yet.</summary>
internal interface IPendingOperation
{
    bool IsPending { get; }

    void CompleteWithDefault();
}

/// <summary>
/// A reusable source behind a pending <see cref="ValueTask"/> or <see cref="ValueTask{TResult}"/>.
/// <see cref="Start"/> hands out a task that is not complete, and the source allocates nothing, so
/// what a gate counts is the code under test. A source is started again only after it was
/// completed: the code awaiting it runs on, on the completing thread, before <c>Complete</c>
/// returns.
/// </summary>
internal sealed class PendingSource<T>(T result) : IValueTaskSource<T>, IValueTaskSource, IPendingOperation
{
    private ManualResetValueTaskSourceCore<T> _core;

    public bool IsPending { get; private set; }

    public ValueTask<T> Start()
    {
        _core.Reset();
        IsPending = true;
        return new ValueTask<T>(this, _core.Version);
    }

    public ValueTask StartVoid()
    {
        _core.Reset();
        IsPending = true;
        return new ValueTask((IValueTaskSource)this, _core.Version);
    }

    public void CompleteWithDefault()
    {
        IsPending = false;
        _core.SetResult(result);
    }

    T IValueTaskSource<T>.GetResult(short token) => _core.GetResult(token);

    void IValueTaskSource.GetResult(short token) => _core.GetResult(token);

    ValueTaskSourceStatus IValueTaskSource<T>.GetStatus(short token) => _core.GetStatus(token);

    ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _core.GetStatus(token);

    void IValueTaskSource<T>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        => _core.OnCompleted(continuation, state, token, flags);

    void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        => _core.OnCompleted(continuation, state, token, flags);
}

/// <summary>
/// Completes, in order, what the previous call of the code under test left pending, so each
/// measured call starts like the next one of a busy service: the earlier call is done, and its
/// pooled buffers are back in their pools. Without it every in-flight call would hold a rented
/// buffer and the gate would count the pool growing.
/// </summary>
internal sealed class PendingOperations
{
    private readonly List<IPendingOperation> _operations = [];

    public PendingSource<T> Add<T>(T result)
    {
        var source = new PendingSource<T>(result);
        _operations.Add(source);
        return source;
    }

    /// <summary>
    /// Completes whatever is pending. Completing one operation runs the awaiting code, which may
    /// leave the next one pending, so the list is walked again until nothing is.
    /// </summary>
    public void CompletePending()
    {
        bool any;
        do
        {
            any = false;
            for (var i = 0; i < _operations.Count; i++)
            {
                if (_operations[i].IsPending)
                {
                    _operations[i].CompleteWithDefault();
                    any = true;
                }
            }
        }
        while (any);
    }
}
