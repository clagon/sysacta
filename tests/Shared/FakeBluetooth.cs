using Sysacta.Core.Tools.Bluetooth;
using Sysacta.Core.Tools.Network;
using Sysacta.Core.Tools.SystemMonitoring;

namespace Sysacta.Tests;

/// <summary>
/// Paired Bluetooth endpoints in memory. <see cref="IBluetoothPlatform"/> has read methods only, so nothing here can
/// connect, pair or scan; the counters show whether the OS was read at all.
/// </summary>
public sealed class FakeBluetooth : IBluetoothPlatform
{
    // Synthetic OS ids in the AEP format; they contain synthetic addresses that must never reach a response or the audit.
    public const string HeadphonesOsId = @"Bluetooth#Bluetooth0a:0b:0c:0d:0e:0f-11:22:33:44:55:66";
    public const string MouseOsId = @"BluetoothLE#BluetoothLE0a:0b:0c:0d:0e:0f-77:88:99:aa:bb:cc";
    public const string KeyboardOsId = @"Bluetooth#Bluetooth0a:0b:0c:0d:0e:0f-dd:ee:ff:00:11:22";

    /// <summary>The id key of the fake installation (production generates a random one per database).</summary>
    public static readonly byte[] Key = [.. Enumerable.Range(1, BluetoothDevices.IdKeyLength).Select(i => (byte)i)];

    public static readonly string Headphones = BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, HeadphonesOsId);
    public static readonly string Mouse = BluetoothDevices.IdFor(Key, BluetoothTransport.Le, MouseOsId);
    public static readonly string Keyboard = BluetoothDevices.IdFor(Key, BluetoothTransport.Classic, KeyboardOsId);

    public NetTable<BluetoothRecord> Classic { get; set; } = NetTable.Ok<BluetoothRecord>(
    [
        new(HeadphonesOsId, BluetoothDevices.ClassicProtocol, true, true, true, "Desk Headphones"),
        new(KeyboardOsId, BluetoothDevices.ClassicProtocol, true, false, false, "Keyboard K1"),
    ]);

    public NetTable<BluetoothRecord> Le { get; set; } = NetTable.Ok<BluetoothRecord>(
    [
        new(MouseOsId, BluetoothDevices.LeProtocol, true, true, null, "Mouse M2"),
    ]);

    public BluetoothAdapterInfo Adapter { get; set; } = new(BluetoothAdapterPresence.Present, BluetoothRadioState.On);

    /// <summary>When set, reads wait for it (to test timeouts and cancellation).</summary>
    public TaskCompletionSource? Hold { get; set; }

    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public async Task<NetTable<BluetoothRecord>> ReadPairedAsync(BluetoothTransport transport, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        return transport == BluetoothTransport.Classic ? Classic : Le;
    }

    public async Task<BluetoothAdapterInfo> ReadAdapterAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        if (Hold is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken);
        }

        return Adapter;
    }

    public static NetTable<BluetoothRecord> Failed(UnavailableReason reason) => NetTable.Failed<BluetoothRecord>(reason);
}
