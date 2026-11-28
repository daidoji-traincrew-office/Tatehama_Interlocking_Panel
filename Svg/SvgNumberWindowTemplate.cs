using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>編集可能な外部SVGを列番窓へ取り込む。</summary>
    internal static class SvgNumberWindowTemplate
    {
        private static readonly XNamespace Inkscape = "http://www.inkscape.org/namespaces/inkscape";

        /// <summary>元の窓の座標と変換を保ち、部品SVGの描画を配置する。</summary>
        internal static void Apply(XDocument document, string path, List<string> messages)
        {
            var windows = document.Descendants().Where(e => (string)e.Attribute(Inkscape + "label") == "NumberWindow").ToList();
            var dots = document.Descendants().Where(IsDot).ToList();
            if (dots.Count > 0 && windows.Count <= 1 && dots.All(dot => !dot.Ancestors().Any(windows.Contains)))
            {
                // 部品SVGではドットが背景グループの兄弟なので、全体を操作単位へまとめる。
                foreach (var element in document.Descendants())
                {
                    element.Attribute(Inkscape + "groupmode")?.Remove();
                    if ((string)element.Attribute(Inkscape + "label") == "NumberWindow") element.Attribute(Inkscape + "label")?.Remove();
                }
                var wrapper = new XElement(document.Root.Name.Namespace + "g", new XAttribute(Inkscape + "label", "NumberWindow"));
                // defsやstyle、編集用メタデータはSVGルート直下に保つ。
                var nodes = document.Root.Elements().Where(e => e.Name.Namespace == document.Root.Name.Namespace &&
                    e.Name.LocalName != "defs" && e.Name.LocalName != "style" && e.Name.LocalName != "title" &&
                    e.Name.LocalName != "desc" && e.Name.LocalName != "metadata").ToList();
                foreach (var node in nodes) node.Remove();
                wrapper.Add(nodes);
                document.Root.Add(wrapper);
                return;
            }
            windows = windows.Where(window => !window.Descendants().Any(IsDot)).ToList();
            if (windows.Count == 0) return;
            string templatePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "NumberWindow.svg");
            if (!File.Exists(templatePath)) templatePath = Path.Combine(AppContext.BaseDirectory, "新連動盤", "NumberWindow.svg");
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            XDocument template;
            using (var input = XmlReader.Create(templatePath, settings)) template = XDocument.Load(input);
            if (template.Root == null || template.Root.Name.LocalName != "svg" || template.Root.Attribute("viewBox") == null)
                throw new InvalidDataException("NumberWindow.svgのsvg要素とviewBoxを確認してください。");
            SvgPanelLoader.RemoveTemplateLayers(template);
            var usedIds = document.Root.DescendantsAndSelf().Attributes("id").Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
            int sequence = 0;
            foreach (var window in windows)
            {
                // 既存SVGの背景矩形をローカル配置枠として使用する。
                var frame = window.Elements().FirstOrDefault(e => e.Name.LocalName == "rect");
                if (frame == null || frame.Attribute("transform") != null || !Positive(frame, "width") || !Positive(frame, "height"))
                    throw new InvalidDataException($"NumberWindowの配置用矩形を確認してください [{(string)window.Attribute("id")}]");
                var instance = new XElement(template.Root);
                var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var id in instance.DescendantsAndSelf().Attributes("id"))
                {
                    string replacement;
                    do { replacement = "number_window_" + ++sequence; } while (!usedIds.Add(replacement));
                    if (!replacements.TryAdd(id.Value, replacement)) throw new InvalidDataException("NumberWindow.svg内のIDが重複しています。");
                    id.Value = replacement;
                }
                foreach (var element in instance.DescendantsAndSelf())
                {
                    element.Attribute(Inkscape + "groupmode")?.Remove();
                    if ((string)element.Attribute(Inkscape + "label") == "NumberWindow") element.Attribute(Inkscape + "label")?.Remove();
                    foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "id").ToList())
                    {
                        attribute.Value = Regex.Replace(attribute.Value, @"url\(\s*(['""']?)#([^)'""\s]+)\1\s*\)", match =>
                            replacements.TryGetValue(match.Groups[2].Value, out var replacement) ? "url(#" + replacement + ")" : match.Value);
                        if (attribute.Name.LocalName == "href" && attribute.Value.StartsWith("#", StringComparison.Ordinal) && replacements.TryGetValue(attribute.Value.Substring(1), out var target))
                            attribute.Value = "#" + target;
                    }
                }
                instance.SetAttributeValue("x", (string)frame.Attribute("x") ?? "0");
                instance.SetAttributeValue("y", (string)frame.Attribute("y") ?? "0");
                instance.SetAttributeValue("width", (string)frame.Attribute("width"));
                instance.SetAttributeValue("height", (string)frame.Attribute("height"));
                window.ReplaceNodes(instance);
            }
            messages.Add($"NumberWindow部品を配置 ×{windows.Count} [{templatePath}]");
        }

        /// <summary>編集用のドットラベルを判定する。</summary>
        private static bool IsDot(XElement element) =>
            Regex.IsMatch((string)element.Attribute(Inkscape + "label") ?? "", @"^Dot_[0-7]_[0-6]_[0-4]$");

        /// <summary>配置枠の幅と高さが有効なSVG数値か確認する。</summary>
        private static bool Positive(XElement element, string attribute) =>
            double.TryParse((string)element.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0;
    }
}
