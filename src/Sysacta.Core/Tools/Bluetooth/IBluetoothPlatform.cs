using Sysacta.Core.Tools.Network;
using Sysacta.Core.Tools.SystemMonitoring;

namespace Sysacta.Core.Tools.Bluetooth;

/// <summary>The OS enumeration a device record came from. Part of the canonical id: the same machine seen over both is two devices.</summary>
public enum BluetoothTransport
{
    /// <summary>Bluetooth Classic (BR/EDR) association endpoint.</summary>
    Classic,
    /// <summary>Bluetooth Low Energy association endpoint.</summary>
    Le,
}

/// <summary>
/// One association endpoint (AEP) as returned by the paired-device enumeration. Raw values; Core validates and interprets
/// them. <paramref name="OsId"/> is DeviceInformation.Id: it never leaves the Windows adapter and Core except as a hash.
/// Null booleans mean the property was missing or not a boolean.
/// </summary>
/// <param name="ProtocolId">System.Devices.Aep.ProtocolId (the protocol the endpoint was discovered over).</param>
/// <param name="IsPaired">System.Devices.Aep.IsPaired.</param>
/// <param name="IsPresent">System.Devices.Aep.IsPresent ("live and discovered"; a paired device is cached even when absent).</param>
/// <param name="IsConnected">System.Devices.Aep.IsConnected ("currently connected to the system"; not per profile).</param>
/// <param name="Name">DeviceInformation.Name (untrusted; may be set by the remote device).</param>
public sealed record BluetoothRecord(string? OsId, Guid? ProtocolId, bool? IsPaired, bool? IsPresent, bool? IsConnected, string? Name);

public enum BluetoothAdapterPresence
{
    Present,
    /// <summary>Windows reported no default Bluetooth adapter.</summary>
    Absent,
    /// <summary>The adapter could not be read (failure or timeout); presence is not asserted.</summary>
    Unknown,
}

/// <summary>Windows.Devices.Radios.RadioState of the default adapter's radio, as observed (never changed by Sysacta).</summary>
public enum BluetoothRadioState
{
    On,
    Off,
    /// <summary>Disabled by a hardware switch, airplane-mode policy or similar.</summary>
    Disabled,
    Unknown,
}

public sealed record BluetoothAdapterInfo(BluetoothAdapterPresence Presence, BluetoothRadioState Radio);

/// <summary>
/// OS adapter for the Bluetooth tools. Read-only by construction: it only enumerates already-paired association endpoints
/// with the official paired-state selectors and reads the default adapter's radio state. There is no method that opens a
/// device object (FromIdAsync), connects, discovers services, pairs, unpairs, scans, or changes the radio — the read tools
/// cannot request any of that. What Windows does internally to answer the paired-state enumeration is not verified on
/// hardware (docs/phase-2c-progress.md). Implementations bound every call by their own budget and do not throw except
/// <see cref="OperationCanceledException"/> for <paramref name="cancellationToken"/>.
/// </summary>
public interface IBluetoothPlatform
{
    /// <summary>
    /// Paired endpoints of one transport. Problem is <see cref="UnavailableReason.Truncated"/> (rows up to the internal limit),
    /// <see cref="UnavailableReason.Timeout"/>, <see cref="UnavailableReason.PermissionDenied"/> or <see cref="UnavailableReason.Unavailable"/> (no rows).
    /// </summary>
    Task<NetTable<BluetoothRecord>> ReadPairedAsync(BluetoothTransport transport, CancellationToken cancellationToken);

    /// <summary>The default adapter and its radio state, or Unknown values when they cannot be read.</summary>
    Task<BluetoothAdapterInfo> ReadAdapterAsync(CancellationToken cancellationToken);
}
