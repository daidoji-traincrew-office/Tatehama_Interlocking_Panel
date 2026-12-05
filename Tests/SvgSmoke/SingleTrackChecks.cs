using System.IO;
using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.Svg;

/// <summary>実SVG読込で単線表示の対応名・状態・経過時間を検証する。</summary>
internal static class SingleTrackChecks
{
    /// <summary>2秒境界を待ち時間なしで確認する単調時計。</summary>
    private sealed class TestClock : TimeProvider
    {
        public long Timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Timestamp;
    }

    /// <summary>新しい命名規則と旧盤の表示条件を確認する。</summary>
    internal static void Run(string output, Action<bool, string> check)
    {
        string file = Path.Combine(output, "TH64_single-track-fixture.svg");
        string[] names = { "TH64_98", "TH64_11L", "TH64_11R", "TH64_11F", "DF2T_F11", "DF2T_F11L", "DF2T_F11R", "TH64_MISSING_F11L", "MISSING_F11R", "DF2T_F11 L", "TH64_48T_W47NW48R_F11L" };
        string layers = string.Join("", names.Select((name, index) =>
            $"<g i:groupmode='layer' i:label='{name}'><rect i:label='{(index == 0 ? "KeyLever_Handle" : index < 4 ? "OtherLight" : "TrackLight")}' width='10' height='10'/>"
            + (index == 0 ? "<rect i:label='OtherLight' x='20' width='10' height='10'/><rect i:label='AcrylicLight' x='30' width='10' height='10'/>" : "") + "</g>"));
        File.WriteAllText(file, $"<svg xmlns='http://www.w3.org/2000/svg' xmlns:i='http://www.inkscape.org/namespaces/inkscape' width='100' height='100'>{layers}</svg>");
        var document = new SvgPanelLoader().Load(file);
        var clock = new TestClock();
        var controller = new SvgPanelController(document, clock: clock, panelStation: "TH64");
        SvgLayerState State(string name) => document.GetState(document.Layers.Single(layer => layer.Label == name));
        void Apply(int direction = 0, bool on = false, bool locked = false, int release = 2, bool key = false, bool includeDirection = true, int point47 = 0, int point48 = 1)
        {
            var store = new ReceiveState();
            store.AcceptData(JsonSerializer.SerializeToElement(new {
                Directions = includeDirection ? new[] { new { Name = "TH64_11F", State = direction }, new { Name = "TH65_11F", State = 2 } } : Array.Empty<object>(),
                TrackCircuits = new[] { new { Name = "上りDF2T", On = on, Lock = locked }, new { Name = "TH64_48T", On = on, Lock = locked } },
                Points = new[] { new { Name = "TH64_W47", State = point47 }, new { Name = "TH64_W48", State = point48 } },
                PhysicalKeyLevers = new[] { new { Name = "TH64_98", State = release, IsKeyInserted = key } }
            }));
            controller.Apply(store.Snapshot, false);
        }
        check(State("DF2T_F11").TrackLight == -1, "before receipt remains unlit");
        Apply();
        check(State("TH64_98").OtherLight == 4 && State("TH64_98").AcrylicLight == 1, "release lamp on at right without inserted key");
        check(State("TH64_11L").OtherLight == 4 && State("TH64_11R").OtherLight == 0 && State("TH64_11F").OtherLight == 4, "left and center lamps map to TH64 direction rather than TH65");
        check(State("DF2T_F11").TrackLight == 2 && State("DF2T_F11L").TrackLight == 2 && State("DF2T_F11R").TrackLight == 0, "first direction receipt starts red with left arrow only");
        check(State("MISSING_F11R").TrackLight == 1 && State("TH64_MISSING_F11L").TrackLight == 1, "missing track uses old yellow fallback without direction gate");
        check(controller.Messages.Any(message => message.Contains("半角空白")) && State("DF2T_F11 L").TrackLight == 2, "whitespace corrected and warned for direction track");
        check(State("TH64_48T_W47NW48R_F11L").TrackLight == 2, "multiple point conditions allow matching direction track");
        Apply(point48: 0);
        check(State("TH64_48T_W47NW48R_F11L").TrackLight == 0, "one mismatched point condition hides direction track");
        clock.Timestamp = 1999; controller.RefreshDirectionLights();
        check(State("TH64_48T_W47NW48R_F11L").TrackLight == 0, "timer refresh keeps mismatched point condition hidden");
        Apply(point47: 1);
        check(State("TH64_48T_W47NW48R_F11L").TrackLight == 0, "other mismatched point condition hides direction track");
        Apply();
        clock.Timestamp = 1999; controller.RefreshDirectionLights();
        check(State("DF2T_F11").TrackLight == 2, "red retained until two seconds");
        Apply(); clock.Timestamp = 2000; controller.RefreshDirectionLights();
        check(State("DF2T_F11").TrackLight == 1 && State("DF2T_F11L").TrackLight == 1, "unchanged receipt does not restart transition and nonoccupied is yellow");
        Apply(on: true);
        check(State("DF2T_F11").TrackLight == 2, "occupied is red after transition");
        Apply(locked: true);
        check(State("DF2T_F11").TrackLight == 1, "lock alone does not change direction track color");
        Apply(direction: 2, release: 1, key: true);
        check(State("TH64_98").OtherLight == 0 && State("TH64_98").AcrylicLight == 0, "inserted key does not light neutral release");
        check(State("TH64_11L").OtherLight == 0 && State("TH64_11R").OtherLight == 4 && State("TH64_11F").OtherLight == 4, "right and center lamps");
        check(State("DF2T_F11L").TrackLight == 0 && State("DF2T_F11R").TrackLight == 2, "direction change restarts red and gates arrows");
        clock.Timestamp = 4000; controller.RefreshDirectionLights();
        check(State("DF2T_F11R").TrackLight == 1, "new direction transition finishes after two seconds");
        Apply(direction: 1);
        check(State("TH64_11F").OtherLight == 0 && State("TH64_11L").OtherLight == 0 && State("TH64_11R").OtherLight == 0, "neutral turns all three lamps off");
        check(State("DF2T_F11").TrackLight == 2 && State("DF2T_F11L").TrackLight == 0 && State("DF2T_F11R").TrackLight == 0, "neutral still shows base and hides arrows");
        Apply(includeDirection: false);
        check(State("DF2T_F11L").TrackLight == 1 && State("DF2T_F11R").TrackLight == 1, "missing direction uses ungated track fallback");
        clock.Timestamp = 7000;
        Apply(direction: 1);
        check(State("DF2T_F11").TrackLight == 2, "same direction reappearing after absence starts new transition");
        Apply(on: true, includeDirection: false);
        check(State("DF2T_F11L").TrackLight == 2 && State("DF2T_F11R").TrackLight == 2, "missing direction occupied fallback is red");
    }
}
