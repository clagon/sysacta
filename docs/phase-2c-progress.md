# Phase 2C Bluetooth 管理 — 進捗と判断

対象: [phase-2c.md](phase-2c.md)、spec §7.8 / §8 / §10 / §11。ツールは `bluetooth_list_devices` / `bluetooth_get_state` / `bluetooth_connect` / `bluetooth_disconnect` の 4 つと、管理画面「デバイス」の Bluetooth カテゴリ。

## 状態

| 項目 | 状態 |
|---|---|
| 読み取り 2 ツール・デバイス画面・別名管理 | 実装済み・提供 |
| `bluetooth_connect` / `bluetooth_disconnect` | **本番で利用不可**(正式 API で完了契約・安全性・実機動作を確認できるプロファイルが 0 件。下の「接続・切断の対応表」) |
| Linux/WSL の Release build / test | 成功(警告・エラー 0)。Windows 専用テストはスキップ、App.Tests は対象外 |
| Windows CI(build / test / smoke) | PR で確認する(下の「検証結果」に追記) |
| 実機での読み取り | 未確認(manual-tests B1〜B8) |
| 実機での接続・切断 | 実施しない(提供しないため。利用者の承認も得ていない) |

## 技術調査と API の採否(2026-12-02)

| 用途 | 採用 | 不採用・理由 |
|---|---|---|
| ペアリング済み Classic / LE の列挙 | `DeviceInformation.FindAllAsync(selector, props, DeviceInformationKind.AssociationEndpoint)`。selector は `BluetoothDevice.GetDeviceSelectorFromPairingState(true)` と `BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)` | `DeviceWatcher`(イベント購読・停止の管理が増え、列挙完了後も監視が続き得る。1 回の読み取りに不要)、`GetDeviceSelectorFromPairingState(false)`(文書が「スキャンを要求する」と明記)、PnP デバイスノード(Classic/LE の区別とペアリング状態の対応が公式に定義されていない) |
| 状態 | AEP プロパティ `System.Devices.Aep.IsPaired` / `IsPresent` / `IsConnected` / `ProtocolId`(要求したプロパティだけ読む)と `DeviceInformation.Name` | `BluetoothDevice.FromIdAsync` / `BluetoothLEDevice.FromIdAsync` + `ConnectionStatus`(デバイスオブジェクトを開く。LE は「単独では必ずしも接続しない」=接続し得る、UI スレッドから呼ぶ必要がある)、GATT の読み取り・未キャッシュのサービス探索(接続を誘発する。文書に明記) |
| 種類・プロファイル | 採用しない(返さない) | `System.Devices.Aep.Bluetooth.Cod.*`(Learn のプロパティ一覧に記載がなく、意味・欠損時の扱いが公式に定義されていない)、`System.Devices.Aep.Category`(値の定義がない)、サービス UUID(取得に探索が要る)、名前・アイコンによる推定(禁止) |
| アダプター・無線 | `BluetoothAdapter.GetDefaultAsync()`(null → アダプターなし)→ `GetRadioAsync()` → `Radio.State` の読み取り | `Radio.RequestAccessAsync`(文書上は制御のための要求で、同意 UI を出し得る。読み取りに不要)、`Radio.SetStateAsync`(無線の変更。対象外) |
| Classic オーディオの接続/切断 | 採用しない | `KSPROPERTY_ONESHOT_RECONNECT` / `KSPROPERTY_ONESHOT_DISCONNECT`(下の「接続・切断の調査」) |
| LE の接続/切断 | 採用しない | `GattSession.MaintainConnection`、`BluetoothLEDevice` の破棄(下の「接続・切断の調査」) |
| リモート機器 → PC の音声 | 採用しない | `AudioPlaybackConnection`(方向が逆: PC を A2DP シンク=スピーカーにする API。PC からヘッドホンへの接続ではない) |
| ペアリング解除・無線 OFF・PnP 無効化・サービス停止・非公開 COM/IOCTL・外部ツール | 使わない(接続/切断の代用にしない) | 指示書の禁止事項。ペアリング情報・他プロファイル・入力機器に影響する |

