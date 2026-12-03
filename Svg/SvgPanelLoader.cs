using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using SharpVectors.Converters;
using SharpVectors.Dom.Svg;
using SharpVectors.Renderers.Wpf;
using SharpVectors.Runtime;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>Inkscapeの階層情報を保ったままSVGをベクターDrawingへ読み込む。</summary>
    public sealed class SvgPanelLoader
    {
        private static readonly SemaphoreSlim loadGate = new SemaphoreSlim(1, 1);
        private static readonly XNamespace Inkscape = "http://www.inkscape.org/namespaces/inkscape";


        /// <summary>ファイルを一度だけ解析し、独立して操作できるドキュメントを返す。</summary>
        public SvgPanelDocument Load(string path) => LoadCore(path, true);

        /// <summary>専用STAでSVGを解析し、UIへ渡せる凍結描画を返す。</summary>
        internal async Task<SvgPanelDocument> LoadFrozenAsync(string path, CancellationToken cancellationToken)
        {
            await loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            var completion = new TaskCompletionSource<SvgPanelDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var result = LoadCore(path, false);
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Drawing.Freeze();
                    completion.TrySetResult(result);
                }
                catch (OperationCanceledException) { completion.TrySetCanceled(cancellationToken); }
                catch (Exception exception) { completion.TrySetException(exception); }
                finally
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                    loadGate.Release();
                }
            }) { IsBackground = true, Name = "SVG読み込み" };
            try
            {
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch
            {
                loadGate.Release();
                throw;
            }
            // キャンセル後に完了した解析の例外も観測する。
            _ = completion.Task.ContinueWith(task => { _ = task.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>SVGと描画を解析し、同期読み込み時だけ操作状態を初期化する。</summary>
        private SvgPanelDocument LoadCore(string path, bool initialize)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            XDocument xml;
            using (var input = XmlReader.Create(path, settings)) xml = XDocument.Load(input);
            if (xml.Root == null || xml.Root.Name.LocalName != "svg") throw new InvalidDataException("SVGファイルではありません。");
            RemoveTemplateLayers(xml);
            var messages = new List<string>();
            var buttonPalette = SvgButtonLampPalette.Read(xml);
            SvgNumberWindowTemplate.Apply(xml, path, messages);
            // SharpVectorsのtext/tspan探索はSVG接頭辞に非対応。XNameを維持して既定名前空間へ揃える。
            if (xml.Root.Name.NamespaceName == "http://www.w3.org/2000/svg")
            {
                foreach (var declaration in xml.Root.DescendantsAndSelf().Attributes()
                    .Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns" && a.Value == xml.Root.Name.NamespaceName).ToList())
                    declaration.Remove();
                xml.Root.SetAttributeValue("xmlns", xml.Root.Name.NamespaceName);
            }
            foreach (var image in xml.Descendants().Where(e => e.Name.LocalName == "image").ToList())
            {
                messages.Add($"imageを除外 [{(string)image.Attribute("id") ?? "IDなし"}]");
                image.Remove();
            }
            var elements = xml.Root.DescendantsAndSelf().ToList();
            var originalIds = elements.ToDictionary(e => e, e => (string)e.Attribute("id"));
            var reservedIds = new HashSet<string>(originalIds.Values.Where(id => !string.IsNullOrEmpty(id)), StringComparer.Ordinal);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int generated = 0;
            foreach (var element in elements)
            {
                var id = (string)element.Attribute("id");
                if (string.IsNullOrEmpty(id))
                {
                    do { id = "svg_generated_" + ++generated; } while (!reservedIds.Add(id));
                    element.SetAttributeValue("id", id);
                }
                if (!ids.Add(id)) throw new InvalidDataException($"IDが重複しています [{id}]");
            }
            var originals = elements.ToDictionary(e => e, e => new { Style = (string)e.Attribute("style") ?? "", Display = (string)e.Attribute("display"), Visibility = (string)e.Attribute("visibility") });
            // WPF標準のパス解析で、閉じたパス以降の相対座標も維持する。
            var drawingSettings = new WpfDrawingSettings { IncludeRuntime = true, TextAsGeometry = true, OptimizePath = true, EnsureViewboxPosition = false };
            drawingSettings.Visitors.FontFamilyVisitor = new SvgFontFamilyVisitor(drawingSettings);
            var reader = new FileSvgReader(drawingSettings);
            var keys = elements.Where(e => Label(e) == "KeyLever_Key").ToList();
            var keyVisibility = new Dictionary<XElement, bool>();
            bool normalizeText = SvgTextLayout.IsRequired(xml);
            if (keys.Count > 0 || normalizeText)
            {
                // CSSのカスケードはライブラリへ任せ、制御用に書き換える前の状態を記録する。
                using (var input = xml.CreateReader()) reader.Read(input);
                foreach (var key in keys)
                {
                    var style = reader.DrawingDocument.GetSvgById((string)key.Attribute("id")) as SvgStyleableElement;
                    keyVisibility[key] = style == null || (style.GetPropertyValue("display") != "none" && style.GetPropertyValue("visibility") != "hidden" && style.GetPropertyValue("visibility") != "collapse");
                }
            }
            // 非表示のキーも初回読み込みで描画を作成し、以降はOpacityのみで切り替える。
            foreach (var key in keys)
            {
                key.SetAttributeValue("display", "inline");
                key.SetAttributeValue("visibility", "visible");
                key.SetAttributeValue("style", string.Join(";", originals[key].Style.Split(';').Where(s => !string.IsNullOrWhiteSpace(s) && !s.TrimStart().StartsWith("display:", StringComparison.OrdinalIgnoreCase) && !s.TrimStart().StartsWith("visibility:", StringComparison.OrdinalIgnoreCase)).Concat(new[] { "display:inline!important", "visibility:visible!important" })));
            }
            var renderingXml = normalizeText ? SvgTextLayout.CreateRenderingDocument(xml, reader.DrawingDocument, messages, drawingSettings) : xml;
            reader = new FileSvgReader(drawingSettings);
            DrawingGroup drawing;
            using (var input = renderingXml.CreateReader()) drawing = reader.Read(input);
            if (drawing == null) throw new InvalidDataException("描画できるSVG要素がありません。");
            SvgPaintOrder.Apply(drawing, reader.DrawingDocument);
            var drawingMap = new Dictionary<string, Drawing>(StringComparer.Ordinal);
            MapDrawings(drawing, drawingMap);
            var parts = new List<SvgPart>();
            var map = new Dictionary<XElement, SvgPart>();
            foreach (var element in elements)
            {
                string id = (string)element.Attribute("id");
                var initial = originals[element];
                bool visible = initial.Display != "none" && initial.Visibility != "hidden" && !initial.Style.Split(';').Any(s => s.Replace(" ", "").Trim() == "display:none" || s.Replace(" ", "").Trim() == "visibility:hidden");
                if (keyVisibility.TryGetValue(element, out var keyVisible)) visible = keyVisible;
                var part = new SvgPart
                {
                    Id = originalIds[element], InternalId = id, Label = Label(element), ElementName = element.Name.LocalName,
                    IsLayer = Attribute(element, "groupmode") == "layer",
                    ButtonLampBrushes = SvgButtonLampPalette.Resolve(element, Label(element), buttonPalette),
                    Parent = element.Parent != null && map.TryGetValue(element.Parent, out var parent) ? parent : null,
                    DrawingOrder = parts.Count, Drawing = drawingMap.TryGetValue(id, out var mappedDrawing) ? mappedDrawing : null, InitiallyVisible = visible, Visible = visible
                };
                if (part.Parent != null) part.Parent.Children.Add(part);
                if (SvgPanelDocument.OperationLabels.Contains(part.Label, StringComparer.Ordinal) && part.Drawing != null && !(part.Drawing is DrawingGroup))
                    part.Drawing = WrapDrawing(drawing, part.Drawing);
                if (part.Drawing is DrawingGroup group)
                {
                    part.InitialTransform = group.Transform?.Value ?? Matrix.Identity;
                    part.InitialOpacity = group.Opacity;
                    if (part.Label == "KeyLever_Key" && !visible) group.Opacity = 0;
                }
                if (SvgPanelDocument.OperationLabels.Contains(part.Label, StringComparer.Ordinal) && part.Drawing == null)
                    messages.Add($"動作対象のDrawingなし [{id}] {part.Label}");
                parts.Add(part);
                map.Add(element, part);
            }
            var parents = new Dictionary<Drawing, Matrix>();
            CollectMatrices(drawing, Matrix.Identity, parents);
            double rootScale = RootScale(xml.Root);
            foreach (var part in parts.Where(p => p.Drawing != null))
            {
                part.ParentToWorld = parents.TryGetValue(part.Drawing, out var parentMatrix) ? parentMatrix : Matrix.Identity;
                if (!IsTransformLabel(part.Label)) continue;
                var element = elements[part.DrawingOrder];
                bool hasCenter = Attribute(element, "transform-center-x") != null || Attribute(element, "transform-center-y") != null;
                Rect bounds = GeometryBounds(part.Drawing, part.ParentToWorld, !hasCenter);
                var center = bounds.IsEmpty ? new Point() : new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);

                center.Offset(Number(Attribute(element, "transform-center-x")) * rootScale, -Number(Attribute(element, "transform-center-y")) * rootScale);
                part.RotationCenter = center;
                if (!part.ParentToWorld.HasInverse)
                    messages.Add($"逆変換できないため変形を抑止 [{part.Id}]");
            }
            var layers = parts.Where(p => p.IsLayer).ToList();
            // レイヤー外のラベルも独立したルート操作単位へ所属させる。
            layers.Insert(0, parts[0]);
            foreach (var part in parts.Where(p => IsTransformLabel(p.Label)))
                for (var ancestor = part.Parent; ancestor != null && !ancestor.IsLayer; ancestor = ancestor.Parent)
                    if (IsTransformLabel(ancestor.Label))
                    {
                        messages.Add($"入れ子変形は外側を優先 [{part.Id}] ← [{ancestor.Id}]。子の回転・縮小を抑止（表示と塗りは独立）。");
                        break;
                    }
            var result = new SvgPanelDocument { Drawing = drawing, Parts = parts.AsReadOnly(), Layers = layers.AsReadOnly(), Messages = messages.AsReadOnly(), Bounds = drawing.Bounds, PageBounds = GetPageBounds((SvgSvgElement)reader.DrawingDocument.GetSvgById((string)xml.Root.Attribute("id"))) };
            result.FilterRenderer = new SvgFilterRenderer(drawing, SvgFilterDefinition.Read(xml, result.Parts, reader.DrawingDocument, messages));
            var displayBounds = result.Bounds;
            displayBounds.Union(result.FilterRenderer.GetBounds());
            result.Bounds = displayBounds;
            if (initialize) result.Initialize();
            return result;
        }

        /// <summary>ひな形レイヤーを子孫ごと除外し、描画と部品解析の対象から外す。</summary>
        internal static void RemoveTemplateLayers(XDocument document)
        {
            foreach (var layer in document.Descendants()
                .Where(element => Attribute(element, "groupmode") == "layer" && Label(element) == "ひな形").ToList())
                layer.Remove();
        }

        /// <summary>DOMで単位と既定サイズを解決し、viewBox変換後のviewportをページ範囲として取得する。</summary>
        private static Rect GetPageBounds(SvgSvgElement root)
        {
            // SharpVectorsはviewBoxとpreserveAspectRatioを既にviewportへ変換済み。
            // 描画側と同じ丸めを使い、非0のviewBox原点や余白をページ原点へ持ち込まない。
            if (root.Width.AnimVal.ValueInSpecifiedUnits <= 0 || root.Height.AnimVal.ValueInSpecifiedUnits <= 0)
                return Rect.Empty;
            double width = Math.Round(root.Width.AnimVal.Value, 4);
            double height = Math.Round(root.Height.AnimVal.Value, 4);
            if (double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0)
                return new Rect(0, 0, width, height);
            // viewportサイズ未解決時はSharpVectorsもviewBox座標のまま描画する。
            var viewBox = root.ViewBox.AnimVal;
            if (viewBox != null && double.IsFinite(viewBox.X) && double.IsFinite(viewBox.Y) &&
                double.IsFinite(viewBox.Width) && double.IsFinite(viewBox.Height) && viewBox.Width > 0 && viewBox.Height > 0)
                return new Rect(viewBox.X, viewBox.Y, viewBox.Width, viewBox.Height);
            return Rect.Empty;
        }

        /// <summary>RuntimeのSVG IDから実際の描画階層を対応付ける。</summary>
        private static void MapDrawings(Drawing drawing, Dictionary<string, Drawing> map)
        {
            string id = SvgObject.GetId(drawing);
            if (!string.IsNullOrEmpty(id)) map[id] = drawing;
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children) MapDrawings(child, map);
        }

        /// <summary>単体Drawingを描画順を変えず操作用のグループへ包む。</summary>
        private static Drawing WrapDrawing(DrawingGroup parent, Drawing target)
        {
            int index = parent.Children.IndexOf(target);
            if (index >= 0)
            {
                var wrapper = new DrawingGroup();
                parent.Children[index] = wrapper;
                wrapper.Children.Add(target);
                return wrapper;
            }
            foreach (var child in parent.Children.OfType<DrawingGroup>())
            {
                var found = WrapDrawing(child, target);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>初期Drawing階層の親座標行列を収集する。</summary>
        private static void CollectMatrices(Drawing drawing, Matrix parent, Dictionary<Drawing, Matrix> result)
        {
            result[drawing] = parent;
            if (drawing is DrawingGroup group)
            {
                var matrix = group.Transform?.Value ?? Matrix.Identity;
                matrix.Append(parent);
                foreach (var child in group.Children) CollectMatrices(child, matrix, result);
            }
        }

        /// <summary>全初期変換を適用した文書座標境界を取得し、必要に応じて線幅を含める。</summary>
        internal static Rect GeometryBounds(Drawing drawing, Matrix parent, bool includeStroke)
        {
            var bounds = Rect.Empty;
            if (drawing is DrawingGroup group)
            {
                var matrix = group.Transform?.Value ?? Matrix.Identity;
                matrix.Append(parent);
                foreach (var child in group.Children) bounds.Union(GeometryBounds(child, matrix, includeStroke));
            }
            else if (drawing is GeometryDrawing geometry)
            {
                Geometry shape = geometry.Geometry.Clone();
                if (includeStroke && geometry.Pen != null)
                    shape = new GeometryGroup { Children = { shape, geometry.Geometry.GetWidenedPathGeometry(geometry.Pen) } };
                var matrix = shape.Transform?.Value ?? Matrix.Identity;
                matrix.Append(parent);
                shape.Transform = new MatrixTransform(matrix);
                bounds = shape.Bounds;
            }
            else if (drawing != null) bounds = new MatrixTransform(parent).TransformBounds(drawing.Bounds);
            return bounds;
        }

        /// <summary>ルートviewBoxの文書単位を表示座標へ換算する。</summary>
        private static double RootScale(XElement root)
        {
            var values = ((string)root.Attribute("viewBox") ?? "").Split(new[] { ' ', ',', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
            if (values.Length != 4 || values[2] <= 0 || values[3] <= 0) return 1;
            double width = Length((string)root.Attribute("width"), values[2]);
            double height = Length((string)root.Attribute("height"), values[3]);
            return Math.Min(width / values[2], height / values[3]);
        }

        /// <summary>SVGの標準長さ単位をピクセルへ換算する。</summary>
        private static double Length(string value, double fallback)
        {
            if (string.IsNullOrWhiteSpace(value) || value.EndsWith("%", StringComparison.Ordinal)) return fallback;
            var match = System.Text.RegularExpressions.Regex.Match(value, @"^\s*([+-]?[\d.]+(?:[eE][+-]?\d+)?)\s*(\w*)\s*$");
            if (!match.Success) return fallback;
            double factor = match.Groups[2].Value switch { "mm" => 96 / 25.4, "cm" => 96 / 2.54, "in" => 96, "pt" => 96 / 72.0, "pc" => 16, _ => 1 };
            return Number(match.Groups[1].Value) * factor;
        }

        /// <summary>変形を持つ動作ラベルを判定する。</summary>
        internal static bool IsTransformLabel(string label) => label == "Lever_Handle" || label == "KeyLever_Handle" || label == "KeyLever_Key" || SvgPanelDocument.IsButtonLabel(label);

        /// <summary>Inkscape属性を名前空間で取得する。</summary>
        private static string Attribute(XElement element, string name) => (string)element.Attribute(Inkscape + name);

        /// <summary>大文字小文字を保持したラベルを取得する。</summary>
        private static string Label(XElement element) => Attribute(element, "label");

        /// <summary>SVGの数値をカルチャ非依存で読む。</summary>
        private static double Number(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;
    }
}
