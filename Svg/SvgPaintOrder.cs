using System;
using System.Windows.Media;
using SharpVectors.Dom.Svg;
using SharpVectors.Renderers.Wpf;
using SharpVectors.Runtime;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SVG図形のpaint-orderに従い、線を塗りの下へ描画する。</summary>
    internal static class SvgPaintOrder
    {
        /// <summary>CSS継承を含む指定を読み、図形のIDと階層を保って描画順を補正する。</summary>
        internal static void Apply(DrawingGroup group, WpfDrawingDocument document)
        {
            ApplyGroup(group, document, false);
        }

        /// <summary>形状の外側グループに付いた指定を、その形状の匿名描画へ引き継ぐ。</summary>
        private static void ApplyGroup(DrawingGroup group, WpfDrawingDocument document, bool inheritedStrokeFirst)
        {
            bool strokeFirst = IsStrokeFirst(group, document, inheritedStrokeFirst);
            for (int index = 0; index < group.Children.Count; index++)
            {
                var child = group.Children[index];
                if (child is DrawingGroup nested)
                {
                    ApplyGroup(nested, document, strokeFirst);
                    continue;
                }
                if (!(child is GeometryDrawing geometry) || geometry.Brush == null || geometry.Pen == null) continue;
                string id = SvgObject.GetId(geometry);
                if (!IsStrokeFirst(geometry, document, strokeFirst)) continue;

                var ordered = new DrawingGroup();
                ordered.Children.Add(new GeometryDrawing(null, geometry.Pen, geometry.Geometry));
                geometry.Pen = null;
                ordered.Children.Add(geometry);
                SvgObject.SetId(geometry, null);
                SvgObject.SetId(ordered, id);
                group.Children[index] = ordered;
            }
        }

        /// <summary>ID付き要素で判定し直し、別要素へ形状単位の指定が漏れるのを防ぐ。</summary>
        private static bool IsStrokeFirst(Drawing drawing, WpfDrawingDocument document, bool inheritedStrokeFirst)
        {
            string id = SvgObject.GetId(drawing);
            if (string.IsNullOrEmpty(id)) return inheritedStrokeFirst;
            var element = document.GetSvgById(id) as SvgStyleableElement;
            return element != null && IsShape(element.LocalName) && StrokeFirst(element.GetPropertyValue("paint-order"));
        }

        /// <summary>文字の描画を変更せず、基本図形だけを対象にする。</summary>
        private static bool IsShape(string name)
        {
            return name == "path" || name == "rect" || name == "circle" || name == "ellipse"
                || name == "line" || name == "polyline" || name == "polygon";
        }

        /// <summary>省略された項目を標準順で補い、線が塗りより前にあるか判定する。</summary>
        private static bool StrokeFirst(string value)
        {
            var order = (value ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            foreach (string item in order)
            {
                if (item == "stroke") return true;
                if (item == "fill" || item == "normal") return false;
            }
            return false;
        }
    }
}