- 追加の NuGet 依存はない。WinRT は既存 TFM(`net10.0-windows10.0.19041.0`)の投影(CsWinRT)を使う。パッケージ ID・capability 宣言・昇格は不要で、通常権限の unpackaged WPF から呼べる(非パッケージアプリには capability の強制がない。実機で同意 UI が出ないことは B2 で確認する)。
- `FindAllAsync` は呼び出しスレッドを問わない(MTA のスレッドプールから呼ぶ)。STA/Dispatcher を要する `FromIdAsync` は使わない。
- `FindAllAsync` は結果全体を OS 側で materialize する(上限を渡す引数はない)。Sysacta は先頭 512 件だけを読み、超過は `truncated`(完全な結果として扱わない)。返却は 128 件まで。
- WinRT 呼び出しはすべて `AsTask(token)` で待つ。読み取り 1 回ごとに 3 秒の予算(`CancelAfter`)を持ち、超過は `timeout`、`UnauthorizedAccessException` は `permission_denied`、その他の例外は `unavailable`、結果の読み出し中の例外は `invalid_data`(例外文は返さない)。3 つの読み取り(Classic・LE・アダプター)は並行に行い、ツールの既定タイムアウト 5 秒に収める。取消後も WinRT 側の処理は続き得るが、読み取りのみで副作用はない。

### 参照(2026-12-02 に確認、いずれも HTTP 200)

- BluetoothDevice.GetDeviceSelectorFromPairingState(「pairingState が false のときスキャンを要求する」): https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothdevice.getdeviceselectorfrompairingstate
- BluetoothLEDevice.GetDeviceSelectorFromPairingState(同上): https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothledevice.getdeviceselectorfrompairingstate
- Device information properties(AEP の IsConnected「現在システムに接続中」、IsPaired、IsPresent「ペアリング済みの機器はキャッシュされ、クエリで常に見つかる。使えるかどうかはこのプロパティで判断する」、ProtocolId): https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/device-information-properties
- Enumerate devices over a network(AEP、Bluetooth `{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}` / Bluetooth LE `{bb7bb05e-5972-42b5-94fc-76eaa7084d49}` のプロトコル ID、列挙範囲をプロトコルに絞る推奨): https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/enumerate-devices-over-a-network
- BluetoothLEDevice.FromIdAsync(「単独では必ずしも接続しない。MaintainConnection、未キャッシュの探索、読み書きで接続する」「接続処理は取り消せない」「UI スレッドから呼ぶ」): https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothledevice.fromidasync
- BluetoothDevice.FromIdAsync(「UI スレッドから呼ぶ」): https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothdevice.fromidasync
- KSPROPERTY_ONESHOT_DISCONNECT / RECONNECT(「成功は、ドライバーが試みたことを意味し、試みが成功したことを意味しない」): https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-oneshot-disconnect 、 https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-oneshot-reconnect
- Kernel streaming considerations(Bluetooth バイパスの HFP。「HFP ドライバーは要求を完了し、その後非同期に切断を試みる」、サウンドのコントロールパネルが HFP エンドポイントに接続/切断コマンドを出す): https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/kernel-streaming-considerations
- Enable remote audio playback(`AudioPlaybackConnection`: リモートの音源から PC へ、PC が A2DP シンク): https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback
- GATT client(「すべての参照を破棄し、他のアプリも参照していなければ、短いタイムアウトの後に自動で切断される」): https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/gatt-client
- GattSession.MaintainConnection(「true にするとシステムは無期限に接続を待つ」。false の意味は記載なし): https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.genericattributeprofile.gattsession.maintainconnection
- BluetoothAdapter / Radio(`RequestAccessAsync` は「無線を制御する前に」必要、`SetStateAsync` が唯一の変更): https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothadapter 、 https://learn.microsoft.com/en-us/uwp/api/windows.devices.radios.radio

**未確認の公式契約**: ペアリング済みのセレクターで列挙したときに無線の問い合わせ(inquiry)を行わないことは、「false のときスキャンを要求する」という記述からの推論で、「true ではスキャンしない」とは明記されていない。`System.Devices.Aep.Bluetooth.IssueInquiry` は Learn のプロパティ一覧に記載がないため使っていない。実機で列挙の前後に未接続の機器が接続されないこと(B2)を確認するまで、「列挙は無線を使わない」とは報告しない。

