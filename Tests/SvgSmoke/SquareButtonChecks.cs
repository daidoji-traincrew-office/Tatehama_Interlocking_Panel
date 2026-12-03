using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Xml.Linq;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.Svg;

internal static class SquareButtonChecks
{
    internal static void Run(string output, Action<bool, string> check)
    {
        XNamespace svg = "http://www.w3.org/2000/svg";
        XNamespace ink = "http://www.inkscape.org/namespaces/inkscape";
        var xml = new XDocument(new XElement(svg + "svg", new XAttribute("width", 300), new XAttribute("height", 100),
            new XAttribute("viewBox", "0 0 300 100")));
        foreach (var spec in new[] { ("UNLIT", "SquareButton", false), ("WRONG_MARKER", "Button", true), ("LEGACY", "Button", false) })
        {
            var face = new XElement(svg + "g", new XAttribute(ink + "label", spec.Item2),
                new XElement(svg + "rect", new XAttribute("x", 12), new XAttribute("y", 15),
                    new XAttribute("width", 22), new XAttribute("height", 18), new XAttribute("fill", "#adb2aa")));
            if (spec.Item3) face.Add(new XElement(svg + "rect", new XAttribute(ink + "label", "ButtonLamp"),
                new XAttribute("width", 10), new XAttribute("height", 10), new XAttribute("fill", "#B6A438")));
            xml.Root!.Add(new XElement(svg + "g", new XAttribute(ink + "groupmode", "layer"), new XAttribute(ink + "label", spec.Item1), face));
        }
        string path = Path.Combine(output, "square-button-kinds.svg");
        xml.Save(path);
        var document = new SvgPanelLoader().Load(path);
        var square = document.Layers.Single(p => p.Label == "UNLIT");
        var part = document.GetOperations(square).Single(p => p.Label == "SquareButton");
        var initial = part.Drawing.Bounds;
        var colors = ButtonPaletteChecks.Fills(part.Drawing).ToArray();
        check(document.IsSquareButton(square), "unlit square is identified by its operation label without lamps");
        check(SvgPanelDocument.IsButtonLabel("SquareButton") && SvgPanelDocument.IsButtonLabel("Button")
            && !SvgPanelDocument.IsButtonLabel("ButtonLamp"), "mouse/manual controls recognize both operation labels, not lamps");
        foreach (bool pressed in new[] { true, false, true, false })
        {
            document.SetButtonPressed(square, pressed);
            var current = part.Drawing.Bounds;
            double ratio = pressed ? .95 : 1;
            check(Math.Abs(current.Width - initial.Width * ratio) < .0001 && Math.Abs(current.Height - initial.Height * ratio) < .0001,
                "unlit square press uses 95 percent and release restores size");
            check(Math.Abs(current.X + current.Width / 2 - initial.X - initial.Width / 2) < .0001
                && Math.Abs(current.Y + current.Height / 2 - initial.Y - initial.Height / 2) < .0001, "unlit square press retains its center");
            check(colors.SequenceEqual(ButtonPaletteChecks.Fills(part.Drawing)), "unlit square press does not recolor the face");
            check(SvgPanelDocument.SquareButtonSound(pressed) == (pressed ? "pressButton.wav" : "releaseButton.wav"),
                "square sound selection is independent of illumination");
        }
        var controller = new SvgPanelController(document);
        var store = new ReceiveState();
        store.AcceptData(JsonSerializer.SerializeToElement(new {
            PhysicalButtons = document.Layers.Select(p => new { Name = p.Label, IsRaised = 1 }).ToArray(),
            IlluminatedButtons = document.Layers.Select(p => new { Name = p.Label, Kind = 0, IsPressed = true, IsLit = true }).ToArray()
        }));
        controller.Apply(store.Snapshot);
        foreach (string label in new[] { "UNLIT", "WRONG_MARKER" })
        {
            var layer = document.Layers.Single(p => p.Label == label);
            check(!controller.HasReceivedOperation(layer) && !document.GetState(layer).ButtonPressed,
                "unassigned unlit square or wrong illuminated marker cannot consume button state");
            check(controller.CreateOperation(layer, false, false) == null && controller.CreateOperation(layer, false, false, true) == null,
                "unassigned unlit square or wrong illuminated marker cannot send press/release");
        }
        var legacy = document.Layers.Single(p => p.Label == "LEGACY");
        check(!document.IsSquareButton(legacy) && document.GetState(legacy).ButtonPressed
            && controller.CreateOperation(legacy, false, false)?.Method == "SetDestinationButtonState", "legacy Button keeps destination routing");
    }
}
