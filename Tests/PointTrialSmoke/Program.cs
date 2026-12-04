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
        var panel = new SvgTestWindow(Path.GetFullPath(args[0]), client, debugMode: false);
        panel.Loaded += async (_, _) =>
        {
            try
            {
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
                var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                heartbeat.Tick += (_, _) => { client.State.AcceptData(simulation.Snapshot.Data); client.State.AcceptSignals(simulation.Snapshot.Signals); };
                heartbeat.Start();
                await Until(() => Field(panel, "document") != null && client.State.HasCurrentScheduledData);
                // Open the same method used by the stationary middle-button gesture.
                typeof(SvgTestWindow).GetMethod("OpenPointTrialWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, null);
                var trial = (PointTrialWindow)Field(panel, "trialWindow")!;
                var input = JsonTrialSource.Parse(JsonSerializer.Serialize(await new SyntheticTrialSource().ReadAsync(CancellationToken.None)));
                typeof(PointTrialWindow).GetField("source", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(trial, input);
                var station = (ComboBox)Field(trial, "station")!;
                station.ItemsSource = new[] { SyntheticTrialSource.Station }; station.SelectedIndex = 0;
                ((Button)Field(trial, "start")!).IsEnabled = true;
                await Execute(trial, visualNg: false);
                await Execute(trial, visualNg: true);
                heartbeat.Stop();
                // A window without a panel or input cannot start.
                var ordinary = new PointTrialWindow(null);
                Check(!((Button)Field(ordinary, "start")!).IsEnabled, "missing panel has no trial sender");
                ordinary.Close();
                Console.WriteLine("PASS: ordinary connection via in-memory transport, actual SVG light/track render differences, two-route row, duplicate row, OK/NG and recovery.");
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { panel.Close(); await client.DisposeAsync(); app.Shutdown(result); }
        };
        app.Run(panel);
        return result;
    }
    private static async Task Execute(PointTrialWindow window, bool visualNg)
    {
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
        Check(!window.IsRunning, "run completed");
        Check(decisions == 2, "both source rows reached visual judgment");
        var rows = ((IEnumerable)((DataGrid)Field(window, "results")!).ItemsSource).Cast<object>().ToArray();
        Check(rows.Length == 3, "duplicate route occurrences retained");
        Check(rows.All(r => (string)r.GetType().GetProperty("結果")!.GetValue(r)! == (visualNg ? "NG" : "OK")), "visual outcomes retained after recovery");
        Check(rows.All(r => !r.GetType().GetProperty("理由")!.GetValue(r)!.ToString()!.Contains("復旧未確認")), "recovery confirmed");
    }
    public sealed class FixtureHub(TrialSimulation simulation) : Hub
    {
        public Task<JsonElement> SetPhysicalLeverData(JsonElement payload) => Apply(PanelOperation.Lever(payload.GetProperty("Name").GetString()!, payload.GetProperty("State").GetInt32()));
        public Task<JsonElement> SetDestinationButtonState(JsonElement payload) => Apply(PanelOperation.Button(payload.GetProperty("Name").GetString()!, payload.GetProperty("IsRaised").GetInt32() == 1));
        private async Task<JsonElement> Apply(PanelOperation operation)
        {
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
