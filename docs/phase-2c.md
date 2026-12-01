# Sysacta — Phase 2C: Bluetooth 管理

## 目的・範囲

spec §7.8 / §8 / §10 / §11 に従い、Windows が認識するペアリング済み Bluetooth 機器の一覧・接続状態・別名管理を提供する。接続/切断は対応プロファイルごとに正式 API の実現性と安全性を検証し、検証済みの機能だけを提供する。汎用の接続/切断を保証しない。

最初に AGENTS.md、README.md、docs/spec.md、docs/tools.md、docs/security.md、docs/manual-tests.md、docs/phase-1a-progress.md、docs/phase-1e-progress.md、docs/phase-2a-progress.md、docs/phase-2b-progress.md と既存コード・テストを読む。最新 main から専用ブランチ（例: phase-2c）を作成する。読み取りを先に完成させ、変更操作の技術検証を分離する。

Phase 2B と同様、実現性・完了契約・安全性・実機検証が不足する変更機能は capability unavailable として出荷し、理由と残課題を記録する。DefaultPolicy.Off は機能の利用不可を意味しない。未検証機能を設定や UI で公開可能にしない。

対象外: 未ペアリング機器の探索/ペアリング/再ペアリング/解除、PIN/資格情報、無線全体の ON/OFF、任意の Bluetooth アドレス/UUID/RFCOMM/GATT 読み書き・通知購読、広告送信/スキャン、プロファイル設定変更、デバイス/ドライバーの無効化・削除、音声エンドポイントの既定変更（既存 audio ツールの領域）、任意 CLI/PowerShell/WMI/GUI 操作、バックグラウンド再接続・監視サービス。Phase 3 や Phase 2B の未検証変更機能には着手しない。

## 1. 技術調査・採用基準

Microsoft 公式文書・SDK を確認し、採用 API、OS/SDK/TFM、権限・capability・アプリ ID の要件、同期/非同期完了の契約、対応プロファイル、失敗時の意味を docs/phase-2c-progress.md に記録する。候補は以下。採用は検証結果で判断する。

| 用途 | 調査候補 |
|---|---|
| ペアリング済み Classic / BLE の列挙 | BluetoothDevice / BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)、DeviceInformation.FindAllAsync、AssociationEndpoint |
| 状態・機器情報 | DeviceInformation.Pairing.IsPaired、System.Devices.Aep.IsConnected、公式 AEP/Container プロパティ、OS が報告する ConnectionStatus（副作用なしに得られる場合のみ） |
| 無線/対応状況 | BluetoothAdapter、Radio の状態読み取り（取得できる場合のみ、アクセス要求/状態変更なし） |
| Classic オーディオ | 公開されたプロファイル別 API、必要なら公式 KS プロパティ KSPROPERTY_ONESHOT_CONNECT / DISCONNECT の用途・ユーザーモードからの対応範囲と完了契約を検証 |
| BLE | BluetoothLEDevice、GattSession の接続の所有権・ライフサイクル・キャンセルの意味を調査 |
| HID / PAN / RFCOMM / その他 | 公式 API で対象プロファイルを安全に制御可能か調査。初期実装は変更対象外を基本とする |

参照の起点（採用の根拠は実装時に確認する）:
- https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothdevice
- https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothledevice.getdeviceselectorfrompairingstate
- https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothledevice.fromidasync
- https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/gatt-client
- https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback
- https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/kernel-streaming-considerations
- https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-oneshot-disconnect

- BluetoothLEDevice.FromIdAsync によるオブジェクト生成だけを接続成功とみなさない。GattSession.MaintainConnection はアプリの GATT 接続維持要求であり、無期限に接続待ちとなり得る。Dispose や MaintainConnection=false が OS 全体の物理接続を切断する保証とは異なる。GATT の読み書き・未キャッシュ探索を接続確認の代用品にしない。
- AudioPlaybackConnection はリモート機器から PC への音声再生のための API であり、PC から一般の Bluetooth ヘッドホン/スピーカーへの接続とは別である。A2DP/HFP/AVRCP/LE Audio と方向を区別する。既定音声デバイス変更や endpoint の状態変更を Bluetooth 接続の代用品にしない。
- ペアリング解除、Radio.SetStateAsync、PnP disable、サービス有効化/無効化、仮想キー操作、非公開 COM/IOCTL、Device Portal の有効化、外部ツールを接続/切断の代用にしない。本フェーズは公式 API のみに限定し、非公開 API/EXP が必要な案は将来の独立検証として記録するだけにする。
- 通常権限の unpackaged WPF / .NET 10、既存 net10.0-windows10.0.19041.0 TFM、win-x64 自己完結 publish / Windows CI / WSL cross-build での動作を確認する。パッケージ ID、capability、ユーザー同意 UI、STA/Dispatcher が必要なら、現在の構成を壊さず無人 MCP で安全に扱えるか確認する。昇格、同意ダイアログ自動操作、権限の回避は禁止する。
- Core/Tools/Bluetooth にドメイン・型・OS インターフェース、Windows/Bluetooth に WinRT/必要なネイティブ処理、App に構成/UI を置く。追加依存は必要最小限。既存の非同期・COM/WinRT ライフサイクル実装を参照する。

