using System.Collections.Concurrent;
using System.Diagnostics;
using Sysacta.Core.Tools.Bluetooth;
using Sysacta.Core.Tools.Network;
using Sysacta.Core.Tools.SystemMonitoring;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using WinBluetoothDevice = Windows.Devices.Bluetooth.BluetoothDevice;

namespace Sysacta.Windows.Bluetooth;

/// <summary>
/// Read-only Bluetooth adapter. Paired devices come from DeviceInformation.FindAllAsync over association endpoints with
/// the official paired-state selectors (BluetoothDevice / BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
/// Microsoft documents that the unpaired selector requests scanning; it does not state what the paired one does inside
/// Windows (not verified on hardware). Sysacta itself requests no scan: no watcher, no FromIdAsync (no device object),
/// no connection or service discovery, no pairing, no radio change, no access request. The OS id stays inside Core/this class and is only ever exposed as a keyed hash.
/// </summary>
public sealed class WindowsBluetooth : IBluetoothPlatform
{
    /// <summary>FindAllAsync materializes the whole result in the OS; only this many rows are read.</summary>
    internal const int MaxRecords = 512;

    /// <summary>
    /// How long one read waits in total: the Classic, LE and adapter reads run concurrently, and the adapter read's two
    /// steps (adapter, then radio) share this one deadline, so every read ends within the 5 s tool timeout. Waiting ends
    /// even if a WinRT operation never completes, so a hung asynchronous operation holds neither a thread nor the
    /// executor's slots (the synchronous call that creates the operation is not bounded; it is expected to return at once).
    /// </summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The operation's own budget: after it, WinRT is asked to cancel (the operation may still ignore that). Shorter than
    /// <see cref="Wait"/>, so a reader that joined early sees the operation's own outcome. A reader that joins a running
    /// operation late gets only what is left of it (a timeout rather than a fresh read).
    /// </summary>
    private static readonly TimeSpan OperationBudget = TimeSpan.FromSeconds(2.5);

    internal const string IsPaired = "System.Devices.Aep.IsPaired";
    internal const string IsPresent = "System.Devices.Aep.IsPresent";
    internal const string IsConnected = "System.Devices.Aep.IsConnected";
    internal const string ProtocolId = "System.Devices.Aep.ProtocolId";
    private static readonly string[] Properties = [IsPaired, IsPresent, IsConnected, ProtocolId];

    // One running OS operation per source, shared by concurrent readers (the console and MCP clients). A reader's
    // cancellation or timeout ends only its own wait; operations abandoned by a hung stack never pile up.
    private readonly SharedOperation<DeviceInformationCollection> _classic = new(OperationBudget);
    private readonly SharedOperation<DeviceInformationCollection> _le = new(OperationBudget);
    private readonly SharedOperation<BluetoothAdapter> _adapter = new(OperationBudget);
    // Keyed by the adapter's device id: a radio read is shared only for the same adapter, and a hung read of a removed
    // adapter does not block a new one. Bounded by the adapters this PC has had since Sysacta started.
    private readonly ConcurrentDictionary<string, SharedOperation<Radio>> _radios = new(StringComparer.OrdinalIgnoreCase);

    public async Task<NetTable<BluetoothRecord>> ReadPairedAsync(BluetoothTransport transport, CancellationToken cancellationToken)
    {
        DeviceInformationCollection found;
        try
        {
            var (shared, selector) = transport == BluetoothTransport.Classic
                ? (_classic, WinBluetoothDevice.GetDeviceSelectorFromPairingState(true))
                : (_le, BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            found = await shared.WaitAsync(token => DeviceInformation.FindAllAsync(selector, Properties, DeviceInformationKind.AssociationEndpoint).AsTask(token),
                Wait, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The caller's cancellation is passed on; the operation's own failure or timeout is a reason.
            cancellationToken.ThrowIfCancellationRequested();
            return NetTable.Failed<BluetoothRecord>(ex switch
            {
                OperationCanceledException or TimeoutException => UnavailableReason.Timeout,
                UnauthorizedAccessException => UnavailableReason.PermissionDenied,
                _ => UnavailableReason.Unavailable,
            });
        }

        try
        {
            var count = found.Count;
            var rows = new List<BluetoothRecord>((int)Math.Min(count, MaxRecords));
            for (var i = 0; i < count && i < MaxRecords; i++)
            {
                var d = found[i];
                rows.Add(new BluetoothRecord(d.Id, Value<Guid>(d, ProtocolId), Value<bool>(d, IsPaired), Value<bool>(d, IsPresent), Value<bool>(d, IsConnected), d.Name));
            }

            return count > MaxRecords ? new NetTable<BluetoothRecord>(rows, UnavailableReason.Truncated) : NetTable.Ok<BluetoothRecord>(rows);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return NetTable.Failed<BluetoothRecord>(UnavailableReason.InvalidData);
        }
    }

    public async Task<BluetoothAdapterInfo> ReadAdapterAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        BluetoothAdapter? adapter;
        try
        {
            adapter = await _adapter.WaitAsync(token => BluetoothAdapter.GetDefaultAsync().AsTask(token), Wait, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new BluetoothAdapterInfo(BluetoothAdapterPresence.Unknown, BluetoothRadioState.Unknown);
        }

        if (adapter is null)
        {
            return new BluetoothAdapterInfo(BluetoothAdapterPresence.Absent, BluetoothRadioState.Unknown);
        }

        try
        {
            // Reading the state needs no RadioAccess request (only control does); nothing is changed. The radio read gets
            // what is left of the one deadline (TimeSpan.Zero times out at once).
            var left = Wait - Stopwatch.GetElapsedTime(started);
            var shared = _radios.GetOrAdd(adapter.DeviceId ?? "", _ => new SharedOperation<Radio>(OperationBudget));
            var radio = await shared.WaitAsync(token => adapter.GetRadioAsync().AsTask(token), left > TimeSpan.Zero ? left : TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            return new BluetoothAdapterInfo(BluetoothAdapterPresence.Present, radio?.State switch
            {
                RadioState.On => BluetoothRadioState.On,
                RadioState.Off => BluetoothRadioState.Off,
                RadioState.Disabled => BluetoothRadioState.Disabled,
                _ => BluetoothRadioState.Unknown,
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new BluetoothAdapterInfo(BluetoothAdapterPresence.Present, BluetoothRadioState.Unknown);
        }
    }

    private static T? Value<T>(DeviceInformation d, string key)
        where T : struct =>
        d.Properties.TryGetValue(key, out var value) && value is T typed ? typed : null;
}
