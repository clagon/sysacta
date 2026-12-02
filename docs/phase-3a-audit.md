# Phase 3A — 全体セキュリティ・設計監査報告

## 0. 監査の基準

| 項目 | 内容 |
|---|---|
| 監査対象 SHA | `d27b8239eeb90552131f16fa367505ebf0c7c5dc`(main、PR #26 のマージ。Phase 2C マージ `a0f151ae1e65e10c0c6b48012c8c8bccea91c859` からの差分は `docs/phase-3.md` のみ) |
| 監査ブランチ | `phase-3a-audit`(上記 SHA から作成。この報告書以外は変更しない) |
| 実施日 | 2026-12-02 |
| 監査者 | Claude Opus 5.5(Claude Code、単独の監査。独立した第二の監査は未実施。3B の再レビューで補う) |
| 作業環境 | WSL2 Ubuntu 24.04、.NET SDK 10.0.404(Linux では Windows 専用の挙動を実行できない) |
| 作業境界 | 本番コード・DB スキーマ・配布設定は未変更。実機の危険操作・負荷試験・外部への試験は未実施。再現には一時テスト(合成データ、実行後に削除し未コミット)のみ使用 |
| 改訂 | PR #27 のレビューを反映: S3-001 を全カテゴリの対象識別として中へ、S3-008 を共通安全境界の不一致として中へ見直し、S3-013 を追加、コード参照を `d27b823` のファイル内行番号に訂正、出荷判定の前提(§10)を追加。PR のレビューは文書の差分に対するもので、全体監査の代わりではない |

### 判定の表記

- **確信度**: 再現済み(テストで観測)/ 高(コードで経路を確認、未実行)/ 中(コードから推論、OS の挙動に依存)/ 低(仮説)。
- **重要度**: phase-3.md の定義(重大 / 高 / 中 / 低 / 情報)。到達性と影響で判断し、未確認は重要度とは別に記録する。
- **リリース阻害**: 初版(0.1.0)の出荷を止めるか。将来の機能提供の前提になるものは「提供時に阻害」と書く。

## 1. 実行したコマンドと結果

| コマンド | 結果 |
|---|---|
| `dotnet build Sysacta.sln -c Release`(Linux) | 成功、警告 0・エラー 0 |
| `dotnet test Sysacta.sln -c Release --no-build`(Linux) | Core 1088 成功 / Infrastructure 79 成功 / Mcp 148 成功 / Windows.Tests 76 成功・62 スキップ(Windows 専用)/ App.Tests は Linux 対象外。失敗 0 |
| Windows CI(run 46770939797、`a0f151a`、windows-latest、SDK 10.0.404 / runtime 10.0.15) | App 42 / Core 1088 / Infrastructure 79 / Mcp 148 / Windows 127 成功・11 スキップ、app smoke 成功。`d27b823` は docs のみの差分のためコードの証拠として有効。`d27b823` 自体の CI(run 46772056551)も成功 |
| `dotnet list Sysacta.sln package --vulnerable --include-transitive` | 全プロジェクト「脆弱なパッケージなし」(nuget.org の情報源。GitHub Advisory DB 由来。取得は成功) |
| `dotnet list ... --deprecated` | 非推奨なし |
| `dotnet list ... --outdated` | System.Management / Microsoft.Data.Sqlite 11.0.0、xunit.v3 4.x が存在(メジャー更新。本番の脆弱性情報はなし) |
| 一時テスト(Infrastructure.Tests、実行後削除) | S3-001(ネットワーク・ディスプレイ・音声の別名登録と解決)・S3-002 を再現(下記) |
| この報告書の PR の CI(`build-test`) | 初版コミット `e9d4392` で成功(run 46773495829)。改訂後の結果は PR で確認する |

Windows 実機・管理者起動・WinRT/COM/DDC/CI の実動作はこの監査で実行していない(3C)。

## 2. 指摘一覧(要約)

| ID | 重要度 | 確信度 | 概要 | リリース阻害 |
|---|---|---|---|---|
| [S3-001](#s3-001) | 中 | 再現済み(登録と解決。音声の実ツール経由は未再現) | 音声・ディスプレイ・ネットワークで別名が明示 ID より先に解決され、別機器の ID 形式の別名(未接続機器の ID・大小文字違い・旧 DB の行)がその ID を遮蔽する。提供中の音量・ミュート・輝度等の変更が別機器に向き得る | はい(現行の変更ツールに影響する範囲は初版の前に解消) |
| [S3-002](#s3-002) | 中 | 再現済み | 利用不可の変更ツールへのクライアント別付与を UI で保存でき、ストア層に可用性の検査がない(将来の提供時に権限が復活する) | 初版: いいえ / 該当ツールの提供時: はい |
| [S3-003](#s3-003) | 低 | 高(未再現) | Kestrel の同時接続上限 64 は要求予算より前で、接続元ごとの上限がない。非ループバック公開時に未認証の接続保持で正規クライアントを締め出せる | いいえ(非ループバック公開を推奨しない前提) |
| [S3-004](#s3-004) | 低 | 高 | CI が lockfile なしで npm パッケージ(推移的依存とインストールスクリプト)を取得・実行し、NuGet もロックファイルがない | 初版: いいえ / 3E の成果物生成ワークフロー: はい |
| [S3-005](#s3-005) | 低 | 高 | 非公開 COM(`IPolicyConfig`)の能力判定が、Experimental ツールが無効でも任意の tools/list・ツール画面で 1 回実行される | いいえ |
| [S3-006](#s3-006) | 低 | 中(未再現) | UI が `InvalidOperationException` / `ArgumentException` の `Message` を表示する(起動時エラーも同様)。Sysacta 以外が投げた同型の例外の文言が表示され得る | いいえ |
| [S3-007](#s3-007) | 低 | 高 | 電源遷移の保持中(シャットダウン取消後など)はローカル復旧 `display_restore_mode` も BUSY で拒否され、先にゲート解除が必要 | いいえ(3D で案内を確認) |
| [S3-008](#s3-008) | 中 | 高(コード確認。Windows の複数セッション・昇格境界は未確認) | 単一インスタンスの判定が `Local\`(セッション単位)だが DB は同一ユーザーで共有。2 つ目のインスタンスが DB の初期化・`RecoverInterrupted` を実行し、認可ゲート・リソースロック・電源ゲート・管理プロセスはプロセス内にしかないため、共通の排他・認可の前提が崩れる | はい(3B-1 の優先修正) |
| [S3-009](#s3-009) | 情報 | 高 | 開始点の後に投げられた `ToolFailureException` の `retryable` を executor が強制的に false にしない(現行ツールでの違反は未発見) | いいえ |
| [S3-010](#s3-010) | 情報 | 高 | ビルド環境の固定: `global.json` 10.0.100 + `latestFeature` でランナーの SDK に依存。自己完結 publish のランタイム版が不定。CI のテスト基盤テレメトリーは無効化していない | 3E で対応 |
| [S3-011](#s3-011) | 情報 | 高 | マイグレーション前のバックアップ `sysacta.db.v<N>.bak` はトークンハッシュ・Bluetooth の ID 鍵・登録アプリのパスを含み、削除されない | 3E(アンインストール/データ削除の設計に含める) |
| [S3-012](#s3-012) | 情報 | 高 | リポジトリにライセンスファイルがない | 3E(利用者の判断が必要) |
| [S3-013](#s3-013) | 中 | 高(未再現) | `audio_set_default_device` が指定方向の 3 役割だけをロックする一方、全 6 役割の変化を検証する。入力と出力を対象とする 2 要求が並行すると、互いの正当な変更を意図しない役割連動と判定し、途中で止まる | 初版: いいえ(Experimental・既定無効)/ 公開範囲の拡大時: はい。修正は 3B-1 を推奨 |

件数: 中 4(S3-001, S3-002, S3-008, S3-013)/ 低 5 / 情報 4。指摘件数は経路を確認できたものに限っている。**今回の確認範囲で重大・高は見つかっていないが、これは初版の出荷可否の判定ではない**。出荷判定の前提は §10 に示す。

## 3. 指摘の詳細

### S3-001

**別名が明示 ID より先に解決され、別機器の ID を遮蔽する(音声・ディスプレイ・ネットワーク)**

- 重要度: 中(初版は低としていたが、レビューを受けて提供中の変更ツールまで含めて見直した)/ 確信度: 再現済み(別名の登録と解決。音声は実ツール経由では未再現)/ リリース阻害: はい(提供中の変更ツールに影響する範囲は初版の前に解消する)
- 位置(`d27b823` のファイル内行番号):
  - 別名を先に解決: `src/Sysacta.Core/Tools/Audio/AudioTarget.cs:32-47`(`ResolveExplicit`、L39 で `aliases.Resolve(...) ?? device`)、`src/Sysacta.Core/Tools/Display/DisplayTarget.cs:14-34`(`Resolve`、L27-28)、`src/Sysacta.Core/Tools/Network/NetworkAdapters.cs:153-175`(`ResolveId`、L165)。Bluetooth だけは ID 形式を先に判定する(`BluetoothDevices.cs:125`)
  - 登録時の検査: `src/Sysacta.Infrastructure/AccessStore.cs:240-266`(`ValidateAlias`)。ID 形式として拒否するのは `bt-` と `net-` の小文字の正規形だけ(L254)。`display-` と音声の endpoint ID の形式は拒否しない。既知 ID との比較(L260)は、UI が渡すいまの一覧(`DevicesViewModel.cs:414` の `KnownIds`)と別名表の device_id に限られる
  - 照合規則: 別名は `COLLATE NOCASE`(`SysactaDatabase.cs:44`)。ディスプレイの ID 照合は `OrdinalIgnoreCase`(`DisplayTarget.cs:52-53`)。ネットワークの `ParseId` は大文字小文字を区別する(`NetworkAdapters.cs:138-142`)。音声の `GetEndpoint` の照合は OS 依存(未確認)
- ID の形式: ディスプレイ `display-` + 32 桁 16 進(OS のデバイスパスの SHA-256。`DisplayTopologyReader.cs:70`)、ネットワーク `net-` + 32 桁 16 進、Bluetooth `bt-` + 32 桁 16 進、音声は OS の endpoint ID(`{0.0.0.00000000}.{GUID}` 形式の文字列)。
- 成立条件(いずれもローカル利用者の登録操作か、旧 DB の行が必要。MCP から別名は登録できない):
  1. **未接続の機器**: 登録時にいない機器 B の ID 文字列を、機器 A の別名として登録する。ディスプレイの一覧はいま有効な表示先だけなので、取り外したモニターの ID が該当する。音声は `DeviceState.All` で列挙する(`CoreAudioEndpoints.cs:57`)ため、OS が記憶している機器は既知になり、該当するのは一度も接続していない機器の ID に限られる。ネットワークは存在しないアダプター。
  2. **大小文字違い**: `NET-<32 桁>` や `DISPLAY-<32 桁>` は正規形の判定をすり抜け、NOCASE の照合で正規形の入力に一致する。
  3. **旧 DB の行**: `a0f151a` より前には ID 形式の検査がなく、既存行の移行もない。ディスプレイと音声は現在も検査がない。
- 影響: クライアントが B の canonical ID を指定すると別名の照合が先に一致し、A に解決される。そのまま A に対して、提供中で既定 ON の `audio_set_volume`・`audio_set_mute`・`display_set_brightness`・`display_set_contrast`、既定 Off の `display_set_mode`・`display_set_input`・`display_set_power` が実行され得る。応答の対象は A の ID になるため、呼び出し側は結果の ID を確認すれば気付けるが、変更自体は実行済み。ネットワークは読み取りツールで別アダプターの値が返る(`network_set_adapter_enabled` は利用不可)。Bluetooth は遮蔽されない。
- 根拠/再現(合成データ、一時テストは削除済みで未コミット):
  - ネットワーク: 新規 DB で `SetAlias("network", a, B.ToUpperInvariant(), [a])` が成功し、`NetworkAdapters.ResolveId(store, B)` が `(a, ByAlias: true)` を返す。
  - ディスプレイ: 新規 DB で A だけが既知のときに `SetAlias("display", A, B, [A])` と `SetAlias("display", A, "DISPLAY-<32 桁>", [A])` が成功し、後で B が接続したトポロジー `[A, B]` で `DisplayTarget.Resolve(topology, store, B)` が A を返す(実際の `AccessStore` と `DisplayTarget` を使用)。
  - 音声: `SetAlias("audio", a, b, [a])`(b は endpoint ID 形式の別の ID)が成功し、`store.Resolve("audio", b を大文字化)` が a を返す。`AudioTarget.ResolveExplicit` はその結果をそのまま `GetEndpoint` に渡す(コードで確認。フェイクの endpoint を使った実ツール経由の再現は未実施)。
  - 未再現: Windows 実機での音声 endpoint ID の大小文字の扱い、旧 DB(`a0f151a` より前)からの移行後の挙動。
- 推奨修正(3B-1、既存の正当な ID・別名の契約はできるだけ維持する):
  - 全カテゴリで「ID 形式の入力は ID として扱い、別名にフォールバックしない」に統一する。先に 3B-1 で各カテゴリの canonical ID の実際の形式・OS の照合規則・大小文字を確認する(音声の endpoint ID は特に)。
  - `ValidateAlias` は、全カテゴリの ID 形式(大小文字を無視)と衝突し得る別名を新規登録・改名で拒否する。
  - 旧 DB の衝突する別名は、黙って削除・再紐付けしない。解決に使わず(無効)、デバイス画面で警告として明示し、利用者が改名・削除する。
- 回帰テスト(合成データ):
  - AccessStore: `display-`・`net-`・`bt-`・音声の ID 形式の別名を、小文字・大文字・混在のいずれでも拒否する(新規登録と改名)。
  - 未接続の機器: 登録時にない B の ID は別名にできない。登録済みの古い行があっても、後で B が現れたとき B の ID の入力は B に解決される(Display・Audio・Network。フェイクのトポロジー/endpoint)。
  - 旧 DB: マイグレーション前の DB に衝突する別名を入れて起動しても、行は削除されず、解決に使われず、一覧で警告になる。
  - 既存の契約: ID 形式でない別名の解決、別名の大小文字無視、予約語の拒否は従来どおり。

### S3-002

**利用不可の変更ツールへの付与が保存でき、将来の提供時に復活する**

- 重要度: 中 / 確信度: 再現済み / リリース阻害: 初版はいいえ(現在は executor の可用性検査で必ず拒否)、`bluetooth_connect` / `bluetooth_disconnect` / `network_set_adapter_enabled` を提供する版でははい
- 位置: `src/Sysacta.App/Views/ClientsPage.xaml:143`(付与のスイッチに可用性の条件がない)、`src/Sysacta.App/ViewModels/ClientsViewModel.cs:247-255`(注記は全体無効のみ)、`src/Sysacta.Infrastructure/AccessStore.cs:84-92,180-186`(`SetToolEnabled` / `SetClientGrant` に可用性の検査がない)
- 条件: 利用者がクライアント画面で利用不可のツールを「許可」にする。将来の版で該当ツールを提供に切り替え、利用者が全体で有効にする。
- 影響: その時点で保存済みの付与がすべてのクライアントに即時に効く(仕様 §6「将来の許可追加を既存トークンへ自動付与しない」に反する)。現在の版ではツール画面のスイッチは `IsAvailable` で無効化され(`ToolsPage.xaml:47`)、「すべて有効」も利用可能なものだけ(`ToolsViewModel.cs:93`)なので、全体の有効化は UI からはできない。phase-2c-progress.md の「ツール画面で有効化…を保存できる」は現行コードでは付与のみが該当する(文書の不一致)。
- 根拠/再現: 一時テストで `SetClientGrant(c, "bluetooth_connect", true)` と `SetToolEnabled("bluetooth_connect", true)` がどちらも保存されることを確認(ストア層は可用性を知らない)。executor 側の拒否は既存テスト(Core.Tests / Mcp.Tests の Bluetooth・Network 利用不可テスト)で確認済み。
- 推奨修正: (1) 提供に切り替える版で、該当ツールの `tools.enabled` と `client_permissions` をリセットするマイグレーション(追記のみ)を必須にする(phase-3.md 3B のとおり)。(2) 初版では、クライアント画面で利用不可のツールの付与スイッチを無効にし「この版では利用できません」と表示する。
- 回帰テスト: 提供版のマイグレーション後、以前の付与・有効化が残らない。クライアント画面で利用不可のツールを付与できない(App.Tests)。

### S3-003

**接続数の上限が要求予算より前にあり、接続元ごとの上限がない**

- 重要度: 低(ループバック既定。非ループバック公開時は可用性への影響が中程度) / 確信度: 高(コード確認、負荷試験は未実施) / リリース阻害: いいえ
- 位置: `src/Sysacta.Mcp/McpServerHost.cs:218-224`(`MaxConcurrentConnections = 64`、ほかの Kestrel 既定値は未変更)、`src/Sysacta.Mcp/RequestGuards.cs:57-66`(予算は要求単位)
- 条件: `0.0.0.0` や LAN の IP で待受け、攻撃者が TCP で到達できる。攻撃者は TCP 接続を 64 本開いてヘッダーを送らない/ゆっくり送る、または 1 要求ずつ送ってキープアライブで保持する。
- 影響: 接続の上限に達すると、正規クライアントの新しい接続は Kestrel が受け付けない。要求予算・認証予算は要求が届いてから数えるため働かない。Kestrel の既定(ヘッダーのタイムアウト 30 秒、キープアライブ 130 秒)で解放されるが、攻撃者は再接続を続けられる。ループバック待受け・Tailscale Serve 経由(接続元はプロキシ)では到達者が限られる。
- 根拠: 接続単位の制御はコード上に `MaxConcurrentConnections` 以外にない。安全な再現手順(3B、テストホスト上のみ): テスト用ホストを loopback・上限 4 で起動し、ソケットを 4 本開いて何も送らず保持 → 5 本目の正規要求が失敗することを確認。
- 推奨修正: 接続ミドルウェア(`ListenOptions.Use`)で接続元アドレスごとの同時接続数を制限(例 16)し、`KeepAliveTimeout`・`RequestHeadersTimeout` を短くする(例 10 秒/5 秒)。
- 回帰テスト: 1 アドレスの接続保持が上限を超えても、別アドレス(テストでは別の loopback アドレス 127.0.0.2)からの要求が処理される。

### S3-004

**CI の依存取得が固定されていない(npm の推移的依存、NuGet のロックファイル)**

- 重要度: 低 / 確信度: 高 / リリース阻害: 初版のコードには影響しない。3E で成果物を生成するワークフローを作る前に解消が必要
- 位置: `scripts/smoke-app.ps1:78`(`npm install --no-save --silent "@modelcontextprotocol/sdk@1.32.2"`、lockfile・`--ignore-scripts` なし)、`Directory.Packages.props`(`RestorePackagesWithLockFile` / `packages.lock.json` なし。phase-0-progress.md の OPS-01 の延期項目)
- 条件: npm 上の推移的依存の新しい版が侵害される。
- 影響: PR の CI(`contents: read`、秘密なし、`persist-credentials: false`)でインストールスクリプトが実行される。現在の権限では書き込み・秘密の漏えいはないが、テスト結果・artifact の改ざん(偽の成功)は可能。同じジョブで配布物を作るとサプライチェーン上の重大な経路になる。Actions は SHA 固定済み、`permissions: contents: read` で問題なし。
- 推奨修正: `scripts/ci/` に `package.json` と `package-lock.json` を置き `npm ci --ignore-scripts` にする。NuGet は `RestorePackagesWithLockFile` + CI で `--locked-mode`。配布ワークフローは PR CI と分離(phase-3.md 3E)。
- 回帰テスト: CI がロックファイルと異なる依存で失敗すること(`--locked-mode` / `npm ci` の挙動)。

### S3-005

**Experimental の非公開 COM が無効時にも生成される**

- 重要度: 低 / 確信度: 高 / リリース阻害: いいえ
- 位置: `src/Sysacta.Core/Security/Access.cs:76-92`(`AccessPolicy.Evaluate`。可用性を全体の有効より先に評価)、`src/Sysacta.Core/Tools/ToolExecutor.cs:64-65`(tools/list は全ツールを評価)、`src/Sysacta.Windows/Experimental/Audio/PolicyConfigDefaultEndpoints.cs:56-127,146-187`
- 条件: `audio_set_default_device` が無効(既定)のまま、認証済みクライアントが tools/list を呼ぶ、または利用者がツール画面を開く。
- 影響: プロセスで最初の 1 回、非公開 COM クラスを `CoCreateInstance` して QI する(結果はキャッシュ。vtable のメソッドは呼ばない)。spec §12 の「隔離・初期無効・機能単位で停止可能」に対して、無効でも非公開 COM を読み込む。COM クラスの読み込みで異常が起きた場合の影響はプロセス全体に及ぶ。実害の報告・再現はない。
- 推奨修正: `AccessPolicy.Evaluate` で `DefaultPolicy.Experimental` のツールは全体の有効を先に確認する(無効なら能力判定をしない)。ツール画面の表示は「無効(能力未確認)」とする。
- 回帰テスト: Experimental ツールが無効のとき、tools/list と tools/call で `GetAvailability` が呼ばれない(Core.Tests のフェイクで呼び出し回数を数える)。

### S3-006

**UI が型だけを根拠に例外の文言を表示する**

- 重要度: 低 / 確信度: 中(該当する例外の発生は未再現) / リリース阻害: いいえ
- 位置: `src/Sysacta.App/ViewModels/PageViewModel.cs:66-71`、`src/Sysacta.App/App.xaml.cs:45-50`
- 条件: Sysacta 以外(BCL・SQLite・WMI ラッパー等)が `InvalidOperationException` / `ArgumentException` を投げる。
- 影響: AGENTS.md ルール 5 は UI のエラー表示に例外メッセージを出さず固定文言にすることを求める。現在は「Sysacta 自身が投げる型」という前提で文言をそのまま表示しており、内部の文言(パス等)が出る可能性がある。ローカルの本人に対する表示で、外部への漏えいではない。
- 推奨修正: 利用者向け文言を持つ専用の例外型(例 `UserFacingException`)を Infrastructure/Core に設け、その型だけ `Message` を表示する。
- 回帰テスト: 任意の `InvalidOperationException("C:\\secret")` を投げる処理で、表示が固定文言になる(App.Tests)。

### S3-007

**電源遷移の保持中はローカル復旧も拒否される**

- 重要度: 低 / 確信度: 高 / リリース阻害: いいえ
- 位置: `src/Sysacta.Core/Tools/ToolExecutor.cs:118-127`(`ReleasesPowerGate` 以外の状態変更はすべてゲート対象)、`src/Sysacta.Core/Tools/Display/DisplayModeTools.cs`(`display_restore_mode` は `LocalOnly` だが `ReleasesPowerGate` ではない)
- 条件: 二次ディスプレイの表示モードを変更した後、シャットダウン/再起動が取り消される(または Running 中)。
- 影響: トレイ・デバイス画面の「表示モードを元に戻す」が BUSY になる。概要画面でゲートを解除すれば復旧できるため安全側だが、画面消失時の復旧手順が 2 段階になる。
- 推奨修正: コードは安全側のため変更を必須としない。3D で、復旧が BUSY のときに「電源操作の保持を解除してから」と案内しているか確認し、必要なら文言を追加する。
- 回帰テスト: ゲート保持中の `display_restore_mode` が BUSY で、案内文言が表示される(App.Tests)。

### S3-008

**単一インスタンスの範囲と共通安全境界の範囲が一致しない**

- 重要度: 中(初版は低としていたが、レビューを受けて共通安全境界の不一致として見直した)/ 確信度: 高(コードで経路を確認。Windows の複数セッション・昇格境界での再現は未確認)/ リリース阻害: はい(3B-1 の優先修正)
- 位置(`d27b823`): `src/Sysacta.App/Platform/SingleInstance.cs:22-37`(`TryAcquire`、L26 の `Local\Sysacta-{SID}`)、`src/Sysacta.App/App.xaml.cs:26`(try の外、`DispatcherUnhandledException` の登録前)、`src/Sysacta.App/SysactaRuntime.cs:36-50`(DB を開き `Migrate` → `AuthorizationGate` 生成 → `RecoverInterrupted`)、`src/Sysacta.Core/Tools/ToolExecutor.cs:34-45`(`ResourceLocks`・同時実行枠・`PowerTransitionGate` は executor のフィールド)、`src/Sysacta.Core/Tools/Apps/ManagedProcesses.cs`
- 前提の不一致: Mutex はログオンセッション単位だが、データディレクトリ(`%LOCALAPPDATA%\Sysacta`)と DB は同一ユーザーの全セッション・昇格/非昇格で共有される。共通安全境界のうち DB にあるもの(権限・監査容量の `BEGIN IMMEDIATE`)はプロセス間でも効くが、次はプロセス内にしかない。
  - `AuthorizationGate`: 取り消し・無効化の書き込みと開始点の判定を直列化する(SEC-01)。別プロセスの取り消しとは排他されないため、「取り消しが完了した後に新しい副作用は始まらない」という保証が成り立たない(開始点の DB 再照合と OS 書き込みの間に取り消しが入る)。
  - `ResourceLocks`: 同じ機器への 2 プロセスからの変更が直列化されない。
  - `PowerTransitionGate`: 片方の電源遷移(停止の保持など)中も、もう片方は状態変更を実行できる。
  - `ManagedProcesses`: 起動したプロセスの記録は起動したインスタンスだけが持つ。
  - 要求予算・認証枠・同時実行枠・監査の集約カウンターもプロセスごと。
- 成立条件と影響:
  - 同じユーザーが別セッション(RDP・ユーザー切り替え)で起動する、または、OS の既定の DACL で昇格/非昇格の間で Mutex を共有できない場合(未確認)。
  - 2 つ目のインスタンスは、1 つ目が動作中のまま DB を開いて `Migrate`(新しい版なら動作中の旧版の下でスキーマが変わる)と `RecoverInterrupted` を実行する。1 つ目の実行中の pending が `unknown/INTERRUPTED` に書き換えられ、監査が誤った記録になる。
  - ポートの bind 失敗は DB を開いた後で、サーバーの起動だけが失敗する。ローカルコンソール(動作確認・トレイの復旧操作・設定変更)は動く。設定でポートを変えれば 2 つ目のサーバーも起動できる。したがって bind 失敗は二重起動の防止にならない。
  - 昇格インスタンスが作った Mutex を非昇格の起動で開けない場合は、`TryAcquire` の例外で起動が失敗する(安全側だが、利用者には原因が分からない)。
- 推奨修正(3B-1): 同じデータディレクトリを使うプロセスが、DB の初期化・マイグレーション・`RecoverInterrupted` より前に排他的な所有権を取得し、終了まで保持する。方式(`Global\` の Mutex、データディレクトリ内のロックファイルの排他オープンなど)は、権限(ACL)、放棄された Mutex、クラッシュ時の解放、他ユーザーとの分離、昇格/非昇格の挙動を調べて必要最小限のものを選ぶ。同じセッションの再起動で既存のウィンドウを再表示する現在の動作は維持する。別セッション・別権限のため所有権を取得できない場合は、DB に触れずに安全に終了し、固定文言(例「Sysacta は別のセッションまたは別の権限で実行中です」)を表示する。
- 回帰テスト(合成 DB): 所有権を持つプロセスがあるとき、2 つ目は DB を開かず終了する(pending が書き換わらない)。起動の競合で所有権を得るのは 1 つだけ。所有者が異常終了した後は次の起動で所有権を取得でき、`RecoverInterrupted` が実行される。同じセッションの 2 回目の起動は既存のウィンドウを再表示する。
- 3C の確認(Windows 実機): 昇格中の非昇格起動、非昇格中の昇格起動、RDP/ユーザー切り替えでの同時起動、強制終了後の再起動。

### S3-009

**開始点後の失敗の再試行可否を executor が強制しない**

- 重要度: 情報 / 確信度: 高 / リリース阻害: いいえ
- 位置: `src/Sysacta.Core/Tools/ToolExecutor.cs:203-211,254-257`
- 内容: 開始点の後にツールが投げた `ToolFailureException` / 返した `Error` の `retryable` はそのまま返る。spec §9 は「副作用が未発生と判断できる場合に限り true」。電源遷移ツールは「開始後の Error は未実行」の規約で運用しているが、一般のツールでは規約(docs/tools.md)とレビューに依存する。全変更ツールを確認した範囲では、開始点の後に `retryable: true` を返す箇所は `power_release_gate` の `StillRunning`(ゲートは変更されていない)のみで、違反はなかった。
- 推奨修正(任意): `execution.HasStarted` のときは、`ToolDescriptor.Transition` 以外で `retryable` を false に固定するか、Core.Tests で全変更ツールのフェイクを使って検査する。

### S3-010

**ビルド環境の固定(3E)**

- 重要度: 情報 / 確信度: 高
- 内容: `global.json` は `10.0.100` + `rollForward: latestFeature`。CI はランナーに事前導入された SDK 10.0.404 / ランタイム 10.0.15 を使った(run 46770939797 のログ)。自己完結 publish に含まれるランタイムの版はランナーのイメージ更新で変わる。`Microsoft.Testing.Extensions.Telemetry` がテストの推移的依存にあり、CI で `DOTNET_CLI_TELEMETRY_OPTOUT` / `TESTINGPLATFORM_TELEMETRY_OPTOUT` を設定していない(本番バイナリには含まれない)。
- 推奨: 3E で SDK の正確な版(セキュリティ修正済みの最新パッチ)を固定し、publish したランタイムの版を記録する。CI でテレメトリーを無効化する。

### S3-011

**マイグレーションのバックアップに秘密に準じる情報が残る**

- 重要度: 情報 / 確信度: 高
- 位置: `src/Sysacta.Infrastructure/SysactaDatabase.cs:176-181`
- 内容: `sysacta.db.v<N>.bak` は削除されず、トークンのハッシュ・Bluetooth ID の HMAC 鍵(Phase 2C 以降の DB)・登録アプリのパスと固定引数・監査ログを含む。ユーザープロファイルの ACL で保護される(同一ユーザーは脅威モデル外)。security.md の復旧手順は `sysacta.db*` の退避を案内している。
- 推奨: 3E のアンインストール時データ削除・バックアップ/サポート資料の案内に含める。古いバックアップの保持数を決める。

### S3-012

**ライセンス未確定**

- 重要度: 情報 / 確信度: 高
- 内容: リポジトリにライセンスファイルがない。依存の ThirdPartyNotices も未作成(3E の作業)。phase-3.md のとおり利用者の判断が必要。

### S3-013

**既定オーディオデバイスの変更が入出力をまたいで排他されない**

- 重要度: 中 / 確信度: 高(コードで経路を確認。並行実行・実機での再現は未実施)/ リリース阻害: 初版はいいえ(Experimental・既定無効)、公開範囲を広げる版でははい。修正は 3B-1 を推奨
- 位置(`d27b823`): `src/Sysacta.Core/Tools/Audio/AudioSetDefaultDeviceTool.cs:81-97`(`ResolveTargetAsync`。ロックするのは対象機器と、指定方向の 3 役割のキーだけ)、L113 と L182(`ReadAllDefaults` で入力・出力の全 6 役割を読む)、L246-266(要求外の方向・役割の変化を `unrequested_changes` とし `VERIFICATION_FAILED` で中止)、L317-329(`ReadAllDefaults`)
- 条件: Experimental のツールを利用者が有効にし、入力を対象とする要求と出力を対象とする要求が並行する(同じクライアントでも別クライアントでも)。ロックのキーが重ならないため、executor は 2 つを同時に実行する。
- 影響: 一方の書き込みがもう一方の `before` と `after` の間に入ると、正当な操作による変化を「非公開 API の意図しない役割連動」と判定し、途中で止まる。結果は `partial` / `VERIFICATION_FAILED` になり、実際には成功した変更が失敗として報告される(副作用は要求どおりで、誤った機器への書き込みではない)。2 要求の両方が中止されることもある。
- 推奨修正(最小、3B-1): `ResolveTargetAsync` で、方向に関係なく全 6 役割の既存のロックキー(`AudioTarget.DefaultRoleKey`)を取得する。既定機器を対象とする音量・ミュートは従来どおり、その方向の multimedia のキーで直列化される。外部アプリや OS による既定の変更は排他できない限界は残る(既知の制約)。Experimental の公開範囲の拡大や実機での変更は不要。
- 回帰テスト(合成フェイク、同期点を使う): 出力の変更をフェイクの書き込み中に止めた状態で、入力の変更が開始点に入らずロック待ちになる。両方が完了した後、どちらも `unrequested_changes` を含まない。既定機器を対象とする `audio_set_volume` は、同じ方向の既定機器の変更と従来どおり直列化される。

## 4. 領域別の監査カバレッジ

「問題なし」はコードの経路と既存テストを確認したもの。「既存レビュー依拠」は各フェーズのレビュー・テストを証拠とし、この監査では要所だけを確認したもの(完全な再監査ではない)。

| 領域 | 判定 | 確認した内容(主な根拠) |
|---|---|---|
| HTTP / MCP | 問題なし(S3-003 を除く) | 設定ソースの全削除と Production 固定(`McpServerHost.cs:205-217`)、要求予算 → 認証枠 → Host/Origin → Bearer → クライアント予算 → `RecordUse` の順(`RequestGuards.cs:57-141`)、転送ヘッダー不使用、`/mcp` のみ・`/sse` 等は 404(Mcp.Tests `No_other_endpoints_are_exposed`)、stateless、例外文の非開示。IPv6 /64 分散・プロキシ共有の予算は既知(security.md)|
| 認証・認可 | 問題なし(S3-002 を除く) | 256 bit 乱数・`sya_` 形式、SHA-256 照合 + `FixedTimeEquals`(`ClientTokens.cs`)、毎回 DB 照合(キャッシュなし)、実行時に資格情報ハッシュを再照合(`Access.cs:99-107`)、能力 ∩ 全体 ∩ クライアント、LocalOnly は MCP から未知ツール(`ToolExecutor.cs:87`)、新規ツールは既存 DB で無効・未付与(`AccessStore.SyncTools`)、権限を狭める書き込みは `BeginUpdate` 内 |
| 入力と結果 | 問題なし(既知: SDK の重複キー) | 未知プロパティ・null・列挙の表記・数値の厳密化・制御文字(`ToolJson.cs:205-261`)、エラー文に値を含めない、`isError` は success 以外すべて、出力スキーマ。重複キーは SDK の辞書化で検出不能(security.md の既知事項)|
| 対象識別 | 指摘あり(S3-001 中) | 解決時に ID 固定、ロック後の再確認(音声の既定、ディスプレイのプライマリ、アプリの世代、プロセスの pid + 生成時刻)、別の機器への暗黙のフォールバックなし。ただし音声・ディスプレイ・ネットワークは別名を明示 ID より先に解決し、ID 形式の別名が別機器の ID を遮蔽する(S3-001)|
| 共通実行基盤 | 指摘あり(S3-008 中、S3-009 情報) | プロセス内では次を確認: 開始点の CAS と放棄(`ToolExecution.cs:55-87` の `BeginSideEffect`、L168 の `TryAbandon`)、取消の登録、開始前は「Nothing was changed」、開始後は unknown/accepted、ネイティブ実完了までロック・スロット・ゲートを保持(`HeldResources.Release`)、キュー上限、ロックの順序(`ResourceLocks` の序数順)、pending 監査の失敗で実行しない。これらはプロセス内の保証で、同じ DB を使う 2 つ目のインスタンスとの間では成り立たない(S3-008)|
| 電源・カテゴリ横断の排他 | 指摘あり(S3-013 中、S3-007 低) | 遷移と変更の原子的な判定(`PowerTransitionGate`)、開始前の終了は Idle、Lock は即 Idle、Sleep は開始点後の suspend→resume のみ、停止は保持、世代付きローカル解除。特権は複製トークンで開始点の後に 1 回だけ偽装し `RevertToSelf` 失敗で FailFast(`WindowsPower.cs:166-225`)。読み取りはゲート対象外。既定オーディオデバイスの変更は方向をまたいで排他されない(S3-013)|
| 永続化・監査 | 問題なし(S3-011 情報) | マイグレーションは追記のみ・前版のバックアップ・バージョン不一致で起動拒否、`synchronous=FULL`、`BEGIN IMMEDIATE` での容量判定・予約枠・HTTP 拒否の別枠、pending の保持と起動時の `INTERRUPTED`、CSV の数式注入対策、監査の許可リスト(数値・真偽・列挙と解決済み target のみ)|
| アプリ・プロセス | 問題なし(既存レビュー + 要所確認) | 昇格時の `app_launch` 非公開、`CreateProcessW` に検証済みパス・継承なし・`CREATE_SUSPENDED`、NT パスでのイメージ照合、再開直前の `BeginNextSideEffect(stillCurrent)`、拒否時の回収と unknown、終了は `ManagedProcesses` の同世代のみ、同一ハンドルで再検証。登録時の実行対象の規則(`ExecutablePolicy`)は既存テストに依拠 |
| Windows API・各ツール | 既存レビュー依拠(一部未確認) | 電源・アプリ・非公開 COM の能力判定は確認。音声 COM、DDC/CI・WMI、GSMTC、PDH/D3DKMT/WMI、トースト、IP Helper/WMI、WinRT Bluetooth はフェーズ別レビューと Windows.Tests に依拠し、実機の完了契約は未確認(§6)|
| UI・ローカル起動 | 指摘あり(S3-006。単一インスタンスは S3-008) | 例外の型名のみ表示、`asInvoker`、HKCU Run(昇格なし)、管理者表示、ツール画面で利用不可のスイッチ無効。トークン表示/コピーの画面挙動は App.Tests に依拠(3D で実操作確認)|
| 依存・ビルド・供給網 | 指摘あり(S3-004, S3-010, S3-012) | 中央パッケージ管理・脆弱性なし・非推奨なし、Actions の SHA 固定・`contents: read`・`persist-credentials: false`、警告をエラー扱い。配布・インストーラーは未実装(3E)|
| 容量・可用性 | 問題なし(S3-003 低) | 本文 256 KiB、同時実行 8 + 待機 32、クライアント 60/分、監査容量、列挙の上限(各ツール)、ハングの隔離。tools/list は executor の枠外で全ツールの評価(約 3 回の DB 読み取り × ツール数)を行うが、クライアント予算で上限がある(情報)|

## 5. 既知の制約・受容済みリスク(新規の欠陥ではない)

各進捗文書・security.md の記載を最新コードで確認した。修正済みのものはない(いずれも設計上の受容か、実機確認待ち)。

| 区分 | 内容 | 出典 | 扱い(提案) |
|---|---|---|---|
| 脅威モデル外 | 同一ユーザー権限のプロセスによる DB・設定・監査・ショートカット・ドライブ文字の改変、Bluetooth ID 鍵の平文保存 | security.md、2A/2C | 受容(文書化済み)|
| HTTP | プロキシ経由で接続元予算・拒否監査を共有、IPv6 /64 による分散、非ループバック HTTP の平文 | security.md、1A | 受容。リリースノートで案内 |
| 入力 | MCP SDK が重複キーを解消し Sysacta では検出できない | security.md | 受容(SDK の制約)|
| 監査 | 容量上限のリングバッファ、異常終了で集約カウンターが失われる、長い読み取りトランザクション中の WAL 伸長、最終監査の書き込み失敗で pending が残る(以後の容量を消費し、多数では fail-closed) | 1A、security.md | 受容 |
| 音声 | `IPolicyConfig` の破壊・ABI 変化、役割連動、`session_id` の鍵なしハッシュ | 1B、1B-EXP | Experimental のまま。3C の E1〜E4 は承認時のみ |
| ディスプレイ | 外部プロセスの DDC/CI と排他不可、電源・入力切替後の復帰不能、書き込み実機確認は 1 台のみ、ハング時はプロセス再起動まで使用不可 | 1C-1、1C-2 | 3C で機種別の提供範囲を決める |
| メディア | GSMTC の同一性・ID 保持の実機未検証(1D 文書で「重大なリスク」と記載)、操作の受理と完了の区別 | 1D | 3C 必須。証拠が揃わなければ変更系の提供範囲を縮小 |
| 電源 | resume 通知が届かない環境での保持、取消後のローカル解除、`SetSuspendState` の偽装トークン利用は非文書 | 1E | 3C(隔離環境・承認時のみ)|
| 監視 | D3DKMT の非文書値、WMI ハング時の全体 TIMEOUT、ネットワークドライブの `GetDriveTypeW` | 1F | 受容 |
| 通知 | 任意文章を Sysacta の名前で表示可能(フィッシング)、ロック画面への残存、AUMID の他プロセス利用 | 1G | 受容。付与を必要なクライアントに限る案内 |
| アプリ | 登録アプリ自体の機能は制限できない、禁止リストは補助、ウィンドウハンドル再利用の競合 | 2A | 受容(利用者の登録判断)|
| ネットワーク | `network_set_adapter_enabled` は利用不可(完了契約なし)、WMI `InvokeMethod` にタイムアウトなし | 2B | 初版は非提供。提供時は S3-001/S3-002 の解消が前提 |
| Bluetooth | 接続/切断は利用不可、ペアリング済みセレクターの列挙が無線問い合わせをしないことは推論、`IsConnected` の意味 | 2C | 初版は非提供。B2 を 3C で確認 |
| 配布 | 未署名バイナリの SmartScreen / Smart App Control による制限 | security.md、phase-0 | 3E で利用者が署名を判断 |

## 6. 未検証機能・未確認事項

この監査で確認していないもの。「問題なし」に数えない。

- Windows 実機での全カテゴリの完了契約・読み戻し・デバイス消失(manual-tests.md の未実施項目すべて)。
- 管理者起動での挙動(通知、アプリ起動の非公開化の表示、ネットワーク変更の可用性)。
- S3-003 の接続保持による締め出し(負荷試験は未実施)。
- S3-008 の Mutex の ACL とセッション間・昇格境界の挙動(Windows での再現は未実施)。
- S3-001 の音声の実ツール経由の再現、Windows の音声 endpoint ID の大小文字の扱い、旧 DB(`a0f151a` より前)の別名行の実データでの挙動。
- S3-013 の並行実行による再現(コードでの確認のみ)。
- SQLitePCLRaw 2.1.13 が同梱する SQLite の版と既知の脆弱性(NuGet の脆弱性情報には該当なし。SQLite 本体の CVE は別途確認が必要)。
- npm 依存(`@modelcontextprotocol/sdk@1.32.2` と推移的依存)の脆弱性監査(`npm audit` 未実施。CI 専用)。
- 独立した第二の監査者によるレビュー。

## 7. 3B の優先順位(提案)

重大・高は見つかっていない。中の 4 件を 3B-1 で先に扱う。

**3B-1(初版の前に解消)**

1. **S3-001**(中): 全カテゴリの canonical ID の形式と照合規則を確認し、ID 形式の入力は別名にフォールバックしない、衝突し得る別名は登録・改名で拒否、旧 DB の衝突する別名は削除せず無効化して警告。
2. **S3-008**(中): データディレクトリの排他的な所有権を、DB の初期化・マイグレーション・`RecoverInterrupted` の前に取得し、終了まで保持する。取得できなければ固定文言で安全に終了する。
3. **S3-002**(中): クライアント画面で利用不可ツールの付与を不可にし、将来の提供時のリセットマイグレーションの要件を tools.md に明記。
4. **S3-013**(中): 既定オーディオデバイスの変更で全 6 役割のロックキーを取得する(Experimental のままでよい)。

**3B-1 の後**

5. **S3-004**(低、3E の前提): npm/NuGet のロックファイル。
6. **S3-005 / S3-006 / S3-003**(低): Experimental の評価順、利用者向け例外型、接続元ごとの接続上限。
7. **S3-007 / S3-009**: 文言、executor の規約テスト(任意)。

**3B の再確認**: この監査は単独の監査者によるもので、Windows API の各カテゴリは既存のレビューに依拠している。3B の修正の後、この監査とは別のレビュー担当が、共通安全境界(認可ゲート・開始点・ロック・電源ゲート・対象識別・プロセス間の所有権)をカテゴリ横断で再確認する。

## 8. 3C の検証候補

- phase-3.md の表に加えて: S3-008(昇格中の非昇格起動、別セッション)、S3-007(ゲート保持中の表示モード復旧の案内)。
- S3-008 の修正後: 昇格/非昇格・RDP/ユーザー切り替えでの同時起動、強制終了後の再起動で、所有権の取得と固定文言を確認する。
- 1D の GSMTC 同一性(文書上「重大なリスク」)を最優先。証拠が揃わなければメディア変更系の提供範囲を見直す。
- 2C B2(列挙による無線動作)は読み取りツールの安全性に関わるため、Bluetooth 読み取りの提供判断の前提にする。

## 9. 3E の配布リスク

- SDK/ランタイムの正確な版の固定と記録(S3-010)、ロックファイル(S3-004)、配布ワークフローを PR CI と分離。
- npm 依存の監査(`npm audit` 相当)と、同梱 SQLite 本体の版・既知の脆弱性の調査(§6)。
- 配布物に DB/WAL/バックアップ(S3-011)・ログ・テスト用秘密を含めない検査。
- アンインストール時のデータ削除範囲に `sysacta.db*`(バックアップを含む)とショートカット・Run キーを含める。
- ライセンスと ThirdPartyNotices(S3-012)、未署名時の制限の明記。

## 10. 出荷判定の前提

この報告書は「今回の確認範囲で重大・高を発見していない」ことを示すもので、初版の最終的な出荷可否を判定するものではない。出荷判定には少なくとも次が揃っている必要がある。

- 3B-1 で S3-001・S3-002・S3-008・S3-013 が解消され、回帰テストが CI(windows-latest)で成功している。
- 3B で、この監査とは別のレビュー担当による共通安全境界の横断再確認が済んでいる(§7)。
- 3C の必須の実機証拠が揃っている(phase-3.md の表、§8。とくに GSMTC の同一性、S3-008 の複数セッション・昇格境界)。証拠が揃わない機能は提供範囲から外す。
- 3E の未決事項が解決している: npm 依存と同梱 SQLite 本体の脆弱性調査、SDK/ランタイムの版の固定(S3-010)、ロックファイル(S3-004)、署名の判断、ライセンスと ThirdPartyNotices(S3-012)、アンインストール時のデータ削除(S3-011)。
- PR のコードレビュー(この報告書の PR へのレビューを含む)は差分に対するもので、全体監査の代わりにはならない。
