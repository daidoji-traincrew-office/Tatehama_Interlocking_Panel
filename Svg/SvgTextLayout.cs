using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Media;
using SharpVectors.Converters;
using SharpVectors.Renderers.Texts;
using SharpVectors.Dom.Svg;
using SharpVectors.Dom.Css;
using SharpVectors.Renderers.Wpf;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SharpVectorsが探索しない入れ子tspanを、描画専用の連続した文字列へ展開する。</summary>
    internal static class SvgTextLayout
    {
        private static readonly string[] StyleProperties = {
            "font-family", "font-size", "font-weight", "font-style", "font-stretch", "font-variant",
            "text-anchor", "text-decoration", "letter-spacing", "word-spacing", "direction", "writing-mode",
            "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-linejoin",
            "stroke-linecap", "stroke-dasharray", "stroke-dashoffset", "visibility", "baseline-shift"
        };
        private static readonly string[] Positions = { "x", "y", "dx", "dy", "rotate" };

        /// <summary>入れ子tspanのために、描画前の計算済みスタイル取得が必要か返す。</summary>
        public static bool IsRequired(XDocument source)
        {
            return source.Descendants().Any(e => e.Name.LocalName == "tspan" && e.Parent?.Name.LocalName == "tspan");
        }

        /// <summary>状態管理用XMLを保持し、文字のスタイルと行ごとの基準位置を展開した描画用コピーを返す。</summary>
        public static XDocument CreateRenderingDocument(XDocument source, WpfDrawingDocument styledDocument, IList<string> messages, WpfDrawingSettings drawingSettings = null)
        {
            var rendering = new XDocument(source);
            var endAnchoredLines = new List<XElement>();
            foreach (var text in rendering.Descendants().Where(e => e.Name.LocalName == "text" && e.Descendants().Any(s => s.Name.LocalName == "tspan" && s.Parent?.Name.LocalName == "tspan")).ToList())
            {
                var runs = new List<XElement>();
                AppendRuns(text, styledDocument, runs);
                if (text.Descendants().Any(e => e.Name.LocalName == "tspan" && Opacity(e, styledDocument) < 1))
                    messages.Add($"入れ子文字の半透明は文字列ごとに描画するため、文字が重なる箇所で透過結果に差が生じる場合があります [{(string)text.Attribute("id")}]");
                // 一文字ずつの座標配列はライブラリの配置処理を維持する。
                if (runs.Any(r => Positions.Take(2).Any(p => r.Attribute(p) != null && !IsScalar((string)r.Attribute(p))) ||
                    (r.Attribute("x") == null) != (r.Attribute("y") == null)) ||
                    Positions.Take(2).Any(p => text.Attribute(p) != null && !IsScalar((string)text.Attribute(p))))
                {
                    messages.Add($"入れ子文字の座標配列・片軸絶対座標は未対応 [{(string)text.Attribute("id")}]");
                    continue;
                }
                var group = new XElement(text.Name.Namespace + "g", text.Attributes());
                XElement line = null;
                foreach (var run in runs)
                {
                    if (line == null || run.Attribute("x") != null)
                    {
                        line = new XElement(text.Name, new XAttribute("style", ComputedStyle(text, styledDocument)));
                        foreach (var position in Positions.Take(2))
                            line.SetAttributeValue(position, (string)run.Attribute(position) ?? (string)text.Attribute(position) ?? "0");
                        foreach (var position in Positions.Skip(2))
                            if (text.Attribute(position) != null && (group.Elements().Count() == 0 || position == "rotate"))
                                line.SetAttributeValue(position, (string)text.Attribute(position));
                        group.Add(line);
                    }
                    run.Attribute("x")?.Remove();
                    run.Attribute("y")?.Remove();
                    line.Add(run);
                }
                foreach (var chunk in group.Elements())
                {
                    var first = chunk.Elements().First();
                    if (!((string)first.Attribute("style")).Split(';').Any(p => p.Trim() == "text-anchor:end!important")) continue;
                    chunk.SetAttributeValue("style", (string)chunk.Attribute("style") + ";text-anchor:start!important");
                    foreach (var run in chunk.Elements())
                        run.SetAttributeValue("style", (string)run.Attribute("style") + ";text-anchor:start!important");
                    endAnchoredLines.Add(chunk);
                }
                text.ReplaceWith(group);
            }
            AlignLineEnds(rendering, endAnchoredLines, drawingSettings ?? new WpfDrawingSettings { TextAsGeometry = true });
            return rendering;
        }

        /// <summary>右寄せの行全体を、実際のフォントによる文字送り分だけ左へ配置する。</summary>
        private static void AlignLineEnds(XDocument rendering, List<XElement> lines, WpfDrawingSettings settings)
        {
            if (lines.Count == 0) return;
            var identified = lines.SelectMany(line => line.DescendantsAndSelf()).ToList();
            foreach (var element in identified)
                element.SetAttributeValue("id", "text-layout-" + Guid.NewGuid().ToString("N"));
            var reader = new FileSvgReader(settings);
            using (var input = rendering.CreateReader()) reader.Read(input);
            var context = new WpfDrawingContext(false, settings);
            foreach (var line in lines)
            {
                var text = (SvgTextElement)reader.DrawingDocument.GetSvgById((string)line.Attribute("id"));
                using (var renderer = new WpfHorzTextRenderer(text, new WpfTextRendering(text)))
                using (var drawing = new DrawingGroup().Open())
                {
                    renderer.Initialize(drawing, context);
                    var position = new Point();
                    double initialOffset = 0;
                    foreach (var run in line.Elements())
                    {
                        var span = (SvgTSpanElement)reader.DrawingDocument.GetSvgById((string)run.Attribute("id"));
                        var placement = WpfTextPlacement.Create(span, position);
                        position = placement.Location;
                        if (run == line.Elements().First()) initialOffset = position.X;
                        string value = string.IsNullOrWhiteSpace(run.Value) ? run.Value : WpfTextRenderer.GetText(span, span.FirstChild).Trim();
                        placement.UpdatePositions(value);
                        renderer.RenderText(span, ref position, value, placement.Rotation, placement.HasPositions ? placement : null);
                    }
                    double x = text.X.BaseVal.GetItem(0).Value;
                    line.SetAttributeValue("x", (x - position.X + initialOffset).ToString("R", CultureInfo.InvariantCulture));
                }
            }
            foreach (var element in identified) element.Attribute("id").Remove();
        }

        /// <summary>各文字列の継承済み書式を固定し、祖先の配置指定を先頭文字列だけへ引き継ぐ。</summary>
        private static void AppendRuns(XElement element, WpfDrawingDocument document, List<XElement> runs)
        {
            var styled = document.GetSvgById((string)element.Attribute("id")) as SvgStyleableElement;
            if (styled?.GetPropertyValue("display") == "none") return;
            int first = runs.Count;
            foreach (var node in element.Nodes())
            {
                if (node is XText value)
                    runs.Add(new XElement(element.Name.Namespace + "tspan", new XAttribute("style", ComputedStyle(element, document)), value.Value));
                else if (node is XElement child && child.Name.LocalName == "tspan")
                    AppendRuns(child, document, runs);
            }
            if (first == runs.Count || element.Name.LocalName == "text") return;
            foreach (var position in Positions)
                if (element.Attribute(position) != null && runs[first].Attribute(position) == null)
                    runs[first].SetAttributeValue(position, (string)element.Attribute(position));
        }

        /// <summary>元の階層で解決したCSSを使い、平坦化後もサイズ・太さ・色などを維持する。</summary>
        private static string ComputedStyle(XElement element, WpfDrawingDocument document)
        {
            var styled = document.GetSvgById((string)element.Attribute("id")) as SvgStyleableElement;
            if (styled == null) return (string)element.Attribute("style") ?? "";
            return string.Join(";", StyleProperties.Select(p => new { Property = p, Value = StyleValue(p, styled, element, document) })
                .Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Property + ":" + p.Value + "!important"));
        }

        /// <summary>相対値を元階層で確定し、文字部分ごとの透過率を維持する。</summary>
        private static string StyleValue(string property, SvgStyleableElement styled, XElement element, WpfDrawingDocument document)
        {
            if (property == "font-size") return FontSize(styled).ToString("R", CultureInfo.InvariantCulture) + "px";
            if (property == "font-weight") return FontWeight(styled).ToString(CultureInfo.InvariantCulture);
            if (property == "fill-opacity" || property == "stroke-opacity")
            {
                double value = double.TryParse(styled.GetPropertyValue(property), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 1;
                foreach (var span in element.AncestorsAndSelf().TakeWhile(e => e.Name.LocalName == "tspan"))
                    value *= Opacity(span, document);
                return value.ToString("R", CultureInfo.InvariantCulture);
            }
            return styled.GetPropertyValue(property);
        }

        /// <summary>文字部分の非継承opacityを取得する。</summary>
        private static double Opacity(XElement element, WpfDrawingDocument document)
        {
            var styled = document.GetSvgById((string)element.Attribute("id")) as SvgStyleableElement;
            return double.TryParse(styled?.GetPropertyValue("opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? Math.Clamp(value, 0, 1) : 1;
        }

        /// <summary>親の太さを基準にbolder/lighterを標準の数値へ解決する。</summary>
        private static int FontWeight(SvgStyleableElement element)
        {
            var style = element.GetComputedStyle("");
            string value = style.GetPropertyValue("font-weight");
            if (int.TryParse(value, out int weight)) return weight;
            if (value == "normal") return 400;
            if (value == "bold") return 700;
            int parent = element.ParentNode is SvgStyleableElement ancestor ? FontWeight(ancestor) : 400;
            if (!IsDeclared(style, "font-weight") || element.Style.GetPropertyValue("font-weight") == "inherit") return parent;
            if (value == "bolder") return parent < 350 ? 400 : parent < 550 ? 700 : 900;
            if (value == "lighter") return parent < 550 ? 100 : parent < 750 ? 400 : 700;
            return parent;
        }

        /// <summary>計算済みCSSで対象要素自身に指定されたプロパティか判定する。</summary>
        private static bool IsDeclared(ICssStyleDeclaration style, string property)
        {
            for (ulong i = 0; i < style.Length; i++)
                if (style[i] == property) return true;
            return false;
        }

        /// <summary>相対フォントサイズを元の親子関係でピクセルへ解決する。</summary>
        private static double FontSize(SvgStyleableElement element)
        {
            var style = element.GetComputedStyle("");
            var value = style.GetPropertyCssValue("font-size") as ICssPrimitiveValue;
            if (value == null) return 16;
            if (value.PrimitiveType != CssPrimitiveType.Percentage) return value.GetFloatValue(CssPrimitiveType.Px);
            bool declared = IsDeclared(style, "font-size") && element.Style.GetPropertyValue("font-size") != "inherit";
            double parent = element.ParentNode is SvgStyleableElement ancestor ? FontSize(ancestor) : 16;
            return declared ? parent * value.GetFloatValue(CssPrimitiveType.Percentage) / 100 : parent;
        }

        /// <summary>絶対座標が単一のSVG長さであるか判定する。</summary>
        private static bool IsScalar(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Trim().IndexOfAny(new[] { ' ', ',', '\t', '\r', '\n' }) < 0;
        }
    }
}
