using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sysacta.Core.Security;
using Sysacta.Core.Tools;
using Wpf.Ui.Controls;

namespace Sysacta.App.ViewModels;

public sealed partial class ToolsViewModel(SysactaRuntime runtime) : PageViewModel
{
    private static readonly JsonSerializerOptions IndentedJson = new(ToolJson.Options) { WriteIndented = true };

    public ObservableCollection<ToolCategoryGroup> Categories { get; } = [];

    /// <summary>
    /// Builds the list once and afterwards only updates switches in place, so a save that is still running is neither
    /// overwritten by a stale read nor detached from the switch shown (each switch keeps a single saver).
    /// </summary>
    public override async Task RefreshAsync()
    {
        var states = await Task.Run(() => runtime.Registry.All.ToDictionary(
            t => t.Name,
            t =>
            {
                var enabled = runtime.Access.IsToolEnabled(t.Name);
                return (Enabled: enabled, Availability: AvailabilityFor(t, enabled));
            }));
        if (Categories.Count > 0)
        {
            foreach (var item in Categories.SelectMany(c => c.Items))
            {
                var state = states[item.Name];
                item.ApplyStoredValue(state.Enabled);
                item.ApplyAvailability(state.Availability);
            }

            return;
        }

        foreach (var group in runtime.Registry.All.GroupBy(t => t.Descriptor.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var items = group.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t =>
            {
                var state = states[t.Name];
                return new ToolItem(this, t, state.Enabled, state.Availability);
            });
            Categories.Add(new ToolCategoryGroup(CategoryLabel(group.Key), [.. items]));
        }
    }

    /// <summary>
    /// The capability of a disabled experimental tool is not checked (S3-005): the check may load an undocumented API.
    /// Null means "not checked"; enabling the tool saves first and the refresh that follows checks it off the UI thread.
    /// </summary>
    internal static ToolAvailability? AvailabilityFor(SysactaTool tool, bool enabled) =>
        tool.Descriptor.DefaultPolicy == DefaultPolicy.Experimental && !enabled ? null : tool.GetAvailability();

    internal Task<bool> SetEnabledAsync(ToolItem item, bool enabled) => RunAsync(async () =>
    {
        await Task.Run(() => runtime.Access.SetToolEnabled(item.Name, enabled));
        Notify(InfoBarSeverity.Success, enabled ? $"{item.Name} を有効にしました" : $"{item.Name} を無効にしました", "すべてのクライアントに即時に反映されます。");
    });

    /// <summary>Runs a read-only tool, or sends the fixed test notification, through the same executor as MCP (validated, globally authorized and audited).</summary>
    internal async Task TestAsync(ToolItem item)
    {
        await RunAsync(async () =>
        {
            // The executor starts with synchronous SQLite reads (authorization) and audit writes: keep them off the UI thread.
            var result = await Task.Run(() => runtime.Executor.ExecuteAsync(Caller.LocalConsole, item.Name, item.TestArguments, CancellationToken.None));
            item.TestResult = JsonSerializer.Serialize(result, IndentedJson);
            item.HasTestResult = true;
        });
    }

    private static string CategoryLabel(string category) => category switch
    {
        ToolCategories.Audio => "オーディオ",
        ToolCategories.Display => "ディスプレイ",
        ToolCategories.Media => "メディア",
        ToolCategories.Power => "電源",
        ToolCategories.System => "システム",
        ToolCategories.Apps => "アプリ・プロセス",
        ToolCategories.Network => "ネットワーク",
        ToolCategories.Bluetooth => "Bluetooth",
        ToolCategories.Notification => "通知",
        _ => category,
    };
}

public sealed partial class ToolCategoryGroup(string name, IReadOnlyList<ToolItem> items) : ObservableObject
{
    public string Name { get; } = name;

    public IReadOnlyList<ToolItem> Items { get; } = items;

    // Setting IsEnabled saves through each item's LatestValueSaver. Tools that are off by default (screen loss, lost
    // connection) and experimental tools are only ever enabled one by one.
    [RelayCommand]
    private void EnableAll()
    {
        foreach (var item in Items.Where(i => i.IsOffered && i.IsAvailable && !i.IsExperimental && !i.IsOffByDefault))
        {
            item.IsEnabled = true;
        }
    }

    [RelayCommand]
    private void DisableAll()
    {
        foreach (var item in Items)
        {
            item.IsEnabled = false;
        }
    }
}

