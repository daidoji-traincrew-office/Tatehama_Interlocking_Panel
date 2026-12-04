# ポイント試験

通常盤で中ボタンを保持し、カーソルを動かさない状態が3秒続くと試験窓を開く。自由表示のドラッグパンは維持し、移動ごとに静止時間を数え直す。解放、キャプチャ喪失、非アクティブ化で取り消す。

試験は**通常盤の現在の接続先**へ、既存の物理てこ・着点操作を送信する。試験窓で「試験定義JSONを開く」→駅を選択→「試験を開始」の順に操作する。SVGは通常盤、手順・目視OK/NG・結果は試験窓に表示する。同じ接続を使う他の盤の手動操作・別試験は実行中に抑止する。他のアプリや他の利用者とのサーバー側排他は行わない。

模擬起動コマンドは廃止し、合成データと模擬送信先はTestsだけに移した。製品からは使用しない。接続や認証の設定方法は従来と同じ。

## 試験定義の読み込み

JSONは`TrialRow`の配列（5MB以下）。ローカルファイルを読み取るだけで、入力や結果を保存・アップロードしない。元の配列順で駅を絞り、Noと進路名の重複を保持する。結果は進路名順、同名は元行・行内位置を保持する。

各行の項目:

| 項目 | 内容 |
| --- | --- |
| SourceRow | 元行番号（1以上） |
| Station | 駅コード |
| Number | No（文字列） |
| Routes | 下記の進路定義、1～3件 |
| ControlledPoints | 制御される転てつ器の正式名配列 |

各進路の項目:

| 項目 | 内容 |
| --- | --- |
| Name / Lever / Direction / Destination | 受信RoutesのRouteName / LeverName / LeverState（左0・右2）/ DestinationButtonName。着点なしはnull |
| OriginLayer / CancelLayer | 発点またはてこのSVGレイヤー名。押しボタン式のCancelLayerは取消レイヤー名、通常てこはnull |
| Evidence | `Field: {Collection, Name, Property}, Before, After`の配列。Before / Afterは文字列で、真偽値は`"false"` / `"true"`。進路ごとに少なくとも一つの対象遷移を必要とする |
| Lights / Tracks | `{Layer, Part}`の配列。灯はOtherLight / AcrylicLight、軌道はTrackLight |
| MappingEvidence | 進路・データ・SVGの対応根拠。空欄不可 |

Evidenceの対象CollectionはPoints / TrackCircuits / Lamps / Signals。LampsのPropertyはValue、その他はState / Lock / On / Phaseなど実際に受信する項目を指定する。IsRouteSecuredは着点解除用であり、確保完了のEvidenceには指定しない。

実際の試験順序・対応表は同梱しない。非公開シートID・行・マスターを公開コードへ埋め込まず、別途用意したローカル定義で扱う。Sheetsからの直接取得は実装していない。JSON形式と重複保持は`Tests/ConnectedTrialTests.cs`で検証し、架空の入力例の生成元は`Tests/Fixtures/TrialSimulation.cs`にある。実設備に適用する際は正式な受信名とSVGレイヤーに対応させる。

## 判定と復旧

- 現接続の設備・信号定時データ、断芯灯消灯、全対象の初期値・操作対応を開始前に確認。操作応答は状態表示に反映するが、試験の変化証拠には数えない。
- 最初の操作前から監視。対象を順に操作し、IsRouteSecuredの新しい成立で所有する着点を解除する。先に自動解除済みなら重複送信しない。
- 全操作後から共通15秒。先行変化も保持する。進路ごとの許容遷移が観測され、現在も期待値であることを要求する。別設備、再接続前の値、期限以後の変化は使わない。
- 通常盤の対象WPF描画部品を画素化し、灯集合・軌道集合のそれぞれの差分を確認。その後に目視OK/NG。NG理由は必須。目視中に対象状態が戻る場合も合格させない。
- NG・中止でも所有する押下を解除し、試験で指定したてこを定位へ戻す。押しボタン式は既存controllerの取消→発点。新しい定時受信でてこ定位・着点解除・IsRouteSecured落下・対象軌道鎖錠の復帰を確認する。転てつ器の位置はてこ定位だけでは元に戻らないため、元の方向への復帰を要求しない。
- 復旧未確認なら後続を未実行として停止。接続世代が変わった場合は新接続へ旧試験の復旧操作を送らない。操作と復旧には各10秒の上限を持つ。キャンセルで未送信キューを止めるが、送信済みの操作結果は不明になり得る。

### 転換中Centerについて

Points.Stateが定位0→Center2→反位1と変わる場合、Afterを反位`"1"`と定義した試験ではCenterだけで完了しない。Centerで灯・軌道の両方が変化しても、対象データの期待値を満たすまでは目視へ進まない。Centerのままなら15秒タイムアウトする。この2ケースは合成入力で回帰試験する。

判定は入力のEvidenceに従う。Centerや別の中間事象をAfterとして定義すること自体は一律禁止していない。承認済みの事象を独断で置換せず、現物の対応表で許容する遷移を確定する必要がある。

## 検証

```powershell
dotnet test Tests/Communication.Tests.csproj
dotnet run --project Tests/PointTrialSmoke/PointTrialSmoke.csproj -- Tests/Fixtures/PointTrial.svg
```

通信・進行の試験とWindows用smokeはメモリ内のTestServer / 合成入力を使い、実サーバーの設備操作はしない。Windows用smokeは通常盤の既存接続経路、実SVG loader/controller、試験窓の開始/OK/NGと復旧を通す。OSマウス入力は生成しないため、3秒静止・キャプチャ・パンの体感は実機で別途確認する。

現物の入力・設備対応、共有設備の個別証拠、Windows実機での操作と配布ビルドは引き続き確認が必要。同一行で物理てこ・着点・観測フィールドを共有するケースや未対応の灯室は、根拠不明として合格させない。
