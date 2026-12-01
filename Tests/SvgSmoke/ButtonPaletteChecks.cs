using System.IO;
using System.Windows.Media;
using System.Xml.Linq;
using Tatehama_Interlocking_Panel.Svg;

internal static class ButtonPaletteChecks
{
    private static readonly XNamespace Inkscape = "http://www.inkscape.org/namespaces/inkscape";
    private static readonly XNamespace Palette = "urn:traincrew:illuminated-button-palette";
    private static readonly string[] Codes = { "PW", "R", "G", "Y" };

    internal static void Run(string path, string output, Action<bool, string> check)
    {
        var xml = XDocument.Load(path);
        var colors = new Dictionary<string, string[]> {
            ["PW"] = new[] { "#C4BEB4", "#FFF4CC" }, ["R"] = new[] { "#6D3D3B", "#FF8D84" },
            ["G"] = new[] { "#455841", "#B9F27A" }, ["Y"] = new[] { "#8B8055", "#FFE68A" }
        };
        check(!xml.Descendants().Attributes("data-button-color").Any() && !xml.Descendants(Palette + "palette").Any(), "standard sample needs neither custom attributes nor metadata");
        foreach (string code in Codes)
        foreach (string state in new[] { "unlit", "lit" })
        {
            var swatch = xml.Descendants().Single(e => (string)e.Attribute("id") == $"demo-palette-{code}-{state}");
            check((string)swatch.Attribute("fill") == colors[code][state == "lit" ? 1 : 0], "eight visible swatches match the declared palette");
        }
        var source = new SvgPanelLoader().Load(path);
        ButtonGeometryChecks.Run(source, check);
        // 同じ部位の4色を初期の塗りで指定する。CSSと継承も実ローダー経由で検証する。
        foreach (string code in Codes)
        foreach (string kind in new[] { "SINGLE", "SPLIT" })
        {
            var original = xml.Descendants().Single(e => (string)e.Attribute(Inkscape + "label") == "DEMO_ILLUMINATED_" + kind);
            var clone = new XElement(original);
            clone.SetAttributeValue(Inkscape + "label", $"PALETTE_TEST_{kind}_{code}");
            foreach (var element in clone.DescendantsAndSelf())
            {
                if (element.Attribute("id") is XAttribute id) id.Value += "-" + code;
                if (!SvgPanelDocument.ButtonLampLabels.Contains((string)element.Attribute(Inkscape + "label"))) continue;
                element.SetAttributeValue("fill", colors[code][0]);
                if (code == "R")
                {
                    element.SetAttributeValue("fill", "#123456");
                    element.SetAttributeValue("style", "fill:" + colors[code][0]);
                }
                if (code == "G")
                {
                    element.Attribute("fill")!.Remove();
                    element.Parent!.SetAttributeValue("fill", colors[code][0]);
                }
            }
            original.Parent!.Add(clone);
        }
        string matrix = Path.Combine(output, "palette-matrix.svg");
        xml.Save(matrix);
        // 単体SVGでも、追加スクリプトで作ったひな形でも同じ試験を実行する。
        for (int load = 0; load < 2; load++)
        {
            var document = new SvgPanelLoader().Load(matrix);
            foreach (string code in Codes)
            foreach (string kind in new[] { "SINGLE", "SPLIT" })
            {
                var layer = document.Layers.Single(p => p.Label == $"PALETTE_TEST_{kind}_{code}");
                foreach (string label in kind == "SINGLE" ? new[] { "ButtonLamp" } : new[] { "ButtonUpperLamp", "ButtonLowerLamp" })
                foreach (bool lit in new[] { true, false, true, false })
                {
                    document.SetButtonPressed(layer, true);
                    document.SetButtonLamp(layer, label, lit);
                    var expected = (Color)ColorConverter.ConvertFromString(colors[code][lit ? 1 : 0]);
                    var part = document.GetOperations(layer).Single(p => p.Label == label);
                    check(Matches(part.Drawing, expected), "same-part lamps follow their initial fill after load/reload and toggle");
                    check(Strokes(part.Drawing).All(b => Math.Abs(b.Opacity - 0.55) < 0.001), "lamp stroke keeps its own opacity while following edited fill");
                    document.SetButtonPressed(layer, false);
                    check(Matches(part.Drawing, expected), "release preserves the selected lamp color");
                }
            }
            XDocument.Load(matrix).Save(matrix); // XML保存後の再読み込みでも同じ宣言を使う。
        }
        // 属性がない従来素材では、上R・下G・単灯Yの既存動作を保持する。
        var legacyXml = XDocument.Load(path);
        foreach (var a in legacyXml.Descendants().Attributes("data-button-color").ToList()) a.Remove();
        foreach (var p in legacyXml.Descendants(Palette + "palette").ToList()) p.Remove();
        foreach (var element in legacyXml.Descendants())
        {
            string label = (string)element.Attribute(Inkscape + "label");
            string code = label switch { "ButtonLamp" => "Y", "ButtonUpperLamp" => "R", "ButtonLowerLamp" => "G", _ => null };
            if (code != null) element.SetAttributeValue("fill", colors[code][0]);
        }
        string legacyPath = Path.Combine(output, "legacy-colors.svg");
        legacyXml.Save(legacyPath);
        var legacy = new SvgPanelLoader().Load(legacyPath);
        foreach (var pair in new[] { ("ButtonLamp", "Y", "SINGLE"), ("ButtonUpperLamp", "R", "SPLIT"), ("ButtonLowerLamp", "G", "SPLIT") })
        foreach (bool lit in new[] { true, false })
        {
            var layer = legacy.Layers.Single(p => p.Label == "DEMO_ILLUMINATED_" + pair.Item3);
            legacy.SetButtonLamp(layer, pair.Item1, lit);
            var part = legacy.GetOperations(layer).Single(p => p.Label == pair.Item1);
            var expected = (Color)ColorConverter.ConvertFromString(colors[pair.Item2][lit ? 1 : 0]);
            check(Matches(part.Drawing, expected), "undeclared legacy lamp colors remain compatible");
        }
        // 以前の任意属性は互換経路として維持する。標準素材には不要。
        var explicitXml = XDocument.Load(path);
        explicitXml.Root!.Add(new XElement(Palette + "palette", new XElement(Palette + "color",
            new XAttribute("code", "R"), new XAttribute("unlit", "#123456"), new XAttribute("lit", "#ABCDEF"))));
        explicitXml.Descendants().First(e => (string)e.Attribute("id") == "demo-single-lamp").SetAttributeValue("data-button-color", "R");
        string explicitPath = Path.Combine(output, "legacy-attribute.svg");
        explicitXml.Save(explicitPath);
        var explicitDocument = new SvgPanelLoader().Load(explicitPath);
        var explicitLayer = explicitDocument.Layers.Single(p => p.Label == "DEMO_ILLUMINATED_SINGLE");
        foreach (bool lit in new[] { true, false, true, false })
        {
            explicitDocument.SetButtonLamp(explicitLayer, "ButtonLamp", lit);
            check(Matches(explicitDocument.GetOperations(explicitLayer).Single(p => p.Label == "ButtonLamp").Drawing,
                (Color)ColorConverter.ConvertFromString(lit ? "#ABCDEF" : "#123456")), "optional legacy attribute preserves explicit palette behavior");
        }
        DefaultFillChecks.Run(path, output, check);
        ColorFallbackChecks.Run(path, output, check);

    }

    private static bool Matches(Drawing drawing, Color expected)
    {
        var fills = Fills(drawing).ToArray();
        return fills.Length > 0 && fills.All(color => color == expected) && Strokes(drawing).All(brush => brush.Color == expected);
    }

    internal static IEnumerable<SolidColorBrush> Strokes(Drawing drawing)
    {
        if (drawing is GeometryDrawing geometry && geometry.Pen?.Brush is SolidColorBrush brush) yield return brush;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
            foreach (var childBrush in Strokes(child)) yield return childBrush;
    }

    internal static IEnumerable<Color> Fills(Drawing drawing)
    {
        if (drawing is GeometryDrawing geometry && geometry.Brush is SolidColorBrush brush) yield return brush.Color;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
            foreach (var color in Fills(child)) yield return color;
    }
}
