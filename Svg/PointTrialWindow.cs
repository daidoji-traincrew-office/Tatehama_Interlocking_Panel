#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Tatehama_Interlocking_Panel.PointTrials;

namespace Tatehama_Interlocking_Panel.Svg;

/// <summary>通常盤のポイント試験を進行し、目視判定と結果を表示する。</summary>
public sealed class PointTrialWindow : Window
{
    private readonly TextBlock progress = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
    private readonly Button start = new() { Content = "試験を開始", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button stop = new() { Content = "中止して復旧", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button ok = new() { Content = "目視 OK", IsEnabled = false, Margin = new Thickness(5) };
    private readonly Button ng = new() { Content = "目視 NG", IsEnabled = false, Margin = new Thickness(5) };
    private readonly TextBox reason = new() { MinWidth = 200, Margin = new Thickness(5), ToolTip = "理由（任意）" };
    private readonly DataGrid results = new() { IsReadOnly = true, AutoGenerateColumns = true, CanUserAddRows = false };
    private readonly TextBlock totals = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock fileName = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox errors = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 110,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(8) };
    private readonly ComboBox station = new() { MinWidth = 100, Margin = new Thickness(5) };
    private readonly LocalTsvInput input = new();
    private readonly ITrialPanel? panel;
    private readonly string dataDirectory;
    private CancellationTokenSource? loading;
    private bool closed;
    private PastedTrialTable? table;
    private IReadOnlyDictionary<string, string?>? destinationOverrides;
    private IReadOnlyList<TrialCentralPair>? centralPairs;
    private ResolvedTrialSource? source;
    private CancellationTokenSource? cancel;
    private TaskCompletionSource<TrialVisualDecision>? judgment;
    private Task? run;

    /// <summary>同梱の試験定義を読み込んでいるかを取得する。</summary>
    public bool IsLoading => loading != null;

    /// <summary>試験または復旧を実行しているかを取得する。</summary>
    public bool IsRunning => run is { IsCompleted: false };

    /// <summary>通常盤に接続する試験窓を作成する。データフォルダは検証時のみ差し替える。</summary>
    public PointTrialWindow(ITrialPanel? panel, string? dataDirectory = null)
    {
        this.panel = panel;
        this.dataDirectory = dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "Data");
        Title = "ポイント試験（結果は画面表示のみ）"; Width = 900; Height = 720;
        var root = new DockPanel();
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "通常盤の表示を確認してください。中止時も試験で変更した設備を復旧します。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = "同梱の試験順序を使用します。駅を選んで開始し、表示灯と軌道の変化を確認後に目視OK/NGを入力してください。理由は任意です。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(fileName); header.Children.Add(errors); header.Children.Add(progress); header.Children.Add(totals);
        var buttons = new WrapPanel();
        foreach (var control in new UIElement[] { station, start, stop, ok, ng, reason }) buttons.Children.Add(control);
        header.Children.Add(buttons); root.Children.Add(header); root.Children.Add(results); Content = root;
        results.Sorting += SortResults;
        progress.Text = "試験定義を読み込んでいます。開始すると通常盤の現在の接続先へ操作を送信します。";
        Loaded += async (_, _) => await LoadAsync();
        station.SelectionChanged += (_, _) =>
        {
            results.ItemsSource = null; totals.Text = "";
            ValidateSelection();
        };
        start.Click += async (_, _) =>
        {
            if (panel == null || IsRunning || IsLoading || !ValidateSelection() || source == null || station.SelectedItem is not string selectedStation) return;
            cancel = new CancellationTokenSource();
            start.IsEnabled = station.IsEnabled = false; stop.IsEnabled = true; results.ItemsSource = null;
            bool trialStarted = false;
            try
            {
                var execution = Run(panel, source, selectedStation, cancel.Token);
                run = execution;
                trialStarted = await execution;
            }
            finally
            {
                stop.IsEnabled = false; station.IsEnabled = true; start.IsEnabled = false; source = null;
                cancel.Dispose(); cancel = null;
                if (!closed && !trialStarted)
                {
                    string status = progress.Text;
                    ValidateSelection();
                    progress.Text = status;
                }
            }
        };
        stop.Click += (_, _) => cancel?.Cancel();
        ok.Click += (_, _) => judgment?.TrySetResult(new(true, reason.Text.Trim()));
        ng.Click += (_, _) => judgment?.TrySetResult(new(false, reason.Text.Trim()));
        Closing += async (_, e) =>
        {
            closed = true; loading?.Cancel();
            if (!IsRunning) return;
            e.Cancel = true;
            await StopAsync();
            Close();
        };
    }