## 2. ツール契約

| Tool | 引数 | 種別 | DefaultPolicy |
|---|---|---|---|
| bluetooth_list_devices | なし | 読み取り | On |
| bluetooth_get_state | device | 読み取り | On |
| bluetooth_connect | device | 状態変更 | On* |
| bluetooth_disconnect | device | 状態変更 | Off |

* 正式かつ実機検証済みの安全な対応方式だけ On とする（spec §7.8）。検証不足なら Off かつ本番 capability unavailable。切断は検証後も Off。未対応の実装をフェイクの成功で公開しない。

- SysactaTool<TArgs,TData>、ToolCatalog、ToolExecutor、既存の認可・監査・電源ゲートを利用する。新規 DB の初期値と、既存 DB での追加ツール無効・既存クライアントへの自動付与なしを維持する。
- device はカテゴリ bluetooth の canonical ID またはローカルで明示登録した別名のみ。状態取得・変更では必須。名前・MAC・生 DeviceInformation.Id・任意 AQS/UUID、all/default、複数指定、空・null・過長・前後空白・制御文字・余分な引数を拒否する。
- 既存の厳格な JSON Schema / outputSchema、固定エラー、状態・verification・retryable の契約に従う。読み取りのタイムアウトは初期案 5 秒（列挙の実測によって有限に調整）、変更は初期案 30 秒。API の完了と HTTP/ToolExecutor の応答期限は区別する。

## 3. 対象識別と一覧の範囲

- ペアリング済み Classic と BLE の OS 列挙を固定セレクター/固定プロパティで取得する。未ペアリング機器や周囲の機器を探索しない。広告 watcher、アクティブ inquiry、サービス探索、ペアリング要求を読み取りに含めない。列挙 API が実際に何を行うか確認する。
- デバイスの存在、ペアリング済み、利用可能/到達可能、物理/論理リンク、個別プロファイル接続、アプリが所有するセッションを別の概念として扱う。ペアリング済みを接続済みとしない。IsPresent、音声 endpoint の存在、名前、RSSI などで connected を推定しない。
- canonical ID の初期案: bt- + 公式 DeviceInformation.Id と transport の固定・衝突しないエンコードを SHA-256 でハッシュした小文字 hex（長さを明記し、引数上限と合わせる）。OS ID の比較規約・大文字小文字を調査する。生 ID は Windows アダプター内部だけで扱い、MCP/UI/監査/診断ログに出さない。MAC（ランダム/解決済み含む）は安定 ID や別名の代用にしない。
- 同じ物理機器が Classic/BLE/AEP/複数プロファイルのレコードとして見える場合がある。初期は transport 別の論理デバイスを別々に返す。同一 transport の完全一致は重複処理するが、状態矛盾・ID 衝突・曖昧な対応は不明/拒否。ContainerId 等の公式対応は補助情報として調査するが、確証なしに物理機器の統合・別 transport への切替を行わない。複合機器の切断安全性では別 transport の入力/PAN 等の可能性も考慮する。
- ペアリング解除/再ペアリング、アドレスプライバシー、OS 更新、アダプター再インストール、機器交換で ID が変わり得る。安定性を過大に保証せず、別名は旧 ID のまま保持し明示再紐付けを要求する。再接続時に同名/同メーカーの別機器へ自動紐付けしない。
- 列挙は要求内で完結。内部処理上限初期案 512 件、返却上限 128 件、表示名 64 文字（既存 UntrustedText）。API が OS 側で全件 materialize する場合はその制約も記録する。件数超過を完全な結果として扱わない。watcher を利用する場合は EnumerationCompleted/Stopped/失敗/取消を区別し、有限時間で解除・イベント購読解除し、バックグラウンド探索を継続しない。必要以上のオブジェクト保持を避ける。