public sealed partial class ToolItem : ObservableObject
{
    private readonly ToolsViewModel _owner;
    private readonly LatestValueSaver<bool> _saver;
    private readonly bool _readOnly;
    /// <summary>The console test has no argument input, so tools with a required argument need fixed ones.</summary>
    private readonly bool _needsArguments;

    public ToolItem(ToolsViewModel owner, SysactaTool tool, bool enabled)
        : this(owner, tool, enabled, ToolsViewModel.AvailabilityFor(tool, enabled))
    {
    }

    /// <param name="availability">Null when the capability was deliberately not checked (disabled experimental tool).</param>
    public ToolItem(ToolsViewModel owner, SysactaTool tool, bool enabled, ToolAvailability? availability)
    {
        _owner = owner;
        _isEnabled = enabled;
        _readOnly = tool.Descriptor.ReadOnly;
        _needsArguments = tool.InputSchema.TryGetProperty("required", out var required) && required.GetArrayLength() > 0;
        _saver = new LatestValueSaver<bool>(() => IsEnabled, value => owner.SetEnabledAsync(this, value), owner.RefreshAsync);
        Name = tool.Name;
        Title = tool.Descriptor.Title;
        Description = tool.Descriptor.Description;
        IsExperimental = tool.Descriptor.DefaultPolicy == DefaultPolicy.Experimental;
        IsOffByDefault = tool.Descriptor.DefaultPolicy == DefaultPolicy.Off;
        IsOffered = tool.Descriptor.Offered;
        Caution = CautionFor(tool.Name);
        if (tool.Name == "notification_send")
        {
            // The only state-changing console test: fixed harmless text, and the button says that it really sends.
            TestArguments = JsonSerializer.SerializeToElement(new { title = "Sysacta テスト通知", body = "管理画面から送ったテスト通知です。" });
            TestLabel = "テスト通知を送る";
            TestToolTip = "実際に Windows の通知を 1 件送ります (監査ログに記録されます)";
        }
        PolicyLabel = tool.Descriptor.DefaultPolicy switch
        {
            DefaultPolicy.On => tool.Descriptor.ReadOnly ? "既定で有効・読み取り" : "既定で有効・状態変更",
            DefaultPolicy.Off => "既定で無効・注意が必要な操作",
            _ => "実験的・非公開APIを使用",
        };
        ApplyAvailability(availability);
    }

    public JsonElement? TestArguments { get; }
    public string TestLabel { get; } = "動作確認";
    public string TestToolTip { get; } = "読み取り専用ツールを管理コンソールから実行します (監査ログに記録されます)";

    public string Name { get; }
    public string Title { get; }
    public string Description { get; }
    public string PolicyLabel { get; }
    public bool IsExperimental { get; }
    public bool IsOffByDefault { get; }

    /// <summary>False for a tool this version does not offer: it can be disabled but never enabled (S3-002).</summary>
    public bool IsOffered { get; }

    /// <summary>What the local user must be able to do before enabling the tool (physical recovery), or "".</summary>
    public string Caution { get; }

    public bool HasCaution => Caution.Length > 0;