## ID と別名

- canonical ID = `bt-` + `SHA-256(UTF-8("classic" または "le" + "\n" + DeviceInformation.Id を小文字化))` の先頭 16 byte の小文字 16 進 32 桁。全体 35 文字で引数上限 64 に収まる。Windows のデバイス ID は大文字小文字を区別しない比較なので小文字化してからハッシュする。照合は完全一致で、大文字の ID は受け付けない。
- transport を ID に含めるため、dual-mode 機器が Classic と LE の両方に出る場合は 2 つの別 ID になる。ContainerId などで物理機器を統合しない(公式の対応が確証できないため。ContainerId は読まない)。
- AEP の ID は PC 側アダプターのアドレスと機器のアドレスを含む。ペアリング解除→再ペアリング(同じ ID になる可能性もあるが保証しない)、アダプターの交換、LE のアドレスプライバシーの変化、OS 更新で変わり得る。安定性を過大に保証しない。変わった場合は旧 ID の別名が「見つかりません」として残り、利用者がデバイス画面で明示的に再紐付けする。同名・同メーカーの機器へ自動で付け替えない。
- 生の OS ID・アドレスは Windows アダプターと Core の識別処理の中だけで扱い、MCP 応答・監査・UI・診断ログに出さない。
- 別名は既存の `device_aliases`(カテゴリ `bluetooth`)と、カテゴリ内一意・予約語・ID との衝突検査をそのまま使う(スキーマ変更なし)。登録・変更は管理画面だけ。**ID 形式(`^bt-[0-9a-f]{32}$`)の入力は常に ID として扱い、別名を引かない**ので、ID と同じ文字列の別名(未知の機器の ID を先に別名にした場合)が将来の canonical ID を遮蔽することはない(テストあり)。別名が ID 形式でない値を指していれば `TARGET_NOT_FOUND`。
- 引数 `device` は 1〜64 文字・制御文字なし・前後の空白なし・予約語不可・余分な引数不可。名前・アドレス・OS ID・UUID は ID でも別名でもないので `TARGET_NOT_FOUND`。

## 一覧の範囲と識別

- Classic・LE それぞれ、ペアリング済みのセレクターの結果だけを使う。各レコードについて:
  - OS ID が空・空白・制御文字を含む・512 文字超、または `ProtocolId` がその transport の公式値と一致しない → ID を発行しない(`unidentified_count`)。
  - `IsPaired` が true でない(false・欠損) → 一覧に出さない(`not_paired_count`)。ペアリング状態を確定できないレコードをペアリング済みとして扱わない。
  - 同じ transport で同じ OS ID(小文字化後)のレコードが複数あれば、値がすべて一致するときだけ 1 件にまとめ、矛盾があれば全件を未識別にする。
  - 異なる OS ID が同じ canonical ID になった場合(128 bit の衝突、実質起きない)は両方を未識別にする。
- 表示名は `UntrustedText.Sanitize(64)`(制御・書式文字の除去、パス・URI・スキームに見えるものは null)に加え、アドレスに見える文字列(16 進 12 桁、`:`/`-` 区切りを含む)を含む名前を null にする。名前は機器が設定する不信データとして扱う。

## 状態の契約

| 値 | 意味(OS の観測値) | 混同しないもの |
|---|---|---|
| `paired` | 常に true(ペアリング済みだけを返す) | 接続済み |
| `presence` | `IsPresent`: present(Windows が現在見つけている)/ not_present(キャッシュのみ。電源オフ・範囲外)/ unknown(欠損) | 未接続 |
| `connection_state` | `IsConnected`: connected / disconnected / unknown(欠損)。**AEP の「システムに接続中」フラグで、プロファイル別の状態ではない** | 音声・入力・ネットワークの各プロファイルの接続、アプリが保持するセッション |
| `connect_blocked_reason` / `disconnect_blocked_reason` | 常に `not_offered` | — |
| 一覧の `adapter` / `radio_state` | 既定アダプターの有無と `Radio.State`(on / off / disabled / unknown)。読めなければ unknown(無線 OFF と断定しない) | — |