    /// <summary>同梱TSVを読み込み、現在の通常盤に対応する駅を選択する。</summary>
    private async Task LoadAsync()
    {
        if (closed || IsLoading || table != null) return;
        start.IsEnabled = station.IsEnabled = false;
        loading = new CancellationTokenSource();
        try
        {
            await input.LoadAsync(Path.Combine(dataDirectory, "PointTest.tsv"), loading.Token);
            destinationOverrides = await TrialDestinationOverrides.LoadAsync(Path.Combine(dataDirectory, "RouteP.tsv"), loading.Token);
            centralPairs = await TrialCentralPairs.LoadAsync(Path.Combine(dataDirectory, "CentralPairs.tsv"), loading.Token);
            if (closed) return;
            table = input.Table;
            fileName.Text = "試験順序：Data/PointTest.tsv";
            errors.Text = string.Join(Environment.NewLine, table?.Errors ?? Array.Empty<TrialInputError>());
            if (table?.IsValid != true) { progress.Text = "試験順序にエラーがあるため開始できません。"; return; }
            var stations = table.Rows.Select(r => r.Station).Distinct().ToArray();
            station.ItemsSource = stations;
            var currentStation = (panel as ITrialTablePanel)?.Station;
            int index = Array.IndexOf(stations, currentStation);
            station.SelectedIndex = index >= 0 ? index : stations.Length > 0 ? 0 : -1;
            ValidateSelection();
        }
        catch (OperationCanceledException) { progress.Text = "試験定義の読込を中止しました。"; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { errors.Text = "試験用TSVを読み込めません：" + e.Message; progress.Text = "試験定義は未読込です。"; }
        finally
        {
            loading.Dispose(); loading = null;
            if (!closed) station.IsEnabled = true;
        }
    }

    /// <summary>選択した駅の操作設備を現在の受信状態で検証する。</summary>
    private bool ValidateSelection()
    {
        source = null; start.IsEnabled = false;
        if (closed || IsRunning || table?.IsValid != true || panel is not ITrialTablePanel resolver || station.SelectedItem is not string selected) return false;
        var resolved = resolver.Resolve(table, selected, destinationOverrides, centralPairs);
        errors.Text = string.Join(Environment.NewLine, resolved.Errors);
        source = resolved.Source;
        start.IsEnabled = source?.Rows.Count > 0;
        int runnableRoutes = source?.Rows.Where(r => r.Skipped.Count == 0).Sum(r => r.Routes.Count) ?? 0;
        start.Content = runnableRoutes > 0 ? "試験を開始" : "結果を表示";
        progress.Text = $"選択駅 {selected}：{table.Rows.Count(r => r.Station == selected)}行。" +
            (source == null ? "設備対応を確定できないため開始できません。" : $"実行対象 {runnableRoutes}進路。");
        return start.IsEnabled;
    }

    /// <summary>試験を中止し、実行中の復旧が終了するまで待つ。</summary>
    public async Task StopAsync() { cancel?.Cancel(); if (run != null) await run; }

    /// <summary>開始条件を確認して試験を実行し、実行器を起動したかを返す。</summary>
    private async Task<bool> Run(ITrialPanel panel, ResolvedTrialSource input, string selectedStation, CancellationToken token)
    {
        bool trialStarted = false;
        try
        {
            if (input.Rows.Any(row => row.Skipped.Count == 0 && row.Routes.Count > 0) && panel is ITrialStationControlPanel control)
            {
                bool? stationControl = control.IsStationControl(selectedStation);
                if (stationControl == null)
                { progress.Text = "選択駅の集中・駅扱状態を確認できないため開始できません。"; return false; }
                if (!stationControl.Value)
                {
                    progress.Text = "駅扱への切替確認中です。通常盤からも切り替えられます。";
                    var dialog = new PointTrialControlDialog(panel, control, selectedStation) { Owner = this };
                    if (!await dialog.WaitAsync(token))
                    { progress.Text = dialog.FailureReason; return false; }
                }
            }
            token.ThrowIfCancellationRequested();
            trialStarted = true;
            var runner = new TrialRunner(panel);
            runner.Progress += text => progress.Text = text;
            var output = await runner.RunAsync(input, selectedStation, Judge, token);
            PresentResults(output);
            progress.Text = "終了。結果は進路名順です。復旧未確認・未実行の理由も確認してください。";
        }
        catch (OperationCanceledException) { progress.Text = "中止しました。"; }
        catch (InvalidOperationException e) { progress.Text = e.Message; }
        catch (Exception) { progress.Text = "試験処理エラー。操作結果と復旧状態を確認してください。"; }
        return trialStarted;
    }

    /// <summary>試験実行器から受け取った順序で結果を表示する。</summary>
    private void PresentResults(IReadOnlyList<TrialResult> items)
    {
        totals.Text = $"OK {items.Count(r => r.Outcome == "OK")} / NG {items.Count(r => r.Outcome == "NG")} / " +
            $"操作のみ {items.Count(r => r.Outcome == "操作のみ")} / 操作NG {items.Count(r => r.Outcome == "操作NG")} / " +
            $"その他 {items.Count(r => r.Outcome is not ("OK" or "NG" or "操作のみ" or "操作NG"))}";
        results.ItemsSource = items.Select(r => new ResultRow(r.Station, r.DisplayStation, r.SourceRow, r.Number,
            r.Position < 0 ? "" : (r.Position + 1).ToString(), r.Route, r.Outcome, r.Reason, r.LightChanged, r.TrackChanged, r.VisualOk)).ToArray();
    }

    /// <summary>進路・No列をクリックしたときも数値順で並べ替える。</summary>
    private void SortResults(object sender, DataGridSortingEventArgs e)
    {
        string column = e.Column.SortMemberPath;
        if (column is not (nameof(ResultRow.進路) or nameof(ResultRow.No))) return;
        if (CollectionViewSource.GetDefaultView(results.ItemsSource) is not ListCollectionView view) return;

        e.Handled = true;
        bool descending = e.Column.SortDirection == ListSortDirection.Ascending;
        bool byNumber = column == nameof(ResultRow.No);
        var comparer = TrialNumberComparer.Instance;
        view.CustomSort = Comparer<ResultRow>.Create((left, right) =>
        {
            int order = byNumber ? comparer.Compare(left.No, right.No) : comparer.Compare(left.進路, right.進路);
            if (order != 0) return descending ? -order : order;
            if (!byNumber)
            {
                order = comparer.Compare(left.No, right.No);
                if (order != 0) return order;
            }
            order = left.元行.CompareTo(right.元行);
            return order != 0 ? order : string.CompareOrdinal(left.進路欄, right.進路欄);
        });
        e.Column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
    }

    /// <summary>試験結果表に表示する1行。</summary>
    private sealed record ResultRow(string 論理駅, string 表示元, int 元行, string No, string 進路欄, string 進路, string 結果,
        string 理由, bool? 表示灯差分, bool? 軌道差分, bool? 目視OK);

    /// <summary>自動確認後に利用者の目視OK/NGを待つ。</summary>
    private async Task<TrialVisualDecision> Judge(TrialRow row, CancellationToken token)
    {
        judgment = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reason.Clear(); ok.IsEnabled = ng.IsEnabled = true;
        try { return await judgment.Task.WaitAsync(token); }
        finally { ok.IsEnabled = ng.IsEnabled = false; judgment = null; }
    }
}
