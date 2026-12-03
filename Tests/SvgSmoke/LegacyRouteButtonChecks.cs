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
        foreach (string name in new[] { "TH99_11R", "TH99_22L_1P", "TH99_33R_2P", "TH99_1P", "TH99_3P", "TH99_CANCEL", "TH98_44R", "TH98_CANCEL" })
        {
            bool split = name.Split('_').Length == 3;
            var face = new XElement(svg + "g", new XAttribute(ink + "label", "SquareButton"));
            foreach (string label in split ? new[] { "ButtonUpperLamp", "ButtonLowerLamp" } : new[] { name == "TH98_CANCEL" ? "ButtonLowerLamp" : "ButtonLamp" })
                face.Add(new XElement(svg + "rect", new XAttribute(ink + "label", label), new XAttribute("width", 22), new XAttribute("height", 9),
                    new XAttribute("y", label == "ButtonLowerLamp" ? 9 : 0), new XAttribute("fill", "#C4BEB4")));
            xml.Root!.Add(new XElement(svg + "g", new XAttribute(ink + "groupmode", "layer"), new XAttribute(ink + "label", name), face));
        }
        // 従来ボタンを角ボタンより先に置き、照合がレイヤー順に依存しないことも確認する。
        foreach (string name in new[] { "TH99_1P", "TH99_3P" })
            xml.Root!.AddFirst(new XElement(svg + "g", new XAttribute(ink + "groupmode", "layer"), new XAttribute(ink + "label", name),
                new XElement(svg + "rect", new XAttribute(ink + "label", "Button"), new XAttribute("width", 10), new XAttribute("height", 10))));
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
        controller.Apply(State(a: 2, secured: true, raised: 1));
        check(document.GetState(dest).ButtonPressed && document.GetState(dest).ButtonLowerLamp, "snapshot cannot release a local press");
        check(controller.CreateOperation(other, false, false).Name == "TH99_33", "confirmed pair makes other candidate an origin");
        check(release.Name == "TH99_1P" && release.Payload.GetProperty("IsRaised").GetInt32() == 0, "release remains bound to the pressed destination");
        controller.SetLegacyButtonPressed(dest, false);
        check(!document.GetState(dest).ButtonPressed && document.GetState(dest).ButtonLowerLamp, "release leaves secured lamp lit");
        sounds.Clear(); controller.Apply(State(a: 2, secured: false));
        check(sounds.Count == 0, "route secured lamp change is silent for all copies");
        sounds.Clear(); controller.Apply(State(a: 2, secured: false));
        check(sounds.Count == 0, "unchanged state is silent");
        check(controller.CreateOperation(source, false, false) == null, "origin re-press does not cancel");
        var cancel = document.Layers.Single(l => l.Label == "TH99_CANCEL");
        var destinationOnly = document.Layers.Single(l => l.Label == "TH99_1P" && document.IsSquareButton(l));
        var otherStation = document.Layers.Single(l => l.Label == "TH98_44R");
        check(!controller.IsRouteCancellationAction(document.Layers.Single(l => l.Label == "TH98_CANCEL")), "lower-lamp-only shape is not a cancel button");
        check(controller.IsRouteCancellationAction(cancel), "cancel is a local action without a server button");
        check(controller.HandleRouteCancellation(cancel, false) == null && document.GetState(cancel).ButtonLamp, "cancel lights without sending");
        controller.SetLegacyButtonPressed(cancel, true); controller.SetLegacyButtonPressed(cancel, false);
        check(document.GetState(cancel).ButtonLamp && !document.GetState(cancel).ButtonPressed, "cancel lamp survives release");
        controller.Apply(State(a: 2, secured: true));
        check(document.GetState(cancel).ButtonLamp, "snapshot preserves cancellation selection");
        check(!controller.IsRouteCancellationAction(destinationOnly) && !controller.IsRouteCancellationAction(otherStation), "destination-only and other station do not consume cancellation");
        controller.HandleRouteCancellation(cancel, true);
        check(document.GetState(cancel).ButtonLamp, "repeated cancel stays armed");
        var cancellation = controller.HandleRouteCancellation(source, true);
        check(cancellation?.Method == "SetPhysicalLeverData" && cancellation.Name == "TH99_11"
            && cancellation.Payload.GetProperty("State").GetInt32() == 1, "selected origin cancellation sends neutral");
        check(!document.GetState(cancel).ButtonLamp && !controller.IsRouteCancellationAction(source), "cancellation is consumed once");
        check(document.GetState(source).ButtonLamp && document.GetState(dest).ButtonLowerLamp, "route lamps wait for server state");
        sounds.Clear(); controller.Apply(State());
        check(sounds.Count == 0, "cancel echo and route secured changes are silent");
        controller.HandleRouteCancellation(cancel, true);
        check(controller.HandleRouteCancellation(source, true) == null && !document.GetState(cancel).ButtonLamp, "unopened origin consumes cancel without opening");
        check(controller.CreateOperation(source, false, false)?.Payload.GetProperty("State").GetInt32() == 2, "next ordinary origin press can open again");
        controller.Apply(State(a: 2));
        controller.HandleRouteCancellation(cancel, true);
        check(controller.HandleRouteCancellation(dest, true) == null && !document.GetState(cancel).ButtonLamp, "split cancellation never operates its paired destination");
        controller.Apply(State(a: 2, b: 0));
        controller.HandleRouteCancellation(cancel, true);
        cancellation = controller.HandleRouteCancellation(dest, true);
        check(cancellation?.Name == "TH99_22" && cancellation.Payload.GetProperty("State").GetInt32() == 1, "split cancels its own active origin");
        controller.HandleRouteCancellation(cancel, true);
        check(controller.HandleRouteCancellation(source, false) == null && !document.GetState(cancel).ButtonLamp, "disconnected selection consumes cancellation without sending");
        controller.Apply(new ReceiveState().Snapshot);
        controller.HandleRouteCancellation(cancel, false);
        check(controller.HandleRouteCancellation(source, true) == null && !document.GetState(cancel).ButtonLamp, "missing data consumes cancellation without guessing");
        var bad = new ReceiveState(); bad.AcceptData(State().Data);
        bad.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = new[] { new { Name = dest.Label, Kind = 0, IsPressed = false, IsLit = false } } }));
        controller.Apply(bad.Snapshot);
        check(!controller.HasReceivedOperation(dest), "native kind mismatch never falls back to route bridge");
        controller.HandleRouteCancellation(cancel, true);
        check(!controller.IsRouteCancellationAction(dest), "native kind mismatch never uses local route cancellation");
        controller.Apply(new ReceiveState().Snapshot);
        check(!controller.HasReceivedOperation(source), "missing route data disables operations");

        var round = document.Layers.Single(l => l.Label == "TH99_1P" && !document.IsSquareButton(l));
        var unrelated = document.Layers.Single(l => l.Label == "TH99_3P" && !document.IsSquareButton(l));
        controller.Apply(State()); sounds.Clear();
        controller.Apply(State(a: 2));
        check(sounds.SequenceEqual(new[] { "pressButton.wav", "releaseButton.wav" }), "remote lever movement sounds one square click");
        sounds.Clear(); controller.Apply(State(a: 2, raised: 1));
        check(!document.GetState(round).ButtonPressed, "remote destination handling does not move conventional button while square origin is lit");
        check(sounds.Count == 4 && sounds.All(s => s == "pressButton.wav" || s == "releaseButton.wav"), "remote destination handling sounds square clicks only");
        sounds.Clear(); controller.Apply(State(a: 2));
        check(sounds.Count == 0 && !document.GetState(round).ButtonPressed, "destination release does not add another click or move conventional button");
        controller.SetLegacyButtonPressed(dest, true); controller.SetLegacyButtonPressed(dest, false);
        sounds.Clear(); controller.Apply(State(a: 2, raised: 1, secured: true));
        check(sounds.Count == 0 && !document.GetState(round).ButtonPressed, "local destination echo does not duplicate square or conventional sounds");
        check(controller.CreateOperation(dest, false, false) == null && !controller.HasReceivedOperation(dest), "lit destination cannot act as new origin");
        sounds.Clear(); controller.Apply(State(a: 2, raised: 1, secured: false));
        check(sounds.Count == 0, "route cancellation without physical operation is silent");
        sounds.Clear(); controller.Apply(State(a: 2, unrelatedRaised: 1));
        check(document.GetState(unrelated).ButtonPressed && sounds.Count == 1 && sounds[0].StartsWith("push_"), "unrelated conventional destination remains functional");
        controller.Apply(State()); sounds.Clear(); controller.Apply(State(raised: 1));
        check(document.GetState(round).ButtonPressed && sounds.Count == 1 && sounds[0].StartsWith("push_"), "conventional destination remains functional without a square origin");
        controller.Apply(State(a: 2, secured: true)); sounds.Clear();
        controller.Apply(State(a: 2, secured: false));
        check(sounds.Count == 0, "secured state alone never produces a click");

        controller.Apply(State()); sounds.Clear();
        controller.Apply(State(conventionalSecured: true, raised: 1));
        check(!document.GetState(dest).ButtonLowerLamp && !document.GetState(destinationOnly).ButtonLamp,
            "conventional route with shared destination cannot light square destination lamps");
        check(controller.CreateOperation(dest, false, false)?.Name == "TH99_22", "conventional origin cannot pair with square destination");
        check(document.GetState(round).ButtonPressed && sounds.Count == 1 && sounds[0].StartsWith("push_"),
            "conventional route uses conventional destination display and sound only");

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
        var sharedDestination = bindings.First(x => x.Pieces[2] == "D5P");
        var conventional = new ReceiveState(); conventional.AcceptData(actualStore.Snapshot.Data);
        conventional.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalLevers = actualStore.Snapshot.Data.GetProperty("PhysicalLevers").EnumerateArray().Select(x => (object)x.Clone())
                .Append(new { Name = sharedDestination.Pieces[0] + "_1", State = 2 }),
            Routes = actualStore.Snapshot.Data.GetProperty("Routes").EnumerateArray().Select(x => (object)x.Clone())
                .Append(new { RouteName = "1RD5", LeverName = sharedDestination.Pieces[0] + "_1", LeverState = 2,
                    DestinationButtonName = sharedDestination.Pieces[0] + "_D5P", IsRouteSecured = 1 })
        }));
        var comparisonController = new SvgPanelController(actual);
        comparisonController.Apply(conventional.Snapshot, false);
        check(!actual.GetState(sharedDestination.Layer).ButtonLowerLamp,
            "actual panel: conventional 1RD5 route cannot light square D5 destination");
        check(comparisonController.CreateOperation(sharedDestination.Layer, false, false)?.Collection == "PhysicalLevers",
            "actual panel: conventional origin cannot pair with square D5 destination");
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
        foreach (var actualCancel in actual.Layers.Where(l => l.Label?.EndsWith("_CANCEL") == true && actual.IsSquareButton(l)))
        {
            bool CancelLit() => actual.GetState(actualCancel).ButtonLamp;
            var target = bindings.First(x => x.Pieces[0] == actualCancel.Label.Split('_')[0]);
            check(actualController.IsRouteCancellationAction(actualCancel), "actual cancel button is recognized");
            actualController.HandleRouteCancellation(actualCancel, true);
            actualController.Apply(actualStore.Snapshot, false);
            check(CancelLit(), "actual cancel lamp survives snapshot");
            check(actualController.HandleRouteCancellation(target.Layer, true) == null && !CancelLit(),
                "actual unopened selection consumes cancellation");
            string selectedLever = target.Pieces[0] + "_" + target.Pieces[1][..^1];
            int selectedDirection = target.Pieces[1].EndsWith("L") ? 0 : 2;
            actualStore.AcceptData(JsonSerializer.SerializeToElement(new {
                PhysicalLevers = bindings.Select(x => x.Pieces[0] + "_" + x.Pieces[1][..^1]).Distinct()
                    .Select(name => new { Name = name, State = name == selectedLever ? selectedDirection : 1 })
            }));
            actualController.Apply(actualStore.Snapshot, false);
            actualController.HandleRouteCancellation(actualCancel, true);
            var actualOperation = actualController.HandleRouteCancellation(target.Layer, true);
            check(actualOperation?.Name == selectedLever && actualOperation.Payload.GetProperty("State").GetInt32() == 1
                && !CancelLit(), "actual selected source produces one neutral operation");
        }
    }

    private static ReceiveSnapshot State(int a = 1, bool secured = false, int b = 1, int raised = 0, int unrelatedRaised = 0, bool conventionalSecured = false)
    {
        var store = new ReceiveState();
        store.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalLevers = new[] { new { Name = "TH99_11", State = a }, new { Name = "TH99_22", State = b }, new { Name = "TH99_33", State = 1 }, new { Name = "TH99_1", State = conventionalSecured ? 2 : 1 } },
            PhysicalButtons = new[] { "1P", "2P", "3P" }.Select(n => new { Name = "TH99_" + n, IsRaised = n == "1P" ? raised : n == "3P" ? unrelatedRaised : 0 }),
            Routes = new[] {
                new { LeverName = "TH99_1", LeverState = 2, DestinationButtonName = "TH99_1P", IsRouteSecured = conventionalSecured ? 1 : 0 },
                new { LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_1P", IsRouteSecured = secured ? 1 : 0 },
                new { LeverName = "TH99_11", LeverState = 2, DestinationButtonName = "TH99_2P", IsRouteSecured = 0 },
                new { LeverName = "TH99_22", LeverState = 0, DestinationButtonName = "TH99_3P", IsRouteSecured = 0 },
                new { LeverName = "TH99_33", LeverState = 2, DestinationButtonName = "TH99_3P", IsRouteSecured = 0 }
            }
        })); return store.Snapshot;
    }
}
