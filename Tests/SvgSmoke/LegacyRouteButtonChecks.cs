using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.Svg;

internal static class LegacyRouteButtonChecks
{
    internal static void Run(string actualPath, string output, Action<bool, string> check)
    {
        XNamespace svg = "http://www.w3.org/2000/svg", ink = "http://www.inkscape.org/namespaces/inkscape";
        var xml = new XDocument(new XElement(svg + "svg", new XAttribute("width", 300), new XAttribute("height", 100)));
        foreach (string name in new[] { "TH99_11R", "TH99_22L_1P", "TH99_33R_2P", "TH99_1P" })
        {
            bool split = name.Split('_').Length == 3;
            var face = new XElement(svg + "g", new XAttribute(ink + "label", "SquareButton"));
            foreach (string label in split ? new[] { "ButtonUpperLamp", "ButtonLowerLamp" } : new[] { "ButtonLamp" })
                face.Add(new XElement(svg + "rect", new XAttribute(ink + "label", label), new XAttribute("width", 22), new XAttribute("height", 9),
                    new XAttribute("y", label == "ButtonLowerLamp" ? 9 : 0), new XAttribute("fill", "#C4BEB4")));
            xml.Root!.Add(new XElement(svg + "g", new XAttribute(ink + "groupmode", "layer"), new XAttribute(ink + "label", name), face));
        }
        string sample = Path.Combine(output, "route-button-fixture.svg"); xml.Save(sample);
        var document = new SvgPanelLoader().Load(sample);
        var controller = new SvgPanelController(document);
        var source = document.Layers.Single(l => l.Label == "TH99_11R");
        var dest = document.Layers.Single(l => l.Label == "TH99_22L_1P");
        var other = document.Layers.Single(l => l.Label == "TH99_33R_2P");
        var sounds = new List<string>(); controller.SoundRequested += sounds.Add;
        controller.Apply(State());
        check(sounds.Count == 0 && controller.HasReceivedOperation(source), "first snapshot is silent and maps the origin");
        check(controller.CreateOperation(source, false, false).Payload.GetProperty("State").GetInt32() == 2, "origin selects R");
        controller.SetLegacyButtonPressed(source, true); controller.SetLegacyButtonPressed(source, false);
        check(sounds.SequenceEqual(new[] { "pressButton.wav", "releaseButton.wav" }), "local press release each sound once");
        sounds.Clear(); controller.Apply(State(a: 2));
        check(sounds.Count == 0 && document.GetState(source).ButtonLamp && !document.GetState(source).ButtonPressed, "local echo lights without another press or sound");
        var operation = controller.CreateOperation(dest, false, false);
        check(operation.Method == "SetDestinationButtonState" && operation.Name == "TH99_1P", "split chooses the paired destination");
        var release = controller.CreateOperation(dest, false, false, true);
        controller.SetLegacyButtonPressed(dest, true);
        controller.Apply(State(a: 2, secured: true));
        check(document.GetState(dest).ButtonPressed && document.GetState(dest).ButtonLowerLamp, "snapshot cannot release a local press");
        check(controller.CreateOperation(other, false, false).Name == "TH99_33", "confirmed pair makes other candidate an origin");
        check(release.Name == "TH99_1P" && release.Payload.GetProperty("IsRaised").GetInt32() == 0, "release remains bound to the pressed destination");
        controller.SetLegacyButtonPressed(dest, false);
        check(!document.GetState(dest).ButtonPressed && document.GetState(dest).ButtonLowerLamp, "release leaves secured lamp lit");
        sounds.Clear(); controller.Apply(State(a: 2, secured: false));
        check(sounds.Count == 4, "remote destination lamp change emits a pulse for each visible copy");
        sounds.Clear(); controller.Apply(State(a: 2, secured: false));
        check(sounds.Count == 0, "unchanged state is silent");
        check(controller.CreateOperation(source, false, false).Payload.GetProperty("State").GetInt32() == 1, "origin re-press cancels");
        var bad = new ReceiveState(); bad.AcceptData(State().Data);
        bad.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = new[] { new { Name = dest.Label, Kind = 0, IsPressed = false, IsLit = false } } }));
        controller.Apply(bad.Snapshot);
        check(!controller.HasReceivedOperation(dest), "native kind mismatch never falls back to route bridge");
        controller.Apply(new ReceiveState().Snapshot);
        check(!controller.HasReceivedOperation(source), "missing route data disables operations");

        // 実素材は読み取りのみ。名前付きの分割ボタンを合成受信値で検証する。
        var actual = new SvgPanelLoader().Load(actualPath);
        var bindings = actual.Layers.Where(l => l.Label?.StartsWith("TH") == true && actual.IsSquareButton(l))
            .Select(l => (Layer: l, Pieces: l.Label.Split('_'))).Where(x => x.Pieces.Length == 3).ToArray();
        check(bindings.Length > 0, "actual panel contains named split square buttons");
        var actualStore = new ReceiveState();
        actualStore.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalLevers = bindings.Select(x => new { Name = x.Pieces[0] + "_" + x.Pieces[1][..^1], State = 1 }).DistinctBy(x => x.Name),
            PhysicalButtons = bindings.Select(x => new { Name = x.Pieces[0] + "_" + x.Pieces[2], IsRaised = 0 }).DistinctBy(x => x.Name),
            Routes = bindings.Select((x,i) => new { RouteName = "SYNTHETIC_" + i,
                LeverName = x.Pieces[0] + "_" + x.Pieces[1][..^1], LeverState = x.Pieces[1].EndsWith("L") ? 0 : 2,
                DestinationButtonName = x.Pieces[0] + "_" + x.Pieces[2], IsRouteSecured = 0 })
        }));
        var actualController = new SvgPanelController(actual); actualController.Apply(actualStore.Snapshot, false);
        foreach (var binding in bindings)
        {
            var layer = binding.Layer;
            check(actualController.IsLegacyRouteButton(layer) && actualController.HasReceivedOperation(layer), "actual named button maps using supplied route bindings");
            var face = actual.GetOperations(layer).Single(p => p.Label == "SquareButton"); var initial = face.Drawing.Bounds;
            actualController.SetLegacyButtonPressed(layer, true);
            check(Math.Abs(face.Drawing.Bounds.Width - initial.Width * .95) < .0001, "actual face scales to 95 percent");
            actualController.Apply(actualStore.Snapshot, false);
            check(actual.GetState(layer).ButtonPressed, "actual snapshot keeps local press");
            actualController.SetLegacyButtonPressed(layer, false);
            check(Math.Abs(face.Drawing.Bounds.Width - initial.Width) < .0001, "actual release restores face");
        }
    }

    private static ReceiveSnapshot State(int a = 1, bool secured = false)
    {
        var store = new ReceiveState();
        store.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalLevers = new[] { new { Name = "TH99_11", State = a }, new { Name = "TH99_22", State = 1 }, new { Name = "TH99_33", State = 1 } },
            PhysicalButtons = new[] { "1P", "2P", "3P" }.Select(n => new { Name = "TH99_" + n, IsRaised = 0 }),
            Routes = new[] {
                new { LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_1P", IsRouteSecured = secured ? 1 : 0 },
                new { LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_2P", IsRouteSecured = 0 },
                new { LeverName = "TH99_22", LeverState = 0, DestinationButtonName = "TH99_3P", IsRouteSecured = 0 },
                new { LeverName = "TH99_33", LeverState = 2, DestinationButtonName = "TH99_3P", IsRouteSecured = 0 }
            }
        })); return store.Snapshot;
    }
}
