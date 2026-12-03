using System.ComponentModel;
using System.IO;
using Microsoft.Data.Sqlite;
using Sysacta.App.ViewModels;
using Sysacta.Core;
using Sysacta.Core.Tools;

namespace Sysacta.App.Tests;

/// <summary>S3-006: only Sysacta's own fixed text reaches the console; foreign exception text never does.</summary>
public class SafeErrorTextTests
{
    // Synthetic stand-ins for what a foreign message can carry. None of it is a real secret.
    private const string Leak = @"C:\Users\someone\AppData\secret-path.db SELECT token_hash FROM clients sk-synthetic-0000";

    private static readonly Func<Exception>[] ForeignCases =
    [
        () => new ArgumentException(Leak),
        () => new ArgumentNullException("p", Leak),
        () => new InvalidOperationException(Leak, new IOException(Leak)),
        () => new ObjectDisposedException(Leak),
        () => new IOException(Leak),
        () => new FileNotFoundException(Leak, Leak),
        () => new SqliteException(Leak, 19),
        () => new UnauthorizedAccessException(Leak),
        () => new System.Security.SecurityException(Leak),
        () => new ToolFailureException(ErrorCodes.NotSupported, Leak),
        () => new Win32Exception(5, Leak),
#pragma warning disable CA2201 // synthetic: what Windows interop throws
        () => new System.Runtime.InteropServices.COMException(Leak),
#pragma warning restore CA2201
        () => new FormatException(Leak),
        () => new NotSupportedException(Leak),
    ];

    public static TheoryData<int> Foreign() => [.. Enumerable.Range(0, ForeignCases.Length)];

    [Theory]
    [MemberData(nameof(Foreign))]
    public void Foreign_exception_text_is_replaced_with_fixed_text(int index)
    {
        var ex = ForeignCases[index]();
        var shown = PageViewModel.SafeMessage(Thrown(ex));

        Assert.DoesNotContain("secret", shown);
        Assert.DoesNotContain("SELECT", shown);
        Assert.DoesNotContain("sk-synthetic", shown);
        Assert.DoesNotContain(@"C:\", shown);
        Assert.DoesNotContain(" at ", shown); // no stack trace
        Assert.NotEqual("", shown.Trim());
    }

    [Fact]
    public void Categories_keep_their_recovery_hints()
    {
        Assert.StartsWith("アクセスが拒否されました。", PageViewModel.SafeMessage(new UnauthorizedAccessException(Leak)));
        Assert.StartsWith("データベースの操作に失敗しました。", PageViewModel.SafeMessage(new SqliteException(Leak, 5)));
        Assert.StartsWith("ファイルまたはデータベースにアクセスできませんでした。", PageViewModel.SafeMessage(new IOException(Leak)));
        Assert.StartsWith("Windows から必要な情報を取得できませんでした。", PageViewModel.SafeMessage(new ToolFailureException(ErrorCodes.NotSupported, Leak)));
        Assert.StartsWith("予期しないエラーが発生しました。", PageViewModel.SafeMessage(new InvalidOperationException(Leak)));
        Assert.StartsWith("予期しないエラーが発生しました。", PageViewModel.SafeMessage(new ArgumentException(Leak)));
    }

    [Fact]
    public void Sysacta_user_facing_text_is_shown_as_is()
    {
        const string text = "同じ別名がすでに登録されています。";
        Assert.Equal(text, PageViewModel.SafeMessage(new UserFacingException(text)));
    }

    [Theory]
    [MemberData(nameof(Foreign))]
    public async Task RunAsync_reports_failure_with_fixed_text_and_clears_busy(int index)
    {
        var ex = ForeignCases[index]();
        var vm = new Probe();
        var recoverable = PageViewModel.IsRecoverable(ex);

        if (recoverable)
        {
            Assert.False(await vm.Run(() => throw ex));
            Assert.True(vm.HasMessage);
            Assert.DoesNotContain("secret", vm.Message);
            Assert.DoesNotContain("SELECT", vm.Message);
        }
        else
        {
            // Unchanged from before S3-006: unexpected/COM failures propagate to the dispatcher handler (type name only).
            await Assert.ThrowsAnyAsync<Exception>(() => vm.Run(() => throw ex));
        }

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RunAsync_shows_user_facing_text()
    {
        var vm = new Probe();

        Assert.False(await vm.Run(() => throw new UserFacingException("登録が変更されたか削除されました。再読み込みしてください。")));

        Assert.Equal("登録が変更されたか削除されました。再読み込みしてください。", vm.Message);
        Assert.Equal("失敗", vm.MessageTitle);
    }

    [Fact]
    public async Task Cancellation_is_not_turned_into_an_error_message()
    {
        var vm = new Probe();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.Run(() => throw new OperationCanceledException()));

        Assert.False(vm.HasMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task A_save_failing_with_a_foreign_exception_reloads_the_view()
    {
        var vm = new Probe();
        var reloaded = false;
        var saver = new LatestValueSaver<bool>(() => true, _ => vm.Run(() => throw new InvalidOperationException(Leak)), () => { reloaded = true; return Task.CompletedTask; });

        await saver.ChangedAsync();

        Assert.True(reloaded);
        Assert.DoesNotContain("secret", vm.Message);
    }

    private static Exception Thrown(Exception ex)
    {
        try
        {
            throw ex; // gives it a stack trace, which must not be shown either
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    private sealed class Probe : PageViewModel
    {
        public override Task RefreshAsync() => Task.CompletedTask;

        public Task<bool> Run(Func<Task> work) => RunAsync(work, "失敗");
    }
}
