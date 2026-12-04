using System.Text.Json;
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

// Windows-only integration: actual loader/controller, WPF rendering, start/OK/NG UI, recovery.
// No external server. Does not fabricate operating-system mouse input.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) { Console.Error.WriteLine("PointTrialSmoke <Tests/Fixtures/PointTrial.svg>"); return 2; }
        int result = 1;
        var app = new Application();
        var client = new ReceiveClient();
        string splitDirectory = Path.Combine(Path.GetTempPath(), "point-trial-views-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(splitDirectory);
        string operationSvg = Path.Combine(splitDirectory, "TH999_Test-operation.svg"), displaySvg = Path.Combine(splitDirectory, "TH999_Test-display.svg");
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
        panel.ConfigureTrialGroup("TH999", () => peers.ToArray());
        displayPanel.ConfigureTrialGroup("TH999", () => peers.ToArray());
        string inputPath = Path.Combine(Path.GetTempPath(), "point-trial-smoke-" + Guid.NewGuid().ToString("N") + ".tsv");
        string? selectedPath = inputPath;
        string masterPath = inputPath + ".master";
        string? selectedMaster = masterPath;
        Directory.CreateDirectory(Path.Combine(masterPath, "RendoTable"));
        File.WriteAllText(Path.Combine(masterPath, "進路.csv"), "進路名,進路鎖錠するべき軌道回路リスト\nTH999_1R,TH999_1T\nTH999_2R,TH999_2T");
        File.WriteAllText(Path.Combine(masterPath, "信号リスト.csv"), "DB名," + string.Join(',', Enumerable.Range(1, 11).Select(n => "対応進路名" + n)) + "\nTH999_SIGNAL_1,TH999_1R\nTH999_SIGNAL_2,TH999_2R");
        File.WriteAllText(Path.Combine(masterPath, "RendoTable", "TH999.csv"), "名称,from,dash,to,進路,番号,着点,鎖錠\n出発信号機,,,,,1R,(A),\n同上,,,,,2R,(B),(22)");
        var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        panel.Loaded += async (_, _) =>
        {
            try
            {
                displayPanel.Show();
                await Until(() => Field(displayPanel, "document") != null);
                using var server = new TestServer(new WebHostBuilder().ConfigureServices(s =>
                { s.AddRouting(); s.AddSignalR(); s.AddSingleton<TrialSimulation>(); }).Configure(a =>
                { a.UseRouting(); a.UseEndpoints(e => e.MapHub<FixtureHub>("/hub/interlocking")); }));
                await using var connection = new HubConnectionBuilder().WithUrl("http://localhost/hub/interlocking", o =>
                { o.Transports = HttpTransportType.LongPolling; o.HttpMessageHandlerFactory = _ => server.CreateHandler(); }).Build();
                client.State.BeginConnection();
                connection.On<JsonElement>("ReceiveData", client.State.AcceptData);
                connection.On<JsonElement>("ReceiveSignalData", client.State.AcceptSignals);
                await connection.StartAsync();
                typeof(ReceiveClient).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(client, connection);
                var simulation = server.Services.GetRequiredService<TrialSimulation>();
                heartbeat.Tick += (_, _) => { client.State.AcceptData(simulation.Snapshot.Data); client.State.AcceptSignals(simulation.Snapshot.Signals); };
                heartbeat.Start();
                await Until(() => Field(panel, "document") != null && client.State.HasCurrentScheduledData);
                // Open the same method used by the stationary middle-button gesture.
                typeof(SvgTestWindow).GetMethod("OpenPointTrialWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, new object?[] { (Func<Window, string?>)(_ => selectedPath), (Func<Window, string?>)(_ => selectedMaster) });
                var trial = (PointTrialWindow)Field(panel, "trialWindow")!;
                var controller = (SvgPanelController)Field(panel, "controller")!;
                // Hosted Windows runners have no audio device. Test sound requests without native playback/modal errors.
                var playSound = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), panel,
                    typeof(SvgTestWindow).GetMethod("PlayOperationSound", BindingFlags.Instance | BindingFlags.NonPublic)!);
                controller.SoundRequested -= playSound;
                var soundRequests = new List<string>(); controller.SoundRequested += soundRequests.Add;
                var document = (SvgPanelDocument)Field(panel, "document")!;
                var squareDestination = document.Layers.Single(l => l.Label == "TH999_2P");
                Check(!controller.HasReceivedOperation(squareDestination), "square destination is inactive before origin");
                Check(controller.HasTrialDestination(squareDestination, "TH999_2P"), "inactive destination still has a verified binding");
                const string validTsv = "TH999\t1\tTH999_1R\t\t\t21R\nTH999\t1\t\tなし\tTH999_2R\t22R";
                await File.WriteAllTextAsync(inputPath, validTsv, new System.Text.UTF8Encoding(true));
                Check(!((Button)Field(trial, "start")!).IsEnabled, "saving a TSV does not arm or start a trial");
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled, "formal master is required even for a single point route");
                await LoadMaster();
                Check(((Button)Field(trial, "start")!).IsEnabled, ((TextBox)Field(trial, "errors")!).Text);
                Check(simulation.Current.Get("PhysicalLevers", "TH999_1", "State") == "1"
                    && simulation.Current.Get("PhysicalLevers", "TH999_2", "State") == "1", "file validation sends no commands");
                selectedPath = null;
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled, "cancelled selection clears prior validation");
                selectedPath = inputPath + ".missing";
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled && ((TextBox)Field(trial, "errors")!).Text.Length > 0, "read failure cannot arm a trial");
                selectedPath = inputPath;
                await File.WriteAllTextAsync(inputPath, validTsv + "\nTH999\t2\tTH998_1R\t\t\t");
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled && ((TextBox)Field(trial, "errors")!).Text.Contains("TSV行 3"), "syntax error blocks every row and reports source row");
                await File.WriteAllTextAsync(inputPath, validTsv);
                await Load();
                await Execute(trial, visualNg: false);
                simulation.ResetPoints();
                client.State.AcceptData(simulation.Snapshot.Data); client.State.AcceptSignals(simulation.Snapshot.Signals);
                await Load();
                await Execute(trial, visualNg: true);
                simulation.ResetPoints();
                client.State.AcceptData(simulation.Snapshot.Data); client.State.AcceptSignals(simulation.Snapshot.Signals);
                await File.WriteAllTextAsync(inputPath, "TH999\t2\tTH999_1R\t\tTH999_2R\t22R");
                await Load();
                selectedMaster = null; await LoadMaster(); await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled, "multi-route row requires individual mapping");
                selectedMaster = masterPath; await LoadMaster();
                Check(((Button)Field(trial, "start")!).IsEnabled, ((TextBox)Field(trial, "errors")!).Text);
                await Execute(trial, visualNg: false, expectedDecisions: 2);
                string rendoPath = Path.Combine(masterPath, "RendoTable", "TH999.csv");
                string normalRendo = await File.ReadAllTextAsync(rendoPath);
                await File.WriteAllTextAsync(rendoPath, normalRendo.Replace("出発信号機", "誘導信号機"));
                int beforeSkip = FixtureHub.CommandCount;
                await LoadMaster();
                Check(FixtureHub.CommandCount == beforeSkip, "loading guidance definitions sends nothing");
                Check(((Button)Field(trial, "start")!).IsEnabled, "all Skip results can be explicitly displayed");
                ((Button)Field(trial, "start")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => !trial.IsRunning);
                var skipped = ((IEnumerable)((DataGrid)Field(trial, "results")!).ItemsSource).Cast<object>().ToArray();
                Check(skipped.Length == 2 && skipped.All(r => (string)r.GetType().GetProperty("結果")!.GetValue(r)! == "Skip"), "all guidance slots retained as Skip");
                Check(FixtureHub.CommandCount == beforeSkip, "all Skip sends zero commands despite complete received equipment");
                Check(((TextBlock)Field(trial, "totals")!).Text.StartsWith("OK 0 / NG 0 / Skip 2"), "Skip excluded from OK and NG counts");
                Check(!((Button)Field(trial, "ok")!).IsEnabled && !((Button)Field(trial, "ng")!).IsEnabled, "no subjective judgment for Skip");
                simulation.ResetPoints();
                client.State.AcceptData(simulation.Snapshot.Data); client.State.AcceptSignals(simulation.Snapshot.Signals);
                await File.WriteAllTextAsync(rendoPath, normalRendo.Replace("出発信号機", "誘導信号機").Replace("同上", "出発信号機"));
                await LoadMaster();
                await Execute(trial, visualNg: false, expectedDecisions: 1, expectedSkips: 1);
                Check(((TextBlock)Field(trial, "totals")!).Text.StartsWith("OK 1 / NG 0 / Skip 1"), "mixed row separates Skip from successful independent route");
                await File.WriteAllTextAsync(rendoPath, normalRendo);
                selectedMaster = null; await LoadMaster();
                Check(!((Button)Field(trial, "start")!).IsEnabled, "cancelled master selection clears old mapping");
                selectedMaster = masterPath; await LoadMaster();
                client.State.BeginConnection();
                client.State.AcceptData(simulation.Snapshot.Data); client.State.AcceptSignals(simulation.Snapshot.Signals);
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled && ((TextBox)Field(trial, "errors")!).Text.Contains("接続世代"), "reconnect invalidates previously loaded master");
                // A closed display cannot contribute cached drawings or arm a new trial.
                await LoadMaster();
                var duplicate = new SvgTestWindow(operationSvg, client, debugMode: false);
                duplicate.ConfigureTrialGroup("TH999", () => peers.ToArray()); peers.Add(duplicate); duplicate.Show();
                await Until(() => Field(duplicate, "document") != null);
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled, "ambiguous operation ownership across views cannot send");
                peers.Remove(duplicate); duplicate.Close();
                displayPanel.Close(); peers.Remove(displayPanel);
                await Load();
                Check(!((Button)Field(trial, "start")!).IsEnabled, "closed peer display cannot supply prior tracks");
                heartbeat.Stop();
                // A window without a panel or input cannot start.
                var ordinary = new PointTrialWindow(null);
                Check(!((Button)Field(ordinary, "start")!).IsEnabled, "missing panel has no trial sender");
                ordinary.Close();
                Console.WriteLine("PASS: ordinary connection via in-memory transport, actual SVG light/track render differences, local TSV selection/BOM/validation/cancel/read error, duplicate No and sparse route slot, OK/NG and recovery; local master, no-point signal/compound track drawing, ordered multi-route row and epoch invalidation; all guidance Skip sends 0 commands, mixed guidance/normal sends only 4 including recovery, separate OK/NG/Skip counts.");
                result = 0;
                async Task LoadMaster()
                {
                    ((Button)Field(trial, "loadMaster")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(() => !trial.IsLoading);
                }
                async Task Load()
                {
                    ((Button)Field(trial, "load")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(() => !trial.IsLoading);
                }
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { heartbeat.Stop(); displayPanel.Close(); panel.Close(); await client.DisposeAsync(); File.Delete(inputPath);
                File.Delete(operationSvg); File.Delete(displaySvg); Directory.Delete(splitDirectory);
                foreach (var name in new[] { "進路.csv", "信号リスト.csv", Path.Combine("RendoTable", "TH999.csv") }) File.Delete(Path.Combine(masterPath, name));
                Directory.Delete(Path.Combine(masterPath, "RendoTable")); Directory.Delete(masterPath); app.Shutdown(result); }
        };
        app.Run(panel);
        return result;
    }
    private static async Task Execute(PointTrialWindow window, bool visualNg, int expectedDecisions = 2, int expectedSkips = 0)
    {
        int commandsBefore = FixtureHub.CommandCount;
        var start = (Button)Field(window, "start")!;
        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int decisions = 0;
        object? lastJudgment = null;
        var stopAt = DateTime.UtcNow.AddSeconds(25);
        while (window.IsRunning && DateTime.UtcNow < stopAt)
        {
            var ok = (Button)Field(window, "ok")!;
            if (ok.IsEnabled && Field(window, "judgment") is object currentJudgment && !ReferenceEquals(lastJudgment, currentJudgment))
            {
                lastJudgment = currentJudgment;
                if (visualNg)
                {
                    ((TextBox)Field(window, "reason")!).Text = "合成目視NG";
                    ((Button)Field(window, "ng")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                decisions++;
            }
            await Task.Delay(20);
        }
        var rows = (((DataGrid)Field(window, "results")!).ItemsSource as IEnumerable)?.Cast<object>().ToArray() ?? Array.Empty<object>();
        Console.WriteLine($"Synthetic UI run: NG={visualNg}, judgments={decisions}, progress={((TextBlock)Field(window, "progress")!).Text}, results={JsonSerializer.Serialize(rows)}");
        Check(!window.IsRunning, "run completed");
        Check(FixtureHub.CommandCount - commandsBefore == expectedDecisions * 4, "two views do not duplicate set/press/release/restore commands");
        Check(decisions == expectedDecisions, "every executable route reached visual judgment");
        Check(rows.Length == 2, "both route results retained");
        Check(rows.Count(r => (string)r.GetType().GetProperty("結果")!.GetValue(r)! == (visualNg ? "NG" : "OK")) == expectedDecisions, "visual outcomes retained after recovery");
        Check(rows.Count(r => (string)r.GetType().GetProperty("結果")!.GetValue(r)! == "Skip") == expectedSkips, "guidance never enters subjective judgment");
        Check(rows.All(r => !r.GetType().GetProperty("理由")!.GetValue(r)!.ToString()!.Contains("復旧未確認")), "recovery confirmed");
    }
    public sealed class FixtureHub(TrialSimulation simulation) : Hub
    {
        public static int CommandCount;
        public Task<JsonElement> SetPhysicalLeverData(JsonElement payload) => Apply(PanelOperation.Lever(payload.GetProperty("Name").GetString()!, payload.GetProperty("State").GetInt32()));
        public Task<JsonElement> SetDestinationButtonState(JsonElement payload) => Apply(PanelOperation.Button(payload.GetProperty("Name").GetString()!, payload.GetProperty("IsRaised").GetInt32() == 1));
        private async Task<JsonElement> Apply(PanelOperation operation)
        {
            CommandCount++;
            if (!await simulation.SendAsync(operation, CancellationToken.None)) throw new HubException("Unknown fixture equipment");
            await Clients.Caller.SendAsync("ReceiveData", simulation.Snapshot.Data);
            await Clients.Caller.SendAsync("ReceiveSignalData", simulation.Snapshot.Signals);
            return operation.Payload;
        }
    }
    private static object? Field(object obj, string name) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj);
    private static void Check(bool success, string label) { if (!success) throw new InvalidOperationException(label); }
    private static async Task Until(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!condition()) { if (DateTime.UtcNow >= limit) throw new TimeoutException(); await Task.Delay(20); }
    }
}
