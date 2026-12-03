using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tatehama_Interlocking_Panel.Svg;

internal static class Program
{
    private static int checks;

    [STAThread]
    private static void Main(string[] args)
    {
        // 呼び出し側が専用出力フォルダーのJSONを準備し、ケースごとに別プロセスで起動する。
        string mode = args[0];
        using var expected = JsonDocument.Parse(File.ReadAllText(args[1]));
        var characters = expected.RootElement.GetProperty("Characters");
        var fallback = Rows(expected.RootElement.GetProperty("Fallback"));
        var patterns = NumberWindowCharacterPatterns.Default;
        Check((NumberWindowCharacterPatterns.DefaultLoadError != null) == (mode is "missing" or "invalid"), "external load result");
        Check(patterns.Characters.Order().SequenceEqual(characters.EnumerateObject().Select(p => p.Name).Order()), "complete character set");
        Check(patterns.GetRows(null).SequenceEqual(fallback), "configured fallback");
        foreach (var character in characters.EnumerateObject())
            Check(patterns.GetRows(character.Name).SequenceEqual(Rows(character.Value)), "configured rows: " + character.Name);
        Check(patterns.GetRows("?").SequenceEqual(fallback), "unknown character uses fallback");

        var document = new SvgPanelLoader().Load(args[2]);
        var layer = document.Layers.Single(l => document.GetOperations(l).Any(p => p.Label == "NumberWindow"));
        var dots = document.Parts.Where(p => Regex.IsMatch(p.Label ?? "", @"^Dot_0_[0-6]_[0-4]$")).ToArray();
        Check(dots.Length == 35, "actual SVG has first-digit dots");
        var nonDigits = characters.EnumerateObject().Where(p => p.Name != " " && !char.IsDigit(p.Name[0])).ToArray();
        Check(nonDigits.Any(p => p.Name == "A"), "packaged alphabet exists");
        foreach (var character in nonDigits)
        {
            var rows = Rows(character.Value);
            Check(!rows.SequenceEqual(fallback), "glyph differs from fallback: " + character.Name);
            document.SetNumberWindowText(layer, character.Name + "123A");
            VerifyFirstDigit(rows);
        }
        document.SetNumberWindowText(layer, "?123A");
        VerifyFirstDigit(fallback);
        var fallbackPixels = Render();
        document.SetNumberWindowText(layer, "A123A");
        Check(!fallbackPixels.SequenceEqual(Render()), "WPF alphabet rendering differs from fallback");
        Console.WriteLine($"PASS {mode}: {checks} assertions; {nonDigits.Length} configured nonnumeric glyphs; actual SVG loader and WPF.");

        void VerifyFirstDigit(string[] rows)
        {
            foreach (var dot in dots)
            {
                var position = dot.Label.Split('_');
                bool lit = rows[int.Parse(position[2])][int.Parse(position[3])] == '1';
                var expectedColor = lit ? Color.FromRgb(230, 92, 36) : Color.FromRgb(100, 74, 67);
                var drawings = Geometry(dot.Drawing).Where(g => g.Brush != null).ToArray();
                Check(drawings.Length > 0 && drawings.All(g => g.Brush is SolidColorBrush brush && brush.Color == expectedColor), "WPF dot follows JSON");
            }
        }
        byte[] Render()
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) document.Draw(dc);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(document.PageBounds.Width), (int)Math.Ceiling(document.PageBounds.Height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            return pixels;
        }
    }

    private static string[] Rows(JsonElement element) => element.EnumerateArray().Select(row => row.GetString()).ToArray();
    private static IEnumerable<GeometryDrawing> Geometry(Drawing drawing)
    {
        if (drawing is GeometryDrawing geometry) yield return geometry;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
                foreach (var item in Geometry(child)) yield return item;
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }
}
