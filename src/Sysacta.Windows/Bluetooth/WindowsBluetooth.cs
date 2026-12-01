using Sysacta.Core.Tools.Bluetooth;
using Sysacta.Core.Tools.Network;
using Sysacta.Core.Tools.SystemMonitoring;
using Windows.Devices.Bluetooth;
using WinBluetoothDevice = Windows.Devices.Bluetooth.BluetoothDevice;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Sysacta.Windows.Bluetooth;

/// <summary>
/// Read-only Bluetooth adapter. Paired devices come from DeviceInformation.FindAllAsync over association endpoints with
/// the official paired-state selectors (BluetoothDevice / BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
/// Microsoft documents that only the unpaired selector requests scanning, and paired endpoints are served from Windows'
/// cache. No watcher, no FromIdAsync (no device object, so no connection or service discovery), no pairing, no radio
/// change, no access request. The OS id stays inside Core/this class and is only ever exposed as a hash.
/// </summary>
public sealed class WindowsBluetooth : IBluetoothPlatform
{
    /// <summary>FindAllAsync materializes the whole result in the OS; only this many rows are read.</summary>
    internal const int MaxRecords = 512;

    /// <summary>Per read; the three reads run concurrently inside the 5 s tool timeout.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(3);

    internal const string IsPaired = "System.Devices.Aep.IsPaired";
    internal const string IsPresent = "System.Devices.Aep.IsPresent";
    internal const string IsConnected = "System.Devices.Aep.IsConnected";
    internal const string ProtocolId = "System.Devices.Aep.ProtocolId";
    private static readonly string[] Properties = [IsPaired, IsPresent, IsConnected, ProtocolId];

    public async Task<NetTable<BluetoothRecord>> ReadPairedAsync(BluetoothTransport transport, CancellationToken cancellationToken)
    {
        var selector = transport == BluetoothTransport.Classic
            ? WinBluetoothDevice.GetDeviceSelectorFromPairingState(true)
            : BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        DeviceInformationCollection found;
        try
        {
            found = await DeviceInformation.FindAllAsync(selector, Properties, DeviceInformationKind.AssociationEndpoint).AsTask(budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NetTable.Failed<BluetoothRecord>(UnavailableReason.Timeout);
        }
        catch (UnauthorizedAccessException)
        {
            return NetTable.Failed<BluetoothRecord>(UnavailableReason.PermissionDenied);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return NetTable.Failed<BluetoothRecord>(UnavailableReason.Unavailable);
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

    private static T? Value<T>(DeviceInformation d, string key)
        where T : struct =>
        d.Properties.TryGetValue(key, out var value) && value is T typed ? typed : null;

    public async Task<BluetoothAdapterInfo> ReadAdapterAsync(CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(budget.Token).ConfigureAwait(false);
            if (adapter is null)
            {
                return new BluetoothAdapterInfo(BluetoothAdapterPresence.Absent, BluetoothRadioState.Unknown);
            }

            // Reading the state needs no RadioAccess request (only control does); nothing is changed.
            var radio = await adapter.GetRadioAsync().AsTask(budget.Token).ConfigureAwait(false);
            return new BluetoothAdapterInfo(BluetoothAdapterPresence.Present, radio?.State switch
            {
                RadioState.On => BluetoothRadioState.On,
                RadioState.Off => BluetoothRadioState.Off,
                RadioState.Disabled => BluetoothRadioState.Disabled,
                _ => BluetoothRadioState.Unknown,
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
        {
            return new BluetoothAdapterInfo(BluetoothAdapterPresence.Unknown, BluetoothRadioState.Unknown);
        }
    }
}
