using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>操作用ベクターを保持し、filter対象だけを局所画像として描画する。</summary>
    internal sealed class SvgFilterRenderer
    {
        private readonly DrawingGroup root;
        private readonly Dictionary<Drawing, SvgFilterDefinition> filters;
        private readonly Dictionary<Drawing, ImageDrawing> cache = new Dictionary<Drawing, ImageDrawing>();
        private readonly Dictionary<Drawing, double> cacheDensities = new Dictionary<Drawing, double>();
        private readonly HashSet<Drawing> filteredAncestors = new HashSet<Drawing>();
        private double lastScale;

        /// <summary>変更されたフィルター対象の局所画像だけを作り直す。</summary>
        internal SvgFilterRenderer(DrawingGroup root, Dictionary<Drawing, SvgFilterDefinition> filters)
        {
            this.root = root;
            this.filters = filters;
            FindFiltered(root);
            foreach (var drawing in filters.Keys)
            {
                var target = drawing;
                target.Changed += (sender, args) => cache.Remove(target);
            }
        }

        /// <summary>可変描画の複製へフィルター参照と変更監視を付け替える。</summary>
        internal SvgFilterRenderer CloneFor(DrawingGroup drawing, Dictionary<Drawing, Drawing> drawings)
        {
            var mapped = new Dictionary<Drawing, SvgFilterDefinition>();
            foreach (var filter in filters) mapped.Add(drawings[filter.Key], filter.Value);
            return new SvgFilterRenderer(drawing, mapped);
        }

        /// <summary>子孫にfilterを持つ描画だけを再帰描画の対象へ登録する。</summary>
        private bool FindFiltered(Drawing drawing)
        {
            bool found = filters.ContainsKey(drawing);
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children) found |= FindFiltered(child);
            if (found) filteredAncestors.Add(drawing);
            return found;
        }

        /// <summary>出力解像度に合わせて文書を描画する。</summary>
        internal void Draw(DrawingContext context, double pixelsPerUnit)
        {
            double scale = Math.Clamp(pixelsPerUnit, 0.05, 16);
            if (Math.Abs(scale - lastScale) > 0.001) { cache.Clear(); lastScale = scale; }
            DrawNode(context, root, scale);
        }

        /// <summary>影とぼかしの領域を含めた初期スクロール範囲を求める。</summary>
        internal Rect GetBounds() => Bounds(root, Matrix.Identity);

        /// <summary>各filter領域を初期親行列で文書座標へ合成する。</summary>
        private Rect Bounds(Drawing drawing, Matrix parent)
        {
            var group = drawing as DrawingGroup;
            if (filters.TryGetValue(drawing, out var filter))
            {
                Matrix basis = filter.LocalTransform;
                Matrix inverse = basis;
                inverse.Invert();
                Matrix content = group?.Transform?.Value ?? Matrix.Identity;
                content.Append(inverse);
                Rect box = Rect.Empty;
                if (group != null)
                    foreach (var child in group.Children) box.Union(SvgPanelLoader.GeometryBounds(child, content, false));
                else box = SvgPanelLoader.GeometryBounds(drawing, inverse, false);
                if (!box.IsEmpty && box.Width > 0 && box.Height > 0)
                {
                    Rect region = filter.Region(box);
                    if (region.IsEmpty) return Rect.Empty;
                    basis.Append(parent);
                    return new MatrixTransform(basis).TransformBounds(region);
                }
                return Rect.Empty;
            }
            if (group == null) return new MatrixTransform(parent).TransformBounds(drawing.Bounds);
            Matrix matrix = group.Transform?.Value ?? Matrix.Identity;
            matrix.Append(parent);
            Rect bounds = Rect.Empty;
            foreach (var child in group.Children) bounds.Union(Bounds(child, matrix));
            return bounds;
        }

        /// <summary>filter対象以外はWPFのベクター描画へ渡す。</summary>
        private void DrawNode(DrawingContext context, Drawing drawing, double scale)
        {
            if (filters.TryGetValue(drawing, out var filter))
            {
                DrawFiltered(context, drawing, filter, scale);
                return;
            }
            if (!(drawing is DrawingGroup group) || !filteredAncestors.Contains(drawing))
            {
                context.DrawDrawing(drawing);
                return;
            }
            int pushes = PushGroup(context, group);
            double childScale = scale * MatrixScale(group.Transform?.Value ?? Matrix.Identity);
            foreach (var child in group.Children) DrawNode(context, child, childScale);
            Pop(context, pushes);
        }

        /// <summary>transform、clip、opacityを元の描画と同じ単位で適用する。</summary>
        private static int PushGroup(DrawingContext context, DrawingGroup group)
        {
            int pushes = 0;
            if (group.Transform != null) { context.PushTransform(group.Transform); pushes++; }
            if (group.ClipGeometry != null) { context.PushClip(group.ClipGeometry); pushes++; }
            if (group.Opacity != 1) { context.PushOpacity(group.Opacity); pushes++; }
            if (group.OpacityMask != null) { context.PushOpacityMask(group.OpacityMask); pushes++; }
            return pushes;
        }

        /// <summary>描画コンテキストの積み重ねを戻す。</summary>
        private static void Pop(DrawingContext context, int pushes)
        {
            for (int i = 0; i < pushes; i++) context.Pop();
        }

        /// <summary>行列の最大軸倍率を画素密度の目安にする。</summary>
        private static double MatrixScale(Matrix matrix) => Math.Max(Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12), Math.Sqrt(matrix.M21 * matrix.M21 + matrix.M22 * matrix.M22));

        /// <summary>filterをSVG自身の座標系で評価し、その後に表示属性を適用する。</summary>
        private void DrawFiltered(DrawingContext context, Drawing drawing, SvgFilterDefinition filter, double scale)
        {
            var group = drawing as DrawingGroup;
            if (group?.Opacity == 0) return;
            Matrix current = group?.Transform?.Value ?? Matrix.Identity;
            Matrix basis = filter.LocalTransform;
            Matrix inverseInitial = filter.InitialGroupTransform;
            inverseInitial.Invert();
            basis.Append(inverseInitial);
            basis.Append(current);
            if (!basis.HasInverse) return;
            Matrix inverse = basis;
            inverse.Invert();
            Matrix contentMatrix = current;
            contentMatrix.Append(inverse);
            double density = Math.Max(0.05, scale * MatrixScale(basis));
            if (!cache.TryGetValue(drawing, out var image) || cacheDensities[drawing] != density)
            {
                Rect box = Rect.Empty;
                if (group != null)
                    foreach (var child in group.Children) box.Union(SvgPanelLoader.GeometryBounds(child, contentMatrix, false));
                else box = SvgPanelLoader.GeometryBounds(drawing, inverse, false);
                if (box.IsEmpty || box.Width <= 0 || box.Height <= 0) return;
                Rect region = filter.Region(box);
                if (region.IsEmpty) return;
                double requestedDensity = density;
                // 巨大な入力でも局所画像のメモリーを上限内へ収める。
                density = Math.Min(density, Math.Min(2048 / Math.Max(region.Width, region.Height), Math.Sqrt(2000000 / (region.Width * region.Height))));
                int width = Math.Max(1, (int)Math.Ceiling(region.Width * density));
                int height = Math.Max(1, (int)Math.Ceiling(region.Height * density));
                double sx = width / region.Width, sy = height / region.Height;
                var visual = new DrawingVisual();
                using (var input = visual.RenderOpen())
                {
                    input.PushTransform(new MatrixTransform(sx, 0, 0, sy, -region.X * sx, -region.Y * sy));
                    if (group != null)
                    {
                        input.PushTransform(new MatrixTransform(contentMatrix));
                        foreach (var child in group.Children) DrawNode(input, child, scale * MatrixScale(current));
                        input.Pop();
                    }
                    else
                    {
                        input.PushTransform(new MatrixTransform(inverse));
                        input.DrawDrawing(drawing);
                        input.Pop();
                    }
                    input.Pop();
                }
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                image = new ImageDrawing(SvgFilterPixels.Apply(bitmap, filter, box, region, sx, sy), region);
                image.Freeze();
                cache[drawing] = image;
                cacheDensities[drawing] = requestedDensity;
            }
            context.PushTransform(new MatrixTransform(basis));
            int pushes = 1;
            if (group?.ClipGeometry != null)
            {
                var clip = group.ClipGeometry.Clone();
                Matrix matrix = clip.Transform?.Value ?? Matrix.Identity;
                matrix.Append(contentMatrix);
                clip.Transform = new MatrixTransform(matrix);
                context.PushClip(clip);
                pushes++;
            }
            if (group != null && group.Opacity != 1) { context.PushOpacity(group.Opacity); pushes++; }
            if (group?.OpacityMask != null) { context.PushOpacityMask(group.OpacityMask); pushes++; }
            context.DrawDrawing(image);
            Pop(context, pushes);
        }
    }
}
