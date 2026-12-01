using Sysacta.Core.Tools.Bluetooth;
using Sysacta.Windows.Bluetooth;

namespace Sysacta.Windows.Tests;

/// <summary>
/// Read-only checks on the machine running the tests (often without any Bluetooth adapter). Only the paired-state
/// enumeration and the radio state are read: nothing is scanned, connected, disconnected, paired or switched, with or
/// without SYSACTA_HARDWARE_TESTS.
/// </summary>
public class WindowsBluetoothTests
{
    [Fact]
    public async Task Paired_devices_and_the_adapter_are_read_within_the_budget_without_throwing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var platform = new WindowsBluetooth();
        var started = DateTime.UtcNow;
        var o = await BluetoothDevices.ObserveAsync(platform, new byte[BluetoothDevices.IdKeyLength], TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.All(o.Devices, d => Assert.Matches("^bt-[0-9a-f]{32}$", d.Id));
        Assert.Equal(o.Devices.Count, o.Devices.Select(d => d.Id).Distinct().Count());
        if (o.Adapter.Presence == BluetoothAdapterPresence.Absent)
        {
            // No adapter (typical CI runner): a safe empty or failed read, never a device that cannot exist.
            Assert.Equal(BluetoothRadioState.Unknown, o.Adapter.Radio);
        }

        // The same machine read twice gives the same ids (the id is derived from the OS endpoint id only).
        var again = await BluetoothDevices.ObserveAsync(platform, new byte[BluetoothDevices.IdKeyLength], TimeProvider.System, TestContext.Current.CancellationToken);
        if (o.Complete && again.Complete)
        {
            Assert.Equal(o.Devices.Select(d => d.Id), again.Devices.Select(d => d.Id));
        }
    }
}
