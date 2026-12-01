using Sysacta.Windows.Bluetooth;

namespace Sysacta.Windows.Tests;

/// <summary>The shared read operation of the Bluetooth adapter, without WinRT (runs on every OS).</summary>
public class SharedOperationTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An operation completed by the test; it ignores its token unless <paramref name="honorCancel"/>.</summary>
    private sealed class Op(bool honorCancel = false)
    {
        public TaskCompletionSource<int> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }

        public Task<int> Start(CancellationToken token)
        {
            Token = token;
            if (honorCancel)
            {
                token.Register(() => Result.TrySetCanceled(token));
            }

            return Result.Task;
        }
    }

    [Fact]
    public async Task One_callers_cancellation_does_not_cancel_the_shared_operation_for_another()
    {
        var shared = new SharedOperation<int>(Long);
        var op = new Op(honorCancel: true);
        using var a = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waitA = shared.WaitAsync(op.Start, Long, a.Token);
        var waitB = shared.WaitAsync(op.Start, Long, Ct);
        a.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waitA);
        Assert.False(op.Token.IsCancellationRequested); // the operation has its own token, not A's
        op.Result.SetResult(7);
        Assert.Equal(7, await waitB);
        Assert.Equal(1, shared.Started);
    }

    [Fact]
    public async Task Concurrent_readers_start_the_operation_once()
    {
        var shared = new SharedOperation<int>(Long);
        var starts = 0;
        var op = new Op();
        Task<int> Start(CancellationToken token)
        {
            Interlocked.Increment(ref starts);
            return op.Start(token);
        }

        var waits = Enumerable.Range(0, 8).Select(_ => shared.WaitAsync(Start, Long, Ct)).ToList();
        op.Result.SetResult(3);
        Assert.All(await Task.WhenAll(waits), v => Assert.Equal(3, v));
        Assert.Equal((1, 1), (starts, shared.Started));
    }

    [Fact]
    public async Task A_hung_operation_times_out_the_wait_and_is_never_started_again_until_it_really_ends()
    {
        var shared = new SharedOperation<int>(TimeSpan.FromMilliseconds(10));
        var hung = new Op(); // ignores its own budget
        await Assert.ThrowsAsync<TimeoutException>(() => shared.WaitAsync(hung.Start, TimeSpan.FromMilliseconds(200), Ct));
        // WinRT is asked to stop by the operation budget (waited for explicitly, not by timing).
        await Task.Delay(Timeout.Infinite, hung.Token).ContinueWith(_ => { }, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await Assert.ThrowsAsync<TimeoutException>(() => shared.WaitAsync(hung.Start, TimeSpan.FromMilliseconds(50), Ct));
        Assert.Equal(1, shared.Started);

        hung.Result.SetResult(1); // it finally ends: the next read starts a fresh operation
        var next = new Op();
        var wait = shared.WaitAsync(next.Start, Long, Ct);
        next.Result.SetResult(2);
        Assert.Equal(2, await wait);
        Assert.Equal(2, shared.Started);
    }

    [Fact]
    public async Task The_operation_budget_cancels_it_and_that_is_not_the_callers_cancellation()
    {
        var shared = new SharedOperation<int>(TimeSpan.FromMilliseconds(10));
        var op = new Op(honorCancel: true);
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shared.WaitAsync(op.Start, Long, Ct));
        Assert.False(Ct.IsCancellationRequested);
        Assert.NotEqual(Ct, ex.CancellationToken);
    }

    [Fact]
    public async Task A_failed_operation_reaches_every_reader_and_the_next_read_starts_again()
    {
        var shared = new SharedOperation<int>(Long);
        var op = new Op();
        var a = shared.WaitAsync(op.Start, Long, Ct);
        var b = shared.WaitAsync(op.Start, Long, Ct);
        op.Result.SetException(new InvalidOperationException("synthetic"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => a);
        await Assert.ThrowsAsync<InvalidOperationException>(() => b);

        // A start that throws synchronously is a failed operation too, not an escape from Join.
        await Assert.ThrowsAsync<InvalidOperationException>(() => shared.WaitAsync(_ => throw new InvalidOperationException("sync"), Long, Ct));
        var next = new Op();
        var wait = shared.WaitAsync(next.Start, Long, Ct);
        next.Result.SetResult(5);
        Assert.Equal(5, await wait);
        Assert.Equal(3, shared.Started);
    }
}
