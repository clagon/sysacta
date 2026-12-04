# Phase 3B-3 依存関係の固定・ビルド再現性 — 進捗と判断

対象: [phase-3b-3.md](phase-3b-3.md)。監査基準: [phase-3a-audit.md](phase-3a-audit.md)(S3-004、S3-010 の一部)。

| 項目 | 値 |
|---|---|
| 基点(最新 main) | `3acc942e09a52fe9b25626f9cb021272cc954a69`(#32 3B-3 定義のマージ後) |
| ブランチ | `phase-3b-3` |
| 実装 SHA | `206e9e1`(初版)、`0f16153`、`f4c6bec`(独立レビュー対応。最終コード) |
| PR | [clagon/sysacta#33](https://github.com/clagon/sysacta/pull/33)(自動マージなし) |

本番コード・権限・DB スキーマ・ツール契約・直接依存の版・TFM は変更していない。

## 対応範囲

| ID | 対応 | 3E に残るもの |
|---|---|---|
| S3-004 | NuGet は全 12 プロジェクトの `packages.lock.json` + CI の固定 restore。npm は `scripts/ci/package.json` / `package-lock.json` + `npm ci --ignore-scripts` | 配布ワークフローの分離、再監査 |
| S3-010(一部) | SDK を正確な版に固定、CI の版の一致検査、テレメトリー無効化、Node/npm の版固定 | 自己完結 publish のランタイム/RID の固定と記録 |

## 固定方法

- `Directory.Build.props` の `RestorePackagesWithLockFile`。版の宣言は引き続き `Directory.Packages.props` だけ(中央管理・推移的固定を維持)。ロックは `dotnet restore`(空の専用パッケージキャッシュ)で生成し、手で編集していない。
- `NuGet.Config`: 利用者・マシン設定のソース、フォールバックフォルダー、無効化ソース、ソースマッピングを `clear` し、`https://api.nuget.org/v3/index.json` だけにする。署名・TLS・ハッシュ検証の設定は変更していない。開発者のグローバル設定は変更していない。
- `scripts/ci/restore-locked.ps1`(CI の restore): (1) すべての追跡 csproj にロックがあること、(2) `dotnet restore Sysacta.sln --locked-mode`、(3) restore がロックを作成・変更していないこと、(4) ロックの全パッケージが `obj/project.assets.json` に解決されていること(`packagesToPrune` にあり版が上限以下のものは除く)。失敗時に通常の restore へ戻る経路はない。build は `--no-restore`、test は `--no-build` のまま。
- (1) と (4) が必要な理由(隔離コピーで確認): `--locked-mode` だけでは、ロックが欠落していると黙って再生成して終了コード 0。また推移的依存の `resolved` だけを下げた改変(`NAudio.Core` 3.3.0 → 3.2.0)は restore も Release build も終了コード 0・警告 0 で、そのパッケージが `project.assets.json` から消える。(4) は当初 assets との完全一致で実装し、Windows CI(run 47163350702)で失敗した(Windows ではデスクトップの共有フレームワークが SystemEvents などを除外する)。次にロック内の依存の整合性検査(`0f16153`)に置き換えたが、独立レビューで 2 箇所を同時に改変すると回避できると指摘され、除外分を許可する assets 照合にした。
- npm: `scripts/ci/run-mcp-client.ps1`(smoke から呼ぶ)が一意な一時ディレクトリへ `mcp-client.mjs` / `package.json` / `package-lock.json` をコピーし、`npm ci --ignore-scripts --no-audit --no-fund --registry=https://registry.npmjs.org/`。失敗なら例外で終了して `node` を実行しない。終了時にそのディレクトリだけを削除する。ロックは npm 11.21.3 の `npm install --package-lock-only --ignore-scripts` で生成。
- 更新手順は README の「Pinned dependencies」。**NuGet のロックの再生成は WSL/Linux で行う**: Windows で `--force-evaluate` すると除外分がロックから消え、Linux の固定 restore が失敗する(独立レビューが pruning を模擬して確認。実 Windows での再生成は未確認)。Linux 生成のロックが Windows の固定 restore を通ることは CI で確認済み。グラフを変える `RestoreEnablePackagePruning=false` は採用しない。

## 版の選定(2026-12-04 時点)

| 対象 | 版 | 根拠 |
|---|---|---|
| .NET SDK | 10.0.404 | 公式 release metadata(`builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json`)で最新の SDK。2026-11-10 のセキュリティリリース(runtime 10.0.15)に対応。.NET 10 は LTS、active、2028-11-14 まで。直近の成功 CI(run 47148094168)と同じ版。`rollForward: disable`、`allowPrerelease: false` |
| Node.js | 24.23.0 | 24 "Krypton" LTS(2028-04-30 まで。2026-10-20 から maintenance)の最新(2026-11-30)。2026-11-10 のセキュリティ版 24.22.3 を含む。26 は LTS になって約 5 週間のため、成熟した 24 を選んだ。SDK 1.32.2 の `engines`(>=18)と全依存の下限(最大 >=20)を満たす |
| npm | 11.21.3 | Node 24.23.0 に同梱。グローバル更新はしない。lockfileVersion 3 |
| `actions/setup-node` | v7.1.0 `949feb2413d6458794dcd2491c4babbbce0c15c1` | タグが指すコミットを GitHub API で確認。`node24` ランタイム。v7.2.0 は公開 2 日のため見送り。`package-manager-cache: false` |

Actions 自体を動かす Node(ランナー同梱)と、smoke のクライアントを動かす Node(setup-node)は別。既存の `checkout` v4.4.0 / `setup-dotnet` v4.3.1 / `upload-artifact` v4.6.2 の「Node 20 非推奨」警告(run 47148094168。ランナーが Node 24 で強制実行)は、動作に影響がないため更新していない。

Python(smoke の SQLite fixture、標準ライブラリのみ)とランナーラベル `windows-latest` は固定していない。版とイメージは CI の「Check and record tool versions」に記録する。

CI の追加: `DOTNET_CLI_TELEMETRY_OPTOUT=1` / `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`(全通信の停止を保証するものではない)、版の一致検査、固定 restore、固定の失敗経路の検査(`scripts/ci/verify-pinning.ps1`)。`contents: read`、`persist-credentials: false`、トリガー、artifact の範囲は変更なし。

## 固定前後の依存グラフ

基点コミットを別ディレクトリに展開し、同じ SDK・空のキャッシュで restore して `dotnet list Sysacta.sln package --include-transitive --format json` を比較した: 12 プロジェクト・220 エントリで**差分なし**(固有パッケージ 53、うち直接 11)。直接・推移的とも版の変更・消失はない。限界: 比較は同日の WSL/Linux の解決で、過去の CI 時点の推移的依存を復元したものではない。npm は基点では `npm install --no-save` が実行時に解決しており、固定前のグラフは残っていない。今回のロックは生成日の解決結果。

### 生成したロック(NuGet)

| ファイル | TFM | Direct | Transitive | CentralTransitive |
|---|---|---|---|---|
| `src/Sysacta.App/packages.lock.json` | net10.0-windows10.0.19041 | 3 | 24 | 5 |
| `src/Sysacta.Core/packages.lock.json` | net10.0 | 0 | 0 | 0 |
| `src/Sysacta.Infrastructure/packages.lock.json` | net10.0 | 1 | 5 | 0 |
| `src/Sysacta.Mcp/packages.lock.json` | net10.0 | 1 | 2 | 1 |
| `src/Sysacta.Windows/packages.lock.json` | net10.0-windows10.0.19041 | 2 | 3 | 0 |
| `tests/DataLockHolder/packages.lock.json` | net10.0 | 0 | 5 | 1 |
| `tests/HarmlessTarget/packages.lock.json` | net10.0 | 0 | 0 | 0 |
| `tests/Sysacta.App.Tests/packages.lock.json` | net10.0-windows10.0.19041 | 3 | 42 | 8 |
| `tests/Sysacta.Core.Tests/packages.lock.json` | net10.0 | 3 | 18 | 0 |
| `tests/Sysacta.Infrastructure.Tests/packages.lock.json` | net10.0 | 3 | 23 | 1 |
| `tests/Sysacta.Mcp.Tests/packages.lock.json` | net10.0 | 4 | 34 | 2 |
| `tests/Sysacta.Windows.Tests/packages.lock.json` | net10.0-windows10.0.19041 | 3 | 21 | 2 |

`Sysacta.Core` と `HarmlessTarget` はパッケージ依存がなく、空のグラフ。RID 別のグラフはない(3E)。

製品に入り得るパッケージ(太字は直接参照): **CommunityToolkit.Mvvm 8.4.2**, H.GeneratedIcons.System.Drawing 2.4.1, H.NotifyIcon 2.4.1, **H.NotifyIcon.Wpf 2.4.1**, **Microsoft.Data.Sqlite 10.0.15**, Microsoft.Data.Sqlite.Core 10.0.15, Microsoft.Extensions.AI.Abstractions 10.11.0, Microsoft.Extensions.Caching.Abstractions 10.0.14, Microsoft.Extensions.Configuration.Abstractions 10.0.14, Microsoft.Extensions.DependencyInjection.Abstractions 10.0.14, Microsoft.Extensions.Diagnostics.Abstractions 10.0.14, Microsoft.Extensions.FileProviders.Abstractions 10.0.14, Microsoft.Extensions.Hosting.Abstractions 10.0.14, Microsoft.Extensions.Logging.Abstractions 10.0.14, Microsoft.Extensions.Options 10.0.14, Microsoft.Extensions.Primitives 10.0.14, Microsoft.Win32.SystemEvents 10.0.0, **ModelContextProtocol 2.4.0**, **ModelContextProtocol.AspNetCore 2.4.0**, ModelContextProtocol.Core 2.4.0, NAudio.Core 3.3.0, **NAudio.Wasapi 3.3.0**, SQLitePCLRaw.bundle_e_sqlite3 2.1.13, SQLitePCLRaw.core 2.1.13, SQLitePCLRaw.lib.e_sqlite3 2.1.13, SQLitePCLRaw.provider.e_sqlite3 2.1.13, System.CodeDom 10.0.15, System.Drawing.Common 10.0.0, **System.Management 10.0.15**, System.Numerics.Tensors 9.0.0, **WPF-UI 4.3.0**, WPF-UI.Abstractions 4.3.0

テスト専用: Microsoft.ApplicationInsights 2.23.0, Microsoft.Bcl.AsyncInterfaces 6.0.0, Microsoft.CodeCoverage 18.12.0, **Microsoft.NET.Test.Sdk 18.12.0**, Microsoft.Testing.Extensions.Telemetry 1.9.1, Microsoft.Testing.Extensions.TrxReport.Abstractions 1.9.1, Microsoft.Testing.Platform 1.9.1, Microsoft.Testing.Platform.MSBuild 1.9.1, Microsoft.TestPlatform.ObjectModel 18.12.0, Microsoft.TestPlatform.TestHost 18.12.0, Microsoft.Win32.Registry 5.0.0, xunit.analyzers 1.27.0, **xunit.runner.visualstudio 3.1.5**, **xunit.v3 3.2.2**, xunit.v3.assert 3.2.2, xunit.v3.common 3.2.2, xunit.v3.core.mtp-v1 3.2.2, xunit.v3.extensibility.core 3.2.2, xunit.v3.mtp-v1 3.2.2, xunit.v3.runner.common 3.2.2, xunit.v3.runner.inproc.console 3.2.2

npm(`scripts/ci`、直接は @modelcontextprotocol/sdk のみ、95 エントリ。smoke 専用で製品に入らない): @hono/node-server 2.1.11, @modelcontextprotocol/sdk 1.32.2, accepts 2.0.0, ajv 8.20.0, ajv-formats 3.0.1, body-parser 2.4.0, bytes 3.1.2, call-bind-apply-helpers 1.0.2, call-bound 1.0.4, content-disposition 2.0.1, content-type 1.0.5, content-type 2.1.0, cookie 0.7.2, cookie-signature 1.2.2, cors 2.8.6, cross-spawn 7.1.2, debug 4.4.3, depd 2.0.0, dunder-proto 1.0.1, ee-first 1.1.1, encodeurl 2.0.3, es-define-property 1.0.1, es-errors 1.3.0, es-object-atoms 1.1.2, escape-html 1.0.3, etag 1.8.1, eventsource 3.0.7, eventsource-parser 3.1.1, express 5.3.0, express-rate-limit 8.7.5, fast-deep-equal 3.1.3, fast-uri 3.1.9, finalhandler 2.1.1, forwarded 0.2.0, fresh 2.0.0, function-bind 1.1.2, get-intrinsic 1.3.0, get-proto 1.0.1, gopd 1.2.0, has-symbols 1.1.0, hasown 2.0.4, hono 4.13.23, http-errors 2.0.1, iconv-lite 0.7.3, inherits 2.0.4, ip-address 10.7.7, ipaddr.js 1.9.1, is-promise 4.0.0, isexe 2.0.0, jose 6.2.19, json-schema-traverse 1.0.0, json-schema-typed 8.0.2, math-intrinsics 1.1.0, media-typer 1.1.1, merge-descriptors 2.0.0, mime-db 1.54.0, mime-types 3.0.2, ms 2.1.3, negotiator 1.1.0, object-assign 4.1.1, object-inspect 1.14.0, on-finished 2.4.2, once 1.4.0, parseurl 1.3.3, path-key 3.1.1, path-to-regexp 8.4.2, pkce-challenge 5.0.2, proxy-addr 2.0.8, qs 6.17.1, range-parser 1.3.0, raw-body 3.0.2, require-from-string 2.0.2, router 2.3.0, safer-buffer 2.1.2, send 1.2.1, serve-static 2.2.1, setprototypeof 1.2.0, shebang-command 2.0.0, shebang-regex 3.0.0, side-channel 1.1.1, side-channel-list 1.0.1, side-channel-map 1.0.1, side-channel-weakmap 1.0.2, statuses 2.0.2, toidentifier 1.0.1, type-is 2.1.0, unpipe 1.0.0, vary 1.1.2, which 2.0.2, wrappy 1.0.2, zod 4.6.7, zod-to-json-schema 3.25.2

全エントリの `resolved` は `https://registry.npmjs.org/`、`integrity` は sha512。git・ローカル参照、`hasInstallScript`、非推奨はなし。直近の公開は jose 6.2.19(11-30)、cross-spawn 7.1.2(11-29)、ip-address 10.7.7(11-28)(いずれも registry の公開日時)。

## 脆弱性確認(2026-12-03T17:26Z = 2026-12-04 JST)

| 対象 | コマンド | 終了コード | 結果 |
|---|---|---|---|
| NuGet(推移的含む) | `dotnet list Sysacta.sln package --vulnerable --include-transitive`(ソース nuget.org) | 0 | 全 12 プロジェクトで既知の脆弱性なし |
| NuGet Audit | locked restore(`NuGetAudit=true` / mode `all` / level `low` が SDK の既定値であることを `-getProperty` で確認。nuget.org の脆弱性データの参照をログで確認) | 0 | NU190x なし。`TreatWarningsAsErrors` のため検出は CI の restore を失敗させる想定(抑制なし) |
| NuGet 非推奨 | `... --deprecated --include-transitive` | 0 | テスト専用の Microsoft.Testing.* 1.9.1 が Legacy(xunit.v3 3.2.2 経由)。脆弱性ではないため更新しない |
| npm(推移的含む) | `npm audit --json` | 0 | info/low/moderate/high/critical すべて 0(95 件) |
| npm 署名 | `npm audit signatures` | 0 | 95 件の registry 署名を検証(うち 17 件は attestation あり) |

依存の更新はしていない。npm audit は CI の必須ステップにしない(smoke 専用の依存で、監査データの変化やサービス障害で無関係の PR が止まる)。更新手順と 3E の必須確認にする。NuGet Audit は既定の restore の一部としてそのまま有効。結果はこの時点のデータベースによるもので、安全の証明ではない。

## 負の検証(隔離した一時コピー・専用キャッシュ。WSL/Linux、dotnet / npm を直接実行)

| 内容 | 結果 |
|---|---|
| 基点からの固定 restore(空のキャッシュ) | 成功、ロック変化なし |
| 中央版の変更 / 直接参照の追加 | NU1004 で失敗 |
| `contentHash` の改変(空・温まったキャッシュの両方) | NU1403 で失敗 |
| ロックから推移的依存のエントリを削除 | NU1102 で失敗 |
| ロックの推移的依存の `resolved` を下げる | **`--locked-mode` は成功**(上記。検査 (4) を追加。親の参照も削除する 2 箇所改変も (4) で検出(Linux で確認)) |
| ロックの欠落 | **`--locked-mode` は黙って再生成して成功**(検査 (1) を追加) |
| 固定した SDK がない(`global.json` を未導入の版に) | `dotnet` が非 0 で終了 |
| locked restore / 通常の restore / build の繰り返し | ロック変化なし |
| npm: `package.json` とロックの不一致 / ロック欠落 | `npm ci` が EUSAGE で失敗 |
| npm: `integrity` の改変(空のキャッシュ) | EINTEGRITY で失敗 |
| npm: 正常な `npm ci --ignore-scripts` を 2 回 | 成功、ロック変化なし |
| npm: 合成ローカル fixture(root の preinstall、依存の postinstall) | `--ignore-scripts` でマーカーは作られない |

`.ps1` の失敗経路(固定 restore の検査、失敗時に MCP クライアントを実行しないこと、対照つきのライフサイクルスクリプト)は、この WSL に PowerShell がないため、Windows CI の `verify-pinning.ps1`(使い捨てコピー、合成データ)で確認する。作業中、ローカルへの PowerShell の導入と一括検証スクリプトの実行は作業環境の権限確認で拒否されたため行っていない。

## テスト

| 環境 | コマンド | 結果 |
|---|---|---|
| WSL/Linux(SDK 10.0.404) | `dotnet restore --locked-mode` → `dotnet build -c Release --no-restore` | 警告 0・エラー 0 |
| WSL/Linux | `dotnet test Sysacta.sln -c Release --no-build -m:1` | Core 1102、Infrastructure 96、Mcp 181、Windows 76 成功・62 スキップ(Windows 専用)。App.Tests は WPF のため対象外 |
| Windows CI(run [47447455283](https://github.com/clagon/sysacta/actions/runs/47447455283)、`f4c6bec`) | 固定 restore、固定の失敗経路の検査、build(警告 0・エラー 0)、test、app smoke | 全ステップ成功。App 78、Core 1102、Infrastructure 96、Mcp 181、Windows 127 成功・11 スキップ(音声・ディスプレイ・メディア・既定デバイス変更の実機系。CI では有効にしない) |

CI の環境(同 run): dotnet 10.0.404、node v24.23.0、npm 11.21.3、Python 3.12.10、runner image win25-vs2026 20261129.326.1。smoke では独立した TypeScript クライアントで、認証、tools/list(`audio_get_state` のみ)、呼び出し(ランナーに音声デバイスがなく `TARGET_NOT_FOUND`)、未付与ツールの `PERMISSION_DENIED` を確認した。

`verify-pinning.ps1` の確認(11 件すべて ok): 無改変の restore 成功、宣言とロックの版の不一致、ロック欠落、`contentHash` の改変、推移的依存の版の引き下げ、親の参照も削除した引き下げ、固定 install でクライアントに到達、`package.json` とロックの不一致、失敗後にクライアントを実行しない、`package-lock.json` の欠落、ライフサイクルスクリプトが実行されない(対照の `npm ci` では root と依存の両方が実行される)。

Actions の警告は、上記の Node 20 非推奨の 1 件(`checkout` / `setup-dotnet` / `upload-artifact`)。ログには Actions 内部の Node の `DEP0040` / `DEP0169` の非推奨メッセージもある。いずれもビルド警告ではない。

途中の失敗: run 47163350702(`206e9e1`)は固定 restore の照合の誤検知で失敗。run 47445179916(`0f16153`)は全ステップ成功。

## 独立レビュー

実装に関与していない別のエージェントがコードとセキュリティの観点で読み取り専用レビューを行った(対象 `3acc942..0f16153`)。重大の指摘はなし。ロックの取得元・integrity(95 件が registry のメタデータと一致)、直接依存の版が不変であること、Actions 4 件の SHA とタグの一致、版の選定、最小権限の維持を確認。

| 指摘 | 重要度 | 対応 |
|---|---|---|
| 初版の assets 照合が Windows CI で誤検知 | 高 | `0f16153` で解消(その後、下の指摘で再修正) |
| ロック内の整合性検査は 2 箇所の改変で回避でき、ネイティブ SQLite も黙って脱落し得る | 中 | `packagesToPrune` を許可する assets 照合に変更。`verify-pinning.ps1` に 2 箇所改変を追加 |
| Windows でロックを再生成すると Linux の固定 restore が壊れる | 中 | 再生成は WSL/Linux と README / AGENTS.md に明記(CI は検出しない。残存リスク) |
| 推移的依存を正しい `contentHash` 付きで引き上げる、参照だけを変える等の手編集は通る | 低 | 残存リスクに記録 |
| README / security.md の説明が検査と不一致 | 低 | 修正 |
| 負の検証の対照が root の script だけ | 低 | 依存の postinstall も対照で要求。ロック欠落のケースは `npm ci` より前のコピーで失敗する(fail closed。`npm ci` 自体の欠落時の失敗はローカルで確認済み) |
| npm の更新手順が npm の版を強制しない | 低 | `--engine-strict` と `--registry` を追加(npm 11.19.1 が EBADENGINE で失敗することを確認) |

再レビュー(`0f16153..f4c6bec`): 重大・高・中の新しい指摘はなし。Linux と Windows の pruning の模擬で、無改変は通過し(模擬 Windows で許可されるのは App / App.Tests の SystemEvents・CodeDom・Drawing.Common の 6 件)、版の引き下げ(辺の削除・引き下げの併用を含む)とネイティブ SQLite の脱落は検出された。低の残存 1 件は下の残存リスクに記録した。

レビューの限界: `.ps1` はレビューでもローカル実行していない(Windows CI で実行)。Windows の pruning は Linux 上の模擬。

## 3E に残すもの

自己完結 win-x64 publish のランタイム/RID の固定と版の記録、配布物の検査、同梱 SQLite ネイティブ本体(SQLitePCLRaw.lib.e_sqlite3 2.1.13)の実際の版と CVE の確認、依存の再監査、ライセンス / ThirdPartyNotices、インストーラー、署名、配布ワークフロー。

## 残存リスク

- ロックと `--ignore-scripts` はパッケージの無害性を保証しない。import 時のコード、NuGet のビルドターゲット・analyzer・ネイティブ DLL は実行される。
- ロックを含む PR 自体が悪意ある場合は防げない(検査スクリプトも PR で変えられる)。推移的依存を正しい `contentHash` ごと引き上げる改変や、参照だけの変更は固定 restore を通る。ロックの差分はレビューする。
- 共有フレームワークの除外対象(`packagesToPrune`)にある ID は、上限以下なら依存元の要求未満への引き下げも検査を通る。該当パッケージはフレームワークが提供する。
- Windows でロックを再生成してコミットしても CI は通り、WSL/Linux の固定 restore だけが失敗する。
- 公開から日が浅い推移的依存(npm)がある。
- `windows-latest` のイメージ、OS・ランタイムのパッチ、Python、Actions の実行ランタイム、nuget.org / npm / nodejs.org の可用性は固定していない。バイト単位で同一のビルドは保証しない。
- 正確な SDK の固定は自動のパッチ適用も止める。セキュリティリリースのたびに `global.json` と Node の版を更新する必要がある。
- 固定した SDK がない開発機では `dotnet` が失敗する(意図どおり)。
- 既知の不安定な監査並行処理テスト(phase-2b-progress.md)は未修正。今回の実行では失敗していない。
