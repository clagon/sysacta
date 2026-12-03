# Phase 3B-3 — 依存関係の固定・ビルド再現性

## 目的と範囲

[phase-3.md](phase-3.md) の3B第3段階。[phase-3a-audit.md](phase-3a-audit.md) の S3-004（NuGet/npm のロック不足）と S3-010 の SDK 固定・CI テレメトリー無効化に対応する。Phase 3B-2 のマージ c5c889820d985c1b23f7baaf1f80d4565a56977a 以降の最新 main から専用ブランチを作り、基準 SHA を記録する。最初に AGENTS.md、docs/spec.md、docs/security.md、docs/phase-3.md、docs/phase-3a-audit.md、各3B進捗文書、全プロジェクト・CI・smoke を読む。

本番機能・権限・DB スキーマ・ツール契約は変更しない。既存の直接依存の版と TFM を維持し、固定に伴う推移的依存の差があれば根拠を記録する。脆弱性・サポート終了・互換性などの根拠がある場合だけ必要最小限の更新を検討し、重大な更新は利用者の判断を仰ぐ。依存固定は安全性向上の一手段であり、パッケージの無害性やバイト単位で同一なビルドを保証しない。

3E の自己完結 win-x64 publish 用ランタイム/RID の固定・配布物検査・同梱 SQLite ネイティブ本体の最終 CVE 確認・ライセンス/ThirdPartyNotices・署名・インストーラー・正式リリースはまだ行わない。3C/3D にも着手しない。今回、NuGet/npm の脆弱性確認は固定した依存グラフに対して実施し、3E で再確認する。

## 1. S3-004 — NuGet

- 現在の Directory.Packages.props（中央パッケージ管理・CentralPackageTransitivePinningEnabled）を維持する。全 csproj・ProjectReference・条件付き参照・ターゲットフレームワーク・テスト専用プロジェクト（DataLockHolder 等）を調査し、通常の Sysacta.sln restore に必要な各プロジェクトの packages.lock.json を生成・コミットする。Directory.Build.props 等で RestorePackagesWithLockFile を有効化する。空の依存グラフや ProjectReference のみのプロジェクトも NuGet の実際の挙動に従う。ロックファイルは正規の restore により生成し、解決版・contentHash を手入力しない。
- 基準コミットと同じ SDK・環境で解決された直接/推移的依存を比較する。ロック導入で意図しない版変更・依存消失・プラットフォーム別の差が起きていないか確認する。基準時の推移的依存が未固定で過去と同じ版を復元できない場合はその限界を記録する。既存の中央管理を壊す個別 Version 指定や無根拠な推移的依存の直接参照追加は避ける。
- 通常の Windows CI では dotnet restore Sysacta.sln --locked-mode を使用。build は --no-restore、test は --no-build（暗黙 restore が走らないことも確認）を維持する。依存解決の失敗時に通常 restore へ自動フォールバックしない。ロックファイルが欠落していても新規生成して成功する挙動がないか確認し、必要なら不足/変更を検出する最小限の CI 検査を追加する。Windows と WSL/Linux の通常 restore/build/test で同じロックが使えることを検証し、OS/TFM の条件付き差を無理に抹消しない。既存の EnableWindowsTargeting を維持する。
- 利用するパッケージソースを明確にする（公開 nuget.org を想定）。リポジトリ内外の NuGet 設定・追加ソースによる意図しない解決を確認し、必要なら repo の NuGet.Config を最小限に整備する。ローカル固有のパス・認証情報・秘密を含めない。公式 HTTPS ソース、TLS/署名/ハッシュ検証を無効にしない。開発者のグローバル設定は勝手に変更しない。
- ロックファイルの更新手順を明記する。依存を意図的に更新する場合だけ中央版/プロジェクト参照を変更し、対象 SDK の正規の unlocked restore（必要に応じ --force-evaluate）でロックを再生成し、解決グラフをレビューする。その後 --locked-mode・全テスト・脆弱性確認を実行する。常時 unlocked の CI やバージョンの浮動指定を追加しない。
- 負の検証: 隔離した一時作業コピーで直接依存の宣言とロックの不一致、ロック欠落または改変を用い、固定 restore/CI の検査が失敗することを確認する。実プロジェクトのロックを壊したままコミットしない。固定後に restore/build/test を繰り返し、ロックが勝手に書き換わらないことを確認する。キャッシュ利用時だけ成功する状態にしない。
- 現在の通常 restore と3Eの自己完結 publish は区別する。RID/runtime pack によって別の依存グラフが必要になる場合は3Eで正式に選定・固定する。今回、全プロジェクトに win-x64 RuntimeIdentifier を一律設定する、自己完結化する、ランタイムの更新を止める等は行わない。

