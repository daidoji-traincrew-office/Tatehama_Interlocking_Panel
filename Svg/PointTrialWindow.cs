#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.PointTrials;

namespace Tatehama_Interlocking_Panel.Svg;

/// <summary>通常盤のポイント試験を進行し、目視判定と結果を表示する。</summary>
public sealed class PointTrialWindow : Window
{
    private readonly TextBlock progress = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
    private readonly TextBlock serverStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 0) };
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
    private readonly ReceiveClient? client;
    private readonly string dataDirectory;
    private readonly AudioPlayer audio;
    private readonly BuzzerPlayer buzzer;
    private CancellationTokenSource? loading;
    private Task? initialization;
    private bool closing;
    private bool closed;
    private PastedTrialTable? table;
    private IReadOnlyDictionary<string, string?>? destinationOverrides;
    private IReadOnlyList<TrialCentralPair>? centralPairs;
    private Uri? serverUri;
    private TrialServerControl? serverControl;
    private TrialServerSettings? serverSettings;
    private CancellationTokenSource? cancel;
    private TaskCompletionSource<TrialVisualDecision>? judgment;
    private Task? run;
    private bool preserveRunStatus;
    private string? suggestedStation;

    /// <summary>同梱の試験定義を読み込んでいるかを取得する。</summary>
    public bool IsLoading => loading != null;

    /// <summary>試験または復旧を実行しているかを取得する。</summary>
    public bool IsRunning => run is { IsCompleted: false };

    /// <summary>通常盤に接続する試験窓を作成する。データフォルダは検証時のみ差し替える。</summary>
    public PointTrialWindow(ITrialPanel? panel, string? dataDirectory = null)
        : this(panel, dataDirectory, new AudioPlayer()) { }

    /// <summary>通常盤の受信接続先を使って司令員権限を確認する試験窓を作成する。</summary>
    internal PointTrialWindow(ITrialPanel panel, ReceiveClient client)
        : this(panel, null, new AudioPlayer(), client) { }

    /// <summary>音声出力を差し替えた試験窓を作成し、終了時に音声資源を解放する。</summary>
    internal PointTrialWindow(ITrialPanel? panel, string? dataDirectory, AudioPlayer audio)
        : this(panel, dataDirectory, audio, null) { }

    /// <summary>試験窓の画面と、渡された受信クライアントに対応する操作を初期化する。</summary>
    private PointTrialWindow(ITrialPanel? panel, string? dataDirectory, AudioPlayer audio, ReceiveClient? client)
    {
        this.audio = audio;
        buzzer = new BuzzerPlayer(audio);
        audio.PlaybackFailed += TraceAudioFailure;
        this.panel = panel;
        this.client = client;
        this.dataDirectory = dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "Data");
        Title = "ポイント試験（結果は画面表示のみ）"; Width = 900; Height = 720;
        var root = new DockPanel();
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "通常盤の表示を確認してください。中止時も試験で変更した設備を復旧します。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = "同梱の試験順序を使用します。駅を選んで開始し、表示灯と軌道の変化を確認後に目視OK/NGを入力してください。理由は任意です。", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
        header.Children.Add(fileName); header.Children.Add(errors); header.Children.Add(serverStatus); header.Children.Add(progress); header.Children.Add(totals);
        var buttons = new WrapPanel();
        foreach (var control in new UIElement[] { station, start, stop, ok, ng, reason }) buttons.Children.Add(control);
        header.Children.Add(buttons); root.Children.Add(header); root.Children.Add(results); Content = root;
        results.Sorting += SortResults;
        progress.Text = "試験定義を読み込んでいます。";
        Loaded += (_, _) => initialization ??= LoadAsync();
        station.SelectionChanged += (_, _) =>
        {
            ValidateSelection(preserveRunStatus);
        };
        start.Click += async (_, _) =>
        {
            if (this.panel == null || !ValidateSelection(preserveRunStatus) || station.SelectedItem is not string selectedStation) return;
            cancel = new CancellationTokenSource();
            start.IsEnabled = station.IsEnabled = false; stop.IsEnabled = true;
            results.ItemsSource = null; totals.Text = ""; preserveRunStatus = true;
            progress.Text = "試験を開始しています。";
            try
            {
                var execution = Run(this.panel, selectedStation, cancel.Token);
                run = execution;
                await execution;
            }
            finally
            {
                stop.IsEnabled = false; station.IsEnabled = this.panel != null;
                cancel.Dispose(); cancel = null;
                RefreshAvailablePanels();
            }
        };
        stop.Click += (_, _) => cancel?.Cancel();
        ok.Click += (_, _) => judgment?.TrySetResult(new(true, reason.Text.Trim()));
        ng.Click += (_, _) => judgment?.TrySetResult(new(false, reason.Text.Trim()));
        Closed += (_, _) =>
        {
            TryAudio(buzzer.Dispose);
            TryAudio(audio.Dispose);
            (this.panel as IDisposable)?.Dispose();
        };
        Closing += OnClosing;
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
            if (client?.ServerUri is Uri server)
            {
                try { await CheckCommanderAsync(server, loading.Token); }
                catch (Exception) when (!loading.IsCancellationRequested)
                { serverStatus.Text = "司令員権限を確認できません。試験開始時に再確認します。"; }
            }
        }
        catch (OperationCanceledException) { progress.Text = "試験定義の読込を中止しました。"; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { errors.Text = "試験用TSVを読み込めません：" + e.Message; progress.Text = "試験定義は未読込です。"; }
        finally
        {
            loading.Dispose(); loading = null;
            RefreshAvailablePanels();
        }
    }

    /// <summary>選択した駅の操作設備を現在の受信状態で検証する。</summary>
    private bool ValidateSelection(bool preserveStatus = false)
    {
        start.IsEnabled = false;
        if (closed || closing || IsLoading || IsRunning || table?.IsValid != true || panel is not ITrialTablePanel resolver || station.SelectedItem is not string selected) return false;
        var resolved = resolver.Resolve(table, selected, destinationOverrides, centralPairs);
        errors.Text = string.Join(Environment.NewLine, resolved.Errors);
        var source = resolved.Source;
        start.IsEnabled = source?.Rows.Count > 0;
        int runnableRoutes = source?.Rows.Where(r => r.Skipped.Count == 0).Sum(r => r.Routes.Count) ?? 0;
        bool canPrepare = client is { IsConnected: true, ServerUri: not null } && !panel.Current.Fresh;
        start.Content = runnableRoutes > 0 || canPrepare ? "試験を開始" : "結果を表示";
        if (!preserveStatus)
            progress.Text = $"選択駅 {selected}：{table.Rows.Count(r => r.Station == selected)}行。" +
                (source == null ? "設備対応を確定できないため開始できません。" :
                    canPrepare ? "開始時に定時処理の状態を確認します。" : $"実行対象 {runnableRoutes}進路。");
        return start.IsEnabled;
    }

    /// <summary>試験を中止し、実行中の復旧が終了するまで待つ。</summary>
    public async Task StopAsync() { cancel?.Cancel(); if (run != null) await run; }

    /// <summary>開いている通常盤で試験できる駅と開始可否を更新する。</summary>
    internal void RefreshAvailablePanels()
    {
        if (closed || closing || IsRunning || IsLoading) return;
        if (table?.IsValid != true || panel is not ITrialTablePanel resolver) return;

        var stations = table.Rows.Select(row => row.Station)
            .Intersect(resolver.OpenStations, StringComparer.OrdinalIgnoreCase).ToArray();
        var selected = station.SelectedItem as string;
        var preferred = suggestedStation;
        suggestedStation = null;
        if (station.ItemsSource is not IEnumerable<string> previous || !previous.SequenceEqual(stations))
            station.ItemsSource = stations;
        station.IsEnabled = stations.Length > 0;
        station.SelectedItem = stations.Contains(preferred) ? preferred
            : stations.Contains(selected) ? selected
            : stations.Contains(resolver.Station) ? resolver.Station : stations.FirstOrDefault();
        if (stations.Length == 0 && !preserveRunStatus)
        {
            errors.Text = "";
            progress.Text = "試験対象の駅を扱える通常盤を開いてください。";
        }
        ValidateSelection(preserveRunStatus);
    }

    /// <summary>待機中に別の通常盤から開いたとき、その駅を選択候補にする。</summary>
    internal void SelectStation(string stationName)
    {
        if (closed || closing || IsRunning) return;
        suggestedStation = stationName;
        RefreshAvailablePanels();
    }

    /// <summary>開始条件を確認して試験を実行する。</summary>
    private async Task Run(ITrialPanel panel, string selectedStation, CancellationToken token)
    {
        if (!await RestoreServerSettingsAsync()) return;
        try
        {
            await PrepareServerSettingsAsync(token);
            if (panel is not ITrialTablePanel resolver || table == null) return;
            var resolved = resolver.Resolve(table, selectedStation, destinationOverrides, centralPairs);
            errors.Text = string.Join(Environment.NewLine, resolved.Errors);
            if (resolved.Source is not { } input)
            { progress.Text = "選択駅の設備対応を確定できないため開始できません。"; return; }
            if (input.Rows.Any(row => row.Skipped.Count == 0 && row.Routes.Count > 0) && panel is ITrialStationControlPanel control)
            {
                bool? stationControl = control.IsStationControl(selectedStation);
                if (stationControl == null)
                { progress.Text = "選択駅の集中・駅扱状態を確認できないため開始できません。"; return; }
                if (!stationControl.Value)
                {
                    progress.Text = "駅扱への切替確認中です。通常盤からも切り替えられます。";
                    var dialog = new PointTrialControlDialog(panel, control, selectedStation) { Owner = this };
                    if (!await dialog.WaitAsync(token))
                    { progress.Text = dialog.FailureReason; return; }
                }
            }
            token.ThrowIfCancellationRequested();
            var runner = new TrialRunner(panel);
            runner.Progress += text => progress.Text = text;
            var output = await runner.RunAsync(input, selectedStation, Judge, token);
            PresentResults(output);
            progress.Text = "終了。結果は進路名順です。復旧未確認・未実行の理由も確認してください。";
        }
        catch (OperationCanceledException) { progress.Text = "中止しました。"; }
        catch (InvalidOperationException e) { progress.Text = e.Message; }
        catch (Exception) { progress.Text = "試験処理エラー。操作結果と復旧状態を確認してください。"; }
        finally { await RestoreServerSettingsAsync(); }
    }

    /// <summary>現在の接続先で認証を復元し、司令員権限の有無を確認する。</summary>
    private async Task<bool> CheckCommanderAsync(Uri server, CancellationToken token)
    {
        serverStatus.Text = "司令員権限を確認しています。";
        try
        {
            if (serverControl == null || serverUri != server)
            {
                await ReleaseServerControlAsync();
                serverControl = new TrialServerControl(server);
                await serverControl.AuthenticateAsync(token);
                serverUri = server;
            }
            bool commander = await serverControl.IsCommanderAsync(token);
            serverStatus.Text = commander ? "司令員権限あり" : "司令員権限なし。サーバー設定を変更せずに試験できます。";
            return commander;
        }
        catch
        {
            await ReleaseServerControlAsync();
            serverStatus.Text = "司令員権限を確認できませんでした。";
            throw;
        }
    }

    /// <summary>司令員権限があれば試験用のサーバー設定を適用する。</summary>
    private async Task PrepareServerSettingsAsync(CancellationToken token)
    {
        if (client is not { IsConnected: true, ServerUri: Uri server }) return;
        try
        {
            bool commander = await CheckCommanderAsync(server, token);
            CheckServerConnection();
            if (!commander) return;
            var before = client.State.CaptureScheduled().Snapshot;
            progress.Text = "サーバーを試験用に設定しています。";
            serverSettings = serverControl!.CreateSettings();
            if (await serverSettings.ApplyAsync(token))
            {
                progress.Text = "定時処理をPrivateに設定しました。設備・信号データを待っています。";
                var started = Stopwatch.GetTimestamp();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    CheckServerConnection();
                    var frame = client.State.CaptureScheduled();
                    if (frame.Fresh && frame.Snapshot.DataCount > before.DataCount && frame.Snapshot.SignalCount > before.SignalCount) break;
                    if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(15))
                        throw new InvalidOperationException("定時処理を開始しましたが、設備・信号データを受信できませんでした。");
                    await Task.Delay(100, token);
                }
            }
            CheckServerConnection();
        }
        catch (Exception exception) when (exception is not InvalidOperationException && !token.IsCancellationRequested)
        {
            throw new InvalidOperationException(serverSettings == null
                ? "司令員権限を確認できませんでした。認証と接続を確認し、再度開始してください。"
                : "試験用のサーバー設定を適用できませんでした。", exception);
        }

        /// <summary>受信接続が試験開始時の接続先を維持しているかを確認する。</summary>
        void CheckServerConnection()
        {
            if (!client.IsConnected || client.ServerUri != server)
                throw new InvalidOperationException("試験開始中に受信接続が切り替わったか切断されました。");
        }
    }

    /// <summary>試験で変更を試みた設定を復旧し、残った項目を画面に表示する。</summary>
    private async Task<bool> RestoreServerSettingsAsync()
    {
        if (serverSettings is not { } settings) return true;
        string previous = progress.Text;
        if (settings.NeedsRestore) progress.Text = "サーバー設定を復旧しています。";
        var failures = await settings.RestoreAsync();
        progress.Text = previous;
        if (failures.Length > 0)
        {
            serverStatus.Text = string.Join(Environment.NewLine, failures);
            return false;
        }
        serverSettings = null;
        await settings.DisposeAsync();
        return true;
    }

    /// <summary>保持していた司令員認証を終了する。</summary>
    private async Task ReleaseServerControlAsync()
    {
        var control = serverControl;
        serverControl = null;
        serverUri = null;
        if (control != null) await control.DisposeAsync();
    }

    /// <summary>認証や試験の終了を待ってから試験窓を閉じる。</summary>
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        if (closing) { e.Cancel = true; return; }
        if (!IsLoading && !IsRunning && serverControl == null && serverSettings == null) { closed = true; return; }
        e.Cancel = true;
        closing = true;
        start.IsEnabled = station.IsEnabled = false;
        loading?.Cancel();
        cancel?.Cancel();
        await Task.Yield();
        if (initialization != null) await initialization;
        await StopAsync();
        if (!await RestoreServerSettingsAsync())
        {
            MessageBox.Show(this, serverStatus.Text, "サーバー設定の復旧", MessageBoxButton.OK, MessageBoxImage.Warning);
            await serverSettings!.DisposeAsync();
        }
        await ReleaseServerControlAsync();
        closed = true;
        Close();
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
        progress.Text = $"行 {row.SourceRow} / {string.Join("、", row.Routes.Select(route => route.Name).Distinct(StringComparer.Ordinal))}：信号盤を目視確認";
        reason.Clear(); ok.IsEnabled = ng.IsEnabled = true;
        try
        {
            TryAudio(() => buzzer.Start(630));
            return await judgment.Task.WaitAsync(token);
        }
        finally
        {
            TryAudio(buzzer.Stop);
            ok.IsEnabled = ng.IsEnabled = false; judgment = null;
            progress.Text = $"行 {row.SourceRow}：目視確認を終了";
        }
    }

    /// <summary>音源や出力機器の失敗を記録し、目視判定と復旧を続行する。</summary>
    private static void TryAudio(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or FormatException or NAudio.MmException
            or Win32Exception or AggregateException)
        { TraceAudioFailure(e); }
    }

    /// <summary>非同期の音声失敗を判定操作へ伝播せずに記録する。</summary>
    private static void TraceAudioFailure(Exception error) => Trace.WriteLine("ポイント試験の音声再生失敗：" + error);
}
