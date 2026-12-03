# Phase 3B-1 安全性・認可・対象識別の修正 — 進捗と判断

対象: [phase-3b-1.md](phase-3b-1.md)。監査基準: [phase-3a-audit.md](phase-3a-audit.md)(PR #27 改訂版、監査対象 SHA `d27b823`)。

| 項目 | 値 |
|---|---|
| 基点(最新 main) | `a05b39388aa2804c43e9cb17362b387abf06cac5`(#27 と #28 のマージ後。監査報告書が main に存在することを確認) |
| ブランチ | `phase-3b-1` |
| 監査時からのコード変更 | `d27b823` → `a05b393` の差分は文書のみ。指摘の根拠(行番号を含む)はそのまま有効 |
| 実装 SHA | `62ec984`(初版)、`41c17b9`(独立レビュー対応)、`4bd46cc`(PR レビュー対応) |

## 対応表

| ID | 重要度 | 対応 | 状態 |
|---|---|---|---|
| S3-001 | 中 | 全カテゴリで ID 形式を予約し ID 優先。旧行は保持・無効化・画面で修復 | 修正・回帰テスト済み(実機の音声 ID 照合は 3C: X5) |
| S3-008 | 中 | DB に触れる前にデータディレクトリの所有権を取り、プロセス終了まで保持 | 修正・プロセス間テスト済み(複数セッション・昇格境界は 3C: X1〜X4) |
| S3-002 | 中 | `ToolDescriptor.Offered` と書き込み境界での拒否、マイグレーション v4 | 修正・回帰テスト済み |
| S3-013 | 中 | 既定音声デバイス変更で全 6 ロールのロックキーを取得 | 修正・回帰テスト済み(旧実装で新テストが失敗することを確認) |
| S3-005 | 低 | Experimental は権限 → 能力の順に評価。ツール画面は「能力未確認」 | 修正・回帰テスト済み |
| S3-009 | 情報 | 規約の根拠を記録し回帰テストで担保。具体的な違反はなくコード変更なし | テストのみ(理由は下) |

## S3-001 — ID と別名の識別

**設計判断**

- 「同一性の比較」と「ID 形式の予約」を分けた。予約は `DeviceAliasRules.IsIdForm`(`src/Sysacta.Core/Devices/IDeviceAliases.cs`)の 1 か所: `display-` / `net-` / `bt-` + 32 桁 16 進、音声の endpoint ID `{n.n.n.hhhhhhhh}.{GUID}`(任意の `…\` デバイスパス接頭辞を含む)を、大文字小文字を問わず予約する。`Guid.Empty` など無効な ID も形式として予約する。同一性の比較(ディスプレイ `OrdinalIgnoreCase`、ネットワーク・Bluetooth の小文字正規形、音声は OS)は変えていない。新しい ID 生成方式は導入していない。
- 解決(すべて「ID 形式なら別名を見ない」):
  - ディスプレイ `DisplayTarget.Resolve`、ネットワーク `NetworkAdapters.ResolveId`、Bluetooth `BluetoothDevices.ResolveId`: ID 形式の入力は ID としてのみ照合。正規形でない(大文字の `NET-…`、`BT-…`)・存在しない ID は `TARGET_NOT_FOUND`。
  - 音声 `AudioTarget.Lookup`: endpoint ID は不透明な文字列(Microsoft Learn「Endpoint ID Strings」)で形だけでは完全に区別できないが、既知の表現はすべて波かっこを含む。そこで**波かっこ(`{` / `}`)を含む入力を全カテゴリで ID 候補として予約**し(`IsIdForm`)、ID 候補は OS に ID として照会するだけで、見つからない・未接続・失敗のどれでも別名や既定機器へフォールバックしない。別名は波かっこを含められない(登録・改名で拒否。旧行は「使用されない別名」)。波かっこを含まない入力は別名を先に解決し、OS に ID として照会しない(通常の別名 `desk` 等は Windows の応答に関係なく使える。独立レビュー M1)。方向不一致は従来どおり拒否。PR レビュー(下)で、ID 候補を照会した後に別名へフォールバックする経路を指摘され、照会→フォールバックを廃止した。
- 登録・改名(`AccessStore.ValidateAlias`): 全カテゴリの ID 形式(任意カテゴリで)・予約語・既知 ID(画面の一覧 + 保存済みの device_id。旧行を含む)を拒否。再紐付けは別名文字列を変えないので検査の対象外(使えない旧行を再紐付けしても使えないまま)。
- 旧 DB: ID 形式・予約語の旧行を削除・改名・再紐付けしない。`AccessStore.Resolve` は使えない別名を解決しない(多層防御)、`List`(MCP・ツール用)は返さない、`ListStored`(管理画面用)だけが全行を返す。音声は一覧の endpoint ID と同じ文字列の別名も MCP の一覧から除く(`AudioDeviceCatalog.List`)。デバイス画面は、使えない別名(予約語・ID 形式・一覧の ID と同じ)を対象の行に表示し「使用されない別名」と警告する(機器が見つからない行でも)。改名・削除で修復できる。対象の ID は変更しない。
- 対象確定後は従来どおり canonical ID でロック・監査・OS 操作を行い、ロック後の再確認(既定・プライマリ)を維持。表示名での照合は追加していない。

**回帰テスト**: `tests/Sysacta.Mcp.Tests/TargetIdentityTests.cs`(実 SQLite ストア + 実 executor + フェイク OS。旧行は SQL で直接挿入)

- ディスプレイ: A だけ接続中に B の ID(小文字/大文字/混在)を A の別名にできない。旧行 `B`・`DISPLAY-0…0` があっても、B 不在なら `TARGET_NOT_FOUND` で書き込み 0、B 出現後は `display_set_brightness` が B にだけ書く(大文字入力も B)。旧行は `ListStored` に残り `List` に出ない。
- 音声: 同様に `audio_set_volume` / `audio_set_mute` で B 不在なら書き込み 0、出現後は B だけ。形式外の OS ID と同じ旧別名(`hp`)は ID に解決。通常の別名は大小文字無視で従来どおり。`audio_list_devices` の別名一覧に使えない別名が出ない。OS 照会が `OS_API_ERROR` のとき別名へ進まない。
- ネットワーク/Bluetooth: 大文字の ID 形式の旧別名があっても正規 ID は正しい機器に、大文字入力は `TARGET_NOT_FOUND`。全カテゴリの ID 形式を任意カテゴリで拒否。
- 旧行は再マイグレーション後も保持され、改名・削除できる。
- `InfrastructureTests.Invalid_aliases_are_rejected` に表示・音声・`Guid.Empty`・大文字・デバイスパス形式を追加。App.Tests `Stored_aliases_that_are_never_resolved_are_shown_with_a_warning_on_their_device`。
- 既存の方向・primary・clone・権限の拒否テストはそのまま成功。

## S3-008 — データディレクトリの所有権

**設計判断**

- 方式: データディレクトリ内の固定名 `sysacta.lock` を `FileShare.None` で開いてハンドルを保持(`src/Sysacta.Infrastructure/DataDirectoryLock.cs`)。公式文書(CreateFileW の dwShareMode): 0 は「後続のオープンが削除・読み取り・書き込みのアクセスを要求すると失敗する」「ハンドルを閉じるまで再度開けない」、競合時は `ERROR_SHARING_VIOLATION`、「共有オプションはプロセスに関係なくハンドルを閉じるまで有効」。ファイルはユーザーのプロファイルにあり、同じユーザーの別セッション・昇格/非昇格の両方が同じファイルを対象にするため、Mutex の名前空間(`Local\` はセッションごと)やトークンの DACL の差に左右されない。プロセス終了時のハンドル解放は Windows の一般的な挙動で(TerminateProcess のページには明記がない)、CI の smoke で強制終了後の再取得を実証している。Global Mutex は他ユーザーとの名前衝突・DACL・放棄の扱いが増えるため採用しない。独自の分散ロック・DB のリースは使わない。
- 起動時の待機: トレイの「終了」は単一インスタンスの Mutex をプロセス終了の少し前に解放するため、直後の起動が所有者の終了を待てるよう、`InUse` に限り最大 3 秒(200 ms 間隔、UI スレッド外)再試行する。期限後は fail-closed(独立レビュー L2)。
- 取得の順序: `SysactaRuntime` のコンストラクターは `DataDirectoryLock` を受け取らないと作れない(DB を開く・`Migrate`(バックアップを含む)・`RecoverInterrupted`・設定/鍵の書き込み・`SyncTools`・サーバー起動はすべてその後)。`App.OnStartup` は `Task.Run` の中で取得 → 構築(UI スレッドを塞がない)。
- 所有は「開いたハンドル」だけで判定する。ファイルの存在・内容・PID・時刻は見ない。稼働中のロックファイルは削除しない(Windows では削除もできない)。強制終了後に残った空ファイルはそのまま開き直す。
- 保持範囲: **アプリは所有権を解放しない**(プロセス終了で OS が閉じる)。所有権は `App` のフィールドで保持し、ランタイムの構築が失敗してもファイナライザーで閉じられないようにした(独立レビュー L1)。`DisposeAsync` の後もタイムアウトで切り離したネイティブ処理・遅れた監査処理・メディアの後始末が残り得るため。初期化の途中で失敗した場合も解放せずに `Shutdown(1)`。executor のハング隔離は変更していない。`SysactaRuntime.DataLock`(internal)はテストだけが解放する。
- 失敗時: `DataDirectoryLockException.Failure` = `InUse`(共有違反)/ `AccessDenied` / `Failed`(その他の I/O・不正パス)。DB に触れず、`StartupText` の固定文言(生パス・例外文を含まない)を表示して `Shutdown(1)`。他のインスタンスを操作・終了しない。
- 単一インスタンス: `Local\` の Mutex/Event はウィンドウ再表示用に維持。Mutex/Event の生成が `UnauthorizedAccessException` 等で失敗した場合(別の権限のインスタンスが同じセッションにいる)は固定文言で終了(従来は未処理例外)。Event の生成失敗時に Mutex を解放・破棄してハンドル漏れを防ぐ。
- 限界: 同一ユーザーの任意コード・外部 SQLite ツールによる直接変更は防がない。**所有権を取らない旧版と新版の同時実行は排他されない** → 3E の更新手順で旧版の完全終了を必須にする。ポータブル版とインストール版は同じデータを使うため同時に 1 つだけ起動できる(意図どおり)。Linux のテストホストでは .NET が `FileShare.None` を advisory な `flock` で実装するため、ファイル削除は妨げない(Windows 専用の検査はテスト内で分岐)。

**回帰テスト**

- `tests/Sysacta.Infrastructure.Tests/DataDirectoryLockTests.cs`(別プロセス `tests/DataLockHolder` を使用。一意な一時ディレクトリ、有限待機、試験用プロセスだけを kill):
  - 別プロセスが所有中は取得できない(`InUse`)、所有者の kill(異常終了)後は取得でき、空のロックファイルが残っても障害にならない。解放後は別プロセスが取得できる。Windows では所有中のロックファイルを削除できない。
  - 4 プロセスの同時起動で所有者がちょうど 1 つ。
  - 起動時の再試行: 所有者がいる間は期限後に `InUse`、所有者が終了すると待機中の取得が成功する。
  - 所有者が pending の監査を持つ DB に対し、2 つ目は所有権を取れず DB を開かない(pending のまま)。所有者の kill 後に取得 → `RecoverInterrupted` で unknown。
  - 異なるディレクトリは独立。ファイルが邪魔をするパスは `InUse` 以外の失敗として分類、例外文は固定。
- `scripts/smoke-app.ps1`(Windows CI、実アプリ): 同じセッションの 2 回目の起動の再表示(既存)、kill 後の再起動(既存)に加え、ロックを別プロセス(スクリプト)が保持した状態で実アプリを起動 → サーバーが起動せず、pending の監査が変わらないこと → 解放後の起動で取得し pending が unknown になること。
- App.Tests の既存ランタイムテストは所有権を取得して構築するよう変更(同じディレクトリで 2 つ目の runtime を作る前に解放)。

## S3-002 — 本版で恒常的に利用不可のツール

**設計判断**

- 恒常的な非提供を `ToolDescriptor.Offered`(既定 true)で明示する。`network_set_adapter_enabled`(`NetworkSetAdapterEnabledTool.Offered = false`。テストだけがコンストラクター引数で true)と `bluetooth_connect` / `bluetooth_disconnect`(常に false)。利用者の無効化・Experimental の能力未確認・一時的な機器不在/権限不足(`GetAvailability()`)とは別の値で、エラー文字列から推測しない。能力の照会や DB への毎回の照会はしない。
- 書き込み境界: `AccessStore` が `SyncTools` で非提供の名前を覚え、`SetToolEnabled(true)` / `SetClientGrant(true)` / `IssueClient`(付与の一覧)を `InvalidOperationException`(固定の日本語文言)で拒否する。無効化・取消は常に許可。ツール画面の個別スイッチ・カテゴリ一括・クライアント画面のスイッチ・発行プリセット(AllEnabled/ReadOnly)・再発行(権限を変えない)・`LatestValueSaver` の遅延保存・再読み込みは、すべてこのメソッドに行き着く。`SyncTools` は新規 DB でも非提供ツールを有効にしない。
- UI: ツール画面はスイッチを有効化不可(保存済みでオンなら無効化だけ可)にし「この版では提供していません」と表示。カテゴリ一括の対象外。クライアント画面は付与スイッチを不可(既存の付与があれば取消だけ可)にし理由を表示。ViewModel でもオンへの変更を保存せずに戻す。
- 移行: マイグレーション v4(追記のみ)で、この 3 ツールに限り `tools.enabled = 0` と `client_permissions` の行の削除を行う。他のツール・クライアント・トークン・設定・別名は変えない。既存クライアントへの自動付与はない(従来どおり)。
- **将来の提供時の必須条件**: どれかを提供に切り替える版は、その時点で該当ツールの enabled と grant を消すマイグレーションを追加し、新しいツールと同じ無効・未付与から始める(v4 はそれ以降の保存を対象にしないため、v4 だけを将来の保証にしない)。docs/tools.md と security.md に明記。**未完了の将来作業**。
- executor の最終防御は維持: 非提供 3 ツールは全設定・全トークン・ローカルコンソールで tools/list 非公開、直接呼び出し `NOT_SUPPORTED`、OS 操作 0 回。異常な保存状態(旧版の値・破損)の検証のため、Mcp.Tests の `ServerFixture.PlantStoredPermission` が SQL で直接書き込む。

**回帰テスト**: `NotOfferedToolTests`(旧版の DB = v3 で有効化・付与 → 更新で 3 ツールだけ消え、他のツールの有効化・付与・トークンが残る。ストアが有効化・付与・発行を拒否し、拒否された発行は何も作らない。旧値の無効化・取消は可能。通常ツールは従来どおり)、`SecurityTests.Presets_never_include_tools_this_version_does_not_offer_even_if_stored_as_enabled`、App.Tests `Tools_that_are_not_offered_are_never_enabled_or_granted_from_the_console_but_can_be_turned_off`、既存の `BluetoothServerTests` / `NetworkSetServerTests`(全体有効・付与済みでも拒否)は弱めずに、保存値を直接書く形に変更し「ストアが拒否すること」も追加。

## S3-013 — 既定音声デバイス変更の排他

- `AudioSetDefaultDeviceTool.ResolveTargetAsync` のロックキーを、対象機器 + 入出力 × console/multimedia/communications の 6 個の `AudioTarget.DefaultRoleKey` にした。`ResourceLocks` の固定順序で取得・保持(新しい排他は作らない)。既定指定の音量・ミュートは従来どおりその方向の multimedia キーで直列化され、方向をまたいでも既定変更と排他される。開始点・`BeginNextSideEffect`・役割連動の検出・`unrequested_changes`・partial/unknown・取消と再認可は変更していない。外部アプリ/OS の変更は排他できない(既知の制約)。Experimental のまま。非公開 API は実機で呼んでいない。
- 回帰テスト(`AudioDefaultDeviceToolTests`): 出力の変更をフェイクの書き込み中に止めた状態で入力の変更を開始 → 入力は開始点(pending 監査)にも書き込みにも入らない。解放後は両方成功し `unrequested_changes` が空(逆方向も)。待機中に権限を失効 → 入力は `PERMISSION_DENIED` で書き込み 0。逆方向の既定指定ミュートも待機し、解放後に成功。**旧実装(指定方向の 3 キー)に戻すと 3 件とも失敗することを確認済み**。既存の外部変更・役割連動の検出テストは維持。

## S3-005 — 無効な Experimental の能力判定

- `AccessPolicy.Evaluate`: `DefaultPolicy.Experimental` のツールだけ、権限(LocalOnly → 全体の有効 → ローカル/資格情報 → 付与)を先に評価し、すべて許可のときだけ `GetAvailability()` を呼ぶ。通常のツールの順序(可用性 → 権限)とエラーコードは変更なし。list / call / 早期再認可 / 開始点の最終認可はすべて `Evaluate` を通るので同じ順序になる。拒否の説明(`ToResult`)で能力を再取得するのは能力判定の後に限られ、本番の `PolicyConfigDefaultEndpoints` は結果をキャッシュするため重複プローブにならない。
- ツール画面: `ToolsViewModel.AvailabilityFor` が無効な Experimental の能力を判定せず「無効のため、この環境で使えるかはまだ確認していません」と表示(恒常非対応と区別)。有効化は可能(カテゴリ一括の対象外は従来どおり)。有効化の保存後の再読み込みで、UI スレッド外で能力を判定し、失敗は利用不可として表示。**無効化は能力の結果に関係なく常に可能**(`CanToggle`。従来は利用不可のツールのスイッチが無効化もできなかった)。概要画面は有効なツールだけ能力を数える(既存の短絡評価)。クライアント画面・プリセットは能力を照会しない。
- 回帰テスト: `AudioDefaultDeviceToolTests.The_capability_is_checked_only_for_an_enabled_tool_and_a_permitted_caller`(フェイクで呼び出し回数を計測: 無効時の tools/list・tools/call・ローカル確認、付与なし・失効の主体で 0 回。有効・許可後は判定し、能力なしは `NOT_SUPPORTED` で書き込み 0、能力ありで成功)、`Ordinary_tools_still_report_unavailability_first`、App.Tests `A_disabled_experimental_tool_is_shown_unchecked_without_a_capability_check_and_can_always_be_enabled_or_disabled`。

## S3-009 — 開始点後の retryable

- 全状態変更ツール(Core と Windows アダプター)の `retryable: true` を確認した。開始点の後に返るのは `power_release_gate` の `StillRunning`(ゲートは未変更)だけで、他は開始点より前(準備・ロック下の再確認・`Prepare`)。通知の `Prepare` もアクションを返すだけで送信は開始点の後。
- executor の既存の保証: 開始点の後の `partial` / `unknown` / `ToolOutcomeUnknownException` / 想定外の例外 / タイムアウト・取消(切り離し)は必ず `retryable: false`。開始点の前のタイムアウト・取消は `retryable: true`(Nothing was changed)。
- 判断: 開始点の後の `ToolFailureException(retryable: true)` を一律 false にする共通ガードは入れない。ロック下の再確認による「何も書いていない」拒否と、電源ゲートの `StillRunning` という正当な契約を壊すため。代わりに規約(docs/tools.md)と回帰テスト `RetryableContractTests` で担保する(ツールが true を宣言しても partial/unknown は false、開始前のタイムアウトは true、内部エラーは retryable を主張しない、明示の「何も変更していない」拒否は宣言を保持)。自動再試行・権限の迂回は追加していない。

## 検証結果

| 環境 | 結果 |
|---|---|
| WSL2 (Linux) `dotnet build Sysacta.sln -c Release --no-incremental` | 警告 0・エラー 0 |
| WSL2 `dotnet test Sysacta.sln -c Release --no-build -m:1` | Core 1102 成功 / Infrastructure 94 成功(プロセス間テストを含む)/ Mcp 154 成功 / Windows.Tests 76 成功・62 スキップ(Windows 専用)。App.Tests は Linux では対象外 |
| Windows CI `41c17b9`(run 46901162980) | build 警告・エラー 0、App 45 / Core 1102 / Infrastructure 94 / Mcp 154 / Windows 127 成功・11 スキップ、テスト失敗 0。**app smoke が失敗**(下の PR レビュー R2) |
| Windows CI(PR レビュー対応後) | 下の「PR レビュー」に追記 |

## 独立レビュー

実装者とは別のレビュー担当(独立したエージェント。実装を書いていない)が `62ec984` の差分と共通安全境界(HTTP/MCP → 認可 → 対象識別 → executor → 開始点 → 監査/ロック/電源 → OS → 結果)をカテゴリ横断で確認した。レビュー担当も Release build(警告 0)と Core/Infrastructure/Mcp の全テストを再実行して成功を確認。App.Tests・Windows テストは実行していない(Linux)。人間のレビュアーによる確認は PR で行う。

重大・高の指摘はなし。

| ID | 重要度 | 指摘 | 対応 |
|---|---|---|---|
| R-M1 | 中(実機未確認) | 音声で別名より先に OS に照会するため、Windows が ID でない文字列に `E_NOTFOUND` 以外を返すと、すべての音声の別名が `OS_API_ERROR` になり得る(安全側だが既存契約の後退) | 修正: `{` を含む入力だけ照会する。回帰テスト `A_plain_audio_alias_is_not_sent_to_the_os_as_an_id`。manual-tests X5 に通常の別名の確認を追加 |
| R-L1 | 低 | 起動失敗時、ランタイムの構築が例外になるとロックを参照する変数がなくなり、GC のファイナライザーでプロセス終了前に閉じ得る | 修正: `App._dataLock` に保持 |
| R-L2 | 低 | トレイの終了直後の再起動や一時的なオープンで不要に拒否される | 修正: `InUse` のみ最大 3 秒の再試行。回帰テスト追加 |
| R-I1 | 情報 | 別名の警告文が「一覧の ID と同じ」ケースを含んでいない | 修正: 文言を変更 |
| R-I2 | 情報(既存) | `ToResult(NotAvailable)` が能力を再取得する(Experimental では 2 回目の COM プローブ。本番の実装はキャッシュ) | 受容: 能力判定の後に限られ、結果が変わっても固定の `NOT_SUPPORTED` になるだけ。共通認可の作り替えは範囲外 |
| R-I3 | 情報 | 非提供の拒否は `SyncTools` の実行後に有効 | 受容: 本番は UI より前にランタイムのコンストラクターで実行 |
| R-I4 | 情報 | 既存の `^bt-…$` / `^net-…$` は末尾改行の前で一致する | 受容: MCP の入力は `NoControlCharacters` で改行を拒否し、ID 形式の予約は `\z` を使う |

レビュー担当が問題なしとした項目: 起動順序(Mutex → 所有権 → DB)、所有権の非解放、失敗時のハンドル漏れなし、Windows の共有違反の分類、固定文言、SingleInstance の解放、smoke の pending 検査、付与・有効化の全経路(スイッチ・一括・プリセット・再発行・遅延保存・再読み込み)、v4 の追記のみ・3 ツール限定、旧別名行の扱い、全カテゴリの ID 優先、正規表現の誤検出なし、6 ロールのロック順序(デッドロックなし)、Experimental の残りの `GetAvailability` 呼び出し、executor・開始点・監査の不変、AGENTS.md の規則。

## PR レビュー(#29、リポジトリ所有者)

S3-008 / S3-002 / S3-013 / S3-005 / S3-009 は概ね適切との評価。指摘 2 件に対応した(`4bd46cc`)。

| ID | 重要度 | 指摘 | 対応・根拠 | 回帰テスト |
|---|---|---|---|---|
| R1 | 中 | 予約形式外で `{` を含む入力を OS に照会し、`TARGET_NOT_FOUND` のとき別名へフォールバックしていた。未知形式の B の ID が A の旧別名と同じとき、B が消えると A に書き込める | 波かっこを含む値を全カテゴリで ID 候補として予約し、ID 候補は照会のみ(フォールバックなし)。別名は波かっこを含められない。旧行は解決・一覧から除外し警告・修復。波かっこのない通常の別名は従来どおり。波かっこのない未知の ID 形式は未解決として記録(上の残存リスク) | `TargetIdentityTests.An_unknown_form_id_shadowed_by_a_legacy_alias_never_reaches_the_alias_owner`(B が存在/未接続/消失/未知/OS エラーのすべてで A への書き込み 0。旧実装で 5 件とも失敗することを確認)、`A_plain_audio_alias_is_not_sent_to_the_os_as_an_id`、`Invalid_aliases_are_rejected` に `{desk}` / `desk}` |
| R2 | 低 | smoke の pending の固定日時(2026-01-01)が保持期間 30 日を超えており、回復後に起動時の保持期間による削除で消えた(読み戻しで行がない) | 現在の UTC 時刻で登録。照会は `$LASTEXITCODE` を確認し、行がないときは `missing` を返して SQL/プロセスの失敗と状態の不一致を区別。拒否後は `pending|`(error_code なし)、次の起動後は `unknown|INTERRUPTED` を要求。製品の保持期間・回復・削除の仕様は変更なし | Windows CI の app smoke |

独立再レビュー(前回と同じ独立エージェント、`41c17b9`・`4bd46cc` が対象): 重大・高・中の指摘はなし。レビュー担当も Release build(警告 0)と Core 1102 / Infrastructure 96 / Mcp 158 の成功を再確認(pwsh・Windows CI・App.Tests は実行していない)。全カテゴリで波かっこ入力が ID 照合のみになり別名へ進まないこと、`aliases.Resolve` / `List` の全呼び出し元で ID 候補が別機器に解決される経路がないこと、ロック・監査・OS 操作が OS の返す canonical ID を使うこと、smoke スクリプトの引用符・`$LASTEXITCODE`・期待値、`41c17b9` の L1/L2/I1 の修正を確認。

| ID | 重要度 | 指摘 | 対応 |
|---|---|---|---|
| RR-L1 | 低 | smoke の日時の書式が実行環境のカルチャに依存する(`:` が時刻区切り文字として置換され得る) | 修正: `ToString("o", InvariantCulture)` |
| RR-I1 | 情報 | 波かっこのない未知の ID の遮蔽は残存リスクとして正しく記録されている | 記録済み |
| RR-I2 | 情報 | 波かっこを含む既存の別名が使えなくなる互換性の変化を利用者向けに明示すべき | README に追記 |

## 残存リスク・未確認

- 実機・複数セッション・昇格境界の確認は 3C(manual-tests X1〜X8)。未確認を成功としない。
- Windows が受け付ける音声 endpoint ID の別表現(大文字・デバイスパス付き)の実機での挙動は未確認(X5)。波かっこを含む表現は ID 候補として扱い、別の機器には解決しない。
- **未解決**: 波かっこを含まない形の endpoint ID が存在する場合(観測されていない)、それと同じ文字列の旧別名や、その機器が一度も列挙されていないときに登録した別名が ID を遮蔽し得る。登録時は OS が列挙する全状態の機器の ID を拒否する。形だけで不透明な ID と任意の別名を完全には区別できないため、解消済みとはしない(公開契約を変える明示的な ID/別名の指定は範囲外。必要なら 3C の実機結果を見て判断)。
- 互換性: 波かっこを含む既存の別名(全カテゴリ)は使えなくなる(削除はせず、デバイス画面の警告から改名・削除する)。
- 旧版(所有権を取らない版)と新版の同時実行は排他できない(3E の更新手順で旧版の完全終了を必須にする)。
- 非提供ツールを将来提供するときのリセットマイグレーションは未実装(その版で必須)。
- 外部アプリ・OS による既定音声デバイスの変更は排他できない(既知)。
- 3B-2(S3-003/006)、3B-3(S3-004/010)、S3-007(3D)、S3-011/012(3E)は対象外。
