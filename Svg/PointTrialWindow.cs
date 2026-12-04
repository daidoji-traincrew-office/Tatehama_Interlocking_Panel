#nullable enable
using System;
using System.Linq;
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
    private readonly Button start = new() { Content = "合成試験を開始", Margin = new Thickness(5) };
    private readonly Button stop = new() { Content = "中止して復旧", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button ok = new() { Content = "目視 OK", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button ng = new() { Content = "目視 NG", IsEnabled = false, Margin = new Thickness(5) };
    private readonly TextBox reason = new() { MinWidth = 200, Margin = new Thickness(5), ToolTip = "NG理由" };
    private readonly DataGrid results = new() { IsReadOnly = true, AutoGenerateColumns = true, CanUserAddRows = false };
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
        foreach (var control in new UIElement[] { start, stop, ok, ng, reason }) buttons.Children.Add(control);
        header.Children.Add(buttons); root.Children.Add(header); root.Children.Add(results); Content = root;
        start.IsEnabled = panel?.IsIsolatedSimulation == true;
        progress.Text = start.IsEnabled ? "TH999 合成模擬盤。外部サーバーには接続しません。" :
            "試験操作は無効です。通常接続には送信しません。承認済みマスター入力と設備対応表は未接続です。合成検証は --point-trial-demo で起動します。";
        start.Click += async (_, _) =>
        {
            if (panel == null || IsRunning) return;
            cancel = new CancellationTokenSource();
            start.IsEnabled = false; stop.IsEnabled = true; results.ItemsSource = null;
            run = Run(panel, cancel.Token);
            await run;
            stop.IsEnabled = false; start.IsEnabled = true;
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
    private async Task Run(ITrialPanel panel, CancellationToken token)
    {
        try
        {
            var runner = new TrialRunner(panel);
            runner.Progress += text => progress.Text = text;
            var output = await runner.RunAsync(new SyntheticTrialSource(), SyntheticTrialSource.Station, Judge, token);
            results.ItemsSource = output.Select(r => new { 元行 = r.SourceRow, No = r.Number, 進路 = r.Route, 結果 = r.Outcome,
                理由 = r.Reason, 表示灯差分 = r.LightChanged, 軌道差分 = r.TrackChanged, 目視OK = r.VisualOk }).ToArray();
            progress.Text = "終了。結果は進路名順です。復旧未確認・未実行の理由も確認してください。";
        }
        catch (OperationCanceledException) { progress.Text = "中止しました。"; }
        catch (Exception) { progress.Text = "試験を開始できませんでした。通常接続には送信していません。"; }
    }
    private async Task<TrialVisualDecision> Judge(TrialRow row, CancellationToken token)
    {
        judgment = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reason.Clear(); ok.IsEnabled = ng.IsEnabled = true;
        try { return await judgment.Task.WaitAsync(token); }
        finally { ok.IsEnabled = ng.IsEnabled = false; judgment = null; }
    }
}
