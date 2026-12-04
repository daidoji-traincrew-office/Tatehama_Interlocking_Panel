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
    private readonly Button load = new() { Content = "TSVファイルを選択", Margin = new Thickness(5) };
    private readonly Button loadMaster = new() { Content = "対応マスターのフォルダを選択", Margin = new Thickness(5) };
    private readonly TextBlock masterName = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock totals = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock fileName = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly LocalTsvInput input = new();
    private CancellationTokenSource? loading;
    private bool closed, masterInputFailed;
    public bool IsLoading => loading != null;
    private readonly TextBox errors = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 110,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(8) };
    private PastedTrialTable? table;
    private readonly ComboBox station = new() { MinWidth = 100, Margin = new Thickness(5) };
    private ResolvedTrialSource? source;
    private CancellationTokenSource? cancel;
    private TaskCompletionSource<TrialVisualDecision>? judgment;
    private Task? run;
    public bool IsRunning => run is { IsCompleted: false };
    public PointTrialWindow(ITrialPanel? panel, Func<Window, string?>? selectFile = null, Func<Window, string?>? selectMaster = null)
    {
        Title = "ポイント試験（結果は画面表示のみ）"; Width = 900; Height = 720;
        var root = new DockPanel();
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "通常盤の表示を確認してください。中止時も試験で変更した設備を復旧します。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = "Sheetsの「ポイント試験順序」をローカルTSVに保存して選択してください。読込・検証だけでは送信しません。正式種別を確認する対応マスターも選択してください。誘導進路は Skip（未実施・サーバー側対応待ち）です。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(fileName); header.Children.Add(masterName); header.Children.Add(errors); header.Children.Add(progress); header.Children.Add(totals);
        var buttons = new WrapPanel();
        foreach (var control in new UIElement[] { load, loadMaster, station, start, stop, ok, ng, reason }) buttons.Children.Add(control);
        header.Children.Add(buttons); root.Children.Add(header); root.Children.Add(results); Content = root;
        start.IsEnabled = false;
        load.IsEnabled = panel is ITrialTablePanel; loadMaster.IsEnabled = panel is ITrialMasterPanel;
        progress.Text = "TSVファイルを選択してください。開始すると通常盤の現在の接続先へ操作を送信します。";
        selectFile ??= owner =>
        {
            var dialog = new OpenFileDialog { Filter = "タブ区切りファイル (*.tsv;*.txt)|*.tsv;*.txt", CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        };
        load.Click += async (_, _) =>
        {
            if (IsRunning || IsLoading) return;
            masterInputFailed = false; input.Clear(); table = null; source = null; start.IsEnabled = false; station.ItemsSource = null;
            fileName.Text = ""; errors.Text = "";
            load.IsEnabled = loadMaster.IsEnabled = station.IsEnabled = false;
            loading = new CancellationTokenSource();
            try
            {
                string? path = selectFile(this);
                await input.LoadAsync(path, loading.Token);
                if (closed) return;
                table = input.Table;
                if (table == null) { progress.Text = "ファイル選択をキャンセルしました。試験定義は未読込です。"; return; }
                fileName.Text = input.FileName;
                errors.Text = string.Join(Environment.NewLine, table.Errors);
                station.ItemsSource = table.IsValid ? table.Rows.Select(r => r.Station).Distinct().ToArray() : Array.Empty<string>();
                station.SelectedIndex = table.IsValid ? 0 : -1;
                if (!table.IsValid) progress.Text = "TSVにエラーがあるため開始できません。";
                else ValidateSelection();
            }
            catch (OperationCanceledException) { progress.Text = "読込を中止しました。試験定義は未読込です。"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { errors.Text = "TSVを読み込めません：" + e.Message; progress.Text = "試験定義は未読込です。"; }
            finally { loading.Dispose(); loading = null; if (!closed) load.IsEnabled = loadMaster.IsEnabled = station.IsEnabled = true; }
        };
        selectMaster ??= owner =>
        {
            var dialog = new OpenFolderDialog { Title = "進路.csv・信号リスト.csv・RendoTableを含むローカルDataフォルダ" };
            return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
        };
        loadMaster.Click += async (_, _) =>
        {
            if (IsRunning || IsLoading || panel is not ITrialMasterPanel target) return;
            masterInputFailed = true; target.SetMaster(null); source = null; start.IsEnabled = false; masterName.Text = "";
            load.IsEnabled = loadMaster.IsEnabled = station.IsEnabled = false;
            loading = new CancellationTokenSource();
            try
            {
                string? directory = selectMaster(this);
                if (directory == null) { progress.Text = "対応マスターの選択をキャンセルしました。再検証が必要です。"; return; }
                var definition = await TrialMaster.LoadAsync(directory, loading.Token);
                if (closed) return;
                target.SetMaster(definition); masterInputFailed = false;
                masterName.Text = $"対応マスター：{Path.GetFileName(directory)} / {definition.Routes.Count}進路（接続先の配備版は別途確認してください）";
                ValidateSelection();
            }
            catch (OperationCanceledException) { progress.Text = "対応マスターの読込を中止しました。"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { errors.Text = "対応マスターを読み込めません：" + e.Message; }
            finally { loading.Dispose(); loading = null; if (!closed) load.IsEnabled = loadMaster.IsEnabled = station.IsEnabled = true; }
        };
        station.SelectionChanged += (_, _) => ValidateSelection();
        bool ValidateSelection()
        {
            source = null; start.IsEnabled = false;
            if (masterInputFailed || table?.IsValid != true || panel is not ITrialTablePanel resolver || station.SelectedItem is not string selected) return false;
            var resolved = resolver.Resolve(table, selected);
            errors.Text = string.Join(Environment.NewLine, resolved.Errors);
            source = resolved.Source;
            start.IsEnabled = source != null && source.Rows.Any(r => r.Routes.Count > 0 || r.Skipped.Count == 0 || r.Skipped.Any(s => s.Outcome == TrialSkip.GuidanceOutcome)) && !IsRunning;
            start.Content = source?.Rows.Any(r => r.Routes.Count > 0) == true ? "試験を開始" : "未実施の結果を表示";
            progress.Text = $"TSV {table.Rows.Count}行 / {table.Rows.Select(r => r.Station).Distinct().Count()}駅。選択駅 {selected}：{table.Rows.Count(r => r.Station == selected)}行。" +
                (source == null ? "設備対応を確定できないため開始できません。" : $"実行対象 {source.Rows.Sum(r => r.Routes.Count)}進路／Skip {source.Rows.Sum(r => r.Skipped.Count(s => s.Outcome == TrialSkip.GuidanceOutcome))}進路／その他未実施 {source.Rows.Sum(r => r.Skipped.Count(s => s.Outcome != TrialSkip.GuidanceOutcome))}進路。" + (source.Rows.Any(r => r.Routes.Count > 0) ? "開始ボタンで実行対象だけを操作します。" : "操作送信なしで結果を表示します。"));
            if (source != null) PresentResults(source.Rows.SelectMany(row => row.Skipped.Select(s => new TrialResult(row.SourceRow, row.Number, s.Position, s.Route, s.Outcome, s.Reason)
                { Station = row.Station, DisplayStation = row.DisplayStation })).ToArray());
            return start.IsEnabled;
        }
        start.Click += async (_, _) =>
        {
            if (panel == null || IsRunning || IsLoading || !ValidateSelection() || source == null || station.SelectedItem is not string selectedStation) return;
            cancel = new CancellationTokenSource();
            start.IsEnabled = load.IsEnabled = loadMaster.IsEnabled = station.IsEnabled = false; stop.IsEnabled = true; results.ItemsSource = null;
            run = Run(panel, source, selectedStation, cancel.Token);
            await run;
            stop.IsEnabled = false; load.IsEnabled = loadMaster.IsEnabled = station.IsEnabled = true; start.IsEnabled = false; source = null;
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
            closed = true; loading?.Cancel();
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
            PresentResults(output);
            progress.Text = "終了。結果は進路名順です。復旧未確認・未実行の理由も確認してください。";
        }
        catch (OperationCanceledException) { progress.Text = "中止しました。"; }
        catch (InvalidOperationException e) { progress.Text = e.Message; }
        catch (Exception) { progress.Text = "試験処理エラー。操作結果と復旧状態を確認してください。"; }
    }
    private void PresentResults(System.Collections.Generic.IEnumerable<TrialResult> output)
    {
        var items = output.ToArray();
        totals.Text = $"OK {items.Count(r => r.Outcome == "OK")} / NG {items.Count(r => r.Outcome == "NG")} / Skip {items.Count(r => r.Outcome == TrialSkip.GuidanceOutcome)}（未実施・サーバー側対応待ち） / その他 {items.Count(r => r.Outcome != "OK" && r.Outcome != "NG" && r.Outcome != TrialSkip.GuidanceOutcome)}";
        results.ItemsSource = items.OrderBy(r => r.Route, StringComparer.Ordinal).ThenBy(r => r.SourceRow).ThenBy(r => r.Position).Select(r => new { 論理駅 = r.Station, 表示元 = r.DisplayStation, 元行 = r.SourceRow, No = r.Number,
            進路欄 = r.Position < 0 ? "" : (r.Position + 1).ToString(), 進路 = r.Route, 結果 = r.Outcome,
            理由 = r.Reason, 表示灯差分 = r.LightChanged, 軌道差分 = r.TrackChanged, 目視OK = r.VisualOk }).ToArray();
    }
    private async Task<TrialVisualDecision> Judge(TrialRow row, CancellationToken token)
    {
        judgment = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reason.Clear(); ok.IsEnabled = ng.IsEnabled = true;
        try { return await judgment.Task.WaitAsync(token); }
        finally { ok.IsEnabled = ng.IsEnabled = false; judgment = null; }
    }
}
