# Tatehama_Interlocking_Panel

.NET 8 / WPFの独立した連動盤ソフト。
SVG表示・部品操作、通信受信、音声再生をそれぞれ独立したクラスで管理する。

## 起動

.NET 8 SDKを使用する。Visual Studio開発ではVisual Studio 2022を使用する。
`global.json` でSDK 8.0.311以降の8.0 SDKを選択する。

```powershell
dotnet build -c Release
dotnet run
# 任意のSVGを起動時に開く
dotnet run -- "C:\任意の場所\信号盤.svg"
```

`E:\Soft\TATEHAMA_Tools\新連動盤` の `TH70.svg`・`ひな形.svg`・`NumberWindow.svg` をプロジェクト内の `Samples` へリンクし、ビルド時に出力先へコピーする。
引数で指定したSVGを優先する。引数なしでは元フォルダの `TH70.svg` があれば開き、なければ `Samples/TH70.svg` を開く。
「SVGを開く」で切り替え、レイヤー選択後に各部品を手動操作する。「再読込」で現在のSVGと外部部品を読み直し、元ファイルの編集を反映する。
読み込み失敗時は現在の表示と再読込対象を保持する。
音声欄でWAVの単発再生・ループ・全停止・音量を操作できる。

## 通信とローカル設定

接続先はATSと同じ静的クラス `ServerAddress` で定義する。
ATSの `ServerAddress.cs` をプロジェクト直下へ配置し、名前空間だけ `Tatehama_Interlocking_Panel` に変更する。
`SignalAddress` / `Version` / `IsDebug` の公開APIを共用する。
実ファイル `ServerAddress.cs` はGit除外対象。接続先とVersionの実値はサンプル・コミットへ記載しない。
未配置の場合は、接続先とVersionが空の `ServerAddress.example.cs` でビルドする。
実ファイルを配置した場合はexampleをコンパイル対象から除外する。

「通信受信検証」に `ServerAddress.SignalAddress` を読み取り専用で表示し、ブラウザー認証後に受信する。
認証DBはユーザーのLocalApplicationData配下に作成する。
Gitでは実接続先ファイル、ローカル設定JSON、認証DB、ログ、ビルド出力を除外する。

- `AuthenticationSession` が認可コード・更新トークンと独立した認証ホストを管理する。
- `ReceiveClient` がハブ接続、受信ハンドラー、500ms間隔の再接続、キャンセルと終了待機を管理する。
- `ReceiveState` が受信JSONを画面から独立して保持する。
- `ReceiveWindow` が接続・切断と現在の受信JSONを表示する。

ハブの相対パスは `/hub/interlocking`。クエリの `access_token` とクライアントID `MultiATS_Client` を継承する。
`ReceiveData` と `ReceiveSignalData` はそれぞれ単一引数で受信する。
設備データはトップレベルの非nullプロパティで部分更新し、欠落・nullのプロパティは前の値を保持する。信号一覧は配列全体を置換する。接続先の変更時は受信状態を初期化し、同じ接続先への再接続では保持する。
起動時は「手動モード」。サーバー送信を行わず、サイドバーとSVG上のクリックで検証する。
「サーバーデータ」へ切り替えると、最新の受信状態を表示する。接続は「通信受信検証」から開始する。
サーバーモード中はサイドバーの状態操作を無効化し、SVG上の左クリックでてこをL方向、右クリックでR方向へ操作する。ボタンは押下と解放を送信する。
クリック対象は動作ラベルだけでなく、所属レイヤー内の固定図形・文字も含む。描画順・変形・クリップを反映する。
通信画面を閉じても接続を維持し、SVG画面を閉じると切断する。

TH70の確認済み設備名を `SvgPanelController` で対応付ける。軌道回路の受信名は先頭の「上り」「下り」を除いて照合する。
信号のNone・停止現示は消灯する。
30TEK・60TEKは同名のLamps値で緑点灯、CABLE-FAILUREはネットワーク未接続時に赤点灯する。
種別出発指示・故障確認はサーバー未実装のため未接続。UPP/DWPもサーバー側での接近条件計算と配信を待つ。
2026年11月23日に取得したサーバー公開部のorigin/main（442eb91）とttc-initial-foundationでは、GetLampsに接近表示の実装がないことを確認した。対応外のレイヤーはログへ表示する。

## SVGクラス

`SvgPanelLoader` がXMLの階層・レイヤー・ラベルとWPF描画参照を読み込む。
`SvgPanelDocument` / `SvgPart` / `SvgLayerState` が各部品と初期状態、レイヤーごとの状態を保持する。
`SvgDrawingView` と `SvgFilterDefinition` / `SvgFilterPixels` / `SvgFilterRenderer` が表示、影・ぼかしを処理する。
再利用時は `SvgPanelDocument.Draw(DrawingContext, pixelsPerUnit)` で描画する。

