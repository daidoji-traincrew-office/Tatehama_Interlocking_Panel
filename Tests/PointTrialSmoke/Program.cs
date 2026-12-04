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
        if (args.Length != 1) { Console.Error.WriteLine("PointTrialSmoke <Samples/PointTrial.svg>"); return 2; }
        int result = 1;
        var app = new Application();
        var panel = SvgTestWindow.CreatePointTrialDemo(Path.GetFullPath(args[0]));
        panel.Loaded += async (_, _) =>
        {
            try
            {
                await Until(() => Field(panel, "document") != null);
                // Open the same method used by the stationary middle-button gesture.
                typeof(SvgTestWindow).GetMethod("OpenPointTrialWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, null);
                var trial = (PointTrialWindow)Field(panel, "trialWindow")!;
                await Execute(trial, visualNg: false);
                await Execute(trial, visualNg: true);
                // Ordinary panel path is deliberately disabled, even with a valid SVG loaded.
                var ordinary = new PointTrialWindow(null);
                Check(!((Button)Field(ordinary, "start")!).IsEnabled, "ordinary connection has no trial sender");
                ordinary.Close();
                Console.WriteLine("PASS: ordinary-entry blocking, actual SVG light/track render differences, two-route row, duplicate row, OK/NG and recovery.");
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { panel.Close(); app.Shutdown(result); }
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
    private static object? Field(object obj, string name) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj);
    private static void Check(bool success, string label) { if (!success) throw new InvalidOperationException(label); }
    private static async Task Until(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!condition()) { if (DateTime.UtcNow >= limit) throw new TimeoutException(); await Task.Delay(20); }
    }
}
