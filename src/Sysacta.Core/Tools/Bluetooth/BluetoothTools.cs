using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Sysacta.Core.Devices;
using Sysacta.Core.Tools.SystemMonitoring;

namespace Sysacta.Core.Tools.Bluetooth;

public sealed class BluetoothNoArgs;

public sealed class BluetoothDeviceArgs
{
    [Description("Bluetooth device id (bt-...) or alias. Required; names, addresses, 'all', 'default' and lists are not accepted.")]
    [StringLength(64, MinimumLength = 1)]
    [NoControlCharacters]
    public required string Device { get; init; }
}

public sealed record BluetoothStateData(
    DateTimeOffset MeasuredAt,
    [property: Description("Radio state of the default adapter as observed.")] BluetoothRadioState RadioState,
    BluetoothDeviceEntry Device);

/// <summary>bluetooth_list_devices (spec §7.8). Enumerates paired devices only; requests no scan, connection or pairing.</summary>
public sealed class BluetoothListDevicesTool(IBluetoothPlatform platform, IDeviceAliases aliases, byte[] idKey, TimeProvider time) : SysactaTool<BluetoothNoArgs, BluetoothDeviceListData>
{
    public override ToolDescriptor Descriptor { get; } = new("bluetooth_list_devices", ToolCategories.Bluetooth, "List paired Bluetooth devices",
        "Lists the Bluetooth devices paired with this PC as Windows reports them, ordered by id: canonical id, name, aliases, transport (classic / le; a dual-mode device can appear once per transport), presence (Windows' cached observation, not a probe of reachability or power), and Windows' 'connected to the system' flag (not a per-profile state). Also reports the default adapter and its radio state. Sysacta enumerates paired endpoints only and does not explicitly request scanning, connecting, service discovery or pairing; Windows' underlying enumeration behavior has not been verified on hardware. Profiles, device classes, addresses, battery and signal strength are not returned. Connecting and disconnecting are not offered in this version (connect_blocked_reason / disconnect_blocked_reason). A failed or truncated enumeration is reported per transport; the list is then partial. At most 128 devices.",
        DefaultPolicy.On, true, []);

    protected override async Task<ToolOutcome<BluetoothDeviceListData>> ExecuteAsync(BluetoothNoArgs args, ToolExecution execution, CancellationToken cancellationToken)
    {
        var observation = await BluetoothDevices.ObserveAsync(platform, idKey, time, cancellationToken).ConfigureAwait(false);
        return new ToolOutcome<BluetoothDeviceListData>(BluetoothDevices.List(observation, aliases), Verification.NotApplicable);
    }
}

/// <summary>bluetooth_get_state (spec §7.8). The same enumeration and rules as the list, for one device.</summary>
public sealed class BluetoothGetStateTool(IBluetoothPlatform platform, IDeviceAliases aliases, byte[] idKey, TimeProvider time) : SysactaTool<BluetoothDeviceArgs, BluetoothStateData>
{
    public override ToolDescriptor Descriptor { get; } = new("bluetooth_get_state", ToolCategories.Bluetooth, "Get Bluetooth device state",
        "Returns the observed state of one paired Bluetooth device (id or alias from bluetooth_list_devices): transport, presence and Windows' 'connected to the system' flag for that endpoint, which is not a per-profile state, plus the radio state and the observation time. Sysacta enumerates paired endpoints only and does not explicitly request scanning, connecting, service discovery or pairing; Windows' underlying enumeration behavior has not been verified on hardware. A paired device that Windows does not currently report as present is returned normally (presence not_present). A device that is no longer paired is TARGET_NOT_FOUND (DEVICE_DISCONNECTED for an alias); when the enumeration was incomplete the absence is not asserted (OS_API_ERROR).",
        DefaultPolicy.On, true, []);

    protected override ValueTask<ToolTarget> ResolveTargetAsync(BluetoothDeviceArgs args, CancellationToken cancellationToken)
    {
        var (id, byAlias) = BluetoothDevices.ResolveId(aliases, args.Device);
        return ValueTask.FromResult<ToolTarget>(new BluetoothTarget(id, byAlias));
    }