## 4. 読み取りの提供契約

### bluetooth_list_devices()

- id、sanitized name、aliases、transport（classic / le / unknown 等）、paired、connection_state（connected / disconnected / unknown）、対応 profile/kind（OS が確定的に報告する範囲のみ）、connect/disconnect の可否と固定理由を返す。ペアリング済みレコードを基本とする。
- ペアリング状態を確定できないレコードをペアリング済みとして扱わない。接続状態が取得できない場合は unknown と固定理由を返す。Classic/LE ごとの欠損・列挙失敗・切り詰め・未識別件数、正常な空、アダプターなし、無線 OFF（確実に観測できた場合のみ）を区別する。部分結果は成功時も完全性を明示する。
- OS が報告するプロファイル/クラス情報と推定を区別する。名前/アイコン/メーカーだけで audio/HID/安全な機器と判定しない。サービス UUID 一覧や任意の GATT データは返さない。バッテリー/RSSI は本フェーズでは必須ではなく、追加するための能動接続/探索は禁止する。
- 生の Bluetooth/MAC アドレス、OS ID、ContainerId、PnP パス、シリアル、周辺の未ペアリング機器、ペアリング鍵、サービスデータは返さない。表示名は不信データとして制御文字・パス/URI 等を検証する。結果全文を監査・診断ログに残さない。

### bluetooth_get_state(device)

- 同じ列挙/分類ロジックを再利用し、指定 ID/別名の現在の観測状態を返す。別名の対象が消えたら DEVICE_DISCONNECTED、直接指定で確実に見つからなければ TARGET_NOT_FOUND。対象が欠けた原因が表の不完全性の場合は不在と断定せず固定エラーと理由を返す。
- ペアリング済みだが電源 OFF/範囲外の機器を正常に表示する。disconnected と unreachable/unknown を混同しない。接続/ペアリング/サービス探索を誘発しない。プロファイル状態が取れないなら unknown。観測時刻と、どの層の状態かを説明する。
- UI/別名管理と MCP の ID・状態・可否は一致させる。読み取りは無人で完了し、ダイアログ/権限要求を出さない。

## 5. 接続・切断の技術検証と安全境界

### 提供判定（プロファイル単位）

読み取りを完成させた後、候補ごとに以下を記録する。

| 対象 | 初期方針 |
|---|---|
| Classic A2DP/HFP オーディオ | 公式の対象 endpoint/プロファイル操作が存在し、OS 側の接続状態・完了・対象同一性を確認できる場合のみ候補 |
| LE Audio | Classic/GATT と同一視しない。専用 API/完了契約が確認できなければ未対応 |
| BLE GATT | アプリ所有セッションと Windows 全体の接続を区別。汎用接続/切断の意味を満たせなければ未対応 |
| HID / HOGP / キーボード・マウス・コントローラー | 初期の変更対象外。読み取りのみ |
| PAN / ネットワーク・テザリング | 初期の変更対象外。読み取りのみ |
| RFCOMM / その他 / 複合・不明 | 初期の変更対象外。読み取りのみ |

- 変更 API は目的と方向・プロファイルが一致し、固定された 1 対象のみを操作し、他機器/プロファイル/ペアリング情報/ネットワーク/無線全体に影響しないことを確認する。プロファイルの再接続が他の端末との接続を奪う可能性も明記する。
- 操作対象はペアリング済みで、公式の機器/プロファイル対応を確実に同定できるもののみ。ロック後、実行直前に同一 ID、ペアリング状態、対応プロファイル、安全条件を再確認する。不明/複合/矛盾/切り詰め/消失時は副作用なしで拒否。別名を解決した ID に固定し、途中の再紐付けで対象を切り替えない。
- HID/PAN は単なる種別の推定で除外しない。音声機器に HID/HOGP やネットワーク等の別プロファイルが併存し得る。公式情報によって切断の範囲と依存関係を限定できない場合、切断は提供しない。Bluetooth キーボード/マウスが唯一の入力手段であるかを推定して許可する仕組みは作らない。入力機器・ネットワーク経路・操作不能になり得る機器は常に拒否。
- 「接続」「切断」が特定プロファイルだけに限定されるなら、それが tool description、出力の scope/profile、一覧/UI と整合し、物理リンク全体の状態と混同されないこと。既存の device だけの引数で対象プロファイルを一意に決定できない場合は拒否し、任意 profile/UUID 入力やフォールバックを追加しない。
- 正式 API がアプリ所有セッションを長期間保持することを前提とする場合、所有権・リソース上限・終了時の解放・取消・他プロセスへの影響を先に検討する。汎用操作のために永続 GATT セッションや再接続ループを導入しない。初期フェーズでは未対応とする方を優先する。
- 変更 API の受理、プロファイル接続状態の観測、OS の操作完了を区別する。状態一致の観測だけで裏側の非同期処理完了を証明できない（Phase 2B の教訓）。文書化された完了契約と実機確認を満たさない場合は未対応。
- 正式 API での検証済み対応が 0 件の場合も読み取り 2 ツールは完成させる。変更 2 ツールは capability unavailable（NOT_SUPPORTED 等の固定理由）とし、tools/list に出さず、直接 tools/call でも OS に触れない。Off/Experimental だけでは不可。テスト用の有効化はテストコードに限定し、通常/管理者起動、全体有効化、トークン権限、ローカル UI/設定で迂回できないことを検証する。存在しない変更 API の疑似実装は不要。

