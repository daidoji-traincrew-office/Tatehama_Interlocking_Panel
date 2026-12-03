using System.IO;
using System.Windows;
using System.Windows.Media;
using Tatehama_Interlocking_Panel.Svg;

internal static class DigitScaleChecks
{
    internal static void Run(string source, Action<bool, string> check)
    {
        string path = Path.Combine(Path.GetDirectoryName(source)!, "NumberWindow.svg");
        if (!File.Exists(path)) path = Path.Combine(AppContext.BaseDirectory, "新連動盤", "NumberWindow.svg");
        var digit = new SvgPanelLoader().Load(path);
        Rect Bounds(SvgPart part) => new MatrixTransform(part.ParentToWorld).TransformBounds(part.Drawing.Bounds);
        Point Center(string label)
        {
            var bounds = Bounds(digit.Parts.Single(p => p.Label == label));
            return new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        }
        var origin = Center("Dot_0_0_0");
        check(Math.Abs((Center("Dot_0_0_1") - origin).Length - 3) < 0.0001
            && Math.Abs((Center("Dot_0_1_0") - origin).Length - 3) < 0.0001, "real digit loader preserves 3-unit pitch on both axes (2.54 mm reference)");
        var frame = Bounds(digit.Parts.Single(p => p.Id == "rect3015"));
        check(Math.Abs(frame.Width - 15) < 0.0001 && Math.Abs(frame.Height - 21) < 0.0001, "digit package drawing is approximately 15 x 21 units");
        // 筐体長辺の丸め誤差はドット間隔の一様な縮尺と区別する。
        check(Math.Abs(frame.Width - 12.7 * 3 / 2.54) < 0.0001
            && Math.Abs(frame.Height - 17.7 * 3 / 2.54) < 0.095, "package reference agrees within existing SVG rounding; depth does not set a 2D scale");

        var template = new SvgPanelLoader().Load(source);
        foreach (var firstDot in template.Parts.Where(p => p.Label == "Dot_0_0_0"))
        {
            SvgPart Window(SvgPart part)
            {
                while (part != null && part.Label != "NumberWindow") part = part.Parent;
                return part;
            }
            var window = Window(firstDot);
            check(window != null, "inserted digit belongs to an actual number-window operation");
            var a = Bounds(firstDot);
            foreach (string label in new[] { "Dot_0_0_1", "Dot_0_1_0" })
            {
                var b = Bounds(template.Parts.Single(p => p.Label == label && Window(p) == window));
                check(Math.Abs(new Vector(b.X + b.Width / 2 - a.X - a.Width / 2, b.Y + b.Height / 2 - a.Y - a.Height / 2).Length - 3) < 0.0001,
                    "template number-window parent transforms preserve the reference pitch");
            }
        }
    }
}
