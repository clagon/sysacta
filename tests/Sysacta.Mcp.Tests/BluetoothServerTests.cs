using System.Text;
using System.Text.Json;
using Sysacta.Core;
using Sysacta.Core.Auditing;
using Sysacta.Core.Tools;
using Sysacta.Infrastructure;
using Sysacta.Tests;

namespace Sysacta.Mcp.Tests;

/// <summary>Phase 2C over HTTP/MCP with a fake Bluetooth stack: nothing is scanned, connected or paired.</summary>
public class BluetoothServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Reads = ["bluetooth_list_devices", "bluetooth_get_state"];
    private static readonly string[] Changes = ["bluetooth_connect", "bluetooth_disconnect"];

    private static JsonElement Structured(ModelContextProtocol.Protocol.CallToolResult r) => Assert.IsType<JsonElement>(r.StructuredContent);

    private static string? Code(ModelContextProtocol.Protocol.CallToolResult r) =>
        Structured(r).TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;

    private static Dictionary<string, object?> Device(string device) => new() { ["device"] = device };

    [Fact]
    public async Task Reads_are_on_and_listed_read_only_and_changes_are_off_in_a_new_database()
    {
        await using var f = await ServerFixture.StartAsync(includeBluetooth: true);
        Assert.All(Reads, n => Assert.True(f.Store.IsToolEnabled(n), n));
        Assert.All(Changes, n => Assert.False(f.Store.IsToolEnabled(n), n));

        var issued = f.Issue(Reads);
        foreach (var n in Changes)
        {
            f.PlantStoredPermission(n, issued);
        }

        await using var client = await f.ClientAsync(issued.Token);
        var tools = (await client.ListToolsAsync(cancellationToken: Ct)).Where(t => t.Name.StartsWith("bluetooth_", StringComparison.Ordinal)).ToList();
        Assert.Equal(Reads.Order(), tools.Select(t => t.Name).Order());
        Assert.All(tools, t =>
        {
            Assert.True(t.ProtocolTool.Annotations!.ReadOnlyHint);
            Assert.NotNull(t.ProtocolTool.OutputSchema);
        });
    }

    [Fact]
    public void Tools_added_to_an_existing_database_start_disabled_and_ungranted()
    {
        var dir = Directory.CreateTempSubdirectory("sysacta-bt-").FullName;
        try
        {
            var db = new SysactaDatabase(Path.Combine(dir, "sysacta.db"));
            db.Migrate();
            var store = new AccessStore(db, TimeProvider.System, new Core.Security.AuthorizationGate());
            store.SyncTools([new ToolDescriptor("audio_get_state", ToolCategories.Audio, "t", "d", DefaultPolicy.On, true, [])], "1.0");
            var issued = store.IssueClient("old", null, ["audio_get_state"]);
            store.SyncTools(ServerFixture.BluetoothTools(new FakeBluetooth(), store).Select(t => t.Descriptor), "2.0");
            Assert.All([.. Reads, .. Changes], n => Assert.False(store.IsToolEnabled(n), n));
            Assert.All([.. Reads, .. Changes], n => Assert.False(store.IsClientToolAllowed(issued.Client.Id, n), n));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Change_tools_stay_hidden_and_refused_when_enabled_and_granted_and_never_reach_the_os()
    {
        await using var f = await ServerFixture.StartAsync(includeBluetooth: true);
        // The store refuses both (S3-002); values left by an older version are planted directly.
        Assert.All(Changes, n => Assert.Throws<UserFacingException>(() => f.Store.SetToolEnabled(n, true)));
        Assert.Throws<UserFacingException>(() => f.Issue([.. Reads, .. Changes]));
        var issued = f.Issue(Reads);
        foreach (var n in Changes)
        {
            f.PlantStoredPermission(n, issued);
        }

        await using (var client = await f.ClientAsync(issued.Token))
        {
            Assert.DoesNotContain(await client.ListToolsAsync(cancellationToken: Ct), t => Changes.Contains(t.Name));
            foreach (var n in Changes)
            {
                Assert.Equal(ErrorCodes.NotSupported, Code(await client.CallToolAsync(n, Device(FakeBluetooth.Headphones), cancellationToken: Ct)));
            }
        }

        await using (var client = await f.ClientAsync(f.Issue(Reads).Token))
        {
            Assert.Equal(ErrorCodes.NotSupported, Code(await client.CallToolAsync("bluetooth_connect", Device(FakeBluetooth.Headphones), cancellationToken: Ct)));
        }

        Assert.Equal(0, f.Bluetooth.Reads);
    }

    [Fact]
    public async Task Calls_without_a_grant_are_refused_before_the_os()
    {
        await using var f = await ServerFixture.StartAsync(includeBluetooth: true);
        await using var client = await f.ClientAsync(f.Issue("audio_get_state").Token);
        Assert.Equal(ErrorCodes.PermissionDenied, Code(await client.CallToolAsync("bluetooth_list_devices", cancellationToken: Ct)));
        Assert.Equal(ErrorCodes.PermissionDenied, Code(await client.CallToolAsync("bluetooth_get_state", Device(FakeBluetooth.Headphones), cancellationToken: Ct)));
        Assert.Equal(0, f.Bluetooth.Reads);
    }

    [Fact]
    public async Task Names_reach_the_authorized_client_but_os_ids_addresses_and_input_never_reach_the_audit()
    {
        const string Secret = "SYNTHETICSECRETbtdevice9";
        await using var f = await ServerFixture.StartAsync(includeBluetooth: true);
        var issued = f.Issue(Reads);
        foreach (var n in Changes)
        {
            f.PlantStoredPermission(n, issued);
        }

        await using var client = await f.ClientAsync(issued.Token);
        var list = Structured(await client.CallToolAsync("bluetooth_list_devices", cancellationToken: Ct)).GetRawText();
        Assert.Contains("Desk Headphones", list, StringComparison.Ordinal); // the read contract
        Assert.False((await client.CallToolAsync("bluetooth_get_state", Device(FakeBluetooth.Headphones), cancellationToken: Ct)).IsError);
        Assert.Equal(ErrorCodes.TargetNotFound, Code(await client.CallToolAsync("bluetooth_get_state", Device(Secret), cancellationToken: Ct)));
        Assert.Equal(ErrorCodes.TargetNotFound, Code(await client.CallToolAsync("bluetooth_get_state", Device("0a:0b:0c:0d:0e:0f"), cancellationToken: Ct)));
        Assert.Equal(ErrorCodes.NotSupported, Code(await client.CallToolAsync("bluetooth_disconnect", Device(Secret), cancellationToken: Ct)));

        var events = await Task.Run(() => f.Audit.Query(new AuditQuery()), Ct);
        var bluetooth = events.Where(e => e.ToolName?.StartsWith("bluetooth_", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(5, bluetooth.Count);
        Assert.Contains(bluetooth, e => e.Arguments == $$"""{"target":"{{FakeBluetooth.Headphones}}"}""");

        using var csv = new StringWriter();
        AuditLog.ExportCsv(events, csv);
        using var json = new MemoryStream();
        AuditLog.ExportJson(events, json);
        var contents = new List<byte[]> { Encoding.UTF8.GetBytes(csv.ToString()), json.ToArray() };
        using var liveDatabase = f.Database.Open(); // Keep SQLite from removing WAL during inspection.
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(f.Database.Path)!))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            contents.Add(copy.ToArray());
        }

        foreach (var leaked in new[] { Secret, "Desk Headphones", "Keyboard K1", "0a:0b:0c", "11:22:33", "Bluetooth#", "connected" })
        {
            foreach (var content in contents)
            {
                Assert.True(content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(leaked)) < 0, leaked);
                Assert.True(content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(leaked)) < 0, leaked);
            }
        }
    }
}
