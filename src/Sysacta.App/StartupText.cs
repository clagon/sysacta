using Sysacta.Infrastructure;

namespace Sysacta.App;

/// <summary>Fixed startup refusal texts (S3-008). They never include paths or exception text.</summary>
internal static class StartupText
{
    public const string OtherInstance =
        "Sysacta は別の権限（管理者として実行など）で既に実行中のため、起動できませんでした。\n\n実行中の Sysacta をトレイの「終了」で終了してから、起動し直してください。";

    public static string ForLockFailure(DataDirectoryLockFailure failure) => failure switch
    {
        DataDirectoryLockFailure.InUse =>
            "同じデータを使う Sysacta が別のセッション・別の権限で実行中か、終了処理中のため、起動できませんでした。\n\n実行中の Sysacta を終了してから、起動し直してください。設定やログは変更していません。",
        DataDirectoryLockFailure.AccessDenied =>
            "データフォルダーにアクセスできないため、起動できませんでした。\n\nフォルダーのアクセス許可を確認してから、起動し直してください。設定やログは変更していません。",
        _ =>
            "データフォルダーを準備できないため、起動できませんでした。\n\nディスクの空き容量や状態を確認してから、起動し直してください。設定やログは変更していません。",
    };
}
