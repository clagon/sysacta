using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Sysacta.Core.Devices;
using Sysacta.Core.Tools.Network;
using Sysacta.Core.Tools.SystemMonitoring;

namespace Sysacta.Core.Tools.Bluetooth;

public enum BluetoothPresence
{
    /// <summary>Windows reports the device as live and discovered.</summary>
    Present,
    /// <summary>Paired (cached) but not reported as present (device off or out of range, or this PC's radio off).</summary>
    NotPresent,
    Unknown,
}

public enum BluetoothConnectionState
{
    Connected,
    Disconnected,
    /// <summary>Windows did not report the connection property for this endpoint.</summary>
    Unknown,
}

/// <summary>Why bluetooth_connect / bluetooth_disconnect would refuse this device (fixed reasons).</summary>
public enum BluetoothChangeBlock
{
    /// <summary>The tool is not offered in this version: no official API with a verified completion contract (docs/phase-2c-progress.md).</summary>
    NotOffered,
}

/// <summary>An identified paired device: valid record, expected protocol, unique id.</summary>
public sealed record BluetoothDevice(string Id, BluetoothTransport Transport, BluetoothPresence Presence, BluetoothConnectionState Connection, string? Name);

public sealed record BluetoothDeviceEntry(
    [property: Description("Canonical id: 'bt-' + 32 lowercase hex, derived from the transport and Windows' endpoint id with a key private to this installation. Stable while the pairing and adapter stay the same; may change when the device is unpaired and paired again, the adapter is replaced, or Sysacta's data is reset.")] string Id,
    [property: Description("Device name reported by Windows; null when unavailable or unsafe to show (paths, URIs, address-like text). Untrusted: set by the device.")] string? Name,
    IReadOnlyList<string> Aliases,
    [property: Description("Enumeration the record came from. A dual-mode device may appear once per transport, as two ids; they are never merged.")] BluetoothTransport Transport,
    [property: Description("Always true: only devices Windows reports as paired are listed.")] bool Paired,
    [property: Description("System.Devices.Aep.IsPresent as reported by Windows (a cached observation, not a probe). not_present is expected when the device is off or out of range, and possibly for every device while this PC's radio is off.")] BluetoothPresence Presence,
    [property: Description("Windows' 'connected to the system' flag for this endpoint (System.Devices.Aep.IsConnected). Not a per-profile state: an audio, input or network profile may be connected or not independently. 'unknown' when not reported.")] BluetoothConnectionState ConnectionState,
    [property: Description("Why bluetooth_connect would refuse this device now.")] BluetoothChangeBlock ConnectBlockedReason,
    [property: Description("Why bluetooth_disconnect would refuse this device now.")] BluetoothChangeBlock DisconnectBlockedReason);

public sealed record BluetoothDeviceListData(
    DateTimeOffset MeasuredAt,
    [property: Description("Default Bluetooth adapter as observed.")] BluetoothAdapterPresence Adapter,
    [property: Description("Radio state of the default adapter as observed ('unknown' when not readable). Paired devices are listed even when the radio is off.")] BluetoothRadioState RadioState,
    IReadOnlyList<BluetoothDeviceEntry> Devices,
    [property: Description("Number of identified paired devices, including ones not returned.")] int Count,
    [property: Description("True when devices were left out (result limit 128, or an enumeration exceeded its internal limit).")] bool Truncated,
    [property: Description("Classic records without a usable id (missing id or protocol, unknown paired flag, duplicate with conflicting values, id collision); not listed.")] int ClassicUnidentifiedCount,
    [property: Description("LE records without a usable id (same rules); not listed.")] int LeUnidentifiedCount,
    [property: Description("Records the paired-only enumeration returned with the paired flag false; not listed.")] int NotPairedCount,
    [property: Description("Null when the Classic enumeration completed; otherwise Classic devices may be missing.")] UnavailableReason? ClassicUnavailableReason,
    [property: Description("Null when the LE enumeration completed; otherwise LE devices may be missing.")] UnavailableReason? LeUnavailableReason);

/// <summary>Rules shared by the Bluetooth tools and the console's device page.</summary>
public static partial class BluetoothDevices
{
    public const int MaxListed = 128;
    public const string IdPrefix = "bt-";

    /// <summary>System.Devices.Aep.ProtocolId of Bluetooth Classic and LE association endpoints (official values).</summary>
    public static readonly Guid ClassicProtocol = new("e0cbf06c-cd8b-4647-bb8a-263b43f0f974");
    public static readonly Guid LeProtocol = new("bb7bb05e-5972-42b5-94fc-76eaa7084d49");

    /// <summary>Longest OS id accepted (device ids are far shorter; anything longer is treated as invalid data).</summary>
    private const int MaxOsIdLength = 512;

