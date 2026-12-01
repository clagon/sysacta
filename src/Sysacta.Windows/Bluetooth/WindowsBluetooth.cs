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
/// Microsoft documents that only the unpaired selector requests scanning, and paired endpoints are served from Windows'
/// cache. No watcher, no FromIdAsync (no device object, so no connection or service discovery), no pairing, no radio
/// change, no access request. The OS id stays inside Core/this class and is only ever exposed as a keyed hash.
/// </summary>
public sealed class WindowsBluetooth : IBluetoothPlatform
{
    /// <summary>FindAllAsync materializes the whole result in the OS; only this many rows are read.</summary>
    internal const int MaxRecords = 512;

    /// <summary>
    /// Per read; the three reads run concurrently inside the 5 s tool timeout. AsTask(token) asks WinRT to cancel and
    /// WaitAsync stops waiting even if the operation never completes, so a hung Bluetooth stack holds neither a thread
    /// nor the executor's slots.
    /// </summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(3);

    internal const string IsPaired = "System.Devices.Aep.IsPaired";
    internal const string IsPresent = "System.Devices.Aep.IsPresent";
    internal const string IsConnected = "System.Devices.Aep.IsConnected";
    internal const string ProtocolId = "System.Devices.Aep.ProtocolId";
    private static readonly string[] Properties = [IsPaired, IsPresent, IsConnected, ProtocolId];

    private const int AdapterSource = 2;
    private const int RadioSource = 3;

    /// <summary>
    /// The last OS operation per source (Classic, LE, adapter, radio). While one has not completed, a new read waits for
    /// that same operation (within its own budget) instead of starting another, so concurrent reads share one call and
    /// operations abandoned by a hung stack never pile up.
    /// </summary>
    private readonly Task?[] _inFlight = new Task?[4];
    private readonly Lock _gate = new();

    public async Task<NetTable<BluetoothRecord>> ReadPairedAsync(BluetoothTransport transport, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        DeviceInformationCollection found;
        try
        {
            var selector = transport == BluetoothTransport.Classic
                ? WinBluetoothDevice.GetDeviceSelectorFromPairingState(true)
                : BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var operation = Start((int)transport, () => DeviceInformation.FindAllAsync(selector, Properties, DeviceInformationKind.AssociationEndpoint).AsTask(budget.Token));
            found = await operation.WaitAsync(budget.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return NetTable.Failed<BluetoothRecord>(ex switch
            {
                OperationCanceledException => UnavailableReason.Timeout,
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
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        BluetoothAdapter? adapter;
        try
        {
            adapter = await Start(AdapterSource, () => BluetoothAdapter.GetDefaultAsync().AsTask(budget.Token)).WaitAsync(budget.Token).ConfigureAwait(false);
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
            // Reading the state needs no RadioAccess request (only control does); nothing is changed.
            var radio = await Start(RadioSource, () => adapter.GetRadioAsync().AsTask(budget.Token)).WaitAsync(budget.Token).ConfigureAwait(false);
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

    /// <summary>
    /// The source's running operation, or a new one when none is running. A shared operation keeps the token of the read
    /// that started it, so it can end as cancelled for a later reader too (reported as a timeout).
    /// </summary>
    private Task<T> Start<T>(int source, Func<Task<T>> start)
    {
        lock (_gate)
        {
            if (_inFlight[source] is Task<T> { IsCompleted: false } running)
            {
                return running;
            }

            var task = start();
            _inFlight[source] = task;
            return task;
        }
    }

    private static T? Value<T>(DeviceInformation d, string key)
        where T : struct =>
        d.Properties.TryGetValue(key, out var value) && value is T typed ? typed : null;
}