- 名前・アイコン・メーカー・音声エンドポイントの有無・RSSI から接続や種類を推定しない。プロファイル・機器クラス・サービス UUID・バッテリー・RSSI は返さない。
- `bluetooth_list_devices`: `measured_at`、`adapter`、`radio_state`、`devices[]`(`id`、`name`、`aliases`、`transport`、`paired`、`presence`、`connection_state`、`connect_blocked_reason`、`disconnect_blocked_reason`)、`count`、`truncated`、`unidentified_count`、`not_paired_count`、`classic_unavailable_reason`、`le_unavailable_reason`。両方の列挙が失敗しても成功応答で理由を返す(空の一覧と区別できる)。正常な空は理由が null。
- `bluetooth_get_state(device)`: 同じ読み取り・同じ識別規則で `measured_at`、`radio_state`、`device`(一覧と同じ形)を返す。見つからない場合、一覧が完全(両 transport の理由が null かつ未識別 0)なら直接指定は `TARGET_NOT_FOUND`、別名は `DEVICE_DISCONNECTED`(ペアリングが解除された・取り外された)。不完全なら不在と断定せず `OS_API_ERROR`(列挙の一時的な失敗なら retryable=true、未識別レコードによる不完全なら false)。ペアリング済みで電源オフ・範囲外の機器は正常な結果(`not_present`)。
- UI と MCP は同じ `BluetoothDevices.ObserveAsync` / `List` を使うので、ID・状態・可否が一致する。

## 接続・切断の調査(提供判定)

### 候補ごとの結論

| 候補 | 公式文書の契約 | 判定 |
|---|---|---|
| `KSPROPERTY_ONESHOT_RECONNECT` / `DISCONNECT`(KS フィルターへの GET 要求) | 「STATUS_SUCCESS は、ドライバーが接続/切断を**試みた**ことを意味し、成功したことを意味しない」。HFP ドライバーは要求を完了した**後に非同期**で処理する。文書が説明するのは Bluetooth バイパスの **HFP** オーディオドライバーで、A2DP への適用・ユーザーモードの `IKsControl` から送ってよいこと・状態の確認方法(`KSPROPERTY_JACK_DESCRIPTION` を実装していれば確認できる、とドライバー実装者向けに書かれているだけ)は文書化されていない | 完了契約がない・対象プロファイルが限定的・送信主体が不明 → **不採用** |
| `GattSession.MaintainConnection = true`(LE 接続) | 「システムは無期限に接続を待つ」。接続処理は取り消せない。アプリのセッションに紐づく維持要求で、OS 全体の物理接続の確立・完了を示す契約ではない | 無期限待機・アプリ所有のセッション・取消不能 → **不採用** |
| `BluetoothLEDevice` / `GattSession` の破棄、`MaintainConnection = false`(LE 切断) | 「すべての参照を破棄し、**他のアプリも参照していなければ**、短いタイムアウトの後に自動で切断」。false の意味は記載なし | 切断を保証しない・他アプリ依存 → **不採用** |
| `AudioPlaybackConnection` | リモート機器から PC への音声(PC が A2DP シンク) | 方向が逆 → **対象外** |
| ペアリング解除・`Radio.SetStateAsync`・PnP 無効化・サービス停止・仮想キー/GUI 操作・非公開 COM/IOCTL・外部ツール | — | 禁止(代用にしない)。非公開 API による将来案も本フェーズでは検証しない |

### 接続・切断の対応表(プロファイル/方向ごと)

| 対象 | 方向 | 読み取り | 接続 | 切断 | 実機検証 |
|---|---|---|---|---|---|
| Classic A2DP(ヘッドホン/スピーカー) | PC → 機器 | 可(AEP 全体の接続フラグのみ。プロファイル別は不可) | 不可(公式 API なし) | 不可(公式 API なし) | 読み取り未確認 |
| Classic HFP(ヘッドセット) | 双方向 | 同上 | 不可(KS ONESHOT は「試みた」だけで完了契約なし) | 不可(同左) | 読み取り未確認 |
| Classic A2DP シンク(PC がスピーカー) | 機器 → PC | 同上 | 対象外(`AudioPlaybackConnection` は別用途) | 対象外 | — |
| AVRCP | — | 同上 | 不可 | 不可 | 読み取り未確認 |
| LE Audio | — | 同上(LE の AEP として) | 不可(専用 API・完了契約なし) | 不可 | 読み取り未確認 |
| BLE GATT | — | 同上 | 不可(アプリ所有・無期限待機) | 不可(破棄で切断を保証しない) | 読み取り未確認 |
| HID / HOGP(キーボード・マウス・コントローラー) | — | 同上 | 対象外(読み取りのみ) | 対象外(入力手段を失う恐れ) | 読み取り未確認 |
| PAN / テザリング | — | 同上 | 対象外 | 対象外(通信経路を失う恐れ) | 読み取り未確認 |
| RFCOMM / その他 / 複合・不明 | — | 同上 | 対象外 | 対象外 | 読み取り未確認 |

