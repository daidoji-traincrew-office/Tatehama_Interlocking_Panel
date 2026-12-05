using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NAudio.Wave;
using Tatehama_Interlocking_Panel;
using Tatehama_Interlocking_Panel.Svg;

internal static class Program
{
    private static int checks;
    private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            // UIディスパッチャーを使うが、ウィンドウ表示・サーバー接続はしない。
            _ = new Application();
            string directory = Path.Combine(Path.GetTempPath(), "panel-audio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try { CheckPlayer(directory); }
            finally { Directory.Delete(directory, true); }
            CheckBundledSounds();
            CheckBuzzer();
            if (args.Contains("--device")) CheckDeviceAndWindow();
            Console.WriteLine($"PASS: {checks} assertions; device={args.Contains("--device")}");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static AudioPlayer Create(Func<IWavePlayer> factory) =>
        (AudioPlayer)Activator.CreateInstance(typeof(AudioPlayer), Hidden, null, new object[] { factory }, null);

    private static void Drain()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void CheckPlayer(string directory)
    {
        string path = Path.Combine(directory, "pcm.wav");
        using (var writer = new WaveFileWriter(path, new WaveFormat(48000, 16, 1)))
            writer.Write(new byte[] { 0x10, 0x27, 0xf0, 0xd8 }, 0, 4); // +10000, -10000
        var outputs = new List<FakeOutput>();
        using var audio = Create(() => { var output = new FakeOutput(); outputs.Add(output); return output; });
        int failures = 0;
        int owner = Environment.CurrentManagedThreadId;
        audio.PlaybackFailed += _ => { Check(Environment.CurrentManagedThreadId == owner, "failure on UI thread"); failures++; };
        audio.Volume = 0.5;
        var first = audio.Play(path, true);
        var second = audio.Play(path);
        Check(first != second && outputs.All(x => x.PlaybackState == PlaybackState.Playing), "independent simultaneous voices");
        var bytes = new byte[12];
        Check(outputs[0].Source.Read(bytes, 0, 12) == 12, "loop fills across several EOFs");
        Check(Enumerable.Range(0, 6).All(i => BitConverter.ToInt16(bytes, i * 2) == (i % 2 == 0 ? 5000 : -5000)), "loop and volume preserve PCM samples");
        audio.Volume = 0;
        Check(outputs[0].Source.Read(bytes, 0, 12) == 12 && bytes.All(x => x == 0), "live mute");
        audio.Volume = 1;
        Check(outputs[1].Source.Read(bytes, 0, 12) == 4 && BitConverter.ToInt16(bytes, 0) == 10000, "volume updated for every active voice");
        Check(outputs[1].Source.Read(bytes, 0, 12) == 0, "one-shot EOF");
        audio.Stop(first);
        Check(outputs[0].Disposed && !outputs[1].Disposed, "individual stop");
        Check(outputs[0].Source.Read(bytes, 0, 12) == 0, "read after disposal is safe");
        outputs[0].Complete(new IOException("late"));
        outputs[1].Complete();
        Drain();
        Check(outputs[1].Disposed && failures == 0, "natural completion releases and late failure ignored");
        audio.Play(path);
        Task.Run(() => outputs[2].Complete(new IOException("device"))).GetAwaiter().GetResult();
        Drain();
        Check(outputs[2].Disposed && failures == 1, "worker error releases and notifies once");
        outputs[2].Complete(new IOException("duplicate"));
        Drain();
        Check(failures == 1, "duplicate error ignored");
        audio.Play(path, true);
        audio.Play(path, true);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check(outputs[^1].Source.Read(bytes, 0, bytes.Length) == bytes.Length, "loop continues without accessing the WAV file");
        }
        audio.StopAll();
        Check(outputs.All(x => x.Disposed), "stop all");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        Throws<ArgumentOutOfRangeException>(() => audio.Volume = double.NaN);
        Throws<ArgumentOutOfRangeException>(() => audio.Volume = 1.01);
        Throws<ArgumentOutOfRangeException>(() => audio.Volume = -0.1);
        Throws<FileNotFoundException>(() => audio.Play(path + ".missing"));
        string invalid = Path.Combine(directory, "invalid.wav");
        File.WriteAllText(invalid, "invalid wave");
        Throws<FormatException>(() => audio.Play(invalid));
        using (File.Open(invalid, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        string unsupported = Path.Combine(directory, "float.wav");
        using (var writer = new WaveFileWriter(unsupported, WaveFormat.CreateIeeeFloatWaveFormat(48000, 1)))
            writer.WriteSample(0.1f);
        Throws<ArgumentException>(() => audio.Play(unsupported));
        using (File.Open(unsupported, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        string empty = Path.Combine(directory, "empty.wav");
        using (var writer = new WaveFileWriter(empty, new WaveFormat(48000, 16, 1))) { }
        audio.Play(empty, true);
        Check(outputs[^1].Source.Read(bytes, 0, 12) == 0, "empty loop terminates");
        var broken = new FakeOutput { FailInit = true };
        using (var bad = Create(() => broken)) Throws<IOException>(() => bad.Play(path));
        Check(broken.Disposed, "init failure disposes device");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        using (var bad = Create(() => throw new IOException("factory"))) Throws<IOException>(() => bad.Play(path));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        var startFailure = new FakeOutput { FailPlay = true };
        using (var bad = Create(() => startFailure)) Throws<IOException>(() => bad.Play(path));
        Check(startFailure.Disposed, "play failure disposes device");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        var stopFailures = new Queue<FakeOutput>(new[] { new FakeOutput { FailDispose = true }, new FakeOutput() });
        var failedStop = stopFailures.Peek();
        using (var bad = Create(() => stopFailures.Dequeue()))
        {
            bad.Play(path);
            var other = stopFailures.Peek();
            bad.Play(path);
            Throws<AggregateException>(() => bad.StopAll());
            Check(failedStop.Disposed && other.Disposed, "cleanup continues after a device disposal failure");
        }
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) checks++;
        Task.Run(() => Throws<InvalidOperationException>(() => audio.StopAll())).GetAwaiter().GetResult();
        audio.Dispose();
        audio.Dispose();
        Throws<ObjectDisposedException>(() => audio.Play(path));
        Throws<ObjectDisposedException>(() => audio.Volume = 0.5);
        audio.StopAll();
        Check(outputs.All(x => x.Disposed), "dispose releases all and is idempotent");
    }

    private static void CheckBundledSounds()
    {
        string[] paths = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Sound"), "*.wav");
        Check(paths.Length == 74, "all 74 bundled sounds copied");
        FakeOutput output = null;
        using var audio = Create(() => output = new FakeOutput());
        var buffer = new byte[4096];
        foreach (string path in paths)
        {
            using var expected = new WaveFileReader(path);
            Check(expected.WaveFormat.Encoding == WaveFormatEncoding.Pcm && expected.WaveFormat.BitsPerSample == 16, "PCM16: " + Path.GetFileName(path));
            var id = audio.Play(path);
            long count = 0;
            var expectedBuffer = new byte[buffer.Length];
            int read;
            while ((read = output.Source.Read(buffer, 0, buffer.Length)) != 0)
            {
                int expectedRead = expected.Read(expectedBuffer, 0, buffer.Length);
                Check(read == expectedRead && buffer.Take(read).SequenceEqual(expectedBuffer.Take(read)), "lossless WAV read");
                count += read;
            }
            Check(count == expected.Length, "full sound read");
            audio.Stop(id);
        }
    }

    /// <summary>630HzのLoopとEnd、断続時の個別消音、停止後の音声解放を検証する。</summary>
    private static void CheckBuzzer()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "Sound");
        string loopPath = Path.Combine(directory, "bz_630Hz_loop.wav");
        string endPath = Path.Combine(directory, "bz_630Hz_end.wav");
        byte[] ReadPcm(string path)
        {
            using var reader = new WaveFileReader(path);
            var bytes = new byte[reader.Length];
            reader.ReadExactly(bytes);
            return bytes;
        }

        var outputs = new List<FakeOutput>();
        using var audio = Create(() => { var output = new FakeOutput(); outputs.Add(output); return output; });
        using var buzzer = new BuzzerPlayer(audio);
        audio.Play(loopPath, loop: true);
        buzzer.Start(630);
        buzzer.Start(630);
        Check(outputs.Count == 2, "same request keeps a single buzzer loop");
        byte[] loop = ReadPcm(loopPath);
        var repeated = new byte[loop.Length + 4096];
        Check(outputs[1].Source.Read(repeated, 0, repeated.Length) == repeated.Length &&
            repeated.Take(loop.Length).SequenceEqual(loop) && repeated.Skip(loop.Length).SequenceEqual(loop.Take(4096)),
            "630Hz loop repeats without a gap");

        buzzer.Stop();
        buzzer.Stop();
        Check(outputs.Count == 3 && !outputs[0].Disposed && outputs[1].Disposed && !outputs[2].Disposed,
            "stop releases the buzzer loop and keeps its single end sound");
        byte[] end = ReadPcm(endPath);
        var ended = new byte[end.Length + 4096];
        Check(outputs[2].Source.Read(ended, 0, ended.Length) == end.Length && ended.Take(end.Length).SequenceEqual(end),
            "630Hz end uses the bundled sample once");
        outputs[2].Complete();
        Drain();
        Check(outputs[2].Disposed, "end releases after playing");

        buzzer.Start(630, intermittent: true);
        var buffer = new byte[4096];
        bool Audible(FakeOutput output) => output.Source.Read(buffer, 0, buffer.Length) == buffer.Length && buffer.Any(b => b != 0);
        Check(outputs.Count == 4 && Audible(outputs[3]), "intermittent buzzer starts audible");
        PumpUntil(() => !Audible(outputs[3]));
        audio.Volume = 0.5;
        Check(!Audible(outputs[3]) && Audible(outputs[0]), "mute remains on the buzzer only through a volume change");
        PumpUntil(() => Audible(outputs[3]));
        Check(outputs.Count == 4, "intermittent buzzer resumes the same loop");
        PumpUntil(() => !Audible(outputs[3]));
        buzzer.Stop();
        Check(outputs.Count == 4 && outputs[3].Disposed, "stopping during silence does not make a new sound");
        buzzer.Start(630, intermittent: true);
        outputs[4].Complete(new IOException("device"));
        Drain();
        buzzer.Start(630, intermittent: true);
        Check(outputs.Count == 6 && outputs[4].Disposed && Audible(outputs[5]), "device failure allows a new start with the same settings");
        buzzer.Dispose();
        Check(outputs[5].Disposed && !outputs[0].Disposed, "disposing stops the buzzer without stopping other sounds");
    }

    private static int Active(AudioPlayer audio) => ((System.Collections.IDictionary)typeof(AudioPlayer).GetField("players", Hidden).GetValue(audio)).Count;

    private static void PumpUntil(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < timeout) { Drain(); Thread.Sleep(10); }
        Check(condition(), "audio condition before timeout");
    }

