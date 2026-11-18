using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using SharpVectors.Dom.Svg;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>対応するSVGフィルターの定義とローカル座標情報。</summary>
    internal sealed class SvgFilterDefinition
    {
        internal XElement Element;
        internal Matrix LocalTransform;
        internal Matrix InitialGroupTransform;
        internal Size Viewport;
        internal bool Linear;
        private static readonly HashSet<string> Supported = new HashSet<string> { "feGaussianBlur", "feOffset", "feFlood", "feComposite", "feMerge" };

        /// <summary>CSSを解決し、未対応の表現をログへ記録してフィルターを作る。</summary>
        internal static Dictionary<Drawing, SvgFilterDefinition> Read(XDocument xml, IReadOnlyList<SvgPart> parts, SharpVectors.Renderers.Wpf.WpfDrawingDocument document, List<string> messages)
        {
            var result = new Dictionary<Drawing, SvgFilterDefinition>();
            var definitions = xml.Descendants().Where(e => e.Name.LocalName == "filter").ToDictionary(e => (string)e.Attribute("id"));
            var view = Values((string)xml.Root.Attribute("viewBox"));
            var viewport = view.Length == 4 ? new Size(Math.Max(0, view[2]), Math.Max(0, view[3])) : new Size(Number((string)xml.Root.Attribute("width"), 300), Number((string)xml.Root.Attribute("height"), 150));
            foreach (var part in parts.Where(p => p.Drawing != null))
            {
                if (!(document.GetSvgById(part.InternalId) is SvgStyleableElement style)) continue;
                string reference = style.GetPropertyValue("filter");
                var match = Regex.Match(reference ?? "", @"url\(\s*['"" ]*#([^)'""\s]+)");
                if (!match.Success)
                {
                    if (!string.IsNullOrWhiteSpace(reference) && reference != "none")
                        messages.Add($"未対応filter参照 [{part.Id}] {reference}。このfilterを省略。");
                    continue;
                }
                if (!definitions.TryGetValue(match.Groups[1].Value, out var definition))
                {
                    messages.Add($"filter参照を解決できません [{part.Id}] {reference}");
                    continue;
                }
                var resolved = new XElement(definition);
                bool supported = true;
                if (definition.Attributes().Any(a => a.Name.LocalName == "href" || a.Name.LocalName == "filterRes"))
                {
                    messages.Add($"filterのhref/filterResは未対応 [{(string)definition.Attribute("id")}]。このfilterを省略。");
                    continue;
                }
                foreach (var primitive in resolved.Elements())
                {
                    if (primitive.DescendantsAndSelf().Attributes().Any(a => (a.Name.LocalName == "in" || a.Name.LocalName == "in2") && new[] { "BackgroundImage", "BackgroundAlpha", "FillPaint", "StrokePaint" }.Contains(a.Value)))
                    {
                        messages.Add($"未対応filter入力 [{(string)definition.Attribute("id")}] {primitive.Name.LocalName}。このfilterを省略。");
                        supported = false;
                    }
                    if (!Supported.Contains(primitive.Name.LocalName))
                    {
                        messages.Add($"未対応filterプリミティブ [{(string)definition.Attribute("id")}] {primitive.Name.LocalName}。このfilterを省略。");
                        supported = false;
                    }
                    string operation = (string)primitive.Attribute("operator") ?? "over";
                    string edge = (string)primitive.Attribute("edgeMode") ?? "none";
                    if ((primitive.Name.LocalName == "feComposite" && !new[] { "over", "in", "out", "atop", "xor", "arithmetic" }.Contains(operation)) || (primitive.Name.LocalName == "feGaussianBlur" && edge != "none"))
                    {
                        messages.Add($"未対応filter属性 [{(string)definition.Attribute("id")}] {primitive.Name.LocalName} operator={operation}, edgeMode={edge}。このfilterを省略。");
                        supported = false;
                    }
                    if (document.GetSvgById((string)primitive.Attribute("id")) is SvgStyleableElement primitiveStyle)
                        foreach (string property in new[] { "flood-color", "flood-opacity", "color-interpolation-filters" })
                        {
                            string value = primitiveStyle.GetPropertyValue(property);
                            if (!string.IsNullOrWhiteSpace(value)) primitive.SetAttributeValue(property, value);
                        }
                }
                if (!supported) continue;
                Matrix local = Matrix.Identity;
                if (style is SvgTransformableElement transformable)
                {
                    var matrix = transformable.Transform.AnimVal.Consolidate().Matrix;
                    local = new Matrix(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
                }
                if (!local.HasInverse)
                {
                    messages.Add($"filterの変換行列が特異なため省略 [{part.Id}]");
                    continue;
                }
                if (!part.InitialTransform.HasInverse)
                {
                    messages.Add($"filterの初期Drawing行列が特異なため省略 [{part.Id}]");
                    continue;
                }
                string interpolation = (document.GetSvgById((string)definition.Attribute("id")) as SvgStyleableElement)?.GetPropertyValue("color-interpolation-filters");
                result[part.Drawing] = new SvgFilterDefinition { Element = resolved, LocalTransform = local, InitialGroupTransform = part.InitialTransform, Viewport = viewport, Linear = interpolation != "sRGB" };
            }
            return result;
        }

        /// <summary>対象の幾何境界からfilter領域をローカル座標で計算する。</summary>
        internal Rect Region(Rect box)
        {
            bool units = (string)Element.Attribute("filterUnits") != "userSpaceOnUse";
            return Region(Element, box, units);
        }

        /// <summary>primitiveの明示領域を求め、省略された属性はfilter領域を使う。</summary>
        internal Rect PrimitiveRegion(XElement primitive, Rect box, Rect fallback)
        {
            if (!new[] { "x", "y", "width", "height" }.Any(a => primitive.Attribute(a) != null)) return fallback;
            bool units = (string)Element.Attribute("primitiveUnits") == "objectBoundingBox";
            double x = primitive.Attribute("x") == null ? fallback.X : Coordinate((string)primitive.Attribute("x"), box.X, box.Width, Viewport.Width, units);
            double y = primitive.Attribute("y") == null ? fallback.Y : Coordinate((string)primitive.Attribute("y"), box.Y, box.Height, Viewport.Height, units);
            double width = primitive.Attribute("width") == null ? fallback.Width : Distance((string)primitive.Attribute("width"), box.Width, Viewport.Width, units);
            double height = primitive.Attribute("height") == null ? fallback.Height : Distance((string)primitive.Attribute("height"), box.Height, Viewport.Height, units);
            return width <= 0 || height <= 0 ? Rect.Empty : new Rect(x, y, width, height);
        }

        /// <summary>属性値を領域へ変換する。</summary>
        private Rect Region(XElement element, Rect box, bool units)
        {
            double x = Coordinate((string)element.Attribute("x") ?? "-10%", box.X, box.Width, Viewport.Width, units);
            double y = Coordinate((string)element.Attribute("y") ?? "-10%", box.Y, box.Height, Viewport.Height, units);
            double width = Distance((string)element.Attribute("width") ?? "120%", box.Width, Viewport.Width, units);
            double height = Distance((string)element.Attribute("height") ?? "120%", box.Height, Viewport.Height, units);
            return width <= 0 || height <= 0 ? Rect.Empty : new Rect(x, y, width, height);
        }

        /// <summary>primitiveUnitsに従って距離を変換する。</summary>
        internal double PrimitiveDistance(string value, Rect box, bool horizontal)
        {
            return Distance(value, horizontal ? box.Width : box.Height, horizontal ? Viewport.Width : Viewport.Height, (string)Element.Attribute("primitiveUnits") == "objectBoundingBox");
        }

        /// <summary>位置をuserSpaceOnUseまたはobjectBoundingBoxへ変換する。</summary>
        private static double Coordinate(string value, double start, double size, double viewport, bool units) => (units ? start : 0) + Distance(value, size, viewport, units);

        /// <summary>数値と百分率を指定した軸の長さへ変換する。</summary>
        private static double Distance(string value, double size, double viewport, bool units)
        {
            if (value == null) return 0;
            if (value.TrimEnd().EndsWith("%", StringComparison.Ordinal)) return Number(value.Trim().TrimEnd('%')) * (units ? size : viewport) / 100;
            return Number(value) * (units ? size : 1);
        }

        /// <summary>SVG数値列を解析する。</summary>
        internal static double[] Values(string text) => Regex.Matches(text ?? "", @"[+-]?(?:\d*\.\d+|\d+\.?\d*)(?:[eE][+-]?\d+)?").Cast<Match>().Select(m => Number(m.Value)).ToArray();

        /// <summary>有限のSVG数値だけを返す。</summary>
        internal static double Number(string text, double fallback = 0) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    }
}
