using System.Diagnostics;
using System.Reflection;
using Sysacta.Core.Auditing;

namespace Sysacta.Infrastructure.Tests;

/// <summary>
/// S3-008: one process owns a data directory. The other side of every contention is a separate test process
/// (DataLockHolder) on a unique temporary directory; only those processes are ever killed.
/// </summary>
public sealed class DataDirectoryLockTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private readonly TempDatabase _temp = new();
    private readonly List<Process> _holders = [];

    private string Dir => _temp.Directory;

    private Process StartHolder(params string[] extra)
    {
        var source = typeof(DataDirectoryLockTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "DataLockHolderDirectory").Value!.Replace('\\', Path.DirectorySeparatorChar);
        var info = new ProcessStartInfo(Path.Combine(source, OperatingSystem.IsWindows() ? "DataLockHolder.exe" : "DataLockHolder"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(Dir);
        foreach (var a in extra)
        {
            info.ArgumentList.Add(a);
        }

        var p = Process.Start(info)!;
        _holders.Add(p);
        return p;
    }

    private static async Task<string> FirstLineAsync(Process p)
    {
        var line = await p.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wait, TestContext.Current.CancellationToken);
        return line ?? "exited";
    }

    private static void Kill(Process p)
    {
        p.Kill();
        Assert.True(p.WaitForExit(Wait));
    }

    [Fact]
    public async Task A_second_process_cannot_take_an_owned_directory_and_takes_it_after_the_owner_is_killed()
    {
        var holder = StartHolder();
        Assert.Equal("held", await FirstLineAsync(holder));

        var refused = Assert.Throws<DataDirectoryLockException>(() => DataDirectoryLock.Acquire(Dir));
        Assert.Equal(DataDirectoryLockFailure.InUse, refused.Failure);
        Assert.Equal("refused:InUse", await FirstLineAsync(StartHolder()));
        if (OperatingSystem.IsWindows())
        {
            // The owned lock file cannot be deleted or replaced (Linux test hosts use advisory locks without this).
            Assert.Throws<IOException>(() => File.Delete(Path.Combine(Dir, DataDirectoryLock.FileName)));
        }

        Kill(holder); // abnormal end: the OS closes the handle; the empty file left behind is not an obstacle
        Assert.True(File.Exists(Path.Combine(Dir, DataDirectoryLock.FileName)));
        using (DataDirectoryLock.Acquire(Dir))
        {
            Assert.Equal("refused:InUse", await FirstLineAsync(StartHolder()));
        }

        // Released by this process: another process can own it again.
        Assert.Equal("held", await FirstLineAsync(StartHolder()));
    }

    [Fact]
    public async Task A_startup_retry_takes_the_directory_once_an_exiting_owner_has_ended_and_fails_closed_otherwise()
    {
        var holder = StartHolder();
        Assert.Equal("held", await FirstLineAsync(holder));
        Assert.Equal(DataDirectoryLockFailure.InUse,
            Assert.Throws<DataDirectoryLockException>(() => DataDirectoryLock.Acquire(Dir, TimeSpan.FromMilliseconds(500))).Failure);

        var waiting = Task.Run(() => DataDirectoryLock.Acquire(Dir, TimeSpan.FromSeconds(20)), TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);
        holder.StandardInput.Close(); // the owner finishes exiting
        using var owner = await waiting.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.True(holder.WaitForExit(Wait));
    }

    [Fact]
    public async Task Of_processes_racing_for_one_directory_exactly_one_owns_it()
    {
        var racers = Enumerable.Range(0, 4).Select(_ => StartHolder()).ToList();
        var answers = await Task.WhenAll(racers.Select(FirstLineAsync));

        Assert.Single(answers, a => a == "held");
        Assert.All(answers.Where(a => a != "held"), a => Assert.Equal("refused:InUse", a));
    }

    [Fact]
    public async Task A_refused_process_never_opens_the_database_so_a_running_intent_stays_pending()
    {
        var holder = StartHolder("--pending", "running-1");
        Assert.Equal("held", await FirstLineAsync(holder));

        // What the app does at startup: ownership first, then (only on success) migrate and recover.
        Assert.Throws<DataDirectoryLockException>(() => DataDirectoryLock.Acquire(Dir));
        Assert.Equal(AuditOutcome.Pending, Outcome("running-1"));

        Kill(holder);
        using var owner = DataDirectoryLock.Acquire(Dir);
        var database = new SysactaDatabase(Path.Combine(Dir, "sysacta.db"));
        database.Migrate();
        Assert.Equal(1, new AuditLog(database).RecoverInterrupted());
        Assert.Equal(AuditOutcome.Unknown, Outcome("running-1"));
    }

    [Fact]
    public void Directories_are_independent_and_failures_are_classified()
    {
        using var first = DataDirectoryLock.Acquire(Path.Combine(Dir, "a"));
        using var second = DataDirectoryLock.Acquire(Path.Combine(Dir, "b"));
        Assert.Equal(DataDirectoryLockFailure.InUse, Assert.Throws<DataDirectoryLockException>(() => DataDirectoryLock.Acquire(Path.Combine(Dir, "a"))).Failure);

        // A path that cannot be a directory (a file is in the way): refused without creating anything.
        var file = Path.Combine(Dir, "file");
        File.WriteAllText(file, "");
        var failed = Assert.Throws<DataDirectoryLockException>(() => DataDirectoryLock.Acquire(Path.Combine(file, "x")));
        Assert.NotEqual(DataDirectoryLockFailure.InUse, failed.Failure);
        Assert.Equal("The data directory is not available.", failed.Message);
    }

    private AuditOutcome Outcome(string requestId)
    {
        var database = new SysactaDatabase(Path.Combine(Dir, "sysacta.db"));
        return new AuditLog(database).Query(new AuditQuery()).Single(e => e.RequestId == requestId).Outcome;
    }

    public void Dispose()
    {
        foreach (var p in _holders)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(Wait);
                }
            }
            catch (InvalidOperationException)
            {
            }

            p.Dispose();
        }

        _temp.Dispose();
    }
}