    private static void CheckDeviceAndWindow()
    {
        foreach (bool debug in new[] { true, false })
        {
            var window = new SvgTestWindow(debugMode: debug);
            var audio = (AudioPlayer)typeof(SvgTestWindow).GetField("audio", Hidden).GetValue(window);
            audio.Volume = 0; // 実機出力を使うが、実聴や利用者の音環境を変更しない。
            int failures = 0;
            audio.PlaybackFailed += _ => failures++;
            var operation = typeof(SvgTestWindow).GetMethod("PlayOperationSound", Hidden);
            operation.Invoke(window, new object[] { "pressButton.wav" });
            operation.Invoke(window, new object[] { "releaseButton.wav" });
            Check(Active(audio) == 2, "normal/debug window concurrent operation sounds");
            PumpUntil(() => Active(audio) == 0);
            var sounds = (ComboBox)typeof(SvgTestWindow).GetField("sounds", Hidden).GetValue(window);
            sounds.SelectedItem = "pressButton.wav";
            typeof(SvgTestWindow).GetMethod("PlaySound", Hidden).Invoke(window, new object[] { true });
            Check(Active(audio) == 1, "window loop entry");
            var end = DateTime.UtcNow.AddMilliseconds(800);
            while (DateTime.UtcNow < end) { Drain(); Thread.Sleep(10); }
            Check(Active(audio) == 1, "native loop continues across short sound EOF");
            audio.StopAll();
            Drain();
            Check(Active(audio) == 0 && failures == 0, "native stop releases without failure");
            audio.Dispose();
            // 非表示のためLoaded/接続・設定保存を起動しない。
        }
        using var native = new AudioPlayer { Volume = 0 };
        int errors = 0;
        native.PlaybackFailed += _ => errors++;
        foreach (string path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Sound"), "*.wav"))
        {
            native.Play(path);
            native.StopAll();
        }
        using var buzzer = new BuzzerPlayer(native);
        buzzer.Start(630);
        Check(Active(native) == 1, "native buzzer loop started");
        var loopDeadline = DateTime.UtcNow.AddMilliseconds(2400);
        while (DateTime.UtcNow < loopDeadline) { Drain(); Thread.Sleep(10); }
        Check(Active(native) == 1 && errors == 0, "native buzzer continues across two 1-second loop boundaries");
        buzzer.Stop();
        Check(Active(native) == 1, "native buzzer end follows the loop");
        PumpUntil(() => Active(native) == 0);
        Drain();
        Check(Active(native) == 0 && errors == 0, "74 native open/play/stop cycles");
    }

    private sealed class FakeOutput : IWavePlayer
    {
        public event EventHandler<StoppedEventArgs> PlaybackStopped;
        public IWaveProvider Source { get; private set; }
        public bool Disposed { get; private set; }
        public bool FailInit { get; init; }
        public bool FailPlay { get; init; }
        public bool FailDispose { get; init; }
        public float Volume { get => 1; set => throw new InvalidOperationException("Do not change device volume"); }
        public PlaybackState PlaybackState { get; private set; }
        public WaveFormat OutputWaveFormat => Source.WaveFormat;
        public void Init(IWaveProvider source) { Source = source; if (FailInit) throw new IOException("init"); }
        public void Play() { if (FailPlay) throw new IOException("play"); PlaybackState = PlaybackState.Playing; }
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop() => PlaybackState = PlaybackState.Stopped;
        public void Dispose() { Disposed = true; Stop(); if (FailDispose) throw new IOException("dispose"); }
        public void Complete(Exception error = null) { Stop(); PlaybackStopped?.Invoke(this, new StoppedEventArgs(error)); }
    }
}