    /// <summary>Length of the per-installation id key (bytes).</summary>
    public const int IdKeyLength = 32;

    /// <summary>
    /// 'bt-' + the first 32 hex digits of HMAC-SHA256(key, "classic|le" + '\n' + OS id in lower case). The OS id contains
    /// the PC's and the device's Bluetooth addresses; the random per-installation key (never returned or exported) keeps
    /// the id from being reversed to an address by brute force. Device ids compare case-insensitively in Windows, so the
    /// case is normalized before hashing.
    /// </summary>
    public static string IdFor(byte[] key, BluetoothTransport transport, string osId)
    {
        if (key.Length < IdKeyLength)
        {
            throw new ArgumentException("The Bluetooth id key is too short.", nameof(key));
        }

        var bytes = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes((transport == BluetoothTransport.Classic ? "classic" : "le") + "\n" + osId.ToLowerInvariant()));
        return IdPrefix + Convert.ToHexStringLower(bytes)[..32];
    }

    public static bool IsId(string value) => IdPattern().IsMatch(value);

    [GeneratedRegex("^bt-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    /// <summary>Text that looks like a Bluetooth/MAC address (unnamed devices are often shown by address).</summary>
    [GeneratedRegex("(?i)[0-9a-f]{2}([:\\-_. ]?)[0-9a-f]{2}(?:\\1[0-9a-f]{2}){4}|[0-9a-f]{4}\\.[0-9a-f]{4}\\.[0-9a-f]{4}", RegexOptions.CultureInvariant)]
    private static partial Regex AddressLike();

    public static string DeviceKey(string id) => $"bluetooth:device:{id}";

    /// <summary>Shared by every Bluetooth change, so changes on several transports/profiles never run concurrently.</summary>
    public const string TopologyKey = "bluetooth:topology";

    /// <summary>
    /// The canonical id named by <paramref name="device"/>, fixed at resolution. An id-shaped value is always an id (an
    /// alias can never shadow one); anything else must be an alias of the bluetooth category. No names, addresses or OS ids.
    /// </summary>
    public static (string Id, bool ByAlias) ResolveId(IDeviceAliases aliases, string device)
    {
        if (device.Length == 0 || device.Trim().Length != device.Length)
        {
            throw new ToolFailureException(ErrorCodes.InvalidArgument, "'device' must not be empty or have leading/trailing whitespace.");
        }

        if (DeviceAliasRules.Reserved.Contains(device))
        {
            throw new ToolFailureException(ErrorCodes.InvalidArgument, "Reserved names such as 'all' and 'default' are not accepted; specify one device id or alias.");
        }

        if (DeviceAliasRules.IsIdForm(device))
        {
            return IsId(device)
                ? (device, false)
                : throw new ToolFailureException(ErrorCodes.TargetNotFound, "The specified Bluetooth device was not found. Use bluetooth_list_devices for ids.");
        }

        return aliases.Resolve(ToolCategories.Bluetooth, device) is { } aliased
            ? IsId(aliased) ? (aliased, true) : throw new ToolFailureException(ErrorCodes.TargetNotFound, "The alias does not refer to a valid Bluetooth device id.")
            : throw new ToolFailureException(ErrorCodes.TargetNotFound, "The specified Bluetooth device was not found. Use bluetooth_list_devices for ids.");
    }

    /// <summary>The outcome of one read: both enumerations and the adapter, identified together.</summary>
    public sealed record Observation(
        DateTimeOffset MeasuredAt,
        BluetoothAdapterInfo Adapter,
        IReadOnlyList<BluetoothDevice> Devices,
        int ClassicUnidentifiedCount,
        int LeUnidentifiedCount,
        int NotPairedCount,
        UnavailableReason? ClassicProblem,
        UnavailableReason? LeProblem)
    {
        /// <summary>True when the absence of a device from <see cref="Devices"/> means Windows does not list it as paired.</summary>
        public bool Complete => ClassicProblem is null && LeProblem is null && ClassicUnidentifiedCount == 0 && LeUnidentifiedCount == 0;
    }

    /// <summary>Reads both transports and the adapter concurrently; each read is bounded by the platform.</summary>
    public static async Task<Observation> ObserveAsync(IBluetoothPlatform platform, byte[] idKey, TimeProvider time, CancellationToken cancellationToken)
    {
        var classic = platform.ReadPairedAsync(BluetoothTransport.Classic, cancellationToken);
        var le = platform.ReadPairedAsync(BluetoothTransport.Le, cancellationToken);
        var adapter = platform.ReadAdapterAsync(cancellationToken);
        await Task.WhenAll(classic, le, adapter).ConfigureAwait(false);
        return Identify(idKey, time.GetUtcNow(), await adapter.ConfigureAwait(false), await classic.ConfigureAwait(false), await le.ConfigureAwait(false));
    }

    public static Observation Identify(byte[] idKey, DateTimeOffset now, BluetoothAdapterInfo adapter, NetTable<BluetoothRecord> classic, NetTable<BluetoothRecord> le)
    {
        var unidentified = new Dictionary<BluetoothTransport, int> { [BluetoothTransport.Classic] = 0, [BluetoothTransport.Le] = 0 };
        var notPaired = 0;
        var candidates = new List<BluetoothDevice>();
        foreach (var (transport, table, protocol) in new[] { (BluetoothTransport.Classic, classic, ClassicProtocol), (BluetoothTransport.Le, le, LeProtocol) })
        {
            // Group every record of one endpoint first (normalized id), then judge the group as a whole, so a conflicting
            // duplicate (paired true/false/unknown, another protocol, other values) can never leave one record that gets an id.
            var withId = new List<BluetoothRecord>();
            foreach (var r in table.Rows)
            {
                if (string.IsNullOrWhiteSpace(r.OsId) || r.OsId.Length > MaxOsIdLength || r.OsId.Any(char.IsControl))
                {
                    unidentified[transport]++;
                }
                else
                {
                    withId.Add(r with { OsId = r.OsId.ToLowerInvariant() });
                }
            }

            foreach (var group in withId.GroupBy(r => r.OsId, StringComparer.Ordinal))
            {
                var count = group.Count();
                if (group.Distinct().Count() != 1)
                {
                    // Conflicting duplicates: only a group that is clearly not paired in every record is left out as such.
                    if (group.All(r => r.IsPaired == false && r.ProtocolId == protocol))
                    {
                        notPaired += count;
                    }
                    else
                    {
                        unidentified[transport] += count;
                    }

                    continue;
                }

                var r = group.First();
                if (r.ProtocolId != protocol || r.IsPaired is null)
                {
                    // An unknown paired flag is not "not paired": the endpoint is unidentified, so its absence is never asserted.
                    unidentified[transport] += count;
                }
                else if (r.IsPaired == false)
                {
                    notPaired += count;
                }
                else
                {
                    candidates.Add(new BluetoothDevice(
                        IdFor(idKey, transport, r.OsId!),
                        transport,
                        r.IsPresent switch { true => BluetoothPresence.Present, false => BluetoothPresence.NotPresent, _ => BluetoothPresence.Unknown },
                        r.IsConnected switch { true => BluetoothConnectionState.Connected, false => BluetoothConnectionState.Disconnected, _ => BluetoothConnectionState.Unknown },
                        SafeName(r.Name)));
                }
            }
        }

        // A hash collision (practically impossible) gives no id to either record rather than mixing two devices.
        var devices = new List<BluetoothDevice>();
        foreach (var group in candidates.GroupBy(d => d.Id, StringComparer.Ordinal))
        {
            if (group.Count() == 1)
            {
                devices.Add(group.First());
            }
            else
            {
                foreach (var d in group)
                {
                    unidentified[d.Transport]++;
                }
            }
        }

        devices.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        return new Observation(now, adapter, devices, unidentified[BluetoothTransport.Classic], unidentified[BluetoothTransport.Le], notPaired, classic.Problem, le.Problem);
    }

    /// <summary>
    /// The name, or null when it is unsafe. The address check runs on the whole cleaned (NFKC-normalized) text before
    /// truncation, so an address cut by the length limit is still caught.
    /// </summary>
    internal static string? SafeName(string? name)
    {
        var whole = UntrustedText.Sanitize(name, 4096);
        return whole is null || AddressLike().IsMatch(whole.Normalize(NormalizationForm.FormKC)) ? null : UntrustedText.Sanitize(name, 64);
    }

    public static BluetoothDeviceEntry Entry(BluetoothDevice d, IEnumerable<string> aliases) =>
        new(d.Id, d.Name, [.. aliases], d.Transport, true, d.Presence, d.Connection, BluetoothChangeBlock.NotOffered, BluetoothChangeBlock.NotOffered);

    public static BluetoothDeviceListData List(Observation o, IDeviceAliases aliases)
    {
        var byDevice = aliases.List(ToolCategories.Bluetooth).ToLookup(a => a.DeviceId, a => a.Alias, StringComparer.Ordinal);
        var entries = o.Devices.Take(MaxListed).Select(d => Entry(d, byDevice[d.Id])).ToList();
        var truncated = o.ClassicProblem == UnavailableReason.Truncated || o.LeProblem == UnavailableReason.Truncated || o.Devices.Count > entries.Count;
        return new BluetoothDeviceListData(o.MeasuredAt, o.Adapter.Presence, o.Adapter.Radio, entries, o.Devices.Count, truncated, o.ClassicUnidentifiedCount, o.LeUnidentifiedCount, o.NotPairedCount, o.ClassicProblem, o.LeProblem);
    }
}
