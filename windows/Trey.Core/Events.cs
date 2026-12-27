namespace Trey.Core;

/// <summary>Posts events to the context captured at Start, or runs them in order on the thread pool.</summary>
internal sealed class Events(Store store)
{
    readonly Lock _gate = new();
    Task _tail = Task.CompletedTask;

    public SynchronizationContext? Context { get; set; }

    public void Post(Action action)
    {
        void Run()
        {
            try { action(); } catch (Exception e) { store.Log("handler", e); }
        }

        if (Context is { } context) context.Post(_ => Run(), null);
        else lock (_gate) _tail = _tail.ContinueWith(_ => Run(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }
}