6種類の動作ラベル、複数部品、独立した回転中心、鍵の表示、ボタン80%、表示灯の色変更に対応する。
親子両方の変形ラベルは外側を優先し、二重変形を抑止する。PNG等のimage要素は除外する。
詳細とフィルターの制約は Samples/README.md を参照。

## 音声

`AudioPlayer` がWPF MediaPlayerで同時再生、ループ、個別停止、全停止、音量、資源解放を管理する。
作成したUIスレッドから使用する。音声72ファイルは移植元とのハッシュ一致を確認済み。
サーバーモードでは受信・操作応答で確定したてこの変化にswitch、ボタンの変化にpush/pullを単発再生する。初回表示と手動モードからの復帰は無音。
手動モードはサイドバーとSVGクリックの状態変化時に同じ操作音を再生する。鍵の回転はkeychainとswitch、キー表示の切替・Shiftクリックの挿抜はkeychainとinsert/removeを使用する。
同じ状態への操作は無音。音量は音声欄の共通設定を使う。

## 検証

SVG実装について、指定ひな形と同梱サンプルの38項目、回転中心・CSS表示の7項目、フィルター付き部品の7組の状態変更・復元を確認済み。
レイヤー間の独立、50往復後の復元、再読込後の参照独立を含む。旧ひな形のPNG8点除外は前回確認済み。今回のひな形は動作ラベル4種類、image要素0点。
通信状態の18項目（部分更新・スナップショット独立・2000並行更新・入力拒否・切断と解放・状態初期化）も確認済み。
TH70のSTA検証28項目で、変形・ズーム・ページ外・別レイヤー入れ子の当たり判定、NR/LN可動域、操作DTOと応答マージ、表示条件、操作音要求と無音復帰、実TH70の読込・受信反映、手動操作音の再生要求・重複抑止、送信完了を待つ画面終了を確認済み。
実サーバー認証・受信、実画面でのクリック操作・ズーム・スクロール、実機での音声聴取は未確認。

## 表示の制約

影・ぼかしは対象部品だけを局所画像へ描画して合成する。部品参照と元のベクター描画を保持する。
GaussianBlur / Offset / Flood / Composite / Mergeに対応する。
未対応のフィルターはログへ記録して元の図形を表示する。
複雑なフィルターや高倍率ではInkscapeと差が出る場合がある。フィルター画像は最大2048px辺・約200万画素に制限する。

## 列番窓

`inkscape:label="NumberWindow"` のグループは、同じフォルダーの `NumberWindow.svg` を読み込んで描画を差し替える。
同じフォルダーにない場合はアプリの `Samples/NumberWindow.svg` を使う。読み込み時に毎回部品ファイルを参照する。
既存グループのtransformを保ち、直下の最初のrectを配置枠とする。配置枠のx/y/width/heightは単位なし数値で指定する。
部品SVGのviewBoxと全描画内容を使い、ドットの形状・位置・間隔はSVG側で編集する。
部品のIDとurl/href参照は各窓で一意化する。style要素内のIDセレクター・ID参照には未対応。

ドットのラベルは `Dot_桁_行_列`。桁は左から0～7、行は上から0～6、列は左から0～4とし、280個すべてに重複なく設定する。
例は左上が `Dot_0_0_0`、右下が `Dot_7_6_4`。既存の桁グループの `Digit_0`～`Digit_7` は編集用として使用できる。
内部ドットへの動作用ラベル追加は不要。部品単体もドットラベルを検出して1つの列番窓として読み込める。

検証画面で操作レイヤーを選び、NumberWindowから全消灯・全点灯・市松模様・01234567を選択すると、そのレイヤーの全窓に反映する。
初期状態は全消灯。LED色はプログラム内の共通固定色で、点灯 `#E65C24`（230,92,36）、消灯 `#644A43`（100,74,67）とする。
`SvgPanelDocument.SetNumberWindowPattern` は検証パターンのほか、任意の `bool[8,7,5]`（桁・行・列）にも対応する。

## 列番窓の文字パターン編集

「文字パターン編集」から、文字の追加・削除、5×7ドット、未定義文字用パターンを編集する。
操作レイヤーの「文字表示」で入力した文字列を最大8桁表示する。未定義文字は専用の `Fallback` を使用する。
編集内容は表示に即時反映し、「保存」でJSONへ保存する。
初期JSONは実行フォルダーの `NumberWindowCharacters.json`。起動時に読み込み、欠落・破損時は組込初期値を使ってログへ記録する。

JSONの `Characters` は1文字から7行の配列への対応。各行は左から5桁の `0`（消灯）/ `1`（点灯）。
`Fallback` も同じ7行形式。文字はUnicodeスカラー単位で扱う。
`SvgPanelDocument.SetNumberWindowText` と `NumberWindowCharacterPatterns` は編集画面から独立して使用できる。
