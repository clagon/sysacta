using Sysacta.Core.Auditing;
using Sysacta.Infrastructure;

// Takes ownership of the test data directory given as the first argument, like the app does at startup, and prints
// "held" (or "refused:<failure>" and exits 3). With "--pending <request id>" it then opens the database and leaves a
// pending audit intent, like an instance with an operation in progress. Keeps ownership until its standard input is
// closed or it is killed; exits after 60 seconds at the latest. Touches nothing outside that directory.
_ = new Timer(_ => Environment.Exit(4), null, TimeSpan.FromSeconds(60), Timeout.InfiniteTimeSpan);
DataDirectoryLock owner;
try
{
    owner = DataDirectoryLock.Acquire(args[0]);
}
catch (DataDirectoryLockException ex)
{
    Console.WriteLine("refused:" + ex.Failure);
    return 3;
}

if (args is [_, "--pending", var requestId])
{
    var database = new SysactaDatabase(Path.Combine(args[0], "sysacta.db"));
    database.Migrate();
    new AuditLog(database).Write(new AuditEvent
    {
        RequestId = requestId, Timestamp = DateTimeOffset.UtcNow, Source = "mcp", ToolName = "audio_set_volume", Outcome = AuditOutcome.Pending,
    });
}

Console.WriteLine("held");
Console.In.ReadToEnd();
owner.Dispose();
return 0;