### 実行・結果・隔離（変更を提供できる場合のみ）

- 既存 executor の pending 監査と PowerTransitionGate の通常状態変更 admission を通す。接続/切断で共有する canonical ID のロック、必要なら複数 transport/共通プロファイルの変更を直列化する固定 bluetooth:topology キーを利用する。別要求による同時変更と対象の切替を防ぐ。
- 対象の解決、必要なハンドル/セッションの準備、状態・権限・依存関係の確認を副作用開始より前に行う。ただし FromIdAsync 等の準備 API が接続を誘発する場合は副作用として扱い、読み取りや未認可の準備に使用しない。
- 実際の副作用の直前に BeginSideEffect()、複数回必要な場合は BeginNextSideEffect() による再認可・取消確認を必須とする。許可を取り消された後に追加の接続処理を開始しない。
- 既に要求状態であることを同じ対象・同じプロファイルで確認できる場合だけ verified no-op。API 受理だけなら accepted（完了とは区別）、正式な完了と読み戻し一致で verified。明確な事前拒否は error。開始後の取消/タイムアウト/例外/不明な戻り値は unknown・retryable=false。接続していないことや切断できたことを無条件に断定しない。
- 有限の読み戻し、状態変化イベントの適切な購読解除、遅延したイベント/ハンドル再利用/世代変更の排除を検証する。キャンセル不能なネイティブ/WinRT 処理の実完了までロック・スロット・電源ゲートを保持する。WinRT の Cancel や IAsyncOperation の完了が裏側の接続処理終了を保証するか調べる。保証できない API は出荷しない。独自の自動リトライや無期限待機/バックグラウンド監視を追加しない。
- 監査は解決済み canonical ID と固定理由/列挙値のみ。生 ID、MAC、デバイス名/入力文字列、生の例外、セッション情報は残さない。
- 安全に戻せるローカル Windows 設定の手順を説明する。自動再ペアリングや自動再接続はしない。

## 6. デバイス管理 UI・構成

- Devices ページに Bluetooth カテゴリを追加し、表示名、transport、ペアリング/接続状態、確認できた種類/プロファイル、操作可否と理由、別名を表示する。
- 既存 device_aliases、カテゴリ内一意・予約語・ID 衝突検査、明示的な追加/削除/改名/再紐付けを再利用する。ID 形式の別名が将来の canonical ID を遮蔽しないことを確認する。既存 DB のスキーマ変更は不要な限り行わない。
- 列挙失敗/切り詰め/無線 OFF/機器なし/見つからない別名を区別して表示する。別名を勝手に削除しない。日本語 UI、英語 description、非同期読み取り、既存 PageViewModel/スクロール規約を維持する。
- ペアリング、接続/切断のテストボタン、未検証機能の有効化設定を追加しない。必要な復旧は Windows の「Bluetooth とデバイス」等をローカル利用者が操作する。読み取りは通常権限で、権限不足/アダプターなしでも他の機能を壊さない。

## 7. テスト

### Core / Infrastructure / MCP

