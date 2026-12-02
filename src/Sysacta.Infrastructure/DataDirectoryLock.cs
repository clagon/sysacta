namespace Sysacta.Infrastructure;

public enum DataDirectoryLockFailure
{
    /// <summary>Another process holds the lock (another session, another privilege level, or an instance still exiting).</summary>
    InUse,
    /// <summary>The directory or the lock file cannot be opened with the current permissions.</summary>
    AccessDenied,
    /// <summary>Any other I/O failure (invalid path, disk error).</summary>
    Failed,
}

/// <summary>Ownership of the data directory could not be established. Nothing in the directory was opened or changed.</summary>
public sealed class DataDirectoryLockException(DataDirectoryLockFailure failure, Exception inner)
    : Exception("The data directory is not available.", inner)
{
    public DataDirectoryLockFailure Failure { get; } = failure;
}

/// <summary>
/// Exclusive ownership of a data directory across processes, sessions and privilege levels (S3-008). The authorization
/// gate, resource locks, power gate, managed processes and request budgets live in one process, so only one process may
/// use the database. Acquired before the database is opened, migrated, backed up or recovered.
/// </summary>
/// <remarks>
/// A fixed lock file opened with <see cref="FileShare.None"/>: Windows refuses every other open (including delete) with a
/// sharing violation while the handle is open, for any session or token of the same user, and closes the handle when the
/// process ends however it ends. Ownership is the open handle, never the file's existence or contents: a file left by an
/// ended process is simply opened again and never deleted. The app keeps the handle for its whole process lifetime
/// (native calls isolated after a timeout may still run after the server stopped); only tests dispose it.
/// </remarks>
public sealed class DataDirectoryLock : IDisposable
{
    public const string FileName = "sysacta.lock";

    // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION as HRESULTs.
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    private readonly FileStream _handle;

    private DataDirectoryLock(string directory, FileStream handle)
    {
        Directory = directory;
        _handle = handle;
    }

    public string Directory { get; }

    /// <summary>
    /// Bounded wait at app startup for an owner that is just exiting (the tray's exit releases the single-instance mutex a
    /// moment before the process ends) or a brief open by another program. Still fails closed after it.
    /// </summary>
    public static readonly TimeSpan StartupRetry = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Creates the directory if needed and takes the lock, or throws <see cref="DataDirectoryLockException"/>. While another
    /// process holds it, retries for at most <paramref name="retryFor"/> (blocking the calling thread; never the UI thread).
    /// </summary>
    public static DataDirectoryLock Acquire(string directory, TimeSpan retryFor = default)
    {
        var deadline = DateTime.UtcNow + retryFor;
        while (true)
        {
            try
            {
                return AcquireOnce(directory);
            }
            catch (DataDirectoryLockException ex) when (ex.Failure == DataDirectoryLockFailure.InUse && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(200);
            }
        }
    }

    private static DataDirectoryLock AcquireOnce(string directory)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var handle = new FileStream(Path.Combine(directory, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new DataDirectoryLock(directory, handle);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new DataDirectoryLockException(DataDirectoryLockFailure.AccessDenied, ex);
        }
        catch (IOException ex) when (IsHeldElsewhere(ex))
        {
            throw new DataDirectoryLockException(DataDirectoryLockFailure.InUse, ex);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new DataDirectoryLockException(DataDirectoryLockFailure.Failed, ex);
        }
    }

    // Windows reports a held handle as a sharing violation. On other systems (tests only) .NET maps FileShare.None to an
    // advisory flock and reports a conflict as a plain IOException (EWOULDBLOCK), so any IOException that is not about
    // the path is treated as held there.
    private static bool IsHeldElsewhere(IOException ex) =>
        ex.HResult is SharingViolation or LockViolation
        || (!OperatingSystem.IsWindows() && ex is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException));

    /// <summary>Releases the lock. The app never calls this: process exit releases it (see remarks).</summary>
    public void Dispose() => _handle.Dispose();
}
