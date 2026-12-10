namespace PCMHammerAvalonia.Services;

/// <summary>
/// PcmLibrary hands UI work over as an Action, so an async lambda in it is "async void" and returns
/// nothing to await. .NET still reports each async void to the current SynchronizationContext when it
/// starts and finishes, so watching that lets the caller wait for the user's answer.
/// </summary>
internal sealed class AsyncVoidWaiter : SynchronizationContext
{
    private readonly SynchronizationContext _inner;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _pending;

    private AsyncVoidWaiter(SynchronizationContext inner) => _inner = inner;

    /// <summary>Runs the action and completes when any async void it started has finished.</summary>
    public static Task RunAsync(Action action)
    {
        SynchronizationContext? previous = Current;
        AsyncVoidWaiter waiter = new(previous ?? new SynchronizationContext());
        SetSynchronizationContext(waiter);
        try
        {
            action();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }

        return Volatile.Read(ref waiter._pending) == 0 ? Task.CompletedTask : waiter._done.Task;
    }

    public override void OperationStarted() => Interlocked.Increment(ref _pending);

    public override void OperationCompleted()
    {
        if (Interlocked.Decrement(ref _pending) == 0)
            _done.TrySetResult();
    }

    public override void Post(SendOrPostCallback callback, object? state) => _inner.Post(callback, state);

    public override void Send(SendOrPostCallback callback, object? state) => _inner.Send(callback, state);
}