検証済みの対応は **0 件**。よって変更 2 ツールは本番で利用不可とした。

### 利用不可の実装

- `BluetoothChangeTool`(`bluetooth_connect` / `bluetooth_disconnect` の 2 インスタンス)は `GetAvailability()` が常に `NOT_SUPPORTED`。tools/list に出ず、直接の tools/call は executor の可用性検査(認可より前)で拒否される。ローカルコンソールからの呼び出しも同じ。本体も `NOT_SUPPORTED` を投げるだけで、OS インターフェースへの参照を持たない。存在しない変更 API の疑似実装・テスト用の提供フラグは作っていない(Phase 2B と異なり、検証のために残す安全判定もない)。
- 既定は両方 `Off`(`bluetooth_connect` の spec 上の `ON*` は「検証済みの安全な方式に限り On」で、該当なし)。新規・既存 DB とも無効、既存クライアントに付与されない(テストあり)。ツール画面には利用不可として表示される(既存の仕組み)。
- ロックキー `bluetooth:topology` + `bluetooth:device:{id}` と 30 秒のタイムアウトは、将来提供する場合の前提として定義だけしてある(到達しない)。
- 一覧・状態の `connect_blocked_reason` / `disconnect_blocked_reason` は `not_offered`。デバイス画面は「接続・切断: このバージョンでは提供していません」と表示し、Windows の「設定」>「Bluetooth とデバイス」を案内する(画面から接続・切断・ペアリングしない)。

## 権限・リソース・非同期

- 読み取りは通常権限。昇格・同意ダイアログの自動操作・権限の回避はしない。`Radio.RequestAccessAsync` を呼ばない。
- watcher・イベント購読・バックグラウンド監視・キャッシュ・タイマーはない。`DeviceInformationCollection` / `BluetoothAdapter` / `Radio` は要求内でだけ参照する(破棄すべき IDisposable はない)。
- 1 要求あたり WinRT 非同期操作は最大 4 つ(Classic 列挙・LE 列挙・アダプター・無線)で、すべて有限の予算付き。

## 安全性と復旧

- MCP から Bluetooth の状態を変える経路はない。読み取りは接続・探索・ペアリング・スキャンを呼ばない(`IBluetoothPlatform` が読み取りメソッドしか持たないことをテストで検査)。
- 復旧が必要な操作を Sysacta は行わない。機器の接続・切断・ペアリングは PC の「設定」>「Bluetooth とデバイス」で利用者が行う。

## テスト

