#nullable enable
using System;
using System.Linq;
using System.IO;
using Microsoft.Win32;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Tatehama_Interlocking_Panel.PointTrials;

namespace Tatehama_Interlocking_Panel.Svg;

/// <summary>Instructions and judgments only; the SVG stays in the owning ordinary panel.</summary>
public sealed class PointTrialWindow : Window
{
    private readonly TextBlock progress = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
    private readonly Button start = new() { Content = "試験を開始", Margin = new Thickness(5) };
    private readonly Button stop = new() { Content = "中止して復旧", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button ok = new() { Content = "目視 OK", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button ng = new() { Content = "目視 NG", IsEnabled = false, Margin = new Thickness(5) };
    private readonly TextBox reason = new() { MinWidth = 200, Margin = new Thickness(5), ToolTip = "NG理由" };
    private readonly DataGrid results = new() { IsReadOnly = true, AutoGenerateColumns = true, CanUserAddRows = false };
    private readonly Button load = new() { Content = "試験定義JSONを開く", Margin = new Thickness(5) };
    private readonly ComboBox station = new() { MinWidth = 100, Margin = new Thickness(5) };
    private JsonTrialSource? source;
    private CancellationTokenSource? cancel;
    private TaskCompletionSource<TrialVisualDecision>? judgment;
    private Task? run;
    public bool IsRunning => run is { IsCompleted: false };
    public PointTrialWindow(ITrialPanel? panel)
    {
        Title = "ポイント試験（結果は画面表示のみ）"; Width = 820; Height = 520;
        var root = new DockPanel();
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "通常盤の表示を確認してください。中止時も試験で変更した設備を復旧します。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(progress);
        var buttons = new WrapPanel();
        foreach (var control in new UIElement[] { load, station, start, stop, ok, ng, reason }) buttons.Children.Add(control);
        header.Children.Add(buttons); root.Children.Add(header); root.Children.Add(results); Content = root;
        start.IsEnabled = false;
        load.IsEnabled = panel != null;
        progress.Text = "試験定義JSONを開き、駅を選択してください。通常盤の現在の接続先へ操作を送信します。";
        load.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "試験定義 (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            load.IsEnabled = false;
            try
            {
                source = await JsonTrialSource.LoadAsync(dialog.FileName, CancellationToken.None);
                station.ItemsSource = source.Rows.Select(r => r.Station).Distinct().ToArray();
                station.SelectedIndex = 0;
                progress.Text = $"{Path.GetFileName(dialog.FileName)}：{source.Rows.Count}行。断芯と受信データを確認して開始します。";
                start.IsEnabled = panel != null;
            }
            catch (Exception) { source = null; start.IsEnabled = false; progress.Text = "試験定義を読み込めません。JSONの行・設備対応を確認してください。"; }
            finally { load.IsEnabled = true; }
        };
        start.Click += async (_, _) =>
        {
            if (panel == null || source == null || station.SelectedItem is not string selectedStation || IsRunning) return;
            cancel = new CancellationTokenSource();
            start.IsEnabled = load.IsEnabled = station.IsEnabled = false; stop.IsEnabled = true; results.ItemsSource = null;
            run = Run(panel, source, selectedStation, cancel.Token);
            await run;
            stop.IsEnabled = false; start.IsEnabled = load.IsEnabled = station.IsEnabled = true;
            cancel.Dispose(); cancel = null;
        };
        stop.Click += (_, _) => cancel?.Cancel();
        ok.Click += (_, _) => judgment?.TrySetResult(new(true, ""));
        ng.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(reason.Text)) { progress.Text = "目視NGの理由を入力してください。"; return; }
            judgment?.TrySetResult(new(false, reason.Text.Trim()));
        };
        Closing += async (_, e) =>
        {
            if (!IsRunning) return;
            e.Cancel = true;
            await StopAsync();
            Close();
        };
    }
    public async Task StopAsync() { cancel?.Cancel(); if (run != null) await run; }
    private async Task Run(ITrialPanel panel, IPointTrialSource input, string selectedStation, CancellationToken token)
    {
        try
        {
            var runner = new TrialRunner(panel);
            runner.Progress += text => progress.Text = text;
            var output = await runner.RunAsync(input, selectedStation, Judge, token);
            results.ItemsSource = output.Select(r => new { 元行 = r.SourceRow, No = r.Number, 進路 = r.Route, 結果 = r.Outcome,
                理由 = r.Reason, 表示灯差分 = r.LightChanged, 軌道差分 = r.TrackChanged, 目視OK = r.VisualOk }).ToArray();
            progress.Text = "終了。結果は進路名順です。復旧未確認・未実行の理由も確認してください。";
        }
        catch (OperationCanceledException) { progress.Text = "中止しました。"; }
        catch (InvalidOperationException e) { progress.Text = e.Message; }
        catch (Exception) { progress.Text = "試験処理エラー。操作結果と復旧状態を確認してください。"; }
    }
    private async Task<TrialVisualDecision> Judge(TrialRow row, CancellationToken token)
    {
        judgment = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reason.Clear(); ok.IsEnabled = ng.IsEnabled = true;
        try { return await judgment.Task.WaitAsync(token); }
        finally { ok.IsEnabled = ng.IsEnabled = false; judgment = null; }
    }
}