- 4 ツールの schema・既定・アップグレード時の無効/未付与、未認可/失効/全体無効、厳格な引数と別名カテゴリ・対象固定・予約語・長さ・衝突。未提供の変更は tools/list 非公開・直接呼び出し拒否・OS 変更/接続 API 0 回。管理者でも設定/権限を付与しても回避不可。
- Classic/LE、同名別機器、dual-mode、複合機器、同一 OS ID 重複/矛盾、空/欠損/不正 ID、ID 変更/再ペアリング/機器消失/古い別名、未ペアリング混入、ペアリング済みだが未接続、接続不明、アダプターなし/無線 OFF、正常な空、列挙失敗/切り詰め/部分結果をフェイクで検証する。
- 読み取りでは接続/切断/ペアリング/サービス探索/権限要求/無線変更の呼び出しが 0 回であること。プロファイル種別を名前だけで決めない。UI と一覧の可否が一致すること。
- 対応する変更を実装する場合: 対象同一性・ペアリング変化・別 transport/プロファイルへの誤操作防止、HID/PAN/複合/不明/利用中/依存関係不明の拒否、同時要求の排他、ロック待機中の失効、pending 失敗、電源遷移との排他、最終認可、開始前取消、開始後 unknown、非同期/ハング隔離、遅延イベント、no-op/accepted/verified の区別。テストの待ちには有限上限を設ける。
- synthetic な MAC、生 ID、名前/パス、例外、ペアリング情報等で MCP 応答・監査 DB/WAL/CSV/JSON・診断ログに不要な情報が漏れないことを確認する（表示名と明示された観測状態は契約どおり）。
- テスト用フェイクや本番の利用不可フラグを回避するテスト構成を製品側設定に持ち込まない。

### Windows / App / 実機

- Windows CI は公式 API の読み取り、空/アダプターなし等の安全な結果、型変換、リソース/イベント解放、UI/スクロール、app smoke を検証する。実機がないことと API エラーを混同しない。機器なしでも安定して完了するテストにする。
- **自動テストでは Bluetooth の接続・切断・ペアリング/解除・無線状態変更・サービス探索・GATT 通信を行わない。** 実在機器の接続試験はフェイクの代用にせず、個別承認の手動検証として扱う。
- 実機読み取りは通常権限で行い、Windows の設定表示と照合する。利用可能な範囲で Classic ヘッドホン、BLE、dual-mode、接続中/未接続、無線 OFF/アダプターなし（もともとその状態の環境のみ）を確認する。試験のために機器の状態を勝手に変更しない。UI/WinRT のアクセス許可やペアリングのダイアログが生じないことを確認する。
- 変更の実機検証を行う場合は利用者が対象 ID/プロファイル・操作を個別承認し、PC に直接アクセスでき、非重要の予備機器・有線等の独立した入力/通信手段・復旧手段がある場合のみ。利用中の音声機器、唯一の入力機器、PAN/テザリング、リモート接続の依存機器は対象外。変更前状態を記録し、利用者の管理下で復元する。実施条件がなければ未確認とする。
- 実機の状態変化・戻り値・OS 完了の根拠、遅延/再接続、対象の同一性、権限、他プロファイルへの影響、復旧を確認できない変更ツールは公開しない。単一機器での成功をすべての機器/プロファイルへ一般化しない。
- Release build/test（警告・エラー 0）、Windows CI 全テスト、自己完結 publish と app smoke を確認する。

## 8. 完了条件・成果物

- 読み取り 2 ツールとデバイス画面/別名管理を完成させる。対応プロファイル別に変更の可否を調査し、安全性・完了契約・実機検証が揃ったものだけ提供する。未確認なら変更 2 ツールを本番で利用不可のまま Phase 3 の残課題にする。
- docs/phase-2c-progress.md に API 採否と公式参照、Classic/LE/dual-mode の扱い、安定 ID/状態/JSON 契約、接続・切断の対応表と根拠、権限・リソース/非同期完了、安全性/復旧、テスト・実機確認、仕様との差分、残存リスクを記録する。対応表にはプロファイル/方向ごとに読み取り・接続・切断・実機検証の可否を記載する。
- README.md、docs/tools.md、docs/security.md、docs/manual-tests.md を実態に合わせる。Phase 2B までの未確認事項を解消済みと扱わない。必要な共通規約だけ AGENTS.md に追記する。
- 独立コードレビューとセキュリティレビューを行い、対象誤認・入力機器切断・無線/通信経路への影響・読み取りの副作用・非同期完了・機密情報の露出に重点を置き、重大な指摘を残さない。
- Phase 3 に着手せず PR を作成し、自動マージしない。実装済み・提供済み・未対応・検証済み・未確認・残存リスクを分けて報告し、PR URL を提示する。
