# 音声再生

`AudioPlayer` は同梱の16bit PCM WAVを直接読み、NAudio.WinMM 2.2.1の `WaveOutEvent` でWindowsの既定の音声出力へ送る。WPFの `MediaPlayer`、Windows Media Player、Media Foundation、ACMのデコーダーは使わない。.NET 8で使用できる.NET Standard 2.0向けのパッケージを固定し、NAudio.Coreも2.2.1で取得する。NAudioはMITライセンスで、著作権・許諾表示を `ThirdPartyNotices/NAudio.txt` として配布に含める。

- [使用するパッケージ](https://www.nuget.org/packages/NAudio.WinMM/2.2.1)
- [出力実装](https://github.com/naudio/NAudio/blob/v2.2.1/NAudio.WinMM/WaveOutEvent.cs)
- [ライセンス原文](https://github.com/naudio/NAudio/blob/v2.2.1/license.txt)

## 維持する動作

作成元のUIスレッドから呼ぶ。再生ごとに独立した識別子・出力・ファイル読み取りを持ち、単発とループを重ねられる。ループはデータ末尾で巻き戻し、空のWAVでは繰り返さない。音量は0～1の範囲で各再生データへ適用し、再生中・今後の音の両方に反映する。Windowsや他アプリの音量は変更しない。

自然終了、個別停止、全停止、破棄、開始失敗で出力とファイルを解放する。読み取りと巻き戻し・解放は排他し、明示停止後の遅延通知は無視する。非同期の失敗は作成元のDispatcherで `PlaybackFailed` に通知する。読み込み・出力初期化の失敗は `Play` から呼び出し元へ返し、画面側の既存エラー表示を使う。

音源は変更しない。確認時の全74ファイルは、ステレオ・44.1kHz・16bit PCMが56ファイル、モノラル・48kHz・16bit PCMが18ファイル。既存72ファイルに角ボタン用2ファイルが加わっている。圧縮音声や別ビット深度を追加する場合は、このPCM専用経路の対応形式を別途検討する。

## 再現手順

Windowsと.NET 8 SDKを使う。利用者のSVGフォルダーへのジャンクションを使わず、一時フォルダーへビルドする。

```powershell
dotnet build Tests/Audio/AudioSmoke.csproj -p:CreatePanelSvgLink=false -o "$env:TEMP/panel-audio-smoke"
& "$env:TEMP/panel-audio-smoke/AudioSmoke.exe"
# Windowsの音声出力がある場合に追加実行（音量0）
& "$env:TEMP/panel-audio-smoke/AudioSmoke.exe" --device
```

通常実行は実アプリのAudioPlayerとWAV読み取りを使い、出力機器だけを差し替える。同時再生、ループ境界、空データ、音量の数値、自然終了、各停止、破棄、読み取り後のファイル解放、初期化・再生・解放失敗、遅延した通知、UIスレッド契約、全音源のデータ一致を検証する。

`--device` は実WinMM出力を使う。通常・デバッグ両方の `SvgTestWindow` を非表示で構築し、操作音と手動音声の実処理を呼び、角ボタンの押音・離音の同時再生と自然終了、短い音のループ継続、全停止を検証する。また全74音源の開始・停止を繰り返す。サーバー接続、実マウス操作、実聴、WMP未導入端末そのものの確認は含まない。出力機器やドライバーがない環境で音を出せることを保証するものではない。

単一ファイル発行は通常・自己完結の両方で検証する。発行先のSound全74ファイルが原本と同一であることと、ライセンス表示が同梱されることも確認する。公開リリースを伴うワークフローのため、修正ブランチのCIは `[skip ci]` で抑止し、検証はローカルで行う。
