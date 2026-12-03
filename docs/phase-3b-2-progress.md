# Phase 3B-2 可用性・エラー処理 — 進捗と判断

対象: [phase-3b-2.md](phase-3b-2.md)。監査基準: [phase-3a-audit.md](phase-3a-audit.md)(S3-003、S3-006)。

| 項目 | 値 |
|---|---|
| 基点(最新 main) | `eb9d2e2caae88a3e15572bc363856072821993ab`(#29 Phase 3B-1 と #30 3B-2 定義のマージ後) |
| ブランチ | `phase-3b-2` |
| 実装 SHA | `cb69aea`(初版)、`35acd26`(進捗記録)、`09de166`(独立レビュー対応)、`b4a2f1b`(再レビューの記録)、`09983b8`(PR レビュー対応。最終コード) |
| PR | [clagon/sysacta#31](https://github.com/clagon/sysacta/pull/31)(自動マージなし) |

## 対応表

| ID | 重要度 | 対応 | 状態 |
|---|---|---|---|
| S3-003 | 低 | Kestrel の接続ミドルウェアで非ループバックの接続元ごとに同時接続 16 本、ヘッダー受信期限 10 秒、keep-alive 期限 30 秒 | 修正・回帰テスト済み(実際のプロキシ経由は 3C: Y1/Y2) |
| S3-006 | 低 | `UserFacingException`(Sysacta の固定文)だけを表示し、その他の例外は分類別の固定文言 | 修正・回帰テスト済み(実機の画面は 3C: Y3) |

## S3-003 — TCP 接続保持への対策

### 調査した公式 API

- `ListenOptions.Use(Func<ConnectionDelegate, ConnectionDelegate>)`(`IConnectionBuilder`)。接続ミドルウェアは TCP 接続ごとに、HTTP の解析より前に動く(Microsoft Learn「Kestrel connection middleware」)。`ConnectionContext.RemoteEndPoint` はソケットの接続元。
- 順序: `KestrelServerImpl.OnBind`(dotnet/aspnetcore release/10.0)は `options.UseHttpServer(...)`(終端の HTTP ミドルウェア)→ `options.Build()` → `EnforceConnectionLimit(..., Limits.MaxConcurrentConnections, ...)` の順。全体上限 (`ConnectionLimitMiddleware`) は利用者の接続ミドルウェアの**外側**で先に適用される。HTTP/3 の経路は別だが、Sysacta は TLS を持たず HTTP/3 を有効にしていない。
- `KestrelServerLimits.RequestHeadersTimeout`(既定 30 秒): 要求ヘッダーの受信に使う最大時間。`KeepAliveTimeout`(既定 130 秒): 要求の間のアイドル時間。**ヘッダー期限は最初のバイトが届いてから始まり、何も送らない新しい接続には keep-alive 期限が適用される**(`Http1Connection.BeginRequestProcessing`。独立レビューで隔離した Kestrel 10 の計測により確認し、テストを分けた)。どちらも要求の処理中・応答の送信中には適用されない(テストで確認。下記)。Kestrel は 1 秒間隔のハートビートで期限を確認するため、期限は最大約 1 秒遅れる。デバッガー接続中は適用されない。
- 超過時の扱いは Kestrel の全体上限と同じ方式(入出力パイプを完了して接続を閉じる)。TCP/HTTP が成立する前なので HTTP 429 は返さない。

### 採用した制限値と根拠

| 値 | 既定 | 根拠 |
|---|---|---|
| 全体の同時接続 `MaxConcurrentConnections` | 64(変更なし) | 既存値を維持 |
| 接続元ごと `MaxConnectionsPerAddress` | 16 | 全体の 1/4。1 つの非ループバック接続元(または 1 つの NAT)だけでは全体を埋められず、4 接続元が必要。MCP の正規クライアントは通常 1〜数本の keep-alive 接続しか使わないため、16 本は十分な余裕。1〜全体上限の範囲を `Build` で検証し、範囲外は起動失敗(`ApplyAsync` は前の設定に戻す) |
| `RequestHeadersTimeout` | 10 秒 | 候補 5〜10 秒の上限。Tailscale などの遅い経路でも正規クライアントはヘッダーを一度に送るため十分。ヘッダー未完了の接続を Kestrel 既定の 1/3 で解放 |
| `KeepAliveTimeout` | 30 秒 | 候補 10〜30 秒の上限。正規クライアントの接続再利用を大きく損なわず(HTTP クライアントはサーバーが閉じたアイドル接続を張り直す)、既定 130 秒より 4 倍以上早く解放。何も送らない接続もこの期限で閉じるため、1 接続元が 16 本を最大 30 秒ずつ保持し得る(接続元ごとの上限が実際の歯止め) |

設定 UI・DB スキーマは追加していない。`ServerEndpointOptions` のコード上の既定値で、テストだけが小さい値を使う。テスト専用の `LimitLoopbackPeers`(internal)はループバックの接続元にも個別制限を適用する。

### 設計判断

- `ConnectionLimiter`(`src/Sysacta.Mcp/ConnectionLimiter.cs`): 接続元アドレス → 開いている接続数の `Dictionary` を 1 つのロックで管理。取得は「上限未満なら +1」を原子的に行い、超過は待たずに閉じる。許可した接続は `next`(HTTP 処理)が終わるまで保持し、`finally` で 1 回だけ解放する(正常終了・例外・取消・タイムアウトによる切断・サーバー停止のいずれも `next` の終了で通る)。0 になった接続元はロック内で削除するため、表の件数は開いている接続数(≤ 全体上限 64)を超えない。
- 接続元のキー: `RemoteEndPoint` の IP のみ。IPv4-mapped IPv6 は IPv4 に、IPv6 のスコープは除去(`RequestGuards.NormalizeAddress` と同じ)。`Forwarded` / `X-Forwarded-For` / `X-Real-IP` / Host は読まない(HTTP を読む前なので読めない)。IP でない接続元(実際の TCP 待受では生じない)は共有キー `unknown` で同じ上限。
- ループバック: **ループバックの接続元は個別に制限しない**(仕様の第一候補)。既定のループバック待受では、ローカルのクライアントと Tailscale Serve などのプロキシが 127.0.0.1 / ::1 を共有し、低い個別上限は全員をまとめて締め出すため。全体上限 64 とヘッダー/keep-alive の期限、HTTP の要求予算で守る。非ループバック待受(`0.0.0.0` 等)では、遠隔の接続元は個別上限を受け、ローカルの接続は受けない(TCP で遠隔の主体がループバックの送信元を名乗ることはできない)。ループバックが信頼できる、プロキシが利用者を分離する、という保証ではない(残存リスク参照)。共有 NAT/プロキシの後ろの非ループバック接続元は 1 つの接続元として扱う。
- 寿命: `ConnectionLimiter` は `Build` ごと(ホストの 1 回の起動ごと)に作り、Kestrel の接続ミドルウェアのクロージャーだけが参照する。停止後に遅れて終わる旧接続は旧インスタンスだけを減らし、新ホストの数に影響しない。`ToolExecutor` / `ResourceLocks` / `PowerTransitionGate` / データ所有権の寿命は変更していない。
- `StartCoreAsync`: `Build` を `try` の中に移し、構築時の検証失敗も `Faulted` + 固定文言("The server failed to start.")になるようにした(以前は `Build` の例外で状態が `Starting` のまま残り得た)。`ApplyAsync` の前設定への復元はそのまま動く。
- 観測: 接続拒否ごとの監査・ログ・永続カウンターは追加していない(仕様どおり任意)。テスト用に `TrackedAddresses` / `OpenFor` だけを internal で公開。
- 維持: 要求予算(全体 600/接続元 240 件/分)、認証枠 8、クライアント予算、Host/Origin、Bearer、本文 256 KiB、監査容量、429/Retry-After、`/mcp` のみ、stateless、環境変数・設定ファイルからの設定変更防止(既存テストがそのまま成功)。接続段階の拒否は HTTP 429 と別物で、何も書かない。

### 回帰テスト

`tests/Sysacta.Mcp.Tests/ConnectionLimitTests.cs`(23 件)。既存のテストホスト(ループバック・空きポート・合成 DB)だけを使う。独立した接続元は 127.0.0.2 / 127.0.0.3 からの bind + `LimitLoopbackPeers`(テスト時の制限ポリシー)、本番のループバック例外は 127.0.0.1 で別に確認。OS が 127.0.0.2 を送信元に使えない場合は `Assert.Skip`(単体テストだけの確認範囲になる)。待機は `Wait.Until`(10 秒の有限待機)と受信期限で判定し、固定 sleep で成功を判定しない(遅いツールのテストだけが「期限を何度か過ぎても切られない」ことの確認に 3 秒待つ)。

- 単体: キーの正規化(IPv4-mapped、スコープ、IPv6)、本番でのループバック例外とテスト方針、IP のない接続元の共有キー、拒否時に数が変わらない・0 件の削除・同じ接続元の再取得、64 並行取得で正確に 16、50 接続元 × 2000 回の churn 後に表が空、`next` の正常終了・例外・取消で 1 回だけ解放、拒否された接続が HTTP 段階に届かない。
- 実 TCP: 同じ接続元の 3 本目(転送ヘッダー付き)がすぐ閉じられ、数は 2 のまま、監査件数が増えない、別の接続元は利用でき、解放後に同じ接続元が再接続できる。127.0.0.1 から上限 1 で複数接続を保持しても MCP クライアント 2 つが tools/list できる(共有 peer の正規利用)。ヘッダー未完了の接続(ヘッダー期限 1 秒・keep-alive 1 分)、何も送らない接続とアイドルの keep-alive 接続(keep-alive 1 秒・ヘッダー 1 分)がそれぞれの期限で閉じられ枠が戻る。実際に受け付けたソケットの接続元(127.0.0.2)から、本番の方針ではキーなし(ループバック)、テスト方針では `127.0.0.2` になる。**自動テストは全インターフェース(`0.0.0.0`)で待ち受けない**(PR レビューを受け、隔離したループバックのテストホストだけにした。下記)。非ループバック待受での確認範囲は、ループバック上の本番方針の統合テスト(127.0.0.1 の共有で締め出されない)+ 合成の非ループバック接続元のキー(単体)+ 独立した接続元の実 TCP テスト(127.0.0.2/127.0.0.3)+ 認証済み MCP の動作に分け、実際に別 PC から非ループバック待受へ接続する確認は 3C: Y2 に残す。期限 1 秒で遅いツール(合成 `system_set_block`)の応答待ち 3 秒が切られず成功し、その後の再接続で tools/list が成功。停止・再起動で新しい表は空、旧接続は旧表だけを減らす。2 接続元 40 本の短命接続の後に表が空。範囲外の設定で `ApplyAsync` が失敗し前の設定・ポートで稼働を続ける、`StartAsync` は `Faulted`。
- 変異確認: 上限判定を無効化し `KeepAliveTimeout` の設定を外すと 7 件が失敗することを確認(元に戻した)。
- 既存: Host/Origin・認証・429/Retry-After・要求予算・認証枠・本文制限・監査・転送ヘッダー無視(`HostConfigurationTests` ほか)はそのまま成功。独立した TypeScript MCP クライアントの smoke は CI で維持。

## S3-006 — 利用者向け文言と内部例外の分離

### 調査結果(App の例外表示)

| 箇所 | 以前 | 対応 |
|---|---|---|
| `PageViewModel.RunAsync` | `InvalidOperationException` / `ArgumentException` の `Message` を表示 | `UserFacingException` だけ文言を表示。その他は `SafeMessage` の固定文言 |
| `App.OnStartup`(起動失敗) | `InvalidOperationException` の `Message` を表示 | `SafeMessage`(DB 形式が新しい場合は `UserFacingException` の日本語文) |
| `DispatcherUnhandledException` | 固定文言 + 型名 | 変更なし |
| `DataDirectoryLockException` / 単一インスタンス | `StartupText` の固定文言 | 変更なし(fail-closed・所有権の保持を維持) |
| `Host.LastError`(InfoBar・トレイ) | `McpServerHost` が作る固定の英文(利用者が設定した待受アドレス・ポートを含む) | 変更なし(例外文ではない) |
| `SaveSettingsAsync` の戻り値 | `AppSettings.Validate` の固定文 / `Host.LastError` | 変更なし |
| `DevicesViewModel` などの個別 catch | 固定文言 | 変更なし |
| 管理コンソールのパス表示(データ保存場所・登録アプリのパス・書き出し先) | 本人向けの正規の表示 | 変更なし(AGENTS.md が許容) |

### 設計判断

- `Sysacta.Core.UserFacingException`(`src/Sysacta.Core/UserFacingException.cs`): Sysacta が書いた固定文だけを持つ sealed 例外。内部例外を受け取るコンストラクターを持たない(外部の例外を包み直して文言を公開できない)。Infrastructure と App の両方が投げるため Core に置いた(依存方向を維持)。型・名前空間・文字列照合ではなく、この型であることだけを信頼の根拠にする。
- 置き換えたのは利用者が対処できる意図的な拒否だけ: 別名の検証・重複・不在、クライアント名の検証、取り消したクライアントの再発行、非提供ツールの有効化・付与、登録アプリの上限・変更競合・再承認・検証・実行ファイルの重複(既存の `WriteUnique`。セキュリティレビューを受け、変換を制約違反全体(19)から該当する制約だけに絞った: 登録アプリは `SQLITE_CONSTRAINT_UNIQUE`(2067、`ux_registered_apps_file`)、別名は `SQLITE_CONSTRAINT_PRIMARYKEY`(1555、`(category, alias)`)。その他の制約違反は DB の固定文言になり、別の原因を「登録済み」と誤表示しない)、`SettingsStore.Save` の検証、DB 形式が新しい場合の拒否、App 側の登録入力・テーマ保存の検証。全 throw を機械的には置き換えていない。内部不変条件(`Unknown tool.`、`Unknown client.`、監査表の欠落、秘密の保存失敗、`ToolRegistry`・`ToolExecution` の規約違反など)は従来の型のまま(UI では分類別の固定文言になる)。
- 文言の変更: 英語だった 3 件を日本語にした(クライアント名の検証、取り消したクライアントの再発行、DB 形式が新しい場合)。UI 文言は日本語という規約に合わせ、復旧方法を含めた。その他の日本語の文言と復旧案内は変えていない。設定の検証文(英語の固定文)は既存の表示経路(`SaveSettingsAsync` の戻り値)と同じ文なので変えていない。
- `SafeMessage(Exception)` の分類: `UserFacingException` → 文言そのまま / `ToolFailureException` → 「Windows から必要な情報を取得できませんでした…」(MCP 向けの英文は出さない。従来と同じ)/ アクセス拒否・セキュリティ / SQLite / I/O / Win32・COM(`ExternalException`)→ それぞれの固定文 / その他(`ArgumentException`・`InvalidOperationException` を含む)→「予期しないエラーが発生しました。操作をやり直してください。」。固定文には型名を付ける(既存の非機密な診断情報)。
- `RunAsync` が回復して false を返す例外の集合は従来と同じ(`UserFacingException`、`ToolFailureException`、`InvalidOperationException`、`ArgumentException`、`IOException`、`SqliteException`、`UnauthorizedAccessException`、`SecurityException`)。取消・COM・致命的な例外は従来どおり伝播する(新たに握りつぶさない)。`IsBusy` は `finally` で戻す。`LatestValueSaver` の失敗時の再読込はそのまま。UI の例外処理で OS 書き込みを再試行しない。
- MCP の ToolResult・エラーコード・監査の固定文言、最終認可、開始点、retryable 契約は変更していない。変更したストアの例外は MCP の経路から投げられない(管理コンソール専用の書き込み)。
- 新しいログ・スタックトレースの保存・テレメトリーは追加していない。

### 回帰テスト

- `tests/Sysacta.App.Tests/SafeErrorTextTests.cs`(Windows CI): `ArgumentException`・`ArgumentNullException`・内部例外付きの `InvalidOperationException`・`ObjectDisposedException`・`IOException`・`FileNotFoundException`・`SqliteException`・`UnauthorizedAccessException`・`SecurityException`・`ToolFailureException`・`Win32Exception`・`COMException`・その他の合成例外に、合成のパス・SQL・トークン風の文字列を入れ、`SafeMessage` と `RunAsync` の表示に出ないこと(スタックトレースも)。分類ごとの復旧案内、`UserFacingException` はそのまま表示、`RunAsync` が false を返し busy を解除、回復しない例外は伝播して busy を解除、取消はエラー表示にしない、遅延保存の失敗で再読込。
- Infrastructure.Tests / Mcp.Tests: 別名(予約語・ID 形式・重複・不在)、クライアント名、再発行、非提供ツール、登録アプリ、設定、DB 形式の拒否が `UserFacingException` になることを、既存テストの期待型の変更で確認(条件は弱めていない)。内部不変条件の例外(`Unknown tool.` など)は従来の型のまま。

## 検証

| 環境 | 内容 | 結果 |
|---|---|---|
| Linux/WSL (.NET SDK 10) | `dotnet build Sysacta.sln -c Release` | 警告 0・エラー 0 |
| Linux/WSL | `dotnet test Sysacta.sln -c Release` | Core 1102、Mcp 181、Infrastructure 96 成功(レビュー対応後。Mcp は 2 回連続)。Windows.Tests は 62 件スキップ(Windows 専用)、App.Tests は WPF のため対象外 |
| Linux/WSL | `ConnectionLimitTests` を 3 回連続実行(初版) | 3 回とも 22 件成功 |
| Windows CI (`b4a2f1b`) | [run 47142710997](https://github.com/clagon/sysacta/actions/runs/47142710997)(job 144382274554): build / test / app smoke | build 警告・エラー 0。App 78、Core 1102、Infrastructure 96、Mcp 181、Windows 127 成功(計 1584、失敗 0)。スキップ 11 件はすべて Windows.Tests の実機テスト(実デバイスの音声・メディアセッション・DDC/CI ディスプレイが必要で、CI ランナーにはない)。app smoke 成功 |
| Windows CI (`09983b8`、PR レビュー対応後の最終コード) | [run 47146371111](https://github.com/clagon/sysacta/actions/runs/47146371111)(job 144395375984): build / test / app smoke | build 警告・エラー 0。App 78、Core 1102、Infrastructure 96、Mcp 181、Windows 127 成功(計 1584、失敗 0)。スキップ 11 件は上と同じ実機テスト。app smoke 成功。この後のコミットは本書の CI 記録のみ |

全体の並列実行で 1 回、既存の `AuditCapacityTests.Concurrent_writes_maintenance_queries_and_exports_stay_consistent_and_bounded` が失敗し、単独では成功、再実行の全体でも成功した。phase-2b-progress.md に記録済みの負荷による既存の不安定さで、今回の変更とは関係しない(3B の範囲外として未修正。引き続き記録する)。

## 独立レビュー

実装者と別のコンテキストで、コードレビューとセキュリティレビューを並行して実施した(対象 `cb69aea`。読み取りのみ。テストは隔離したループバックのテストホストだけ)。どちらも重大・高・中の指摘なし。

| 指摘 | 重要度 | 出典 | 対応 |
|---|---|---|---|
| 何も送らない接続は keep-alive 期限(30 秒)で閉じられ、ヘッダー期限(10 秒)ではない。文書が不正確で、テストは両方 1 秒のため区別できない | 低 | コード | 文書(README・security.md・本書)を訂正、テストを期限別に分離。既定値は変更しない(接続元ごとの上限が歯止め) |
| 非ループバック待受 + ローカル接続の実 TCP テストがない | 低 | コード | `On_an_all_interfaces_bind_local_clients_are_not_limited_individually` を追加 |
| `WriteUnique` が制約違反全体(19)を「登録済み」に変換 | 低 | セキュリティ | 2067 / 1555 に限定(上記) |
| `LastBuiltConnections` を `builder.Build()` の前に設定 | 軽微 | コード | 構築の後に移動 |
| 並行取得テストが少コアの CI で遅くなり得る(未観測) | 軽微 | コード | `Barrier` + 専用スレッドに変更 |
| 設定の検証文が英語のまま UI に出る | 情報 | セキュリティ | 既存の固定文で今回の範囲外(3D の UI 改修で扱う) |
| 内部不変条件の例外(`Unknown client.` など)は汎用の文言になる | 情報 | セキュリティ | 意図どおり |
| ブラウザーのページがループバックへ多数の接続を張れる(既存) | 情報 | セキュリティ | 残存リスクに追記 |

**再レビュー(`09de166`、対象 `cb69aea..09de166`)**: 新しい指摘なし。期限の記述とテストの分離、`0.0.0.0` 待受のテスト、`Barrier` 化、SQLite の拡張コード(別名の `(category, alias)` 主キー → 1555、`ux_registered_apps_file` → 2067)がスキーマと一致し、重複の既存テスト(INSERT・UPDATE の両経路)が実際に通ることを確認。`0.0.0.0` 待受のテストは開発機の Windows でファイアウォールの確認が出得る(CI では問題なし)。

**PR レビュー(リポジトリ所有者、head `b4a2f1b`)**: 本番コードにマージを妨げる問題なし。指摘は低 1 件。

| 指摘 | 重要度 | 対応 |
|---|---|---|
| `On_an_all_interfaces_bind_local_clients_are_not_limited_individually` が通常の `dotnet test` で `0.0.0.0` に待ち受ける(LAN から到達し得る、Windows Firewall の確認が出得る)。隔離したローカルテストホストだけという方針と揃える | 低 | テストを削除し、実際に受け付けたソケットの接続元でキーを確かめる単体テスト `Keys_come_from_the_peer_of_a_real_accepted_socket`(ループバックの一時リスナー)に置き換えた。確認範囲の分担は上記の回帰テストと manual-tests Y2 に記録。本番の接続制限・公開範囲は変更なし。自動テストで `IPAddress.Any` / `IPv6Any` に待ち受けるものがないことを確認 |

確認された主な点: 接続ミドルウェアは HTTP 解析・認証・DB より前で、全体上限はその外側(release/10.0 の `KestrelServerImpl.OnBind`)。拒否時は HTTP 応答・監査・DB なし。キーの正規化、`unknown` の共有キー、`0.0.0.0` 待受で遠隔の接続元がループバックを名乗れないこと(ローカルの中継を除く)、表の件数が開いている接続数以下、解放は `finally` で 1 回、起動ごとの表、`Build` を `try` に入れた変更で `ApplyAsync` の復元が維持されること。`UserFacingException` の全生成箇所が固定文(定数・自前の数値・`AppRules` / `AppSettings.Validate` / `RefusalText` の固定文)であること、App に他の例外文の表示経路がないこと、MCP の経路・認可・開始点・retryable・データ所有権に影響しないこと。

## 未確認事項

- 実際の Tailscale Serve 経由の正規 MCP 呼び出し・アイドル切断後の再接続・共有 peer の制約(3C: Y1)。テストホストでの確認は実機検証ではない。
- 非ループバック待受での別 PC からの接続元制限(3C: Y2)。
- 実機 UI での固定エラー表示と復旧案内(3C: Y3)。App.Tests は文言選択のロジックを確認するもので、ダイアログの画面確認ではない。

## 残存リスク

- 全体上限は接続ミドルウェアより前に適用されるため、接続元ごとの上限で拒否される接続も閉じるまでの短い間は全体の枠を使う。拒否された接続の張り直しを繰り返すと、その瞬間的な占有で正規の接続が拒否され得る。
- 4 つ以上の非ループバック接続元、IPv6 のアドレス分散(/64)、分散攻撃、ネットワーク層の飽和は防げない(DoS 耐性の完全保証は目的外)。既定のループバック待受 + TLS リバースプロキシ/ACL の推奨は変更しない。
- ループバックの接続元は個別に制限しない。同じ PC のプロセス(ローカルのブラウザーで開いたページが張る多数の接続を含む)や、ループバックへ転送するプロキシの後ろの利用者は、全体上限 64・期限・要求予算を共有する。プロキシの後ろの攻撃者が 64 本を保持すると、同じプロキシの正規利用者も新しい接続を張れない(ヘッダー期限・keep-alive 期限で解放は早まる)。
- 共有 NAT の後ろの非ループバック利用者は 16 本を共有する。
- TLS なしの `Http1AndHttp2` 待受では、Kestrel 10 は平文の HTTP/2(prior knowledge)を `GOAWAY`(`HTTP_1_1_REQUIRED`)で拒否する(再レビューで隔離した Kestrel 10 で確認)。将来 HTTP/2 を有効にしても、接続数の制限は要求数の制限ではない(要求予算が別に適用される)。
- `UserFacingException` の文言が固定文であることは型では強制できない。AGENTS.md ルール 5 とレビューで担保する。
