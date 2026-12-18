using System.Runtime.ExceptionServices;

namespace ZeroAlloc.EventSourcing;

/// <summary>Turns a synchronous throw into the faulted or canceled task an async method would have returned.</summary>
internal static class ProjectionTask
{
    public static ValueTask FromFailure(Exception ex)
        => ex is OperationCanceledException ? Cancel(ex) : ValueTask.FromException(ex);

    // An async method that throws an OperationCanceledException yields a Canceled task that keeps
    // the original instance; ValueTask.FromCanceled would create a new one.
    private static async ValueTask Cancel(Exception ex)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        ExceptionDispatchInfo.Capture(ex).Throw();
    }
}