    protected override async Task<ToolOutcome<BluetoothStateData>> ExecuteAsync(BluetoothDeviceArgs args, ToolExecution execution, CancellationToken cancellationToken)
    {
        var target = (BluetoothTarget)execution.Target;
        var o = await BluetoothDevices.ObserveAsync(platform, idKey, time, cancellationToken).ConfigureAwait(false);
        if (o.Devices.FirstOrDefault(d => d.Id == target.Id) is { } device)
        {
            var names = aliases.List(ToolCategories.Bluetooth).Where(a => a.DeviceId == target.Id).Select(a => a.Alias);
            return new ToolOutcome<BluetoothStateData>(new BluetoothStateData(o.MeasuredAt, o.Adapter.Radio, BluetoothDevices.Entry(device, names)), Verification.NotApplicable);
        }

        if (!o.Complete)
        {
            // Only a failed or timed-out enumeration may succeed on retry; truncation, refusal, invalid data and
            // unidentifiable records are not expected to change by retrying at once.
            var temporary = o.ClassicProblem is UnavailableReason.Timeout or UnavailableReason.Unavailable || o.LeProblem is UnavailableReason.Timeout or UnavailableReason.Unavailable;
            throw new ToolFailureException(ErrorCodes.OsApiError, "The paired device list could not be read completely, so the device's absence cannot be confirmed. Nothing was changed.", retryable: temporary);
        }

        throw target.ByAlias
            ? new ToolFailureException(ErrorCodes.DeviceDisconnected, "The Bluetooth device registered under this alias is no longer paired with this PC.")
            : new ToolFailureException(ErrorCodes.TargetNotFound, "The specified Bluetooth device is not paired with this PC. Use bluetooth_list_devices for ids.");
    }
}

public sealed record BluetoothChangeData(string DeviceId);

/// <summary>
/// bluetooth_connect / bluetooth_disconnect (spec §7.8). Not offered: no official Windows API connects or disconnects a
/// paired device (or one of its profiles) with a documented completion contract that could be verified on hardware
/// (docs/phase-2c-progress.md). The tool is unavailable in every configuration, so it is hidden from tools/list and a
/// direct call is refused by the executor's availability check; the body never touches the OS either. No setting, UI,
/// elevation or grant changes this. Kept registered so the console shows it as unavailable and existing databases stay in sync.
/// </summary>
public sealed class BluetoothChangeTool : SysactaTool<BluetoothDeviceArgs, BluetoothChangeData>
{
    private const string NotOfferedMessage = "Connecting or disconnecting a Bluetooth device is not available in this version of Sysacta. Use Windows Settings > Bluetooth & devices on the PC.";

    private readonly IDeviceAliases _aliases;

    private BluetoothChangeTool(IDeviceAliases aliases, ToolDescriptor descriptor)
    {
        _aliases = aliases;
        Descriptor = descriptor;
    }

    public static BluetoothChangeTool Connect(IDeviceAliases aliases) => new(aliases, new("bluetooth_connect", ToolCategories.Bluetooth, "Connect a Bluetooth device",
        "Not available in this version: no official Windows API with a verifiable completion contract connects a paired device. Use Windows Settings > Bluetooth & devices.",
        DefaultPolicy.Off, false, [], TimeSpan.FromSeconds(30), Offered: false));

    public static BluetoothChangeTool Disconnect(IDeviceAliases aliases) => new(aliases, new("bluetooth_disconnect", ToolCategories.Bluetooth, "Disconnect a Bluetooth device",
        "Not available in this version: no official Windows API with a verifiable completion contract disconnects a paired device. Use Windows Settings > Bluetooth & devices.",
        DefaultPolicy.Off, false, [], TimeSpan.FromSeconds(30), Offered: false));

    public override ToolDescriptor Descriptor { get; }

    public override ToolAvailability GetAvailability() => ToolAvailability.Unavailable(ErrorCodes.NotSupported, NotOfferedMessage);

    protected override ValueTask<ToolTarget> ResolveTargetAsync(BluetoothDeviceArgs args, CancellationToken cancellationToken)
    {
        var (id, _) = BluetoothDevices.ResolveId(_aliases, args.Device);
        return ValueTask.FromResult(new ToolTarget([BluetoothDevices.TopologyKey, BluetoothDevices.DeviceKey(id)], id));
    }

    protected override Task<ToolOutcome<BluetoothChangeData>> ExecuteAsync(BluetoothDeviceArgs args, ToolExecution execution, CancellationToken cancellationToken) =>
        throw new ToolFailureException(ErrorCodes.NotSupported, NotOfferedMessage);
}

internal sealed record BluetoothTarget(string Id, bool ByAlias) : ToolTarget([], Id);
