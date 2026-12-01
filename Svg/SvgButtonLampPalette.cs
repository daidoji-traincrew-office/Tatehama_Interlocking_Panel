using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Xml.Linq;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>点灯式ボタン専用のSVGパレット。部位と色記号は独立して扱う。</summary>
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
                if (!Codes.Contains(code, StringComparer.Ordinal) || result.ContainsKey(code))
                    throw new InvalidDataException($"点灯式ボタンの色記号が未対応または重複しています: {code}");
                result.Add(code, new[] { ReadBrush((string)color.Attribute("unlit")), ReadBrush((string)color.Attribute("lit")) });
            }
            return result;
        }

        internal static Brush[] Resolve(XElement element, string label, Dictionary<string, Brush[]> palette)
        {
            if (!SvgPanelDocument.ButtonLampLabels.Contains(label, StringComparer.Ordinal)) return null;
            string code = (string)element.Attribute("data-button-color");
            if (code == null) return null; // 未宣言の旧SVGは従来の部位別配色を保持する。
            if (!palette.TryGetValue(code, out var brushes))
                throw new InvalidDataException($"点灯式ボタンのパレットに色記号がありません: {code}");
            return brushes;
        }

        private static Brush ReadBrush(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#' ||
                !uint.TryParse(value.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
                throw new InvalidDataException("点灯式ボタンの色は#RRGGBBで指定してください。");
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }
    }
}
