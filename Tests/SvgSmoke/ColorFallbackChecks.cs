using System.IO;
using System.Windows.Media;
using System.Xml.Linq;
using Tatehama_Interlocking_Panel.Svg;

internal static class ColorFallbackChecks
{
    internal static void Run(string path, string output, Action<bool, string> check)
    {
        XNamespace ink = "http://www.inkscape.org/namespaces/inkscape";
        XNamespace palette = "urn:traincrew:illuminated-button-palette";
        var defaults = new Dictionary<string, string[]> {
            ["ButtonLamp"] = new[] { "#8B8055", "#FFE68A" },
            ["ButtonUpperLamp"] = new[] { "#455841", "#B9F27A" },
            ["ButtonLowerLamp"] = new[] { "#C4BEB4", "#FFF4CC" }
        };
        foreach (string error in new[] { "unknown", "invalid", "missing", "none", "legacy-unknown", "legacy-missing", "legacy-invalid", "legacy-duplicate" })
        {
            var xml = XDocument.Load(path);
            foreach (string label in defaults.Keys.Append("Both"))
            {
                string kind = label == "ButtonLamp" ? "SINGLE" : "SPLIT";
                var original = xml.Descendants().Single(e => (string)e.Attribute(ink + "label") == "DEMO_ILLUMINATED_" + kind);
                var clone = new XElement(original);
                clone.SetAttributeValue(ink + "label", "FALLBACK_" + label);
                foreach (var id in clone.DescendantsAndSelf().Attributes("id")) id.Value += "-fallback-" + label;
                // 正常な側にはRを指定し、機器既定へ巻き込まれないことを確認する。
                foreach (var lamp in clone.Descendants().Where(e => SvgPanelDocument.ButtonLampLabels.Contains((string)e.Attribute(ink + "label"))))
                    lamp.SetAttributeValue("fill", "#6D3D3B");
                foreach (var target in clone.Descendants().Where(e => label == "Both"
                    ? SvgPanelDocument.ButtonLampLabels.Contains((string)e.Attribute(ink + "label"))
                    : (string)e.Attribute(ink + "label") == label))
                {
                    target.SetAttributeValue("fill", error == "none" ? "none" : error == "invalid" ? "not-a-color" : "#123456");
                    if (error == "missing") target.Attribute("fill")!.Remove();
                    if (error.StartsWith("legacy-")) target.SetAttributeValue("data-button-color", error == "legacy-unknown" ? "UNKNOWN" : "R");
                }
                original.Parent!.Add(clone);
            }
            if (error is "legacy-invalid" or "legacy-duplicate")
            {
                var color = new XElement(palette + "color", new XAttribute("code", "R"),
                    new XAttribute("unlit", error == "legacy-invalid" ? "invalid" : "#123456"), new XAttribute("lit", "#ABCDEF"));
                var metadata = new XElement(palette + "palette", color);
                if (error == "legacy-duplicate") metadata.Add(new XElement(color));
                xml.Root!.Add(metadata);
            }
            string fixture = Path.Combine(output, "fallback-" + error + ".svg");
            xml.Save(fixture);
            var document = new SvgPanelLoader().Load(fixture);
            foreach (string label in defaults.Keys.Append("Both"))
            {
                var layer = document.Layers.Single(p => p.Label == "FALLBACK_" + label);
                void Verify(bool lit)
                {
                    foreach (var lamp in document.GetOperations(layer).Where(p => SvgPanelDocument.ButtonLampLabels.Contains(p.Label)))
                    {
                        string expected = label == "Both" || lamp.Label == label ? defaults[lamp.Label][lit ? 1 : 0] : (lit ? "#FF8D84" : "#6D3D3B");
                        var colors = ButtonPaletteChecks.Fills(lamp.Drawing).ToArray();
                        check(colors.Length > 0 && colors.All(c => c == (Color)ColorConverter.ConvertFromString(expected)), error + ": only the invalid lamp uses its device default");
                        check(ButtonPaletteChecks.Strokes(lamp.Drawing).All(b => b.Color == (Color)ColorConverter.ConvertFromString(expected)), error + ": lamp stroke follows the fallback or valid fill");
                    }
                }
                Verify(false);
                foreach (bool lit in new[] { true, false })
                {
                    foreach (var lamp in document.GetOperations(layer).Where(p => SvgPanelDocument.ButtonLampLabels.Contains(p.Label))) document.SetButtonLamp(layer, lamp.Label, lit);
                    document.SetButtonPressed(layer, true);
                    Verify(lit);
                    document.SetButtonPressed(layer, false);
                    Verify(lit);
                }
            }
        }
        var invalid = XDocument.Load(path);
        invalid.Root!.Add(new XElement(invalid.Descendants().Single(e => (string)e.Attribute("id") == "demo-single-lamp")));
        string duplicate = Path.Combine(output, "invalid-structure.svg");
        invalid.Save(duplicate);
        bool rejected = false;
        try { new SvgPanelLoader().Load(duplicate); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "color fallback does not hide duplicate SVG IDs");
    }
}