| 層 | 内容 |
|---|---|
| Core(`BluetoothToolTests`、フェイク) | 既定と可用性、プラットフォームが読み取りメソッドだけを持つこと、変更ツールの非公開・有効化/付与済み/ローカルコンソールでも `NOT_SUPPORTED`・OS 読み取り 0・pending 監査なし。一覧の transport/presence/connection の区別、OS ID・アドレス・プロトコル ID が応答に出ないこと、ID の形式・transport 別・大文字小文字の正規化。未識別(空・空白・制御文字・プロトコル不一致)、同値の重複の統合、矛盾する重複、ペアリング未確認、正常な空。同名の別機器、アドレス・パス・制御文字を含む名前。Classic/LE 別の失敗・切り詰め・128 件上限、無線 OFF・アダプターなし。状態取得(ID・別名、電源オフ機器)、`TARGET_NOT_FOUND` / `DEVICE_DISCONNECTED` / 不完全時の `OS_API_ERROR`(一時的・恒常的)、16 通りの不正引数(OS 読み取り 0)、別名のカテゴリ分離・ID 形式の別名が ID を遮蔽しないこと・壊れた別名、ハングした列挙のタイムアウト |
| MCP(`BluetoothServerTests`) | 新規 DB の既定(読み取り On・変更 Off)と read-only の注釈、既存 DB への追加は無効・未付与、変更ツールが有効化・付与済みでも一覧に出ず `NOT_SUPPORTED`・OS 読み取り 0、未付与の拒否、表示名は認可済みクライアントに返り、合成の秘密・名前・OS ID・アドレス・状態値が DB/WAL/CSV/JSON に残らないこと(監査は解決済み `target` だけ) |
| Windows(`WindowsBluetoothTests`) | 実機・CI での読み取りが予算内に例外なく完了し、ID が形式どおりで一意、2 回の読み取りで ID が同じ(完全な場合)、アダプターなしなら無線 unknown。**接続・切断・ペアリング・無線変更・探索・GATT は行わない** |
| App(`DevicesViewModelTests`) | Bluetooth 行の表示(transport・presence・connection・可否の文言)、見つからない別名の保持、不完全な一覧で不在と断定しないこと、取得失敗と無線 OFF の通知の区別 |

## 検証結果

- 2026-12-02 Linux/WSL: `dotnet build Sysacta.sln -c Release` 警告・エラー 0、`dotnet test Sysacta.sln -c Release` 成功(Core 1081、Mcp 148、Infrastructure 76、Windows 71 成功・62 スキップ。App.Tests は Linux 対象外)。

## 仕様との差分

- `bluetooth_connect` の既定は spec の `ON*` ではなく `Off`(検証済みの方式がないため。指示書どおり)。
- 一覧・状態にプロファイル/種類を返さない(OS が確定的に報告する公式プロパティが見つからなかったため)。
- ID 形式の入力は別名より優先して ID として扱う(Phase 2B のネットワークは別名を先に引く。ID と同じ文字列の別名による遮蔽を防ぐため)。
- canonical ID は SHA-256 の先頭 128 bit(全長 64 桁ではなく、既存の `net-` ID と同じ 32 桁に揃え、引数上限 64 に収めた)。

## 未対応事項(Phase 3 以降の残課題)

- 接続・切断の提供: 公式 API で完了契約・対象同一性・他プロファイルへの影響を確認できる方式が見つかった場合に、利用者の個別承認と安全な予備機器・復旧手段のもとで実機検証してから判断する。KS ONESHOT は「試みた」以上の契約がなく、GATT はアプリ所有のセッションなので、現状の公式文書では提供できない。
- 実機での読み取り照合(B1〜B8)。特に、ペアリング済みのセレクターでの列挙が無線の問い合わせ・接続を起こさないことと、`IsConnected` が Windows 設定の「接続済み」と一致するか。
- プロファイル/機器クラスの表示(公式に定義されたプロパティが確認できた場合)。

## 残存リスク

- ペアリング済みセレクターが inquiry を行わないことは公式文書の推論で、明記されていない(B2 で確認するまで未確認)。
- `System.Devices.Aep.IsConnected` は機器・ドライバー・プロファイルによって意味がずれ得る(例: 音声プロファイルだけ切れて他が残る、LE のアプリ接続が残る)。プロファイル別の状態ではないことを description と UI に明記した。
- canonical ID は鍵なしのハッシュで、元の OS ID は PC 側アダプターと機器のアドレスから成る。PC のアダプターのアドレスと機器のメーカー(OUI)を知る者は、ID から機器のアドレスを総当たりで推定し得る(探索空間は最小 2^24 程度)。ID はアドレスの秘匿手段ではない。受け取るのは認可済みのクライアントだけで、監査には ID しか残さない。インストールごとの鍵付きハッシュにすると再インストールで ID が変わるため採用していない。
- 表示名は機器が設定する不信データで、制御文字・パス・URI・アドレスに見えるものは除くが、エージェントへの指示に見える文字列までは除けない(他のツールの名前と同じ扱い)。
- 列挙の取消・タイムアウト後も WinRT 側の処理は続き得る(読み取りのみ)。
- 同一ユーザー権限のローカルプロセスによる改ざん(既存の前提どおり対象外)。
