using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Xml.Linq;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.Svg;

internal static class DefaultFillChecks
{
    internal static void Run(string path, string output, Action<bool, string> check)
    {
        XNamespace svg = "http://www.w3.org/2000/svg";
        XNamespace ink = "http://www.inkscape.org/namespaces/inkscape";
        var xml = XDocument.Load(path);
        foreach (string label in new[] { "ButtonLamp", "AcrylicLight" })
        {
            var group = new XElement(svg + "g", new XAttribute(ink + "label", label));
            foreach (var pair in new[] { ("white", "#C4BEB4"), ("red", label == "ButtonLamp" ? "#6D3D3B" : "#6E3A3A"), ("unknown", "#123456"), ("none", "none") })
                group.Add(new XElement(svg + "rect", new XAttribute("id", label + "-" + pair.Item1),
                    new XAttribute("width", "10"), new XAttribute("height", "10"), new XAttribute("fill", pair.Item2), new XAttribute("fill-opacity", "0.35")));
            group.Add(new XElement(svg + "g", new XAttribute(ink + "groupmode", "layer"), new XAttribute(ink + "label", label + "-nested"),
                new XElement(svg + "rect", new XAttribute("id", label + "-nested-fill"), new XAttribute("width", "10"), new XAttribute("height", "10"), new XAttribute("fill", "#C4BEB4"))));
            xml.Root!.Add(new XElement(svg + "g", new XAttribute(ink + "groupmode", "layer"), new XAttribute(ink + "label", "FILL_TEST_" + label), group));
        }
        string fixture = Path.Combine(output, "default-fill.svg");
        xml.Save(fixture);
        var document = new SvgPanelLoader().Load(fixture);
        foreach (string label in new[] { "ButtonLamp", "AcrylicLight" })
        {
            var layer = document.Layers.Single(p => p.Label == "FILL_TEST_" + label);
            var none = document.Parts.Single(p => p.Id == label + "-none");
            var noneBefore = ButtonPaletteChecks.Fills(none.Drawing).ToArray();
            foreach (bool lit in new[] { true, false, true, false })
            {
                if (label == "ButtonLamp") document.SetButtonLamp(layer, label, lit);
                else document.SetLight(layer, label, lit ? 1 : 0);
                foreach (var pair in new[] {
                    ("white", lit ? "#FFF4CC" : "#C4BEB4"),
                    ("red", label == "ButtonLamp" ? (lit ? "#FF8D84" : "#6D3D3B") : (lit ? "#FF6A5E" : "#6E3A3A")),
                    ("unknown", label == "ButtonLamp" ? (lit ? "#FFE68A" : "#8B8055") : "#123456"), ("nested-fill", "#C4BEB4") })
                {
                    var part = document.Parts.Single(p => p.Id == label + "-" + pair.Item1);
                    var fills = Brushes(part.Drawing).ToArray();
                    check(fills.Length > 0 && fills.All(b => b.Color == (Color)ColorConverter.ConvertFromString(pair.Item2)), "button and acrylic use initial fill; only button color errors use device defaults; nested layers are untouched");
                    if (pair.Item1 != "nested-fill") check(fills.All(b => Math.Abs(b.Opacity - 0.35) < 0.001), "initial fill opacity survives toggles");
                }
                check(label == "ButtonLamp"
                    ? ButtonPaletteChecks.Fills(none.Drawing).All(c => c == (Color)ColorConverter.ConvertFromString(lit ? "#FFE68A" : "#8B8055"))
                    : ButtonPaletteChecks.Fills(none.Drawing).SequenceEqual(noneBefore), "missing button fill uses Y; acrylic unpainted decoration remains unchanged");
            }
        }

        // mainの設備名補正と、点灯式ボタンの型判定・送信先を同時に通す。
        var naming = XDocument.Load(path);
        var target = naming.Descendants().Single(e => (string)e.Attribute(ink + "label") == "DEMO_ILLUMINATED_SINGLE");
        target.SetAttributeValue(ink + "label", "TH00-TH01_DEMO X");
        string names = Path.Combine(output, "equipment-names.svg");
        naming.Save(names);
        var namedDocument = new SvgPanelLoader().Load(names);
        var namedLayer = namedDocument.Layers.Single(p => p.Label == "TH00-TH01_DEMO X");
        var controller = new SvgPanelController(namedDocument);
        var state = new ReceiveState();
        foreach (string name in new[] { "TH01_DEMOX", "TH01_DEMO X" })
        {
            state.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = new[] { new { Name = name, Kind = 0, IsPressed = true, IsLit = true } } }));
            controller.Apply(state.Snapshot);
            var operation = controller.CreateOperation(namedLayer, false, false);
            check(namedDocument.GetState(namedLayer).ButtonPressed && operation?.Method == "SetIlluminatedButtonState"
                && JsonSerializer.SerializeToElement(operation.Payload).GetProperty("Name").GetString() == name, "main equipment-name correction and exact-match preference preserve illuminated routing");
        }
    }

    private static IEnumerable<SolidColorBrush> Brushes(Drawing drawing)
    {
        if (drawing is GeometryDrawing geometry && geometry.Brush is SolidColorBrush brush) yield return brush;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
            foreach (var item in Brushes(child)) yield return item;
    }
}