## 2. S3-004 — npm smoke クライアント

- scripts/ci/package.json と package-lock.json を追加する。private: true、既存の @modelcontextprotocol/sdk の正確な版 1.32.2 を原則維持し、必要な Node 互換性を調査する。依存・推移的依存の取得先、integrity、スクリプト、Git/ローカルファイル等の参照が意図したものか確認する。ロックは正規 npm コマンドで生成し、手編集しない。npm install 用の lock 生成時も --ignore-scripts を使用し、未知のライフサイクルスクリプトを実行しない。node_modules・キャッシュ・認証情報をコミットしない。
- scripts/smoke-app.ps1 の npm install --no-save を npm ci --ignore-scripts に置換する。既存の mcp-client.mjs、package.json、package-lock.json を一意な一時ディレクトリにコピーし、そのディレクトリで実行する。既存ディレクトリや古い node_modules に依存しない。試験終了・失敗時も今回作成した一時ディレクトリだけを finally で後始末する。必要なら --no-audit / --no-fund でインストール時の付随動作を抑え、監査は別の明示的な手順で行う。
- npm ci の直後に LASTEXITCODE を検査し、失敗なら node mcp-client.mjs を実行しない。古い依存や unlocked install へフォールバックしない。Node 実行の終了コードも維持する。テスト用 Bearer トークンは既存の合成トークンのみ。ログ・npm 設定・artifact に実トークンや認証情報を出さない。
- 公式でサポートされる Node.js LTS の正確なパッチ版と npm 版（その Node に同梱される npm を第一候補）を調査し、CI で固定する。必要な場合は公式 actions/setup-node の信頼できるリリースに対応する完全なコミット SHA を使用し、実際の node --version / npm --version を記録・検証する。新しいバージョンは SDK 1.32.2 の engines と lockfileVersion に適合すること。Actions 自体の Node ランタイムと smoke クライアントの Node は別であることを区別する。不用意なグローバル npm 更新はしない。
- 負の検証: 隔離コピーで package.json と package-lock.json の不一致を作り、npm ci が失敗することを確認する。合成ローカル fixture 等でライフサイクルスクリプトが実行されないこと、失敗時に後続処理を実行しないことを確認する。実際に疑わしい依存のスクリプトを走らせない。正常な npm ci の反復でロックが変化せず、独立した TypeScript MCP クライアントで既存の認証・tools/list/call smoke が動くこと。
- smoke の GitHub Actions 限定ガード・実プロファイルの存在チェック・合成 DB/トークン・同一セッション起動・DB 所有権の拒否と復旧・終了時の後処理は維持する。運用中の Sysacta や開発者の実データに対して実行しない。

## 3. S3-010（一部）— SDK・CI 実行環境

- 現状 global.json は 10.0.100 + latestFeature。直近 Windows CI run 47148094168 の setup-dotnet ログでは 10.0.404 がインストール済み。10.0.404 を互換性の基準とし、実装時点の公式 .NET 10 LTS のセキュリティ修正・サポート状況と SDK の実在を確認して正確な SDK 版を選ぶ。既存の成功版で問題なければその版、必要な場合は最小限のサポート済みパッチへ変更する。版の選定根拠を記録する。実際に提供されていない版を指定しない。
- global.json の sdk.version を正確な版にし、rollForward: disable、allowPrerelease: false を基本とする。CI は global.json-file を利用した正確な SDK のセットアップと dotnet --version の一致検査を行う。インストール不足は明示的に失敗させる。Windows/WSL のセットアップ方法、固定版の更新手順を README/AGENTS.md 等に記載し、開発者の別 SDK を削除しない。
- CI の環境に DOTNET_CLI_TELEMETRY_OPTOUT=1 と TESTINGPLATFORM_TELEMETRY_OPTOUT=1 を設定する。必要なら公式文書で対象テストランナーと有効な値を確認する。全ネットワーク通信停止を保証するものではない。通常の restore と脆弱性データ取得は引き続き必要。
- dotnet --info / --version、node/npm の版、Python（smoke の SQLite fixture）の版、Windows ランナーイメージを記録する。必要性を確認した上で Python のセットアップも固定を検討するが、今回の主対象は SDK と npm の再現性である。windows-latest のイメージ・OS/ランタイムパッチ・Python 等の残る可変要素を記録し、完全再現性を主張しない。ランナーラベルの固定を採用する場合は根拠を示す（ラベル固定でもイメージは更新される）。
- CI の contents: read、checkout の persist-credentials: false、pull_request と main push の既存分離・Actions 完全 SHA 固定・秘密なし・テスト artifact の範囲を維持する。pull_request_target や書き込み権限・秘密・外部 PR の成果物を信頼する配布経路を追加しない。既存 Actions の Node 20 廃止に関するランナー警告（run 47148094168）は今回記録し、互換性のために更新が必要なら公式リリースと SHA を検証して最小限に扱う。警告を隠す目的だけで更新・回避しない。3E の配布 workflow は別工程とする。

