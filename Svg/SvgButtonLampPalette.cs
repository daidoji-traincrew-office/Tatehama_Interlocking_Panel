using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using System.Xml.Linq;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>旧SVGの独自属性を読み込む互換用パレット。新規素材は初期の塗り色で指定する。</summary>
    internal static class SvgButtonLampPalette
    {
        private static readonly XNamespace PaletteNamespace = "urn:traincrew:illuminated-button-palette";
        private static readonly string[] Codes = { "PW", "R", "G", "Y" };

        internal static Dictionary<string, Brush[]> Read(XDocument xml)
        {
            var result = new Dictionary<string, Brush[]>(StringComparer.Ordinal);
            foreach (var palette in xml.Descendants(PaletteNamespace + "palette"))
            foreach (var color in palette.Elements(PaletteNamespace + "color"))
            {
                string code = (string)color.Attribute("code");
                if (!Codes.Contains(code, StringComparer.Ordinal)) continue;
                if (result.ContainsKey(code)) { result[code] = null; continue; }
                var brushes = new[] { ReadBrush((string)color.Attribute("unlit")), ReadBrush((string)color.Attribute("lit")) };
                result.Add(code, brushes.All(brush => brush != null) ? brushes : null);
            }
            return result;
        }

        internal static Brush[] Resolve(XElement element, string label, Dictionary<string, Brush[]> palette)
        {
            if (!SvgPanelDocument.ButtonLampLabels.Contains(label, StringComparer.Ordinal)) return null;
            string code = (string)element.Attribute("data-button-color");
            if (code == null) return null; // 属性なしは初期の塗り色で判定する。
            if (palette.TryGetValue(code, out var brushes) && brushes != null) return brushes;
            // 色の異常だけを機器既定へ戻す。XMLの構文や構造の検査はローダーに委ねる。
            return label switch {
                "ButtonLamp" => new[] { ReadBrush("#B6A438"), ReadBrush("#FFE451") },
                "ButtonUpperLamp" => new[] { ReadBrush("#4f995a"), ReadBrush("#87ED70") },
                _ => new[] { ReadBrush("#C4BEB4"), ReadBrush("#FFF4CC") }
            };
        }

        private static Brush ReadBrush(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#' ||
                !uint.TryParse(value.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
                return null;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }
    }
}
