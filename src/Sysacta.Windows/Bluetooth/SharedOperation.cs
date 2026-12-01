namespace Sysacta.Windows.Bluetooth;

/// <summary>
/// At most one running OS operation for one source, shared by every reader. The operation owns its cancellation: it gets
/// its own token, cancelled after <paramref name="operationBudget"/> (asking WinRT to stop), never a caller's token, so
/// one caller's cancellation or timeout only ends that caller's wait. A new operation starts only after the previous
/// one has really completed (success, failure or cancellation); an operation that ignores the cancel keeps the source
/// busy instead of being started again. The operation's exception is always observed.
/// </summary>
internal sealed class SharedOperation<T>(TimeSpan operationBudget)
{
    private readonly Lock _gate = new();
    private Task<T>? _running;
    private int _started;

    /// <summary>How many operations were started (tests).</summary>
    internal int Started => Volatile.Read(ref _started);

    /// <summary>The running operation, or a new one started with an operation-owned token.</summary>
    public Task<T> Join(Func<CancellationToken, Task<T>> start)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false } running)
            {
                return running;
            }

            var budget = new CancellationTokenSource(operationBudget);
            Task<T> task;
            try
            {
                task = start(budget.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                task = Task.FromException<T>(ex);
            }

            _started++;
            // Disposes the budget only once the operation has really ended, and observes its exception.
            _ = task.ContinueWith(static (t, state) =>
            {
                _ = t.Exception;
                ((CancellationTokenSource)state!).Dispose();
            }, budget, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return _running = task;
        }
    }

    /// <summary>
    /// Joins the operation and waits for it for at most <paramref name="wait"/>. Throws <see cref="OperationCanceledException"/>
    /// only for <paramref name="cancellationToken"/>; <see cref="TimeoutException"/> when this wait ran out; otherwise the
    /// operation's own outcome (including its cancellation by the operation budget).
    /// </summary>
    public Task<T> WaitAsync(Func<CancellationToken, Task<T>> start, TimeSpan wait, CancellationToken cancellationToken) =>
        Join(start).WaitAsync(wait, cancellationToken);
}
