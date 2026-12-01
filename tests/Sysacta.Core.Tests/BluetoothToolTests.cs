using System.Text.Json;
using System.Text.Json.Nodes;
using Sysacta.Core.Auditing;
using Sysacta.Core.Security;
using Sysacta.Core.Tools;
using Sysacta.Core.Tools.Bluetooth;
using Sysacta.Core.Tools.Network;
using Sysacta.Core.Tools.SystemMonitoring;
using Sysacta.Tests;
using static Sysacta.Tests.FakeBluetooth;

namespace Sysacta.Core.Tests;

/// <summary>Phase 2C Bluetooth tools with a fake OS: nothing is scanned, connected, disconnected or paired.</summary>
public class BluetoothToolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] All = ["bluetooth_list_devices", "bluetooth_get_state", "bluetooth_connect", "bluetooth_disconnect"];

    private sealed record Setup(Harness H, FakeBluetooth B, Caller C);

    private static Setup Create()
    {
        var b = new FakeBluetooth();
        var h = new Harness(store => [new BluetoothListDevicesTool(b, store, Key, TimeProvider.System), new BluetoothGetStateTool(b, store, Key, TimeProvider.System),
            BluetoothChangeTool.Connect(store), BluetoothChangeTool.Disconnect(store)]);
        var (caller, _) = h.Store.AddClient("c1", All);
        return new Setup(h, b, caller);
    }

    private static Task<ToolResult> Call(Setup s, string tool, string? json = null) =>
        s.H.Executor.ExecuteAsync(s.C, tool, json is null ? null : TestJson.Raw(json), Ct);

    private static Task<ToolResult> State(Setup s, string device) => Call(s, "bluetooth_get_state", JsonSerializer.Serialize(new { device }));

    private static JsonNode Data(ToolResult r) => r.Data ?? throw new InvalidOperationException(r.Error?.Code);

    private static string? Str(JsonNode? n) => n?.GetValue<string>();

    private static Dictionary<string, JsonNode> Devices(ToolResult r) => Data(r)["devices"]!.AsArray().ToDictionary(d => Str(d!["id"])!, d => d!);

    [Fact]
    public void Defaults_follow_the_spec_and_the_change_tools_are_unavailable()
    {
        var s = Create();
        var tools = s.H.Executor.Registry.All.Where(t => t.Descriptor.Category == ToolCategories.Bluetooth).ToDictionary(t => t.Name);
        Assert.Equal(All.Order(), tools.Keys.Order());
        Assert.Equal((DefaultPolicy.On, true), (tools["bluetooth_list_devices"].Descriptor.DefaultPolicy, tools["bluetooth_list_devices"].Descriptor.ReadOnly));
        Assert.Equal((DefaultPolicy.On, true), (tools["bluetooth_get_state"].Descriptor.DefaultPolicy, tools["bluetooth_get_state"].Descriptor.ReadOnly));
        foreach (var name in new[] { "bluetooth_connect", "bluetooth_disconnect" })
        {
            Assert.Equal((DefaultPolicy.Off, false), (tools[name].Descriptor.DefaultPolicy, tools[name].Descriptor.ReadOnly));
            Assert.Equal((false, ErrorCodes.NotSupported), (tools[name].GetAvailability().IsAvailable, tools[name].GetAvailability().ErrorCode));
            Assert.Empty(tools[name].Descriptor.AuditedArguments);
        }
    }

    [Fact]
    public void The_platform_interface_can_only_read()
    {
        // No method that opens a device object, connects, pairs, scans or changes the radio can exist on the platform.
        Assert.Equal(["ReadAdapterAsync", "ReadPairedAsync"], typeof(IBluetoothPlatform).GetMethods().Select(m => m.Name).Order());
    }

    [Fact]
    public async Task Change_tools_are_hidden_and_refused_even_when_enabled_and_granted_and_never_read_the_os()
    {
        var s = Create();
        Assert.DoesNotContain(s.H.Executor.ListTools(s.C), t => t.Name is "bluetooth_connect" or "bluetooth_disconnect");
        foreach (var name in new[] { "bluetooth_connect", "bluetooth_disconnect" })
        {
            var r = await Call(s, name, JsonSerializer.Serialize(new { device = Headphones }));
            Assert.Equal((ToolStatus.Error, ErrorCodes.NotSupported), (r.Status, r.Error?.Code));
            var local = await s.H.Executor.ExecuteAsync(Caller.LocalConsole, name, TestJson.Args(new { device = Headphones }), Ct);
            Assert.Equal(ErrorCodes.NotSupported, local.Error?.Code);
        }

        Assert.Equal(0, s.B.Reads);
        Assert.DoesNotContain(s.H.Audit.Events, e => e.Outcome == AuditOutcome.Pending);
        Assert.All(s.H.Audit.Events.Where(e => e.ToolName?.StartsWith("bluetooth_", StringComparison.Ordinal) == true), e => Assert.Null(e.Arguments));
    }

    [Fact]
    public async Task List_separates_transport_presence_and_connection_and_never_returns_os_ids_or_addresses()
    {
        var s = Create();
        var r = await Call(s, "bluetooth_list_devices");
        Assert.Equal((ToolStatus.Success, Verification.NotApplicable), (r.Status, r.Verification));
        var data = Data(r);
        var devices = Devices(r);
        Assert.Equal(new[] { Headphones, Keyboard, Mouse }.Order(StringComparer.Ordinal), devices.Keys);
        Assert.All(devices.Keys, id => Assert.Matches("^bt-[0-9a-f]{32}$", id));
        Assert.Equal(("classic", "present", "connected"), (Str(devices[Headphones]["transport"]), Str(devices[Headphones]["presence"]), Str(devices[Headphones]["connection_state"])));
        Assert.Equal(("classic", "not_present", "disconnected"), (Str(devices[Keyboard]["transport"]), Str(devices[Keyboard]["presence"]), Str(devices[Keyboard]["connection_state"])));
        Assert.Equal(("le", "present", "unknown"), (Str(devices[Mouse]["transport"]), Str(devices[Mouse]["presence"]), Str(devices[Mouse]["connection_state"])));
        Assert.All(devices.Values, d =>
        {
            Assert.True(d["paired"]!.GetValue<bool>());
            Assert.Equal("not_offered", Str(d["connect_blocked_reason"]));
            Assert.Equal("not_offered", Str(d["disconnect_blocked_reason"]));
        });
        Assert.Equal("Desk Headphones", Str(devices[Headphones]["name"]));
        Assert.Equal(("present", "on"), (Str(data["adapter"]), Str(data["radio_state"])));
        Assert.Equal((3, false, 0, 0, 0), (data["count"]!.GetValue<int>(), data["truncated"]!.GetValue<bool>(), data["classic_unidentified_count"]!.GetValue<int>(), data["le_unidentified_count"]!.GetValue<int>(), data["not_paired_count"]!.GetValue<int>()));
        Assert.Null(data["classic_unavailable_reason"]);
        Assert.Null(data["le_unavailable_reason"]);

        var text = data.ToJsonString();
        foreach (var leaked in new[] { "0a:0b", "11:22:33", "Bluetooth#", "BluetoothLE#", "0a0b0c", "e0cbf06c" })
        {
            Assert.DoesNotContain(leaked, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Ids_are_per_transport_case_insensitive_and_fit_the_argument_limit()
    {
        var classic = BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, HeadphonesOsId);
        Assert.Equal(35, classic.Length);
        Assert.Equal(classic, BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, HeadphonesOsId.ToUpperInvariant()));
        Assert.NotEqual(classic, BluetoothDevices.IdFor(Key, BluetoothTransport.Le, HeadphonesOsId)); // dual mode: two devices, never merged
        Assert.NotEqual(classic, BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, KeyboardOsId));
        // Keyed: another installation (or a plain hash) gives an unrelated id, so the id cannot be reversed to an address.
        var other = new byte[BluetoothDevices.IdKeyLength];
        Assert.NotEqual(classic, BluetoothDevices.IdFor(other, BluetoothTransport.Classic, HeadphonesOsId));
        Assert.DoesNotContain(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("classic\n" + HeadphonesOsId.ToLowerInvariant())))[..32], classic, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => BluetoothDevices.IdFor(new byte[16], BluetoothTransport.Classic, HeadphonesOsId));
    }

    private static BluetoothRecord Rec(string osId, Guid? protocol = null, bool? paired = true, bool? present = true, bool? connected = false, string? name = "Speaker") =>
        new(osId, protocol ?? BluetoothDevices.ClassicProtocol, paired, present, connected, name);

    private static BluetoothDevices.Observation Observe(IReadOnlyList<BluetoothRecord> classic, IReadOnlyList<BluetoothRecord>? le = null) =>
        BluetoothDevices.Identify(Key, DateTimeOffset.UnixEpoch, new(BluetoothAdapterPresence.Present, BluetoothRadioState.On), NetTable.Ok(classic), NetTable.Ok(le ?? []));

    [Fact]
    public void Invalid_ambiguous_and_unpaired_records_get_no_id()
    {
        var o = Observe(
        [
            Rec("a"),
            Rec("A"),                                   // same endpoint, same values (case differs): kept once
            Rec("b"), Rec("b", connected: true),        // same endpoint, contradicting state: ambiguous
            Rec(""), Rec("   "), Rec("c\u0001"),        // missing or invalid id
            Rec("d", protocol: BluetoothDevices.LeProtocol), // protocol of the other transport
            Rec("e", protocol: Guid.Empty),
            Rec("f", paired: false),                    // not paired: not listed
            Rec("g", paired: null),                     // paired flag unknown: unidentified, so absence is never asserted
        ], [Rec("h", protocol: BluetoothDevices.LeProtocol), Rec("i")]); // the second is a Classic record in the LE table
        Assert.Contains(o.Devices, d => d.Id == BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "a"));
        Assert.Contains(o.Devices, d => d.Id == BluetoothDevices.IdFor(Key, BluetoothTransport.Le, "h"));
        Assert.Equal((8, 1, 1), (o.ClassicUnidentifiedCount, o.LeUnidentifiedCount, o.NotPairedCount));
        Assert.Equal(2, o.Devices.Count);
        Assert.False(o.Complete);
        Assert.True(Observe([Rec("a")]).Complete);
        Assert.True(Observe([]).Complete); // a normal empty result
    }

    [Theory]
    [InlineData("true/false", 1, 0)]
    [InlineData("true/null", 1, 0)]
    [InlineData("true/other-protocol", 1, 0)]
    [InlineData("true/other-name", 1, 0)]
    [InlineData("false/false-other-name", 0, 1)]
    [InlineData("false/null", 1, 0)]
    public void Conflicting_duplicates_are_judged_as_a_group_before_anything_is_excluded(string pair, int unidentified, int notPaired)
    {
        var first = pair.StartsWith("true", StringComparison.Ordinal) ? Rec("dup") : Rec("dup", paired: false);
        var second = pair.Split('/')[1] switch
        {
            "false" => Rec("DUP", paired: false),
            "null" => Rec("DUP", paired: null),
            "other-protocol" => Rec("DUP", protocol: BluetoothDevices.LeProtocol),
            "other-name" => Rec("DUP", name: "Other"),
            _ => Rec("DUP", paired: false, name: "Other"),
        };
        var o = Observe([first, second, Rec("single")]);
        Assert.Equal([BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "single")], o.Devices.Select(d => d.Id));
        Assert.Equal((unidentified * 2, notPaired * 2), (o.ClassicUnidentifiedCount, o.NotPairedCount));
        Assert.Equal(unidentified == 0, o.Complete);
    }

    [Fact]
    public async Task A_conflicting_duplicate_of_the_target_never_yields_an_id_or_an_absence()
    {
        var s = Create();
        s.B.Classic = NetTable.Ok<BluetoothRecord>([Rec(HeadphonesOsId), Rec(HeadphonesOsId.ToUpperInvariant(), paired: false)]);
        var r = await State(s, Headphones);
        Assert.Equal((ErrorCodes.OsApiError, false), (r.Error?.Code, r.Error?.Retryable));
        var list = Data(await Call(s, "bluetooth_list_devices"));
        Assert.Equal((2, 0), (list["classic_unidentified_count"]!.GetValue<int>(), list["not_paired_count"]!.GetValue<int>()));
        Assert.DoesNotContain(Headphones, list.ToJsonString(), StringComparison.Ordinal);

        // Identical duplicates differing only in the id's case are one device.
        s.B.Classic = NetTable.Ok<BluetoothRecord>([Rec(HeadphonesOsId), Rec(HeadphonesOsId.ToUpperInvariant())]);
        Assert.Null((await State(s, Headphones)).Error);
    }

    [Fact]
    public void Same_named_devices_stay_separate_and_names_are_untrusted()
    {
        var o = Observe([Rec("x1", name: "Speaker"), Rec("x2", name: "Speaker"), Rec("x3", name: "AA:BB:CC:DD:EE:FF"), Rec("x4", name: @"C:\Users\me"),
            Rec("x5", name: "Phone\u0007 1"), Rec("x6", name: "aabbccddeeff"), Rec("x7", name: null),
            Rec("x8", name: new string('a', 50) + " AA:BB:CC:DD:EE:FF"), Rec("x9", name: "Spk AABB.CCDD.EEFF"), Rec("x10", name: "Spk ＡＡ:ＢＢ:ＣＣ:ＤＤ:ＥＥ:ＦＦ")]);
        Assert.Equal(10, o.Devices.Count);
        var names = o.Devices.ToDictionary(d => d.Id, d => d.Name);
        Assert.Equal("Speaker", names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x1")]);
        Assert.Equal("Speaker", names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x2")]);
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x3")]);
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x4")]);
        Assert.Equal("Phone 1", names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x5")]);
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x6")]);
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x7")]);
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x8")]); // caught before truncation
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x9")]);
        Assert.Null(names[BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "x10")]); // full-width digits
    }

    [Fact]
    public async Task Partial_and_truncated_enumerations_are_reported_per_transport()
    {
        var s = Create();
        s.B.Le = FakeBluetooth.Failed(UnavailableReason.Timeout);
        var data = Data(await Call(s, "bluetooth_list_devices"));
        Assert.Equal("timeout", Str(data["le_unavailable_reason"]));
        Assert.Null(data["classic_unavailable_reason"]);
        Assert.Equal(2, data["devices"]!.AsArray().Count);

        s.B.Classic = new NetTable<BluetoothRecord>([Rec(HeadphonesOsId)], UnavailableReason.Truncated);
        data = Data(await Call(s, "bluetooth_list_devices"));
        Assert.True(data["truncated"]!.GetValue<bool>());
        Assert.Equal("truncated", Str(data["classic_unavailable_reason"]));

        s.B.Le = NetTable.Ok<BluetoothRecord>([]);
        s.B.Classic = NetTable.Ok<BluetoothRecord>([.. Enumerable.Range(0, 130).Select(i => Rec($"dev{i}"))]);
        data = Data(await Call(s, "bluetooth_list_devices"));
        Assert.Equal((128, 130, true), (data["devices"]!.AsArray().Count, data["count"]!.GetValue<int>(), data["truncated"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task Radio_off_and_missing_adapter_are_reported_without_hiding_paired_devices()
    {
        var s = Create();
        s.B.Adapter = new(BluetoothAdapterPresence.Present, BluetoothRadioState.Off);
        var data = Data(await Call(s, "bluetooth_list_devices"));
        Assert.Equal(("present", "off", 3), (Str(data["adapter"]), Str(data["radio_state"]), data["devices"]!.AsArray().Count));

        s.B.Adapter = new(BluetoothAdapterPresence.Absent, BluetoothRadioState.Unknown);
        s.B.Classic = NetTable.Ok<BluetoothRecord>([]);
        s.B.Le = NetTable.Ok<BluetoothRecord>([]);
        data = Data(await Call(s, "bluetooth_list_devices"));
        Assert.Equal(("absent", "unknown", 0), (Str(data["adapter"]), Str(data["radio_state"]), data["count"]!.GetValue<int>()));
        Assert.Null(data["classic_unavailable_reason"]); // a normal empty list, not a failure
    }

    [Fact]
    public async Task Get_state_returns_the_same_observation_by_id_or_alias()
    {
        var s = Create();
        s.H.Store.Aliases[(ToolCategories.Bluetooth, "desk")] = Headphones;
        var r = await State(s, "desk");
        Assert.Equal((ToolStatus.Success, Verification.NotApplicable), (r.Status, r.Verification));
        var device = Data(r)["device"]!;
        Assert.Equal((Headphones, "connected", "present"), (Str(device["id"]), Str(device["connection_state"]), Str(device["presence"])));
        Assert.Equal(["desk"], device["aliases"]!.AsArray().Select(a => Str(a)!));
        Assert.Equal("on", Str(Data(r)["radio_state"]));

        // Paired but off or out of range: a normal result, not an error.
        Assert.Equal("not_present", Str(Data(await State(s, Keyboard))["device"]!["presence"]));
        Assert.Contains(s.H.Audit.Events, e => e.ToolName == "bluetooth_get_state" && e.Arguments == $$"""{"target":"{{Headphones}}"}""");
    }

    [Fact]
    public async Task Missing_devices_are_not_found_or_disconnected_and_an_incomplete_list_asserts_nothing()
    {
        var s = Create();
        var gone = BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, "unpaired-device");
        s.H.Store.Aliases[(ToolCategories.Bluetooth, "old")] = gone;
        Assert.Equal(ErrorCodes.TargetNotFound, (await State(s, gone)).Error?.Code);
        Assert.Equal(ErrorCodes.DeviceDisconnected, (await State(s, "old")).Error?.Code);

        s.B.Le = FakeBluetooth.Failed(UnavailableReason.Unavailable);
        var r = await State(s, gone);
        Assert.Equal((ErrorCodes.OsApiError, true), (r.Error?.Code, r.Error?.Retryable));
        Assert.Equal(ErrorCodes.OsApiError, (await State(s, "old")).Error?.Code);
        Assert.False((await State(s, Headphones)).Error is not null); // a device that was read is still returned

        s.B.Le = NetTable.Ok<BluetoothRecord>([Rec(MouseOsId, BluetoothDevices.LeProtocol), Rec(MouseOsId, BluetoothDevices.LeProtocol, connected: true)]);
        Assert.Equal((ErrorCodes.OsApiError, false), ((await State(s, gone)).Error?.Code, (await State(s, gone)).Error?.Retryable));

        // The target's own record with an unreadable paired flag: never reported as unpaired.
        s.B.Le = NetTable.Ok<BluetoothRecord>([]);
        s.B.Classic = NetTable.Ok<BluetoothRecord>([Rec("unpaired-device", paired: null)]);
        Assert.Equal((ErrorCodes.OsApiError, false), ((await State(s, gone)).Error?.Code, (await State(s, gone)).Error?.Retryable));
        Assert.Equal(ErrorCodes.OsApiError, (await State(s, "old")).Error?.Code);

        // Truncation is not fixed by retrying.
        s.B.Classic = new NetTable<BluetoothRecord>([], UnavailableReason.Truncated);
        Assert.Equal((ErrorCodes.OsApiError, false), ((await State(s, gone)).Error?.Code, (await State(s, gone)).Error?.Retryable));
    }

    [Theory]
    [InlineData("""{"device":"all"}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":"DEFAULT"}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":""}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":" desk"}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":"de\u0001sk"}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":null}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":["desk"]}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":7}""", "INVALID_ARGUMENT")]
    [InlineData("""{}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":"desk","profile":"a2dp"}""", "INVALID_ARGUMENT")]
    [InlineData("""{"device":"Desk Headphones"}""", "TARGET_NOT_FOUND")]
    [InlineData("""{"device":"0a:0b:0c:0d:0e:0f"}""", "TARGET_NOT_FOUND")]
    [InlineData("""{"device":"Bluetooth#Bluetooth0a:0b:0c:0d:0e:0f-11:22:33:44:55:66"}""", "TARGET_NOT_FOUND")]
    [InlineData("""{"device":"0000110b-0000-1000-8000-00805f9b34fb"}""", "TARGET_NOT_FOUND")]
    [InlineData("""{"device":"BT-0123456789ABCDEF0123456789ABCDEF"}""", "TARGET_NOT_FOUND")]
    [InlineData("""{"device":"bt-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}""", "INVALID_ARGUMENT")]
    public async Task Get_state_accepts_only_one_id_or_alias(string json, string code)
    {
        var s = Create();
        s.H.Store.Aliases[(ToolCategories.Bluetooth, "desk")] = Headphones;
        Assert.Equal(code, (await Call(s, "bluetooth_get_state", json)).Error?.Code);
        Assert.Equal(0, s.B.Reads);
        Assert.Equal(ErrorCodes.InvalidArgument, (await Call(s, "bluetooth_list_devices", """{"device":"desk"}""")).Error?.Code);
        Assert.Equal(0, s.B.Reads);
    }

    [Fact]
    public async Task Aliases_are_per_category_and_an_id_shaped_alias_never_shadows_an_id()
    {
        var s = Create();
        s.H.Store.Aliases[(ToolCategories.Network, "lan")] = Headphones;
        Assert.Equal(ErrorCodes.TargetNotFound, (await State(s, "lan")).Error?.Code);

        s.H.Store.Aliases[(ToolCategories.Bluetooth, Keyboard)] = Headphones;
        Assert.Equal(Keyboard, Str(Data(await State(s, Keyboard))["device"]!["id"]));

        s.H.Store.Aliases[(ToolCategories.Bluetooth, "broken")] = "not-an-id";
        Assert.Equal(ErrorCodes.TargetNotFound, (await State(s, "broken")).Error?.Code);
    }

    [Fact]
    public async Task A_hung_enumeration_times_out_without_a_result()
    {
        var s = Create();
        s.B.Hold = new TaskCompletionSource();
        var r = await Call(s, "bluetooth_list_devices");
        Assert.Equal(ErrorCodes.Timeout, r.Error?.Code);
        s.B.Hold.SetResult();
    }
}
