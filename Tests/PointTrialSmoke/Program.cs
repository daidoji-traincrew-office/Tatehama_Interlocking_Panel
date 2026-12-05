using System.Text.Json;
using NAudio.Wave;
using Tatehama_Interlocking_Panel;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.PointTrials;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Tatehama_Interlocking_Panel.Svg;

/// <summary>ローカルSignalR、通常SVG盤、試験窓の操作と復旧を通して確認する。</summary>
internal static class Program
{
    private static readonly Dictionary<PointTrialWindow, List<SilentOutput>> trialOutputs = new();
    /// <summary>合成SVGを操作盤と表示盤に分け、通常接続の試験を実行する。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) { Console.Error.WriteLine("PointTrialSmoke <Tests/Fixtures/PointTrial.svg>"); return 2; }
        int result = 1;
        var app = new Application();
        var client = new ReceiveClient();
        string splitDirectory = Path.Combine(Path.GetTempPath(), "point-trial-views-" + Guid.NewGuid().ToString("N"));
        string dataDirectory = Path.Combine(splitDirectory, "Data");
        Directory.CreateDirectory(dataDirectory);
        string inputPath = Path.Combine(dataDirectory, "PointTest.tsv");
        string routePath = Path.Combine(dataDirectory, "RouteP.tsv");
        File.WriteAllText(routePath, "進路名\t着点名\nTH999_1R\tTH999_1P\nTH999_2R\tTH999_2P", new System.Text.UTF8Encoding(true));
        string operationSvg = Path.Combine(splitDirectory, "TH999_Test-operation.svg"), displaySvg = Path.Combine(splitDirectory, "TH999_Test-display.svg");
        string remoteSvg = Path.Combine(splitDirectory, "TH998_Test-remote.svg");
        var original = System.Xml.Linq.XDocument.Load(Path.GetFullPath(args[0]));
        System.Xml.Linq.XNamespace inkscape = "http://www.inkscape.org/namespaces/inkscape";
        foreach (bool display in new[] { false, true })
        {
            var copy = new System.Xml.Linq.XDocument(original);
            foreach (var layer in copy.Root!.Elements().Where(e => e.Attribute(inkscape + "groupmode")?.Value == "layer").ToArray())
            {
                bool track = layer.Descendants().Any(e => e.Attribute(inkscape + "label")?.Value == "TrackLight");
                if (display != track) layer.Remove();
            }
            copy.Save(display ? displaySvg : operationSvg);
        }
        var panel = new SvgTestWindow(operationSvg, client, debugMode: false);
        var displayPanel = new SvgTestWindow(displaySvg, client, debugMode: false);
        var peers = new List<SvgTestWindow> { panel, displayPanel };
        ConfigureStation(panel);
        ConfigureStation(displayPanel);
        var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        bool panelClosed = false;
        panel.Closed += (_, _) => panelClosed = true;
        panel.Loaded += async (_, _) =>
        {
            try
            {
                displayPanel.Show();
                await Until(() => Field(displayPanel, "document") != null);
                using var server = new TestServer(new WebHostBuilder().ConfigureServices(s =>
                { s.AddRouting(); s.AddSignalR(); s.AddSingleton<TrialSimulation>(); s.AddSingleton<FixtureState>(); }).Configure(a =>
                { a.UseRouting(); a.UseEndpoints(e => e.MapHub<FixtureHub>("/hub/interlocking")); }));
                await using var connection = new HubConnectionBuilder().WithUrl("http://localhost/hub/interlocking", o =>
                { o.Transports = HttpTransportType.LongPolling; o.HttpMessageHandlerFactory = _ => server.CreateHandler(); }).Build();
                client.State.BeginConnection();
                connection.On<JsonElement>("ReceiveData", client.State.AcceptData);
                connection.On<JsonElement>("ReceiveSignalData", client.State.AcceptSignals);
                await connection.StartAsync();
                typeof(ReceiveClient).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, connection);
                var simulation = server.Services.GetRequiredService<TrialSimulation>();
                var fixture = server.Services.GetRequiredService<FixtureState>();
                heartbeat.Tick += (_, _) =>
                {
                    if (DateTime.UtcNow < fixture.NextScheduledReceive) return;
                    client.State.AcceptData(fixture.Data); client.State.AcceptSignals(fixture.Signals);
                };
                heartbeat.Start();
                await Until(() => Field(panel, "document") != null && client.State.HasCurrentScheduledData);
                var controller = (SvgPanelController)Field(panel, "controller")!;
                // 音声デバイスのない実行環境でも、通常操作の送信経路を検証する。
                var playSound = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), panel,
                    typeof(SvgTestWindow).GetMethod("PlayOperationSound", BindingFlags.Instance | BindingFlags.NonPublic)!);
                controller.SoundRequested -= playSound;
                var document = (SvgPanelDocument)Field(panel, "document")!;
                var squareDestination = document.Layers.Single(l => l.Label == "TH999_2P");
                await Until(() => controller.HasTrialDestination(squareDestination, "TH999_2P"));
                Check(!controller.HasReceivedOperation(squareDestination), "square destination is inactive before origin");
                Check(controller.HasTrialDestination(squareDestination, "TH999_2P"), "inactive destination has a verified binding");

                PointTrialWindow? openTrial = null;
                var missing = await Open(null);
                Check(!((Button)Field(missing, "start")!).IsEnabled && ((TextBox)Field(missing, "errors")!).Text.Contains("PointTest.tsv"), "missing bundled TSV cannot start");
                var invalid = await Open("TH999\t1\tTH999_1R\t\t\nTH999\t2\tTH998_1R\t\t");
                Check(!((Button)Field(invalid, "start")!).IsEnabled && ((TextBox)Field(invalid, "errors")!).Text.Contains("TSV行 2"), "syntax error blocks every row and retains source row");
                Check(FixtureHub.CommandCount == 0, "loading and validation send no commands");

                // 点の期待方向は模擬状態と逆。判定は進路確保と盤全体の表示変化で行う。
                const string validTsv = "TH999\t1\tTH999_2R\t\t\t22N\nTH999\t1\t\tなし\tTH999_1R\t21N";
                var trial = await Open(validTsv);
                Check(((ComboBox)Field(trial, "station")!).SelectedItem?.ToString() == "TH999", "current panel station selected automatically");
                Check(((Button)Field(trial, "start")!).IsEnabled, ((TextBox)Field(trial, "errors")!).Text);
                Check(FixtureHub.CommandCount == 0, "automatic load does not operate equipment");
                await Execute(trial, visualNg: false, expectedDecisions: 2, expectedCommands: 10, expectedOutcomes: new[] { "OK", "OK" }, atJudgment: async () =>
                {
                    Check(((TextBlock)Field(trial, "progress")!).Text == "行 1 / TH999_2R：信号盤を目視確認", "visual prompt identifies the current resolved route");
                    Check(controller.IsTrialInputBlocked(document.Layers.Single(l => l.Label == "TH999_1"), client.IsTrialEquipment), "trial lever blocked in SVG");
                    Check(controller.IsTrialInputBlocked(squareDestination, client.IsTrialEquipment), "trial destination blocked in SVG");
                    Check(!controller.IsTrialInputBlocked(document.Layers.Single(l => l.Label == "TH999_90"), client.IsTrialEquipment), "unrelated lever remains available");
                    Check(!controller.IsTrialInputBlocked(document.Layers.Single(l => l.Label == "TH999_90P"), client.IsTrialEquipment), "unrelated destination remains available");
                    Check(!await client.SendOperationAsync(PanelOperation.Lever("TH999_1", 1)), "manual target lever rejected by transport");
                    Check(!await client.SendOperationAsync(PanelOperation.Button("TH999_2P", true)), "manual target destination rejected by transport");
                    Check(await client.SendOperationAsync(PanelOperation.Lever("TH999_90", 2)), "unrelated lever reaches server during trial");
                    Check(await client.SendOperationAsync(PanelOperation.Button("TH999_90P", true)), "unrelated destination reaches server during trial");
                });
                Check(((TextBlock)Field(trial, "totals")!).Text.StartsWith("OK 2 / NG 0"), "OK totals include both named routes");
                Reset();

                trial = await Open("TH999\t2\tTH999_2R\t\tTH999_1R\t21N\t22N");
                await Execute(trial, visualNg: true, expectedDecisions: 1, expectedCommands: 8, expectedOutcomes: new[] { "NG", "NG" },
                    expectedPrompts: new[] { "行 1 / TH999_2R、TH999_1R：信号盤を目視確認" });
                Check(((TextBlock)Field(trial, "totals")!).Text.StartsWith("OK 0 / NG 2"), "one row judgment is retained on both routes");
                Reset();
                await CheckCancellationSound(trial);
                Reset();

                // 既出進路も連続進路の操作対象に残し、初回の進路だけを検査する。
                trial = await Open("TH999\t6\tTH999_1R\t\t\nTH999\t7\tTH999_2R\tTH999_1R\t\nTH999\t8\tTH999_1R\tTH999_2R\t");
                await Execute(trial, visualNg: false, expectedDecisions: 2, expectedCommands: 20,
                    expectedOutcomes: new[] { "OK", "操作のみ", "操作のみ", "OK", "操作のみ" },
                    expectedPrompts: new[] { "行 1 / TH999_1R：信号盤を目視確認", "行 2 / TH999_2R、TH999_1R：信号盤を目視確認" });
                Check(((TextBlock)Field(trial, "totals")!).Text == "OK 2 / NG 0 / 操作のみ 3 / 操作NG 0 / その他 0", "duplicate operations counted separately from inspected routes");
                var operationOnly = ResultRows(trial).Where(r => Value(r, "結果") == "操作のみ").ToArray();
                Check(operationOnly.All(r => r.GetType().GetProperty("表示灯差分")!.GetValue(r) == null
                    && r.GetType().GetProperty("軌道差分")!.GetValue(r) == null
                    && r.GetType().GetProperty("目視OK")!.GetValue(r) == null), "duplicate occurrences retain no repeated inspection judgment");
                Check(operationOnly.All(r => Value(r, "理由").Contains(Value(r, "進路") == "TH999_1R" ? "元行 1" : "元行 2")), "duplicate results identify the first inspected source row");
                Reset();

                trial = await Open("TH999\t3\tTH999_MISSING\t\t\nTH999\t4\tTH999_1R\t\t");
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK", "NG" });
                Check(ResultRows(trial).Any(r => Value(r, "進路") == "TH999_MISSING" && Value(r, "理由").Contains("受信")), "unknown named route retained with mapping failure");
                Reset();

                trial = await Open("TH999\t10\tTH999_2L\t\t\nTH999\t2\tTH999_21L\t\t\nTH999\t3\tTH999_10LSC\t\t\nTH999\t1\tTH999_2L\t\t");
                ((Button)Field(trial, "start")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => !trial.IsRunning);
                var grid = (DataGrid)Field(trial, "results")!;
                await Until(() => grid.Columns.Count > 0);
                var expectedRoutes = new[] { "TH999_2L", "TH999_2L", "TH999_10LSC", "TH999_21L" };
                Check(grid.Items.Cast<object>().Select(r => Value(r, "進路")).SequenceEqual(expectedRoutes), "initial results use numeric route order");
                Check(grid.Items.Cast<object>().Select(r => Value(r, "No")).SequenceEqual(new[] { "1", "10", "3", "2" }), "equal routes use numeric No order");
                SortBy(grid, "No");
                Check(grid.Items.Cast<object>().Select(r => Value(r, "No")).SequenceEqual(new[] { "1", "2", "3", "10" }), "No column sorts numerically ascending");
                SortBy(grid, "No");
                Check(grid.Items.Cast<object>().Select(r => Value(r, "No")).SequenceEqual(new[] { "10", "3", "2", "1" }), "No column sorts numerically descending");
                SortBy(grid, "進路");
                Check(grid.Items.Cast<object>().Select(r => Value(r, "進路")).SequenceEqual(expectedRoutes), "route column sorts numerically ascending");
                SortBy(grid, "進路");
                Check(grid.Items.Cast<object>().Select(r => Value(r, "進路")).SequenceEqual(expectedRoutes.Reverse()), "route column sorts numerically descending");

                // 実サーバーと同じ鍵てこ・表示灯で、開始前の扱切替を確認する。
                foreach (bool manual in new[] { false, true })
                {
                    fixture.StationControl = false;
                    client.State.AcceptData(fixture.Data);
                    trial = await Open("TH999\t5\tTH999_1R\t\t");
                    await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 5, expectedOutcomes: new[] { "OK" }, afterStart: async () =>
                    {
                        await Until(() => ControlDialog() != null);
                        var dialog = ControlDialog()!;
                        Check(!client.IsTrialRunning, "station control confirmation precedes equipment reservation");
                        if (manual)
                        {
                            var key = document.Layers.Single(l => l.Label == "TH999_81");
                            var operation = controller.CreateOperation(key, false, false);
                            Check(operation?.Collection == "PhysicalKeyLevers" && operation.Payload.GetProperty("State").GetInt32() == 0, "normal SVG key lever requests station control");
                            Check(await client.SendOperationAsync(operation!), "normal key lever operation succeeds while confirmation is open");
                        }
                        else ((Button)Field(dialog, "yes")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Until(() => ControlDialog() == null);
                        Check(fixture.StationControl, "scheduled lamps confirm station control and close dialog");
                    });
                    Reset();
                }

                // 扛上だけ先に受信し、点灯が消えた後に軌道表示が届いても観測した変化を保持する。
                fixture.DelayDisplay = true;
                trial = await Open("TH999\t10\tTH999_1R\t\t");
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" }, atJudgment: () =>
                {
                    Check(fixture.DisplayElapsed >= TimeSpan.FromMilliseconds(1100), "visual judgment waits for delayed track display");
                    Check(!fixture.Data.GetProperty("Lamps").GetProperty("TH999_DEMO1").GetBoolean(), "earlier lamp change is retained after it turns off");
                    return Task.CompletedTask;
                });
                fixture.DelayDisplay = false;
                Reset();

                fixture.HasCentralControl = false;
                client.State.AcceptData(fixture.Data);
                trial = await Open("TH999\t9\tTH999_1R\t\t");
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" });
                Check(ControlDialog() == null, "station with no central control starts without a switch request");
                fixture.HasCentralControl = true;
                Reset();

                var duplicate = new SvgTestWindow(operationSvg, client, debugMode: false);
                ConfigureStation(duplicate); peers.Add(duplicate); duplicate.Show();
                await Until(() => Field(duplicate, "document") != null);
                trial = await Open(validTsv);
                await Execute(trial, visualNg: false, expectedDecisions: 0, expectedCommands: 0, expectedOutcomes: new[] { "NG", "NG" });
                Check(ResultRows(trial).All(r => Value(r, "理由").Contains("複数候補")), "duplicate operation ownership never sends commands");
                peers.Remove(duplicate); duplicate.Close();
                RefreshPanels(trial);

                var ordinary = new PointTrialWindow(null, dataDirectory);
                ordinary.Show();
                await Until(() => !ordinary.IsLoading && ((TextBlock)Field(ordinary, "fileName")!).Text.Length > 0);
                Check(!((Button)Field(ordinary, "start")!).IsEnabled, "missing panel has no trial sender");
                ordinary.Close();

                // 同じ駅を選んだまま、再読み込みと再実行を続けられる。
                trial = await Open("TH999\t9\tTH999_1R\t\t");
                panel.WindowState = WindowState.Minimized;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(trial.Owner != panel && trial.IsVisible && trial.WindowState != WindowState.Minimized,
                    "trial stays visible when the operation panel is minimized");
                panel.WindowState = WindowState.Normal;
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" }, atJudgment: async () =>
                {
                    int beforeReload = (int)Field(panel, "loadVersion")!;
                    var pendingJudgment = Field(trial, "judgment");
                    ((Button)Field(panel, "reload")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(() => (int)Field(panel, "loadVersion")! > beforeReload && Field(panel, "loadCancellation") == null);
                    RefreshPanels(trial);
                    Check(trial.IsVisible && trial.IsRunning && ReferenceEquals(Field(trial, "judgment"), pendingJudgment)
                        && ((Button)Field(trial, "ok")!).IsEnabled, "SVG reload retains the current visual judgment");
                });
                Reset();
                Check(((Button)Field(trial, "start")!).IsEnabled, "same selected station is ready immediately after completion");
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" }, atJudgment: async () =>
                {
                    var pendingJudgment = Field(trial, "judgment");
                    peers.Remove(panel);
                    panel.Close();
                    await Until(() => panelClosed);
                    RefreshPanels(trial);
                    Check(trial.IsVisible && trial.IsRunning && ReferenceEquals(Field(trial, "judgment"), pendingJudgment),
                        "closing the operation panel retains the current visual judgment");
                    await ReopenOperationPanel();
                    RefreshPanels(trial);
                    Check(trial.IsRunning && ReferenceEquals(Field(trial, "judgment"), pendingJudgment)
                        && ((Button)Field(trial, "ok")!).IsEnabled, "reopened operation panel retains the judgment and allows restoration");
                });
                Reset();

                var retainedRows = ResultRows(trial);
                peers.Remove(panel);
                panel.Close();
                await Until(() => panelClosed);
                RefreshPanels(trial);
                Check(trial.IsVisible && ResultRows(trial).SequenceEqual(retainedRows), "closing the operation panel preserves the same window and results");
                Check(((ComboBox)Field(trial, "station")!).SelectedItem?.ToString() == "TH999", "closed panel preserves the selected station");
                Check(((Button)Field(trial, "start")!).IsEnabled, "remaining display panel keeps the station available");
                peers.Remove(displayPanel);
                displayPanel.Close();
                RefreshPanels(trial);
                Check(trial.IsVisible && ResultRows(trial).SequenceEqual(retainedRows), "closing every panel preserves the same result window");
                Check(!((Button)Field(trial, "start")!).IsEnabled, "station with every panel closed cannot start a trial");

                await ReopenOperationPanel();
                displayPanel = new SvgTestWindow(displaySvg, client, debugMode: false);
                ConfigureStation(displayPanel);
                peers.Add(displayPanel);
                displayPanel.Show();
                await Until(() => Field(displayPanel, "document") != null && Field(displayPanel, "loadCancellation") == null);
                RefreshPanels(trial);
                Check(trial.IsVisible && ((Button)Field(trial, "start")!).IsEnabled, "reopened panel enables immediate rerun in the same trial window");
                Check(((ComboBox)Field(trial, "station")!).SelectedItem?.ToString() == "TH999", "reopened panel needs no station reselection");
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" });
                trial.Close();

                // 別駅の盤にある遠制てこで論理駅を選び、同じ物理駅の表示盤も観測する。
                peers.Remove(panel);
                panel.Close();
                await Until(() => panelClosed);
                ConfigureStation(displayPanel, "TH998");
                fixture.HasCentralControl = false;
                Reset();
                trial = await Open("TH999\t1\tTH999_1R\t\t");
                Check(((ComboBox)Field(trial, "station")!).Items.Count == 0
                    && !((Button)Field(trial, "start")!).IsEnabled, "remote display lamps and tracks alone do not offer a trial station");
                var remoteDocument = System.Xml.Linq.XDocument.Load(operationSvg);
                foreach (var layer in remoteDocument.Root!.Elements().Where(e => e.Attribute(inkscape + "groupmode")?.Value == "layer"))
                {
                    string? label = layer.Attribute(inkscape + "label")?.Value;
                    if (label?.StartsWith("TH999_", StringComparison.Ordinal) == true)
                        layer.SetAttributeValue(inkscape + "label", "TH998-" + label);
                }
                remoteDocument.Save(remoteSvg);
                panel = new SvgTestWindow(remoteSvg, client, debugMode: false);
                ConfigureStation(panel, "TH998");
                panelClosed = false;
                panel.Closed += (_, _) => panelClosed = true;
                peers.Add(panel);
                panel.Show();
                await Until(() => Field(panel, "document") != null && Field(panel, "loadCancellation") == null);
                controller = (SvgPanelController)Field(panel, "controller")!;
                controller.SoundRequested -= (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), panel,
                    typeof(SvgTestWindow).GetMethod("PlayOperationSound", BindingFlags.Instance | BindingFlags.NonPublic)!);
                RefreshPanels(trial);
                Check(((ComboBox)Field(trial, "station")!).Items.Cast<string>().SequenceEqual(new[] { "TH999" })
                    && ((Button)Field(trial, "start")!).IsEnabled, "remote route levers offer the logical station rather than the host station");
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" });
                Check(ResultRows(trial).All(row => Value(row, "論理駅") == "TH999" && Value(row, "表示元") == "TH998"),
                    "remote results retain the logical station and physical host station");
                peers.Remove(panel);
                panel.Close();
                await Until(() => panelClosed);
                RefreshPanels(trial);
                Check(((ComboBox)Field(trial, "station")!).Items.Count == 0
                    && !((Button)Field(trial, "start")!).IsEnabled, "closing the remote route panel removes its trial station");
                trial.Close();
                fixture.HasCentralControl = true;
                Reset();
                ConfigureStation(displayPanel);
                await ReopenOperationPanel();

                // 駒野と同じく、同じ設備の角ボタンと従来てこ・丸ボタンを併設する。
                var mixedSvg = System.Xml.Linq.XDocument.Load(operationSvg);
                var square = mixedSvg.Root!.Elements().Single(e => e.Attribute(inkscape + "label")?.Value == "TH999_2R");
                var round = mixedSvg.Root.Elements().Single(e => e.Attribute(inkscape + "label")?.Value == "TH999_1P");
                var lever = mixedSvg.Root.Elements().Single(e => e.Attribute(inkscape + "label")?.Value == "TH999_1");
                var squarePair = new System.Xml.Linq.XElement(square);
                squarePair.SetAttributeValue(inkscape + "label", "TH999_2R_2P");
                squarePair.SetAttributeValue("id", "mixed-square-2");
                var upperLamp = squarePair.Descendants().Single(e => e.Attribute(inkscape + "label")?.Value == "ButtonLamp");
                var lowerLamp = new System.Xml.Linq.XElement(upperLamp);
                upperLamp.SetAttributeValue(inkscape + "label", "ButtonUpperLamp");
                lowerLamp.SetAttributeValue(inkscape + "label", "ButtonLowerLamp");
                upperLamp.Parent!.Add(lowerLamp);
                square.ReplaceWith(squarePair);
                mixedSvg.Root.Elements().Single(e => e.Attribute(inkscape + "label")?.Value == "TH999_2P").Remove();
                var secondLever = new System.Xml.Linq.XElement(lever);
                secondLever.SetAttributeValue(inkscape + "label", "TH999_2");
                secondLever.SetAttributeValue("id", "mixed-lever-2");
                var secondRound = new System.Xml.Linq.XElement(round);
                secondRound.SetAttributeValue(inkscape + "label", "TH999_2P");
                secondRound.SetAttributeValue("id", "mixed-round-2");
                var firstSquare = new System.Xml.Linq.XElement(square);
                firstSquare.SetAttributeValue(inkscape + "label", "TH999_1P");
                firstSquare.SetAttributeValue("id", "mixed-square-1");
                // 同名レイヤーは使わず、通常盤の空白補正で丸着点を同じ設備へ解決する。
                round.SetAttributeValue(inkscape + "label", "TH999_1P ");
                secondRound.SetAttributeValue(inkscape + "label", "TH999_2P ");
                mixedSvg.Root.Add(secondLever, secondRound, firstSquare);
                mixedSvg.Save(operationSvg);
                fixture.MixedControls = true;
                fixture.DelayOperationReceive = true;
                await File.AppendAllTextAsync(routePath, "\nTH999_2RT\tTH999_90P\nTH999_2R1P\tTH999_1P");
                Reset();
                int mixedLoad = (int)Field(panel, "loadVersion")!;
                ((Button)Field(panel, "reload")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => (int)Field(panel, "loadVersion")! > mixedLoad && Field(panel, "loadCancellation") == null);
                controller = (SvgPanelController)Field(panel, "controller")!;
                controller.SoundRequested -= (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), panel,
                    typeof(SvgTestWindow).GetMethod("PlayOperationSound", BindingFlags.Instance | BindingFlags.NonPublic)!);
                foreach (var item in new[] { (Route: "TH999_2R", Mode: "Square"), (Route: "TH999_2RT", Mode: "Lever"), (Route: "TH999_1R", Mode: "") })
                {
                    trial = await Open($"TH999\t1\t{item.Route}\t\t");
                    Check(((Button)Field(trial, "start")!).IsEnabled, ((TextBox)Field(trial, "errors")!).Text);
                    await Execute(trial, visualNg: false, expectedDecisions: 1, expectedCommands: 4, expectedOutcomes: new[] { "OK" }, atJudgment: () =>
                    {
                        if (item.Mode.Length > 0)
                        {
                            var modes = (IDictionary)Field(controller, "originPresentations")!;
                            var origin = modes["TH999_2"]!;
                            Check(origin.GetType().GetField("Kind")!.GetValue(origin)?.ToString() == item.Mode,
                                item.Route + " selects the matching origin and destination presentation");
                        }
                        return Task.CompletedTask;
                    });
                    Reset();
                }
                Check(fixture.DelayedOriginResponses > 0, "square origin response precedes its scheduled receive");
                trial.Close();
                Console.WriteLine("PASS: local SignalR transport, split SVG views, bundled TSV/BOM/read/syntax validation, duplicate No/sparse slots, exact received route mapping, inventory lamps/tracks independent of point expectations, one judgment per first-occurrence row, mixed/duplicate-only operations and separate totals, sorted named results including failures, optional NG reason, selective manual input restriction, automatic/manual station control, stations without central control, recovery, duplicate ownership, reload and panel reopening during visual judgment, repeated same-station runs, retained trial windows after panel reopening, and silent 630Hz visual judgment loop/end on OK/NG/cancellation.");
                result = 0;

                /// <summary>操作盤を開き直し、共有試験窓から参照できるようにする。</summary>
                async Task ReopenOperationPanel()
                {
                    panel = new SvgTestWindow(operationSvg, client, debugMode: false);
                    ConfigureStation(panel);
                    panelClosed = false;
                    panel.Closed += (_, _) => panelClosed = true;
                    peers.Add(panel);
                    panel.Show();
                    await Until(() => Field(panel, "document") != null && Field(panel, "loadCancellation") == null);
                }

                /// <summary>無音の音声出力を所有する共有試験窓を開く。</summary>
                async Task<PointTrialWindow> Open(string? text)
                {
                    openTrial?.Close();
                    if (text == null) File.Delete(inputPath);
                    else await File.WriteAllTextAsync(inputPath, text, new System.Text.UTF8Encoding(true));
                    var adapterType = typeof(SvgTestWindow).GetNestedType("TrialPanel", BindingFlags.NonPublic)!;
                    var adapter = (ITrialPanel)Activator.CreateInstance(adapterType,
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                        new object[] { client, (Func<IReadOnlyList<SvgTestWindow>>)(() => peers.ToArray()), "TH999" }, null)!;
                    var outputs = new List<SilentOutput>();
                    var audio = (AudioPlayer)Activator.CreateInstance(typeof(AudioPlayer),
                        BindingFlags.Instance | BindingFlags.NonPublic, null,
                        new object[] { (Func<IWavePlayer>)(() => { var output = new SilentOutput(); outputs.Add(output); return output; }) }, null)!;
                    var window = (PointTrialWindow)Activator.CreateInstance(typeof(PointTrialWindow),
                        BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { adapter, dataDirectory, audio }, null)!;
                    trialOutputs.Add(window, outputs);
                    openTrial = window;
                    window.Show();
                    await Until(() => !window.IsLoading && (((TextBlock)Field(window, "fileName")!).Text.Length > 0 || ((TextBox)Field(window, "errors")!).Text.Length > 0));
                    return window;
                }
                void Reset()
                {
                    simulation.ResetPoints();
                    client.State.AcceptData(fixture.Data); client.State.AcceptSignals(fixture.Signals);
                }
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally
            {
                heartbeat.Stop(); displayPanel.Close(); if (!panelClosed) panel.Close(); await client.DisposeAsync();
                File.Delete(inputPath); File.Delete(routePath); File.Delete(operationSvg); File.Delete(displaySvg); File.Delete(remoteSvg);
                Directory.Delete(dataDirectory); Directory.Delete(splitDirectory); app.Shutdown(result);
            }
        };
        app.Run(panel);
        return result;
    }

    /// <summary>開始後に行ごとの目視判定を入力し、結果と送信回数を確認する。</summary>
    private static async Task Execute(PointTrialWindow window, bool visualNg, int expectedDecisions, int expectedCommands, string[] expectedOutcomes, Func<Task>? afterStart = null, Func<Task>? atJudgment = null, string[]? expectedPrompts = null)
    {
        int commandsBefore = FixtureHub.CommandCount;
        var outputs = trialOutputs[window];
        int soundsBefore = outputs.Count;
        ((Button)Field(window, "start")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (afterStart != null) await afterStart();
        int decisions = 0;
        object? lastJudgment = null;
        var stopAt = DateTime.UtcNow.AddSeconds(30);
        while (window.IsRunning && DateTime.UtcNow < stopAt)
        {
            var ok = (Button)Field(window, "ok")!;
            if (ok.IsEnabled && Field(window, "judgment") is object currentJudgment && !ReferenceEquals(lastJudgment, currentJudgment))
            {
                lastJudgment = currentJudgment;
                if (expectedPrompts != null)
                    Check(decisions < expectedPrompts.Length && ((TextBlock)Field(window, "progress")!).Text == expectedPrompts[decisions], "visual prompt identifies all currently operated routes, including prior occurrences");
                int loopIndex = soundsBefore + decisions * 2;
                Check(outputs.Count == loopIndex + 1 && !outputs[loopIndex].Disposed, "one buzzer starts per visual judgment");
                CheckSound(outputs[loopIndex], "bz_630Hz_loop.wav", true);
                if (decisions == 0 && atJudgment != null) await atJudgment();
                Check(outputs.Count == loopIndex + 1 && !outputs[loopIndex].Disposed, "reload and panel changes retain the same buzzer");
                // NG理由は空欄でも判定を完了できる。
                ((Button)Field(window, visualNg ? "ng" : "ok")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => outputs.Count > loopIndex + 1);
                Check(outputs[loopIndex].Disposed, "OK/NG stops the loop before the end sound");
                CheckSound(outputs[loopIndex + 1], "bz_630Hz_end.wav", false);
                outputs[loopIndex + 1].Complete();
                await Until(() => outputs[loopIndex + 1].Disposed);
                decisions++;
            }
            await Task.Delay(20);
        }
        var rows = ResultRows(window);
        Console.WriteLine($"Synthetic UI run: NG={visualNg}, judgments={decisions}, progress={((TextBlock)Field(window, "progress")!).Text}, results={JsonSerializer.Serialize(rows)}");
        Check(!window.IsRunning, "run completed");
        Check(!((TextBlock)Field(window, "progress")!).Text.Contains("：信号盤を目視確認"), "completed judgments clear the route prompt");
        Check(outputs.Count - soundsBefore == expectedDecisions * 2 && outputs.All(x => x.Disposed), "each visual judgment ends and releases its buzzer");
        Check(FixtureHub.CommandCount - commandsBefore == expectedCommands, "two views do not duplicate set/press/release/restore commands");
        Check(decisions == expectedDecisions, "each row containing a first route occurrence reached one visual judgment");
        Check(rows.Select(r => Value(r, "結果")).SequenceEqual(expectedOutcomes), "all named outcomes retained after recovery");
        Check(rows.Select(r => Value(r, "進路")).SequenceEqual(rows.Select(r => Value(r, "進路")).Order(StringComparer.Ordinal)), "results sorted by route name");
        Check(rows.All(r => !Value(r, "理由").Contains("復旧未確認")), "recovery confirmed");
        Check(rows.Where(r => Value(r, "結果") == "OK").All(r => (bool?)r.GetType().GetProperty("表示灯差分")!.GetValue(r) == true
            && (bool?)r.GetType().GetProperty("軌道差分")!.GetValue(r) == true), "successful row observes both lamp and track changes");
    }

    /// <summary>目視待機中の中止でもループを止め、終了音を単発再生して解放する。</summary>
    private static async Task CheckCancellationSound(PointTrialWindow window)
    {
        var outputs = trialOutputs[window];
        int before = outputs.Count;
        ((Button)Field(window, "start")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => ((Button)Field(window, "ok")!).IsEnabled);
        Check(outputs.Count == before + 1, "cancel test reaches one visual buzzer");
        CheckSound(outputs[before], "bz_630Hz_loop.wav", true);
        ((Button)Field(window, "stop")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !window.IsRunning);
        Check(!((TextBlock)Field(window, "progress")!).Text.Contains("：信号盤を目視確認"), "cancellation clears the route prompt");
        Check(outputs.Count == before + 2 && outputs[before].Disposed, "cancellation stops the loop and plays the end sound");
        CheckSound(outputs[before + 1], "bz_630Hz_end.wav", false);
        outputs[before + 1].Complete();
        await Until(() => outputs[before + 1].Disposed);
    }

    /// <summary>実機へ出力せず、630Hz音源の内容とループ／単発を確認する。</summary>
    private static void CheckSound(SilentOutput output, string fileName, bool loop)
    {
        using var reader = new WaveFileReader(Path.Combine(AppContext.BaseDirectory, "Sound", fileName));
        var expected = new byte[checked((int)reader.Length)];
        Check(reader.Read(expected, 0, expected.Length) == expected.Length, "reference buzzer WAV read");
        var actual = new byte[expected.Length * 2];
        int read = output.Source.Read(actual, 0, actual.Length);
        Check(read == expected.Length * (loop ? 2 : 1), "buzzer loop or one-shot length");
        Check(actual.Take(read).SequenceEqual(loop ? expected.Concat(expected) : expected), "exact 630Hz buzzer WAV selected");
        if (!loop) Check(output.Source.Read(actual, 0, actual.Length) == 0, "end sound reaches EOF");
    }

    /// <summary>WAV読み取りと完了通知だけを提供し、音声機器を使用しない。</summary>
    private sealed class SilentOutput : IWavePlayer
    {
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public IWaveProvider Source { get; private set; } = null!;
        public bool Disposed { get; private set; }
        public PlaybackState PlaybackState { get; private set; }
        public WaveFormat OutputWaveFormat => Source.WaveFormat;
        public float Volume { get => 1; set => throw new InvalidOperationException(); }
        /// <summary>検証対象のWAV供給元を保持する。</summary>
        public void Init(IWaveProvider source) => Source = source;
        /// <summary>再生状態へ遷移する。</summary>
        public void Play() => PlaybackState = PlaybackState.Playing;
        /// <summary>一時停止状態へ遷移する。</summary>
        public void Pause() => PlaybackState = PlaybackState.Paused;
        /// <summary>停止状態へ遷移する。</summary>
        public void Stop() => PlaybackState = PlaybackState.Stopped;
        /// <summary>解放済みであることを記録する。</summary>
        public void Dispose() { Disposed = true; Stop(); }
        /// <summary>音源の自然終了を通知する。</summary>
        public void Complete() { Stop(); PlaybackStopped?.Invoke(this, new StoppedEventArgs(null)); }
    }

    /// <summary>合成サーバーへの操作を数え、受信を応答より先に配信する。</summary>
    public sealed class FixtureHub(TrialSimulation simulation, FixtureState fixture) : Hub
    {
        public static int CommandCount;
        /// <summary>物理てこの操作を受け付ける。</summary>
        public Task<JsonElement> SetPhysicalLeverData(JsonElement payload) => Apply(PanelOperation.Lever(payload.GetProperty("Name").GetString()!, payload.GetProperty("State").GetInt32()));
        /// <summary>集中の鍵てこの操作を受け付ける。</summary>
        public Task<JsonElement> SetPhysicalKeyLeverData(JsonElement payload) => Apply(PanelOperation.KeyLever(payload.GetProperty("Name").GetString()!, payload.GetProperty("State").GetInt32(), payload.GetProperty("IsKeyInserted").GetBoolean()));
        /// <summary>着点ボタンの操作を受け付ける。</summary>
        public Task<JsonElement> SetDestinationButtonState(JsonElement payload) => Apply(PanelOperation.Button(payload.GetProperty("Name").GetString()!, payload.GetProperty("IsRaised").GetInt32() == 1));
        /// <summary>設備を更新し、通常接続へ通知する。</summary>
        private async Task<JsonElement> Apply(PanelOperation operation)
        {
            CommandCount++;
            var effective = fixture.MixedControls && operation.Collection == "PhysicalButtons" && operation.Name == "TH999_90P"
                ? PanelOperation.Button("TH999_2P", operation.Payload.GetProperty("IsRaised").GetInt32() == 1) : operation;
            if (!fixture.Apply(operation) && !await simulation.SendAsync(effective, CancellationToken.None)) throw new HubException("Unknown fixture equipment");
            if (fixture.DelayOperationReceive)
            {
                if (operation.Collection == "PhysicalLevers" && operation.Name == "TH999_2"
                    && operation.Payload.GetProperty("State").GetInt32() == 2)
                {
                    fixture.NextScheduledReceive = DateTime.UtcNow.AddMilliseconds(350);
                    fixture.DelayedOriginResponses++;
                }
            }
            else
            {
                await Clients.Caller.SendAsync("ReceiveData", fixture.Data);
                await Clients.Caller.SendAsync("ReceiveSignalData", fixture.Signals);
            }
            return operation.Payload;
        }
    }
    /// <summary>試験外の操作設備と、サーバー契約に沿った集中・駅扱を合成する。</summary>
    public sealed class FixtureState(TrialSimulation simulation)
    {
        /// <summary>駅扱表示灯の点灯状態を取得または設定する。</summary>
        public bool StationControl { get; set; } = true;
        /// <summary>集中の鍵てこと表示灯を配信するか設定する。</summary>
        public bool HasCentralControl { get; set; } = true;
        /// <summary>進路確保と表示変化を別々の定時受信で再現する。</summary>
        public bool DelayDisplay { get; set; }
        /// <summary>角・従来操作を併設した追加進路を配信する。</summary>
        public bool MixedControls { get; set; }
        /// <summary>操作時の即時通知を省き、250msの定時受信だけで追従させる。</summary>
        public bool DelayOperationReceive { get; set; }
        /// <summary>発点応答が先行するよう、次回定時受信の最短時刻を指定する。</summary>
        public DateTime NextScheduledReceive { get; set; }
        /// <summary>定時受信を待たずに応答した重複発点の操作回数。</summary>
        public int DelayedOriginResponses { get; set; }
        private DateTime displayStarted;
        /// <summary>最後の着点操作から経過した時間を取得する。</summary>
        public TimeSpan DisplayElapsed => DateTime.UtcNow - displayStarted;
        /// <summary>遅延中の点灯を短時間だけ配信し、変化の累積確認を検証する。</summary>
        private bool ShowDelayedLamp => DisplayElapsed >= TimeSpan.FromMilliseconds(350) && DisplayElapsed < TimeSpan.FromMilliseconds(850);
        /// <summary>通常の信号現示を、表示遅延の設定に従って返す。</summary>
        public JsonElement Signals => !DelayDisplay || ShowDelayedLamp ? simulation.Snapshot.Signals
            : JsonSerializer.SerializeToElement(simulation.Snapshot.Signals.EnumerateArray().Select(s => new { Name = s.GetProperty("Name").GetString(), Phase = 1 }));
        private int unrelatedLever = 1;
        private int unrelatedButton;
        /// <summary>既存の進路データへ鍵てこと表示灯を追加する。</summary>
        public JsonElement Data
        {
            get
            {
                var data = JsonNode.Parse(simulation.Snapshot.Data.GetRawText())!.AsObject();
                if (MixedControls)
                {
                    var source = data["Routes"]!.AsArray().Single(r => r!["RouteName"]!.GetValue<string>() == "TH999_2R")!;
                    foreach (var alias in new[] { (Route: "TH999_2RT", Destination: "TH999_90P"), (Route: "TH999_2R1P", Destination: "TH999_1P") })
                    {
                        var route = source.DeepClone();
                        route["RouteName"] = alias.Route;
                        route["DestinationButtonName"] = alias.Destination;
                        data["Routes"]!.AsArray().Add(route);
                    }
                }
                if (DelayDisplay)
                {
                    if (!ShowDelayedLamp)
                        foreach (string name in data["Lamps"]!.AsObject().Select(p => p.Key).ToArray()) data["Lamps"]![name] = false;
                    if (DisplayElapsed < TimeSpan.FromMilliseconds(1100))
                        foreach (var track in data["TrackCircuits"]!.AsArray()) { track!["Lock"] = false; track["On"] = false; }
                }
                data["PhysicalKeyLevers"] = new JsonArray();
                data["PhysicalLevers"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { Name = "TH999_90", State = unrelatedLever }));
                int raised = MixedControls ? data["PhysicalButtons"]!.AsArray().Single(b => b!["Name"]!.GetValue<string>() == "TH999_2P")!["IsRaised"]!.GetValue<int>() : unrelatedButton;
                data["PhysicalButtons"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { Name = "TH999_90P", IsRaised = raised }));
                if (HasCentralControl)
                {
                    data["PhysicalKeyLevers"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { Name = "TH999_81", State = StationControl ? 0 : 2, IsKeyInserted = true }));
                    data["Lamps"]!["TH999_CHRNK"] = StationControl;
                    data["Lamps"]!["TH999_CHRRK"] = !StationControl;
                }
                return JsonSerializer.SerializeToElement(data);
            }
        }
        /// <summary>試験外設備と扱切替のみを更新する。</summary>
        public bool Apply(PanelOperation operation)
        {
            if (DelayDisplay && operation.Collection == "PhysicalButtons" && operation.Payload.GetProperty("IsRaised").GetInt32() == 1)
                displayStarted = DateTime.UtcNow;
            if (operation.Collection == "PhysicalKeyLevers" && operation.Name == "TH999_81")
            {
                Check(operation.Payload.GetProperty("IsKeyInserted").GetBoolean(), "central key remains inserted");
                StationControl = operation.Payload.GetProperty("State").GetInt32() == 0;
            }
            else if (operation.Collection == "PhysicalLevers" && operation.Name == "TH999_90") unrelatedLever = operation.Payload.GetProperty("State").GetInt32();
            else if (operation.Collection == "PhysicalButtons" && operation.Name == "TH999_90P")
            {
                if (MixedControls) return false;
                unrelatedButton = operation.Payload.GetProperty("IsRaised").GetInt32();
            }
            else return false;
            return true;
        }
    }
    /// <summary>通常盤に試験対象の物理駅を設定する。</summary>
    private static void ConfigureStation(SvgTestWindow panel, string station = "TH999") => typeof(SvgTestWindow)
        .GetMethod("ConfigureTrialStation", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, new object[] { station });
    /// <summary>駅選択窓と同じ契機で、現在開いている盤を試験窓へ反映する。</summary>
    private static void RefreshPanels(PointTrialWindow window) => typeof(PointTrialWindow)
        .GetMethod("RefreshAvailablePanels", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
    /// <summary>表示中の扱切替確認窓を取得する。</summary>
    private static Window? ControlDialog() => Application.Current.Windows.Cast<Window>().SingleOrDefault(w => w.GetType().Name == "PointTrialControlDialog");
    /// <summary>画面に表示された結果を取得する。</summary>
    private static object[] ResultRows(PointTrialWindow window) => (((DataGrid)Field(window, "results")!).ItemsSource as IEnumerable)?.Cast<object>().ToArray() ?? Array.Empty<object>();
    /// <summary>結果表の列見出しをクリックしたときと同じ処理で並べ替える。</summary>
    private static void SortBy(DataGrid grid, string column) => typeof(DataGrid).GetMethod("PerformSort", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(grid, new object[] { grid.Columns.Single(c => c.SortMemberPath == column) });
    /// <summary>結果の文字列項目を取得する。</summary>
    private static string Value(object row, string name) => row.GetType().GetProperty(name)!.GetValue(row)?.ToString() ?? "";
    /// <summary>統合確認に必要な画面内部の状態を取得する。</summary>
    private static object? Field(object obj, string name) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj);
    /// <summary>確認条件を満たさなければ処理を停止する。</summary>
    private static void Check(bool success, string label) { if (!success) throw new InvalidOperationException(label); }
    /// <summary>Dispatcherを進めながら画面の反映を待つ。</summary>
    private static async Task Until(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!condition()) { if (DateTime.UtcNow >= limit) throw new TimeoutException(); await Task.Delay(20); }
    }
}
