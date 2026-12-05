using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SVGを駅番号でまとめ、駅ごとの連動盤を開く起動画面。</summary>
    public sealed class StationSelectionWindow : Window
    {
        private readonly ReceiveClient client = new ReceiveClient();
        private readonly Dictionary<string, List<SvgTestWindow>> stationWindows = new(StringComparer.OrdinalIgnoreCase);
        private readonly TextBlock status = new TextBlock { Text = "未接続", Margin = new Thickness(12) };
        private readonly string svgDirectory;
        private readonly WrapPanel stations = new WrapPanel { Margin = new Thickness(12) };
        private SvgTestWindow templateWindow;
        private ConnectionWindow connectionWindow;
        private PointTrialWindow pointTrialWindow;
        private bool showingAuthenticationWarning;
        private bool closing;
        private bool closed;

        /// <summary>指定フォルダーの駅一覧と共有通信を用意する。</summary>
        public StationSelectionWindow(string svgDirectory)
        {
            this.svgDirectory = svgDirectory;
            Title = WindowTitle.Create("駅選択");
            Width = 640;
            Height = 440;
            WindowPositionStore.Track(this, () => "station-selection");
            var root = new DockPanel();
            var connectionButton = new Button { Content = "接続・切断", Margin = new Thickness(12, 12, 12, 0), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
            connectionButton.Click += (_, _) => OpenConnectionWindow();
            DockPanel.SetDock(connectionButton, Dock.Top);
            root.Children.Add(connectionButton);
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);
            root.Children.Add(new ScrollViewer { Content = stations, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
            ReloadStations();
            var debugHold = new DebugHoldGesture(this, OpenTemplate, ReloadStations);
            MouseRightButtonDown += (_, e) =>
            {
                if (closing) return;
                debugHold.Begin(e);
                e.Handled = true;
            };
            client.StatusChanged += OnStatusChanged;
            client.ReauthenticationRequired += OnReauthenticationRequired;
            Loaded += async (_, _) =>
            {
                if (!Uri.TryCreate(ServerAddress.SignalAddress, UriKind.Absolute, out var server))
                {
                    status.Text = "ServerAddress.csに接続先を設定してください";
                    return;
                }
                try { await client.ConnectAsync(server); }
                catch (Exception exception) { if (!closing) status.Text = exception.Message; }
            };
            Closing += async (_, e) =>
            {
                if (closed) return;
                e.Cancel = true;
                if (closing) return;
                closing = true;
                IsEnabled = false;
                var windows = OwnedWindows.Cast<Window>().ToArray();
                var completions = new List<Task>();
                foreach (var window in windows)
                {
                    var completion = new TaskCompletionSource();
                    window.Closed += (_, _) => completion.TrySetResult();
                    completions.Add(completion.Task);
                    window.Close();
                }
                await Task.WhenAll(completions);
                client.StatusChanged -= OnStatusChanged;
                client.ReauthenticationRequired -= OnReauthenticationRequired;
                await client.DisposeAsync();
                closed = true;
                Close();
            };
        }

        /// <summary>共有通信と開いている連動盤を維持し、SVGフォルダーから駅一覧を再取得する。</summary>
        private void ReloadStations()
        {
            if (closing) return;
            stations.Children.Clear();
            try
            {
                var files = Directory.EnumerateFiles(svgDirectory)
                    .Where(path => string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase))
                    .Select(path => new { Path = path, Name = Regex.Match(Path.GetFileNameWithoutExtension(path), @"^(?<number>[A-Za-z]*\d+)_(?<name>[^-]+)(?:-.+)?$") })
                    .Where(file => file.Name.Success)
                    .GroupBy(file => file.Name.Groups["number"].Value, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);
                foreach (var group in files)
                {
                    string number = group.Key;
                    string[] paths = group.Select(file => file.Path).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
                    var button = new Button
                    {
                        Content = group.First().Name.Groups["name"].Value,
                        ToolTip = number,
                        MinWidth = 140,
                        MinHeight = 64,
                        Margin = new Thickness(6),
                        FontSize = 22
                    };
                    button.Click += (_, _) => OpenStation(number, paths);
                    stations.Children.Add(button);
                }
                if (stations.Children.Count == 0) stations.Children.Add(new TextBlock { Text = "駅のSVGが見つかりません。", Margin = new Thickness(6) });
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                stations.Children.Add(new TextBlock { Text = "SVGフォルダーを読み込めません。\n" + exception.Message, TextWrapping = TextWrapping.Wrap });
            }
        }

        /// <summary>選択した駅の全用途を別々のウィンドウで同時に開く。</summary>
        private void OpenStation(string number, string[] paths)
        {
            if (closing) return;
            if (!stationWindows.TryGetValue(number, out var opened))
            {
                opened = new List<SvgTestWindow>();
                stationWindows[number] = opened;
            }
            foreach (string path in paths)
            {
                var existing = opened.FirstOrDefault(window => string.Equals(window.Tag as string, path, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                    existing.Activate();
                    continue;
                }
                var window = new SvgTestWindow(path, client, false) { Owner = this, Tag = path };
                window.ConfigureTrialStation(number);
                opened.Add(window);
                window.Closed += (_, _) =>
                {
                    opened.Remove(window);
                    if (opened.Count == 0) stationWindows.Remove(number);
                    RefreshPointTrialPanels();
                };
                window.Show();
            }
        }

        /// <summary>開いている通常盤を使う共通のポイント試験窓を表示する。</summary>
        internal void OpenPointTrialWindow(string station)
        {
            if (closing) return;
            if (pointTrialWindow == null)
            {
                var panel = new SvgTestWindow.TrialPanel(client, () => stationWindows.Values.SelectMany(windows => windows).ToArray(), station);
                pointTrialWindow = new PointTrialWindow(panel, client) { Owner = this };
                pointTrialWindow.Closed += (_, _) => pointTrialWindow = null;
                pointTrialWindow.Show();
                return;
            }
            if (pointTrialWindow.WindowState == WindowState.Minimized) pointTrialWindow.WindowState = WindowState.Normal;
            pointTrialWindow.SelectStation(station);
            pointTrialWindow.Activate();
        }

        /// <summary>盤の開閉や再読込のあとに、試験窓の開始可否を再確認する。</summary>
        internal void RefreshPointTrialPanels() => pointTrialWindow?.RefreshAvailablePanels();

        /// <summary>駅選択の右クリックからひな形のデバッグを開く。</summary>
        private void OpenTemplate()
        {
            if (templateWindow != null) { templateWindow.Activate(); return; }
            templateWindow = new SvgTestWindow(Path.Combine(svgDirectory, "ひな形.svg"), client) { Owner = this };
            templateWindow.Closed += (_, _) => templateWindow = null;
            templateWindow.Show();
        }

        /// <summary>駅画面と共有する接続・切断画面を一つだけ開く。</summary>
        private void OpenConnectionWindow()
        {
            if (closing) return;
            if (connectionWindow != null)
            {
                if (connectionWindow.WindowState == WindowState.Minimized) connectionWindow.WindowState = WindowState.Normal;
                connectionWindow.Activate();
                return;
            }
            connectionWindow = new ConnectionWindow(client) { Owner = this };
            connectionWindow.Closed += (_, _) => connectionWindow = null;
            connectionWindow.Show();
        }

        /// <summary>認証切れの警告を駅選択画面で一度に一つだけ表示する。</summary>
        private void OnReauthenticationRequired(string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closing || showingAuthenticationWarning) return;
                showingAuthenticationWarning = true;
                try
                {
                    MessageBox.Show(this, message,
                        WindowTitle.Create("再認証"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { showingAuthenticationWarning = false; }
            }));
        }

        /// <summary>共有クライアントの接続状態をUIスレッドで表示する。</summary>
        private void OnStatusChanged(string text)
        {
            Dispatcher.BeginInvoke(new Action(() => { if (!closing) status.Text = text; }));
        }
    }
}
