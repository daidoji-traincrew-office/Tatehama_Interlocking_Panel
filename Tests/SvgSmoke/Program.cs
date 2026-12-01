using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.Svg;

internal static class Program
{
    private static int checks;
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: SvgSmoke <svg-path> <output-directory|--show>");
            return 2;
        }
        string path = Path.GetFullPath(args[0]);
        if (args.Contains("--show"))
        {
            new Application().Run(new SvgTestWindow(path));
            return 0;
        }
        string output = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(output);
        ButtonPaletteChecks.Run(path, output, Check);
        var document = new SvgPanelLoader().Load(path);
        var single = document.Layers.Single(layer => layer.Label == "DEMO_ILLUMINATED_SINGLE");
        var split = document.Layers.Single(layer => layer.Label == "DEMO_ILLUMINATED_SPLIT");
        var controller = new SvgPanelController(document);
        var store = new ReceiveState();
        Check(!controller.HasReceivedOperation(single), "unreceived button cannot send");
        var hashes = new HashSet<string>();
        foreach (bool upper in new[] { false, true })
        foreach (bool lower in new[] { false, true })
        {
            Apply(false, upper, lower);
            var released = Render();
            foreach (bool pressed in new[] { true, false })
            {
                Apply(pressed, upper, lower);
                var state = document.GetState(split);
                Check(state.ButtonPressed == pressed && state.ButtonUpperLamp == upper && state.ButtonLowerLamp == lower, "received split independence");
                Check(document.GetState(single).ButtonLamp, "other layer remains lit");
                if (pressed) Check(!released.SequenceEqual(Render()), "split press changes geometry");
                var operation = controller.CreateOperation(split, false, false, !pressed);
                var json = JsonSerializer.SerializeToElement(operation.Payload);
                Check(operation.Method == "SetIlluminatedButtonState" && json.GetProperty("IsPressed").GetBoolean() == pressed && json.EnumerateObject().Count() == 2, "press/release payload contains no lamps");
            }
            Check(released.SequenceEqual(Render()), "release restores identical rendering");
            hashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(released)));
            Save("split-" + (upper ? "1" : "0") + (lower ? "1" : "0") + ".png");
        }
        Check(hashes.Count == 4, "four visually distinct split combinations");
        foreach (bool lit in new[] { false, true })
        {
            store.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = new object[] {
                new { Name = single.Label, Kind = 0, IsPressed = false, IsLit = lit }
            }}));
            controller.Apply(store.Snapshot);
            Check(document.GetState(single).ButtonLamp == lit, "received single lamp");
            var operation = controller.CreateOperation(single, false, false);
            Check(operation.Method == "SetIlluminatedButtonState", "single operation uses illuminated contract");
            var released = Render();
            document.SetButtonPressed(single, true);
            Check(document.GetState(single).ButtonLamp == lit && !released.SequenceEqual(Render()), "single press changes geometry only");
            document.SetButtonPressed(single, false);
            Check(released.SequenceEqual(Render()), "single release restores rendering");
        }
        int sounds = 0;
        controller.SoundRequested += _ => sounds++;
        Apply(false, false, false);
        Apply(false, true, true);
        Check(sounds == 0, "lamp-only updates are silent");
        Apply(true, true, true);
        Apply(true, true, true);
        Apply(false, true, true);
        Check(sounds == 2, "press and release sound once each");
        var hit = new SvgLayerHitTest(document);
        if (document.PageBounds.Width == 620)
        {
            Check(hit.HitTest(new Point(140, 121)) == single, "single face hit");
            Check(hit.HitTest(new Point(430, 105)) == split && hit.HitTest(new Point(430, 141)) == split, "both halves use one button operation");
        }
        store.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = new[] { new { Name = split.Label, Kind = 0, IsPressed = true, IsLit = true } }, PhysicalButtons = new[] { new { Name = split.Label, IsRaised = 1 } } }));
        controller.Apply(store.Snapshot);
        Check(!controller.HasReceivedOperation(split) && controller.CreateOperation(split, false, false) == null, "kind mismatch cannot fall back to legacy button");
        store.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = Array.Empty<object>() }));
        controller.Apply(store.Snapshot);
        Check(controller.CreateOperation(single, false, false) == null, "removed equipment cannot send");
        var legacyPath = Path.Combine(Path.GetDirectoryName(path)!, "Svg動作検証.svg");
        if (File.Exists(legacyPath))
        {
            var legacy = new SvgPanelLoader().Load(legacyPath);
            var layer = legacy.Layers.First(item => legacy.GetOperations(item).Any(part => part.Label == "Button"));
            var legacyController = new SvgPanelController(legacy);
            var legacyStore = new ReceiveState();
            legacyStore.AcceptData(JsonSerializer.SerializeToElement(new { PhysicalButtons = new[] { new { Name = layer.Label, IsRaised = 1 } } }));
            legacyController.Apply(legacyStore.Snapshot);
            Check(legacy.GetState(layer).ButtonPressed, "legacy receive");
            Check(legacyController.CreateOperation(layer, false, false).Method == "SetDestinationButtonState", "legacy send");
        }
        Console.WriteLine($"PASS: {checks} assertions; actual SVG loader, WPF drawing, controller and hit testing; no real server/authentication.");
        return 0;

        void Apply(bool pressed, bool upper, bool lower)
        {
            store.AcceptData(JsonSerializer.SerializeToElement(new { IlluminatedButtons = new object[] {
                new { Name = single.Label, Kind = 0, IsPressed = false, IsLit = true },
                new { Name = split.Label, Kind = 1, IsPressed = pressed, UpperIsLit = upper, LowerIsLit = lower }
            }}));
            controller.Apply(store.Snapshot);
        }
        RenderTargetBitmap Bitmap()
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) document.Draw(dc);
            var bitmap = new RenderTargetBitmap((int)document.PageBounds.Width, (int)document.PageBounds.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }
        byte[] Render()
        {
            var bitmap = Bitmap();
            var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
            return bytes;
        }
        void Save(string name)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Bitmap()));
            using var stream = File.Create(Path.Combine(output, name));
            encoder.Save(stream);
        }
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }
}