    private static string CautionFor(string tool) => tool switch
    {
        "display_set_mode" => "注意: 画面が映らなくなることがあります。対象はプライマリ以外のディスプレイだけです。元に戻すには、トレイメニューまたはデバイス画面の「元に戻す」を使います（Sysacta の起動中の直近 1 件のみ）。Windows の設定には保存されないため、サインアウトでも元に戻ります。",
        "display_set_power" => "注意: オフにしたモニターは DDC/CI に応答しなくなったり Windows から消えたりして、Sysacta からはオンに戻せないことがあります。モニターの電源ボタンで戻せることを確認してから有効にしてください。すべての画面をオフにすると、物理操作でしか戻せません。",
        "display_set_input" => "注意: 切り替え先に信号がないと画面が映らず、Sysacta から戻せないことがあります。モニターのメニュー（OSD）で入力を戻せることを確認してから有効にしてください。入力名は MCCS の定義で、本体の端子表示と一致しないことがあります。",
        "notification_send" => "注意: 通知の内容は Windows の通知センターに残り、ロック画面や画面共有中の画面に表示されることがあります。保持・同期・表示は Windows の設定に従います。",
        "power_set_plan" => "注意: 電源プランの変更は Windows に保存され、再起動後も残ります。性能・消費電力・自動スリープまでの時間が変わります。元に戻すには、Windows の設定または MCP から元のプランを指定し直します。",
        "power_lock" => "注意: Windows がロックされ、PC の前で使うにはサインインし直す必要があります。MCP の権限は変わりません。",
        "power_sleep" => "注意: PC がスリープし、MCP の接続が切れます。復帰には PC の前での操作やウェイク設定が必要で、Sysacta からは起こせません。未保存の作業は保存してから有効にしてください。",
        "power_shutdown" => "注意: PC が停止し、MCP の接続が切れます。電源を入れ直すには PC の前での操作が必要です。保存していない作業があるアプリは停止を止めることがあります。",
        "power_restart" => "注意: PC が再起動し、MCP の接続が切れます。Sysacta はサインイン時の自動起動が有効な場合だけ再開します。保存していない作業があるアプリは再起動を止めることがあります。",
        "app_launch" => "注意: 「アプリ」画面で登録し、起動を許可したアプリだけが、承認した実行ファイルと固定引数で起動されます。登録したアプリ自体ができること（開いたファイルの操作など）は制限できません。Sysacta を管理者として実行している間は使えません。",
        "app_close" => "注意: アプリのウィンドウに通常の「閉じる」要求を送ります。保存確認が表示されることがあり、ダイアログは自動操作しません。対象は、Sysacta が app_launch で起動したアプリ(起動後に Sysacta を再起動したり再承認したりしていないもの)で、プロセスとウィンドウが 1 つずつの場合だけです。自分で起動したアプリは閉じません。",
        "process_terminate" => "注意: 強制終了です。対象プロセスの保存していないデータは失われます。対象は、Sysacta が app_launch で起動したアプリのプロセス(起動後に Sysacta を再起動したり再承認したりしていないもの)だけです。自分で起動したアプリ、子プロセス、他のアプリ、保護されたプロセスは終了しません。",
        _ => "",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _isAvailable;

    /// <summary>True while the capability of a disabled experimental tool has deliberately not been checked (S3-005).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _isCapabilityUnchecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailabilityText))]
    private string _availabilityText = "";

    public bool HasAvailabilityText => AvailabilityText.Length > 0;

    /// <summary>
    /// Disabling is always possible, whatever the capability. Enabling needs an offered tool that is available or whose
    /// capability is checked only once it is enabled (experimental).
    /// </summary>
    public bool CanToggle => IsEnabled || (IsOffered && (IsAvailable || IsCapabilityUnchecked));

    [ObservableProperty]
    private bool _canTest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _isEnabled;

    [ObservableProperty]
    private string _testResult = "";

    [ObservableProperty]
    private bool _hasTestResult;

    private bool _applyingStoredValue;

    internal void ApplyAvailability(ToolAvailability? checkedAvailability)
    {
        IsCapabilityUnchecked = checkedAvailability is null;
        if (checkedAvailability is not { } availability)
        {
            IsAvailable = false;
            AvailabilityText = "無効のため、この環境で使えるかはまだ確認していません。有効にすると確認します（確認できない場合は利用できません）。";
            CanTest = false;
            return;
        }

        IsAvailable = availability.IsAvailable;
        AvailabilityText = availability.IsAvailable ? ""
            : Name == "notification_send" ? "通知を登録できないため利用できません。スタートメニューの「Sysacta」がこの Sysacta のものでない場合（別の場所にあるコピーが登録したものを含む）は、そのコピーを使うか、ショートカットを取り除いて Sysacta を再起動してください。"
            : Name == "app_launch" ? "Sysacta を管理者として実行しているため使えません。起動したアプリに管理者権限が引き継がれるのを防ぐためです。標準ユーザーとして Sysacta を起動し直してください。"
            : Name is "bluetooth_connect" or "bluetooth_disconnect" ? "Bluetooth 機器の接続・切断は提供していません。この PC の「設定」>「Bluetooth とデバイス」から操作してください。"
            : !IsOffered ? "この版では提供していません。有効にすることも、クライアントに許可することもできません。"
            : $"この環境では利用できません: {availability.Reason}";
        CanTest = (TestArguments is not null || (_readOnly && !_needsArguments)) && availability.IsAvailable;
    }

    /// <summary>Shows the stored value without saving it again; ignored while this switch's own save is running.</summary>
    internal void ApplyStoredValue(bool enabled)
    {
        if (_saver.IsSaving)
        {
            return;
        }

        _applyingStoredValue = true;
        IsEnabled = enabled;
        _applyingStoredValue = false;
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (value && !IsOffered && !_applyingStoredValue)
        {
            _applyingStoredValue = true;
            IsEnabled = false;
            _applyingStoredValue = false;
            return;
        }

        if (!_applyingStoredValue)
        {
            _ = _saver.ChangedAsync();
        }
    }

    [RelayCommand]
    private Task TestAsync() => _owner.TestAsync(this);
}
