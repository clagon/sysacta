using Sysacta.Core;
using Sysacta.Core.Security;
using Sysacta.Core.Tools;

namespace Sysacta.Infrastructure.Tests;

/// <summary>S3-002: tools this version does not offer can never be enabled or granted, and old values are cleared once.</summary>
public class NotOfferedToolTests
{
    private static readonly string[] NotOffered = ["network_set_adapter_enabled", "bluetooth_connect", "bluetooth_disconnect"];

    private static ToolDescriptor Tool(string name, DefaultPolicy policy, bool offered = true) =>
        new(name, name.Split('_')[0], name, name, policy, ReadOnly: false, [], Offered: offered);

    private static ToolDescriptor[] Catalog() =>
    [
        Tool("audio_set_volume", DefaultPolicy.On),
        Tool("power_sleep", DefaultPolicy.Off),
        .. NotOffered.Select(n => Tool(n, DefaultPolicy.Off, offered: false)),
    ];

    private static void Exec(SysactaDatabase db, string sql, params (string, object)[] p)
    {
        using var c = db.Open();
        SysactaDatabase.Execute(c, sql, [.. p.Select(x => (x.Item1, (object?)x.Item2))]);
    }

    [Fact]
    public void The_upgrade_clears_stored_enablement_and_grants_of_exactly_the_not_offered_tools()
    {
        using var t = new TempDatabase();
        t.Database.Migrate([.. SysactaDatabase.Migrations.Take(3)]); // a database of the previous version
        var old = new AccessStore(t.Database, TimeProvider.System, new AuthorizationGate());
        old.SyncTools([Tool("audio_set_volume", DefaultPolicy.On), Tool("power_sleep", DefaultPolicy.Off), .. NotOffered.Select(n => Tool(n, DefaultPolicy.Off))], "0.9.0");
        old.SetToolEnabled("power_sleep", true);
        var client = old.IssueClient("c1", null, ["audio_set_volume", "power_sleep", .. NotOffered]);
        foreach (var n in NotOffered)
        {
            old.SetToolEnabled(n, true); // saved by the old console
        }

        Assert.Equal(3, t.Database.Migrate()); // the version it upgraded from
        var store = new AccessStore(t.Database, TimeProvider.System, new AuthorizationGate());
        store.SyncTools(Catalog(), "1.0.0");

        Assert.All(NotOffered, n => Assert.False(store.IsToolEnabled(n)));
        Assert.Equal(new HashSet<string> { "audio_set_volume", "power_sleep" }, store.GetClientGrants(client.Client.Id));
        Assert.True(store.IsToolEnabled("audio_set_volume"));
        Assert.True(store.IsToolEnabled("power_sleep"));
        // The token still authenticates the same client.
        Assert.Equal(client.Client.Id, store.FindClientByTokenHash(ClientTokens.Hash(client.Token))?.Client.Id);
    }

    [Fact]
    public void The_store_refuses_to_enable_or_grant_them_but_always_allows_disabling_and_revoking()
    {
        using var t = new TempDatabase();
        t.Database.Migrate();
        var store = new AccessStore(t.Database, TimeProvider.System, new AuthorizationGate());
        store.SyncTools(Catalog(), "1.0.0");
        var client = store.IssueClient("c1", null, ["audio_set_volume"]);

        foreach (var n in NotOffered)
        {
            Assert.False(store.IsToolEnabled(n));
            Assert.Throws<UserFacingException>(() => store.SetToolEnabled(n, true));
            Assert.Throws<UserFacingException>(() => store.SetClientGrant(client.Client.Id, n, true));
            Assert.Throws<UserFacingException>(() => store.IssueClient("c2", null, ["audio_set_volume", n]));

            // A value planted by an older version can still be removed.
            Exec(t.Database, "UPDATE tools SET enabled = 1 WHERE tool_name = $n", ("$n", n));
            Exec(t.Database, "INSERT INTO client_permissions (client_id, tool_name, allowed) VALUES ($c, $n, 1)", ("$c", client.Client.Id), ("$n", n));
            store.SetToolEnabled(n, false);
            store.SetClientGrant(client.Client.Id, n, false);
            Assert.False(store.IsToolEnabled(n));
            Assert.False(store.IsClientToolAllowed(client.Client.Id, n));
        }

        Assert.Equal(["c1"], store.ListClients().Select(c => c.Name)); // the refused issues created nothing
        store.SetToolEnabled("power_sleep", true);
        store.SetClientGrant(client.Client.Id, "power_sleep", true);
        Assert.True(store.IsClientToolAllowed(client.Client.Id, "power_sleep"));
    }
}
