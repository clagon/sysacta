using System.Text.Json.Nodes;
using Sysacta.App.ViewModels;
using Sysacta.Core.Tools;
using Sysacta.Core.Tools.Display;

namespace Sysacta.App.Tests;

/// <summary>Phase 1C-2: the local recovery of a display mode change and the enabling of the cautious display tools.</summary>
public class DisplayRecoveryUiTests
{
    internal static readonly DisplayModeRecord Record = new(
        "display-b", "DELL P2314H", new DisplayMode(1920, 1080, 60, 32, false, 0, 0), new DisplayMode(1280, 720, 60, 32, false, 0, 0));

    [Fact]
    public void The_pending_restore_names_the_display_and_both_modes()
    {
        var recovery = new DisplayModeRecovery();
        Assert.Null(DisplayModeRestoreText.Pending(recovery));

        recovery.Replace(Record);

        Assert.Equal("DELL P2314H: 1280×720 60 Hz → 1920×1080 60 Hz", DisplayModeRestoreText.Pending(recovery));
    }

    [Theory]
    [InlineData(ToolStatus.Success, true, null, "表示モードを元に戻しました")]
    [InlineData(ToolStatus.Partial, false, "VERIFICATION_FAILED", "ほかのディスプレイも変わりました")]
    [InlineData(ToolStatus.Unknown, false, "TIMEOUT", "確認できませんでした")]
    [InlineData(ToolStatus.Error, false, "TARGET_CHANGED", "元に戻せませんでした")]
    [InlineData(ToolStatus.Error, false, "SOMETHING_NEW", "元に戻せませんでした")]
    public void Restore_results_are_shown_in_fixed_japanese_text(ToolStatus status, bool ok, string? code, string title)
    {
        const string ToolMessage = "SYNTHETIC tool message";
        var result = new ToolResult
        {
            Status = status,
            Data = new JsonObject { ["changed"] = true },
            Error = code is null ? null : new ToolError(code, ToolMessage, false),
        };

        var (shownOk, shownTitle, message) = DisplayModeRestoreText.Describe(result);

        Assert.Equal(ok, shownOk);
        Assert.Contains(title, shownTitle, StringComparison.Ordinal);
        Assert.DoesNotContain(ToolMessage, shownTitle + message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enable_all_never_enables_tools_that_are_off_by_default()
    {
        var tools = new ToolsViewModel(null!);
        var on = new ToolItem(tools, new DisplaySetBrightnessTool(null!, null!), enabled: true);
        var modes = new ToolItem(tools, new DisplaySetModeTool(null!, null!, null!), enabled: false);
        var power = new ToolItem(tools, new DisplaySetPowerTool(null!, null!), enabled: false);
        var input = new ToolItem(tools, new DisplaySetInputTool(null!, null!), enabled: false);
        var group = new ToolCategoryGroup("ディスプレイ", [on, modes, power, input]);

        group.EnableAllCommand.Execute(null);

        Assert.True(on.IsEnabled);
        Assert.All([modes, power, input], i => Assert.False(i.IsEnabled));
        Assert.All([modes, power, input], i => Assert.True(i.HasCaution));
        Assert.False(on.HasCaution);
    }

    [Fact]
    public void Tools_that_are_not_offered_are_never_enabled_or_granted_from_the_console_but_can_be_turned_off()
    {
        // S3-002. Switches, the bulk action and the client switch all refuse; a value left by an older version can be removed.
        var tools = new ToolsViewModel(null!);
        var change = new ToolItem(tools, new Sysacta.Core.Tools.Network.NetworkSetAdapterEnabledTool(null!, null!, null!), enabled: false);
        new ToolCategoryGroup("ネットワーク", [change]).EnableAllCommand.Execute(null);
        Assert.False(change.IsEnabled);
        change.IsEnabled = true;
        Assert.False(change.IsEnabled);
        Assert.False(change.IsOffered);
        Assert.Contains("提供していません", change.AvailabilityText, StringComparison.Ordinal);

        var clients = new ClientsViewModel(null!);
        var refused = new PermissionItem(clients, "c1", "bluetooth_connect", "Connect", globallyEnabled: false, allowed: false, offered: false);
        Assert.False(refused.CanChange);
        refused.IsAllowed = true;
        Assert.False(refused.IsAllowed);
        Assert.Contains("提供していない", refused.Note, StringComparison.Ordinal);

        var legacy = new PermissionItem(clients, "c1", "bluetooth_connect", "Connect", globallyEnabled: false, allowed: true, offered: false);
        Assert.True(legacy.CanChange); // revoking is always possible
    }

    private sealed class CountingWriter(ToolAvailability availability) : Sysacta.Core.Tools.Audio.IAudioDefaultEndpointWriter
    {
        public int Checks;

        public ToolAvailability GetAvailability()
        {
            Checks++;
            return availability;
        }

        public Sysacta.Core.Tools.Audio.IAudioDefaultEndpointChange Open() => throw new InvalidOperationException();
    }

    [Fact]
    public void A_disabled_experimental_tool_is_shown_unchecked_without_a_capability_check_and_can_always_be_enabled_or_disabled()
    {
        // S3-005
        var tools = new ToolsViewModel(null!);
        var writer = new CountingWriter(ToolAvailability.Unavailable(ErrorCodes.NotSupported, "no"));
        var tool = new Sysacta.Core.Tools.Audio.AudioSetDefaultDeviceTool(null!, null!, writer);

        var disabled = new ToolItem(tools, tool, enabled: false);
        new ToolCategoryGroup("オーディオ", [disabled]).EnableAllCommand.Execute(null);
        Assert.Equal(0, writer.Checks);
        Assert.True(disabled.IsCapabilityUnchecked);
        Assert.False(disabled.IsEnabled); // never enabled in bulk
        Assert.True(disabled.CanToggle);
        Assert.False(disabled.CanTest);
        Assert.Contains("まだ確認していません", disabled.AvailabilityText, StringComparison.Ordinal);

        // Enabled: checked; unavailable, but it can still be turned off.
        var enabled = new ToolItem(tools, tool, enabled: true);
        Assert.Equal(1, writer.Checks);
        Assert.False(enabled.IsCapabilityUnchecked);
        Assert.False(enabled.IsAvailable);
        Assert.True(enabled.CanToggle);
    }

    [Fact]
    public void Enable_all_in_power_enables_only_reads_and_lock_and_every_power_change_has_a_caution()
    {
        var tools = new ToolsViewModel(null!);
        Sysacta.Core.Tools.Power.IPower power = null!; // availability checks catch the failure and stay available
        var items = new[]
        {
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerGetStateTool(power), enabled: false),
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerListPlansTool(power), enabled: false),
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerLockTool(power), enabled: false),
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerSetPlanTool(power), enabled: false),
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerSleepTool(power), enabled: false),
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerShutdownTool(power), enabled: false),
            new ToolItem(tools, new Sysacta.Core.Tools.Power.PowerRestartTool(power), enabled: false),
        };

        new ToolCategoryGroup("電源", items).EnableAllCommand.Execute(null);

        Assert.Equal(["power_get_state", "power_list_plans", "power_lock"], items.Where(i => i.IsEnabled).Select(i => i.Name));
        Assert.All(items.Skip(2), i => Assert.True(i.HasCaution));
        Assert.All(items, i => Assert.False(i.CanTest && !i.Name.Contains("_get_", StringComparison.Ordinal) && !i.Name.Contains("_list_", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_notification_test_button_says_that_it_sends_and_uses_fixed_valid_text()
    {
        var item = new ToolItem(new ToolsViewModel(null!), new Sysacta.Core.Tools.Notification.NotificationSendTool(new AvailableNotifications(), TimeProvider.System), enabled: true);

        Assert.True(item.CanTest);
        Assert.Equal("テスト通知を送る", item.TestLabel);
        Assert.Contains("実際に", item.TestToolTip, StringComparison.Ordinal);
        Assert.True(item.HasCaution);
        var args = item.TestArguments!.Value;
        Assert.True(Sysacta.Core.Tools.Notification.NotificationTextAttribute.IsAllowed(args.GetProperty("title").GetString()!, multiline: false));
        Assert.True(Sysacta.Core.Tools.Notification.NotificationTextAttribute.IsAllowed(args.GetProperty("body").GetString()!, multiline: true));

        item.ApplyAvailability(ToolAvailability.Unavailable(ErrorCodes.NotSupported, "Notification registration failed when Sysacta started."));
        Assert.False(item.CanTest);
        Assert.False(item.IsAvailable);
        Assert.StartsWith("通知を登録できないため", item.AvailabilityText, StringComparison.Ordinal);
    }

    private sealed class AvailableNotifications : Sysacta.Core.Tools.Notification.IDesktopNotifications
    {
        public ToolAvailability GetAvailability() => ToolAvailability.Available;
        public Action Prepare(string title, string body) => throw new InvalidOperationException("No notification is sent in tests.");
    }

    [Fact]
    public void Release_results_are_described_without_tool_messages()
    {
        static ToolResult Ok(string value) => new() { Status = ToolStatus.Success, Data = new JsonObject { ["result"] = value } };
        Assert.Equal((true, "状態変更を再開しました"), Short(PowerGateText.DescribeRelease(Ok("released"))));
        Assert.Equal((true, "解除は不要です"), Short(PowerGateText.DescribeRelease(Ok("not_held"))));
        var busy = PowerGateText.DescribeRelease(ToolResult.Fail(ErrorCodes.Busy, "The power transition is still running."));
        Assert.False(busy.Ok);
        Assert.Contains("まだ終わっていません", busy.Message, StringComparison.Ordinal);
        var changed = PowerGateText.DescribeRelease(ToolResult.Fail(ErrorCodes.TargetChanged, "Another power transition replaced the confirmed one."));
        Assert.False(changed.Ok);
        Assert.Contains("別の電源操作", changed.Message, StringComparison.Ordinal);
        var other = PowerGateText.DescribeRelease(ToolResult.Fail(ErrorCodes.InternalError, "secret detail"));
        Assert.DoesNotContain("まだ終わっていません", other.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", other.Title + other.Message, StringComparison.Ordinal);

        static (bool, string) Short((bool Ok, string Title, string Message) d) => (d.Ok, d.Title);
    }
}
