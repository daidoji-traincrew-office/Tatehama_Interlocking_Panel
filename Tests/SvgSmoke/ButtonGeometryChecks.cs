using System.Windows;
using System.Windows.Media;
using Tatehama_Interlocking_Panel.Svg;

internal static class ButtonGeometryChecks
{
    internal static void Run(SvgPanelDocument document, Action<bool, string> check)
    {
        var split = document.Layers.Single(p => p.Label == "DEMO_ILLUMINATED_SPLIT");
        var rectangle = document.Layers.Single(p => p.Label == "DEMO_ILLUMINATED_SINGLE_18_22");
        var square = document.Layers.Single(p => p.Label == "DEMO_ILLUMINATED_SINGLE_18_18");
        SvgPart Frame(SvgPart layer) => layer.Children.First(p => p.ElementName == "rect");
        Rect FrameBounds(SvgPart layer, bool stroke) => Bounds(Frame(layer).Drawing, Frame(layer).ParentToWorld, stroke);
        check(FrameBounds(square, false).Size == new Size(18, 18), "existing 18 x 18 frame is preserved in document coordinates");
        check(FrameBounds(rectangle, false).Size == new Size(128, 96), "nominal 22 x 18 single uses the reference drawing dimensions");
        check(FrameBounds(rectangle, false).Size == FrameBounds(split, false).Size, "single and split geometry match after parent transforms");
        check(FrameBounds(rectangle, true).Size == new Size(130, 98) && FrameBounds(rectangle, true).Size == FrameBounds(split, true).Size, "single and split stroke-inclusive outlines match");
        var upper = document.GetOperations(split).Single(p => p.Label == "ButtonUpperLamp");
        var lower = document.GetOperations(split).Single(p => p.Label == "ButtonLowerLamp");
        var greenOff = Color("#455841");
        var whiteOff = Color("#C4BEB4");
        check(Fill(upper) == greenOff && Fill(lower) == whiteOff, "initial GPW colors are upper G and lower PW");
        var hit = new SvgLayerHitTest(document);
        foreach (var layer in new[] { square, rectangle, split })
        {
            var before = FrameBounds(layer, true);
            check(hit.HitTest(new Point(before.X + before.Width / 2, before.Y + before.Height / 2)) == layer, "inserted operation area hits the intended button");
            foreach (bool pressed in new[] { true, false })
            {
                document.SetButtonPressed(layer, pressed);
                foreach (var lamp in document.GetOperations(layer).Where(p => SvgPanelDocument.ButtonLampLabels.Contains(p.Label)))
                    document.SetButtonLamp(layer, lamp.Label, pressed);
                check(FrameBounds(layer, true) == before, "press/release and lamps preserve the reference outer frame");
            }
        }

        check(Fill(upper) == greenOff && Fill(lower) == whiteOff, "GPW off colors are upper G and lower PW");
        foreach (bool top in new[] { false, true })
        foreach (bool bottom in new[] { false, true })
        {
            var previousLower = Fill(lower);
            document.SetButtonLamp(split, "ButtonUpperLamp", top);
            check(Fill(lower) == previousLower, "upper GPW update leaves lower unchanged");
            document.SetButtonLamp(split, "ButtonLowerLamp", bottom);
            foreach (bool pressed in new[] { true, false })
            {
                document.SetButtonPressed(split, pressed);
                check(Fill(upper) == (top ? Color("#B9F27A") : greenOff) && Fill(lower) == (bottom ? Color("#FFF4CC") : whiteOff), "all four GPW combinations survive press/release");
            }
        }
        document.SetButtonLamp(split, "ButtonUpperLamp", false);
        document.SetButtonLamp(split, "ButtonLowerLamp", false);

        // 文字を含む展示グループ同士を比較する。背景は意図的に全体を覆うため対象外。
        var exhibits = document.Layers.Where(p => p.Label?.StartsWith("DEMO_ILLUMINATED_") == true).ToList();
        exhibits.Add(document.Parts.Single(p => p.Id == "demo-illuminated-swatches"));
        exhibits.Add(document.Parts.Single(p => p.Id == "demo-illuminated-heading"));
        exhibits.Add(document.Parts.Single(p => p.Id == "demo-illuminated-instructions"));
        for (int i = 0; i < exhibits.Count; i++)
        {
            var bounds = Bounds(exhibits[i].Drawing, exhibits[i].ParentToWorld, true);
            check(document.PageBounds.Contains(bounds), "exhibit including text fits the document");
            for (int j = i + 1; j < exhibits.Count; j++)
                check(!bounds.IntersectsWith(Bounds(exhibits[j].Drawing, exhibits[j].ParentToWorld, true)), "button areas, labels and palette do not overlap");
        }
        // 挿入先は非表示レイヤーを除き、実際に描画される部品ごとに比較する。
        // 離れた部品を含むグループ全体の矩形では、空白領域まで重なりと判定してしまう。
        bool ExistingVisiblePart(SvgPart part)
        {
            if (part.Drawing == null || part.ElementName is "g" or "svg" or "defs" || part.Children.Count > 0) return false;
            for (var ancestor = part; ancestor != null; ancestor = ancestor.Parent)
            {
                if (!ancestor.Visible || ancestor.Id == "demo-illuminated-section" || exhibits.Contains(ancestor)) return false;
                if (ancestor.Drawing is DrawingGroup group && group.Opacity == 0) return false;
            }
            return true;
        }
        var existing = document.Parts.Where(ExistingVisiblePart).ToArray();
        // 単体サンプルでは全面の背景がある。挿入先のみ既存設備との境界を確認する。
        if (document.Parts.Any(p => p.Id == "demo-illuminated-section"))
            check(exhibits.All(part => existing.All(other => !Bounds(part.Drawing, part.ParentToWorld, true)
                .IntersectsWith(Bounds(other.Drawing, other.ParentToWorld, true)))), "inserted exhibit does not overlap visible existing equipment");
    }

    private static Rect Bounds(Drawing drawing, Matrix parent, bool stroke)
    {
        if (drawing is GeometryDrawing geometry)
            return new MatrixTransform(parent).TransformBounds(stroke ? geometry.Bounds : geometry.Geometry.Bounds);
        if (drawing is GlyphRunDrawing glyph)
            return new MatrixTransform(parent).TransformBounds(glyph.Bounds);
        var bounds = Rect.Empty;
        if (drawing is DrawingGroup group)
        {
            var matrix = group.Transform?.Value ?? Matrix.Identity;
            matrix.Append(parent);
            foreach (var child in group.Children) bounds.Union(Bounds(child, matrix, stroke));
        }
        return bounds;
    }

    private static Color Color(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static Color Fill(SvgPart part) => ButtonPaletteChecks.Fills(part.Drawing).Distinct().Single();
}
