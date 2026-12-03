using System.Text.Json;
using Sysacta.Core;
using Sysacta.Core.Security;
using Sysacta.Core.Tools;
using Sysacta.Core.Tools.Audio;
using Sysacta.Infrastructure;
using Sysacta.Tests;

namespace Sysacta.Mcp.Tests;

/// <summary>
/// S3-001: an explicit id always wins over an alias, in every category. Real SQLite store and executor, fake OS.
/// Legacy rows (written before id forms were reserved) are inserted directly, as an older version could have stored them.
/// </summary>
public class TargetIdentityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string DisplayA = "display-0123456789abcdef0123456789abcdef";
    private const string DisplayB = "display-fedcba9876543210fedcba9876543210";
    private const string AudioA = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}";
    private const string AudioB = "{0.0.0.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";

    private static void InsertLegacyAlias(ServerFixture f, string category, string deviceId, string alias)
    {
        using var c = f.Database.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO device_aliases (category, device_id, alias) VALUES ($c, $d, $a)";
        cmd.Parameters.AddWithValue("$c", category);
        cmd.Parameters.AddWithValue("$d", deviceId);
        cmd.Parameters.AddWithValue("$a", alias);
        cmd.ExecuteNonQuery();
    }

    private static Task<ToolResult> Call(ServerFixture f, string tool, object args) =>
        f.Executor.ExecuteAsync(Caller.LocalConsole, tool, JsonSerializer.SerializeToElement(args), Ct);

    [Fact]
    public async Task Display_id_of_a_later_display_is_never_resolved_to_the_alias_owner()
    {
        await using var f = await ServerFixture.StartAsync();
        f.Displays.Displays.Clear();
        f.Displays.Add(DisplayA, "Monitor A", primary: true);

        // Registration rejects the id form of an absent display in any case; an older version may have stored it.
        foreach (var alias in new[] { DisplayB, DisplayB.ToUpperInvariant(), "Display-" + DisplayB[8..] })
        {
            Assert.Throws<UserFacingException>(() => f.Store.SetAlias("display", DisplayA, alias, [DisplayA]));
        }

        InsertLegacyAlias(f, "display", DisplayA, DisplayB);
        InsertLegacyAlias(f, "display", DisplayA, "DISPLAY-00000000000000000000000000000000");

        // B absent: not found, and nothing is written to A.
        var absent = await Call(f, "display_set_brightness", new { level = 10, device = DisplayB });
        Assert.Equal(ErrorCodes.TargetNotFound, absent.Error?.Code);
        Assert.Empty(f.Displays.Writes);

        f.Displays.Add(DisplayB, "Monitor B");
        Assert.True((await Call(f, "display_set_brightness", new { level = 20, device = DisplayB })).IsSuccess);
        Assert.True((await Call(f, "display_set_brightness", new { level = 30, device = DisplayB.ToUpperInvariant() })).IsSuccess);

        Assert.All(f.Displays.Writes, w => Assert.Equal(DisplayB, w.Id));
        Assert.Equal(2, f.Displays.Writes.Count);

        // The legacy rows are kept, shown to the console, and never offered to clients.
        Assert.Equal(2, f.Store.ListStored("display").Count);
        Assert.Empty(f.Store.List("display"));
        Assert.Null(f.Store.Resolve("display", DisplayB));
    }

    [Fact]
    public async Task Audio_id_wins_over_an_alias_and_an_absent_id_writes_nothing()
    {
        await using var f = await ServerFixture.StartAsync();
        f.AudioDevice.Devices[AudioA] = new(AudioA, "Speakers A", AudioDirection.Output, AudioDeviceState.Active, 0.5f, false);

        foreach (var alias in new[] { AudioB, AudioB.ToUpperInvariant(), @"SWD\MMDEVAPI\" + AudioB, "{0.0.1.00000000}.{00000000-0000-0000-0000-000000000000}" })
        {
            Assert.Throws<UserFacingException>(() => f.Store.SetAlias("audio", AudioA, alias, [AudioA]));
        }

        InsertLegacyAlias(f, "audio", AudioA, AudioB.ToUpperInvariant());
        // Equal to an existing endpoint id in an unknown (not reserved) OS representation: braces make it an id candidate.
        const string Unknown = "{stable}.{endpoint-form}";
        f.AudioDevice.Devices[Unknown] = new(Unknown, "Headset", AudioDirection.Output, AudioDeviceState.Unplugged, null, null);
        InsertLegacyAlias(f, "audio", AudioA, Unknown.ToUpperInvariant());

        var absent = await Call(f, "audio_set_volume", new { level = 10, device = AudioB });
        Assert.Equal(ErrorCodes.TargetNotFound, absent.Error?.Code);
        Assert.Equal(0, f.AudioDevice.Writes);
        Assert.Equal(ErrorCodes.TargetNotFound, (await Call(f, "audio_set_mute", new { enabled = true, device = AudioB })).Error?.Code);
        Assert.Equal(0, f.AudioDevice.Writes);

        f.AudioDevice.Devices[AudioB] = new(AudioB, "Speakers B", AudioDirection.Output, AudioDeviceState.Active, 0.5f, false);
        Assert.True((await Call(f, "audio_set_volume", new { level = 30, device = AudioB })).IsSuccess);
        Assert.True((await Call(f, "audio_set_mute", new { enabled = true, device = AudioB.ToUpperInvariant() })).IsSuccess);
        Assert.All(f.AudioDevice.SetCalls, c => Assert.Equal(AudioB, c.Item1));
        Assert.All(f.AudioDevice.MuteCalls, c => Assert.Equal(AudioB, c.Item1));
        Assert.Equal(2, f.AudioDevice.Writes);

        var unknown = await Call(f, "audio_get_state", new { device = Unknown.ToUpperInvariant() });
        Assert.True(unknown.IsSuccess);
        Assert.Equal(Unknown, unknown.Data!["device"]!["id"]!.GetValue<string>());

        // An ordinary alias still resolves (case-insensitively).
        f.Store.SetAlias("audio", AudioA, "desk", [AudioA, AudioB]);
        Assert.True((await Call(f, "audio_set_volume", new { level = 40, device = "DESK" })).IsSuccess);
        Assert.Equal(AudioA, f.AudioDevice.SetCalls[^1].Item1);

        // The alias spelled like a listed endpoint id is not offered to clients.
        var list = await Call(f, "audio_list_devices", new { });
        var a = list.Data!["devices"]!.AsArray().Single(d => d!["id"]!.GetValue<string>() == AudioA)!;
        Assert.Equal(["desk"], a["aliases"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    /// <summary>
    /// PR review (S3-001): B has an id in an unknown representation that an older version stored as an alias of A. Whether B
    /// exists, is unplugged, disappears, or the OS fails, nothing is ever written to A.
    /// </summary>
    [Theory]
    [InlineData("present")]
    [InlineData("unplugged")]
    [InlineData("gone")]
    [InlineData("not-found")]
    [InlineData("os-error")]
    public async Task An_unknown_form_id_shadowed_by_a_legacy_alias_never_reaches_the_alias_owner(string state)
    {
        const string UnknownB = "{stable}.{endpoint-b}";
        await using var f = await ServerFixture.StartAsync();
        f.AudioDevice.Devices[AudioA] = new(AudioA, "Speakers A", AudioDirection.Output, AudioDeviceState.Active, 0.5f, false);
        Assert.Throws<UserFacingException>(() => f.Store.SetAlias("audio", AudioA, UnknownB, [AudioA])); // braces are never an alias
        InsertLegacyAlias(f, "audio", AudioA, UnknownB);
        InsertLegacyAlias(f, "audio", AudioA, "{desk}");
        switch (state)
        {
            case "present":
                f.AudioDevice.Devices[UnknownB] = new(UnknownB, "Speakers B", AudioDirection.Output, AudioDeviceState.Active, 0.5f, false);
                break;
            case "unplugged":
                f.AudioDevice.Devices[UnknownB] = new(UnknownB, "Speakers B", AudioDirection.Output, AudioDeviceState.Unplugged, null, null);
                break;
            case "os-error":
                f.AudioDevice.UnknownIdFailure = new ToolFailureException(ErrorCodes.OsApiError, "synthetic");
                break;
            case "gone":
                f.AudioDevice.Devices[UnknownB] = new(UnknownB, "Speakers B", AudioDirection.Output, AudioDeviceState.Active, 0.5f, false);
                Assert.True((await Call(f, "audio_get_state", new { device = UnknownB })).IsSuccess);
                f.AudioDevice.Devices.Remove(UnknownB);
                break;
        }

        foreach (var device in new[] { UnknownB, UnknownB.ToUpperInvariant(), "{desk}" })
        {
            var volume = await Call(f, "audio_set_volume", new { level = 10, device });
            var mute = await Call(f, "audio_set_mute", new { enabled = true, device });
            if (state == "present" && device != "{desk}")
            {
                Assert.True(volume.IsSuccess);
            }
            else
            {
                Assert.False(volume.IsSuccess);
                Assert.False(mute.IsSuccess);
                if (state is "gone" or "not-found" || (device == "{desk}" && state != "os-error"))
                {
                    Assert.Equal(ErrorCodes.TargetNotFound, volume.Error?.Code);
                }
                else if (state == "os-error")
                {
                    Assert.Equal(ErrorCodes.OsApiError, volume.Error?.Code);
                }
            }
        }

        Assert.DoesNotContain(f.AudioDevice.SetCalls, c => c.Item1 == AudioA);
        Assert.DoesNotContain(f.AudioDevice.MuteCalls, c => c.Item1 == AudioA);
        Assert.Empty(f.Store.List("audio")); // never offered to clients; kept for repair
        Assert.Equal(2, f.Store.ListStored("audio").Count);
    }

    [Fact]
    public async Task A_plain_audio_alias_is_not_sent_to_the_os_as_an_id()
    {
        // Review M1: whatever Windows returns for a non-id string, a plain alias keeps resolving.
        await using var f = await ServerFixture.StartAsync();
        f.AudioDevice.Devices[AudioA] = new(AudioA, "Speakers A", AudioDirection.Output, AudioDeviceState.Active, 0.5f, false);
        f.Store.SetAlias("audio", AudioA, "desk", [AudioA]);
        f.AudioDevice.UnknownIdFailure = new ToolFailureException(ErrorCodes.OsApiError, "synthetic");
        Assert.True((await Call(f, "audio_set_volume", new { level = 10, device = "desk" })).IsSuccess);
        Assert.Equal(AudioA, f.AudioDevice.SetCalls.Single().Item1);
    }

    [Fact]
    public async Task Network_and_bluetooth_ids_in_any_case_are_never_aliases()
    {
        await using var f = await ServerFixture.StartAsync(includeNetwork: true, includeBluetooth: true);
        var wired = FakeNetwork.Id(FakeNetwork.WiredGuid);
        var spare = FakeNetwork.Id(FakeNetwork.SpareGuid);
        InsertLegacyAlias(f, "network", wired, spare.ToUpperInvariant());
        InsertLegacyAlias(f, "bluetooth", FakeBluetooth.Headphones, FakeBluetooth.Mouse.ToUpperInvariant());
        f.Store.SetToolEnabled("network_get_traffic", true);
        f.Store.SetToolEnabled("bluetooth_get_state", true);

        var traffic = await Call(f, "network_get_traffic", new { adapter = spare });
        Assert.True(traffic.IsSuccess);
        Assert.Equal([spare], traffic.Data!["adapters"]!.AsArray().Select(a => a!["adapter_id"]!.GetValue<string>()));
        Assert.Equal(ErrorCodes.TargetNotFound, (await Call(f, "network_get_traffic", new { adapter = spare.ToUpperInvariant() })).Error?.Code);

        var state = await Call(f, "bluetooth_get_state", new { device = FakeBluetooth.Mouse });
        Assert.Equal(FakeBluetooth.Mouse, state.Data!["device"]!["id"]!.GetValue<string>());
        Assert.Equal(ErrorCodes.TargetNotFound, (await Call(f, "bluetooth_get_state", new { device = FakeBluetooth.Mouse.ToUpperInvariant() })).Error?.Code);

        // Registration rejects the reserved forms of every category in every category.
        Assert.Throws<UserFacingException>(() => f.Store.SetAlias("network", wired, "BT-" + FakeBluetooth.Mouse[3..], [wired]));
        Assert.Throws<UserFacingException>(() => f.Store.SetAlias("bluetooth", FakeBluetooth.Headphones, "Net-" + spare[4..], [FakeBluetooth.Headphones]));
        Assert.Throws<UserFacingException>(() => f.Store.SetAlias("network", wired, "net-00000000000000000000000000000000", [wired]));
    }

    [Fact]
    public async Task Legacy_rows_survive_a_restart_and_can_be_renamed_or_removed()
    {
        await using var f = await ServerFixture.StartAsync();
        InsertLegacyAlias(f, "display", DisplayA, DisplayB);
        InsertLegacyAlias(f, "audio", AudioA, "Default");

        f.Database.Migrate(); // idempotent upgrade step: rows are neither removed nor rewritten
        var reopened = new AccessStore(f.Database, TimeProvider.System, new AuthorizationGate());
        Assert.Equal([new("Default", AudioA)], reopened.ListStored("audio"));
        Assert.Empty(reopened.List("audio"));
        Assert.Null(reopened.Resolve("audio", "default"));

        reopened.RenameAlias("display", DisplayB, "main", [DisplayA]);
        Assert.Equal(DisplayA, reopened.Resolve("display", "main"));
        reopened.RemoveAlias("audio", "Default");
        Assert.Empty(reopened.ListStored("audio"));
        Assert.Equal(DisplayA, reopened.ListStored("display").Single().DeviceId);
    }
}
