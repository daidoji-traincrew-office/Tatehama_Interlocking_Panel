using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>現在のベクター描画から最前面の所属レイヤーを取得する。</summary>
    public sealed class SvgLayerHitTest
    {
        private readonly SvgPanelDocument document;
        private readonly Dictionary<Drawing, SvgPart> owners = new();
        private readonly Dictionary<DrawingGroup, Rect> numberWindows = new();

        /// <summary>描画に対応する最も近いSVGレイヤーを記録する。</summary>
        public SvgLayerHitTest(SvgPanelDocument document)
        {
            this.document = document;
            foreach (var part in document.Parts)
            {
                if (part.Drawing == null) continue;
                if (part.Label == "NumberWindow" && part.Drawing is DrawingGroup window)
                {
                    var bounds = Rect.Empty;
                    foreach (var child in window.Children) bounds.Union(child.Bounds);
                    numberWindows[window] = bounds;
                }
                for (var parent = part; parent != null; parent = parent.Parent)
                    if (parent.IsLayer)
                    {
                        owners[part.Drawing] = parent;
                        break;
                    }
            }
        }

        /// <summary>ページ座標の一点に描かれた物体の所属レイヤーを返す。</summary>
        public SvgPart HitTest(Point pagePoint)
        {
            if (!document.PageBounds.Contains(pagePoint)) return null;
            return Hit(document.Drawing, pagePoint, null, out _);
        }

        /// <summary>変換とクリップを適用し、実際の描画順を逆順で調べる。</summary>
        private SvgPart Hit(Drawing drawing, Point point, SvgPart owner, out bool hit)
        {
            hit = false;
            if (owners.TryGetValue(drawing, out var current)) owner = current;
            if (drawing is DrawingGroup group)
            {
                if (group.Opacity <= 0) return null;
                if (group.Transform != null)
                {
                    var inverse = group.Transform.Inverse;
                    if (inverse == null) return null;
                    point = inverse.Transform(point);
                }
                if (group.ClipGeometry != null && !group.ClipGeometry.FillContains(point)) return null;
                // 列番窓はドット間の余白も含め、部品全体で所属レイヤーを選択する。
                if (numberWindows.TryGetValue(group, out var windowBounds) && windowBounds.Contains(point))
                {
                    hit = true;
                    return owner;
                }
                for (int index = group.Children.Count - 1; index >= 0; index--)
                {
                    var result = Hit(group.Children[index], point, owner, out hit);
                    if (hit) return result;
                }
                return null;
            }
            if (drawing is GeometryDrawing geometry)
                hit = (geometry.Brush != null && geometry.Geometry.FillContains(point))
                    || (geometry.Pen != null && geometry.Geometry.StrokeContains(geometry.Pen, point));
            else if (drawing is GlyphRunDrawing glyph)
                hit = glyph.ForegroundBrush != null && glyph.GlyphRun.BuildGeometry().FillContains(point);
            else hit = drawing.Bounds.Contains(point);
            return hit ? owner : null;
        }
    }
}