## 4. 固定依存の脆弱性・供給網確認

- 固定されたグラフの NuGet 直接/推移的依存一覧と既知の脆弱性を、対象 SDK の正規コマンド（例 dotnet list Sysacta.sln package --vulnerable --include-transitive、または対応する dotnet package list）および NuGet Audit の実際の挙動で確認する。監査ソースと到達性、対象日付、実行コマンド、終了コード、重大度・該当版を記録する。既存の TreatWarningsAsErrors を弱めない。NU190x、監査失敗、脆弱性情報取得失敗を無条件に抑制しない。
- scripts/ci の固定ロックに対して npm audit（必要に応じ --json / --audit-level、対象は推移的依存も含む）を明示的に実行し、結果を記録する。npm audit fix / --force を自動実行しない。ネットワーク/監査サービスの失敗と脆弱性検出を区別する。監査情報が時間とともに変化するため、CI の監査を必須にするか別の明示的な検証にするかは、供給網リスクと運用の安定性を考慮し決める。監査が失敗しても成功扱いにする実装は避ける。
- 重大/高の既知の脆弱性、実際に適用されるその他のリリース阻害事項を見つけたら、到達可能性・対象が本番かテスト専用か・修正版と互換性を評価する。必要な最小更新は根拠・変更した直接/推移的依存・再検証とともに報告する。大きな更新を強行せず、未解決の場合は阻害事項として報告する。脆弱性0件という結果は利用したデータベースと時点における結果であり、安全証明ではない。監査データにアクセスできない場合は未確認と記録する。
- npm のロック・integrity・--ignore-scripts は悪意あるライブラリが import 時にコードを実行することまでは防げない。NuGet のロックもビルドターゲット/analyzer/ネイティブ DLL の無害性を保証しない。今回のインベントリと監査の限界を明示する。SQLitePCLRaw に含まれる SQLite 本体の実際の版とネイティブ CVE の調査は、パッケージ監査とは別の3Eの出荷要件として残す。3Eで固定版を再監査し、自己完結ランタイムも含む最終インベントリとライセンスを確認する。

## 5. 検証と独立レビュー

- 正確な SDK で locked restore、Release build（コンパイラの警告/エラー0）、全自動テスト、Windows CI の build/test/app smoke を実施する。新しい GitHub Actions 警告等とビルド警告を区別する。WSL/Linux と Windows の結果・スキップ理由を別々に報告。既存の実機操作テストは CI では有効にしない。
- 固定前後のグラフ、固定版の選定、lock 不一致/欠落の負の検証、npm スクリプト禁止、失敗時の後続処理停止、CI の最小権限と信頼境界を独立コード/セキュリティレビューで確認する。単なる CI 成功で完了としない。重大/高・今回の阻害事項があれば修正し再レビューする。
- 既存の3B-1/3B-2の回帰テストと MCP 契約を維持する。テストを削除/弱体化しない。不安定な既存監査並行処理テストを隠さず、今回の変更と因果関係が確認できなければ別課題として記録する。
- docs/phase-3b-3-progress.md に基準/実装 SHA、S3-004/S3-010 の対応範囲、生成したロック一覧、依存変更の有無、SDK/Node/npm/CI 環境、監査結果、負の検証、CI リンク・件数、独立レビュー、3Eへ残す配布関連項目、残存リスクを記録する。README/AGENTS.md/security.md のビルド・依存更新手順を実装に揃える。3A 監査報告書は当時の記録として保持する。
- 専用ブランチの PR を作成し、レビューと CI 結果を報告して終了する。自動マージ・タグ付け・配布・正式リリースは行わない。3C 以降には着手しない。
