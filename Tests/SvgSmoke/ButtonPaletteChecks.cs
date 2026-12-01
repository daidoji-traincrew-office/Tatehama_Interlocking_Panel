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
        var colors = xml.Descendants(Palette + "color").ToDictionary(e => (string)e.Attribute("code")!);
        check(colors.Keys.Order().SequenceEqual(Codes.Order()), "SVG palette contains four color codes");
        foreach (string code in Codes)
        foreach (string state in new[] { "unlit", "lit" })
        {
            var swatch = xml.Descendants().Single(e => (string)e.Attribute("id") == $"demo-palette-{code}-{state}");
            check((string)swatch.Attribute("fill") == (string)colors[code].Attribute(state), "eight visible swatches match the declared palette");
        }
        var source = new SvgPanelLoader().Load(path);
        foreach (int height in new[] { 18, 22 })
        {
            string id = $"demo-single-18_{height}-frame";
            var frame = xml.Descendants().Single(e => (string)e.Attribute("id") == id);
            check((string)frame.Attribute("width") == "18" && (string)frame.Attribute("height") == height.ToString(), "18 x 18/22 SVG dimensions survive template insertion");
            var drawing = (GeometryDrawing)source.Parts.Single(p => p.Id == id).Drawing;
            check(drawing.Geometry.Bounds.Width == 18 && drawing.Geometry.Bounds.Height == height, "WPF preserves both frame dimensions");
        }
        // 同じ部位に4種類の色を宣言する。初期fillは同一色にし、読み込み時の見た目による判定を防ぐ。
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
                element.SetAttributeValue("data-button-color", code);
                element.SetAttributeValue("fill", "#123456");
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
                    var expected = (Color)ColorConverter.ConvertFromString((string)colors[code].Attribute(lit ? "lit" : "unlit")!);
                    var part = document.GetOperations(layer).Single(p => p.Label == label);
                    check(Matches(part.Drawing, expected), "same-part lamps follow each SVG declaration after load/reload and toggle");
                    document.SetButtonPressed(layer, false);
                    check(Matches(part.Drawing, expected), "release preserves the declared lamp color");
                }
            }
            XDocument.Load(matrix).Save(matrix); // XML保存後の再読み込みでも同じ宣言を使う。
        }
        // 属性がない従来素材では、上R・下G・単灯Yの既存動作を保持する。
        var legacyXml = XDocument.Load(path);
        foreach (var a in legacyXml.Descendants().Attributes("data-button-color").ToList()) a.Remove();
        foreach (var p in legacyXml.Descendants(Palette + "palette").ToList()) p.Remove();
        string legacyPath = Path.Combine(output, "legacy-colors.svg");
        legacyXml.Save(legacyPath);
        var legacy = new SvgPanelLoader().Load(legacyPath);
        foreach (var pair in new[] { ("ButtonLamp", "Y", "SINGLE"), ("ButtonUpperLamp", "R", "SPLIT"), ("ButtonLowerLamp", "G", "SPLIT") })
        foreach (bool lit in new[] { true, false })
        {
            var layer = legacy.Layers.Single(p => p.Label == "DEMO_ILLUMINATED_" + pair.Item3);
            legacy.SetButtonLamp(layer, pair.Item1, lit);
            var part = legacy.GetOperations(layer).Single(p => p.Label == pair.Item1);
            var expected = (Color)ColorConverter.ConvertFromString((string)colors[pair.Item2].Attribute(lit ? "lit" : "unlit")!);
            check(Matches(part.Drawing, expected), "undeclared legacy lamp colors remain compatible");
        }
        // 未定義の色を部位の色に黙って置き換えない。
        var invalid = XDocument.Load(path);
        invalid.Descendants().Attributes("data-button-color").First().Value = "UNKNOWN";
        string invalidPath = Path.Combine(output, "invalid-color.svg");
        invalid.Save(invalidPath);
        bool rejected = false;
        try { new SvgPanelLoader().Load(invalidPath); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "unknown declared color is rejected");
    }

    private static bool Matches(Drawing drawing, Color expected)
    {
        var fills = Fills(drawing).ToArray();
        return fills.Length > 0 && fills.All(color => color == expected);
    }

    private static IEnumerable<Color> Fills(Drawing drawing)
    {
        if (drawing is GeometryDrawing geometry && geometry.Brush is SolidColorBrush brush) yield return brush.Color;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
            foreach (var color in Fills(child)) yield return color;
    }
}
