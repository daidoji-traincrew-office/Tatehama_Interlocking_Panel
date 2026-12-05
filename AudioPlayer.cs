using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Threading;
using NAudio.Wave;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>PCM WAVをWinMMで同時再生する。作成したUIスレッドから操作する。</summary>
    public sealed class AudioPlayer : DispatcherObject, IDisposable
    {
        private readonly Dictionary<Guid, Playback> players = new Dictionary<Guid, Playback>();
        private readonly Func<IWavePlayer> createOutput;
        private double volume = 1;
        private bool disposed;

        /// <summary>WinMMを使用する音声再生器を作成する。</summary>
        public AudioPlayer() { }

        // 音声機器に依存せず、実際のWAV読み取りと再生枠の寿命を検証するための差し替え口。
        internal AudioPlayer(Func<IWavePlayer> createOutput) => this.createOutput = createOutput;

        /// <summary>非同期の再生失敗を作成元UIスレッドへ通知する。</summary>
        public event Action<Exception> PlaybackFailed;

        /// <summary>自然終了・個別停止・全停止で終了した再生枠を作成元UIスレッドへ通知する。</summary>
        internal event Action<Guid> PlaybackEnded;

        /// <summary>再生中と今後再生する音の音量を0～1で指定する。機器全体の音量は変えない。</summary>
        public double Volume
        {
            get => volume;
            set
            {
                VerifyAccess();
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!double.IsFinite(value) || value < 0 || value > 1)
                    throw new ArgumentOutOfRangeException(nameof(value));
                volume = value;
                foreach (var player in players.Values) player.Source.Volume = player.IsMuted ? 0 : (float)value;
            }
        }

        /// <summary>同梱の16bit PCM WAVを新しい再生枠で再生し、個別停止用の識別子を返す。</summary>
        public Guid Play(string path, bool loop = false)
        {
            VerifyAccess();
            ObjectDisposedException.ThrowIf(disposed, this);
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath)) throw new FileNotFoundException("音声ファイルが見つかりません。", fullPath);
            var source = new PcmSource(fullPath, loop, (float)volume);
            IWavePlayer output = null;
            Guid id = Guid.NewGuid();
            try
            {
                // ループ中に再生スレッドが一時的に遅れても、キューに残った音を再生できるようにする。
                output = createOutput?.Invoke() ?? new WaveOutEvent
                {
                    DesiredLatency = loop ? 240 : 100,
                    NumberOfBuffers = loop ? 6 : 2
                };
                players.Add(id, new Playback(output, source));
                output.PlaybackStopped += (_, args) =>
                {
                    // 出力のワーカースレッド内では解放しない。明示停止後の遅延通知も無視する。
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!players.ContainsKey(id)) return;
                        try { Stop(id); }
                        catch (Exception error) { PlaybackFailed?.Invoke(error); }
                        if (args.Exception != null) PlaybackFailed?.Invoke(args.Exception);
                    }));
                };
                output.Init(source);
                output.Play();
                return id;
            }
            catch
            {
                players.Remove(id);
                try { output?.Dispose(); }
                finally { source.Dispose(); }
                throw;
            }
        }

        /// <summary>指定した再生枠を停止して音声資源を解放する。</summary>
        public void Stop(Guid id)
        {
            VerifyAccess();
            if (!players.Remove(id, out var player)) return;
            try { player.Dispose(); }
            finally { PlaybackEnded?.Invoke(id); }
        }

        /// <summary>指定した再生枠だけを消音または消音解除する。共通音量は変更しない。</summary>
        internal void SetMuted(Guid id, bool muted)
        {
            VerifyAccess();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!players.TryGetValue(id, out var player)) return;
            player.IsMuted = muted;
            player.Source.Volume = muted ? 0 : (float)volume;
        }

        /// <summary>再生中の音をすべて停止して音声資源を解放する。</summary>
        public void StopAll()
        {
            VerifyAccess();
            var activePlayers = new List<KeyValuePair<Guid, Playback>>(players);
            players.Clear();
            List<Exception> errors = null;
            foreach (var player in activePlayers)
            {
                try
                {
                    try { player.Value.Dispose(); }
                    finally { PlaybackEnded?.Invoke(player.Key); }
                }
                catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            }
            if (errors != null) throw new AggregateException(errors);
        }

        public void Dispose()
        {
            VerifyAccess();
            if (disposed) return;
            disposed = true;
            try { StopAll(); }
            finally { PlaybackFailed = null; PlaybackEnded = null; }
        }

        private sealed class Playback : IDisposable
        {
            private readonly IWavePlayer output;
            public PcmSource Source { get; }
            public bool IsMuted { get; set; }
            public Playback(IWavePlayer output, PcmSource source) { this.output = output; Source = source; }
            public void Dispose()
            {
                try { output.Dispose(); }
                finally { Source.Dispose(); }
            }
        }

        // ファイル読み取り・巻き戻し・音量変更・解放を同じロックで保護する。
        // WMP、Media Foundation、ACMのデコーダーはいずれも使用しない。
        private sealed class PcmSource : IWaveProvider, IDisposable
        {
            private readonly object gate = new object();
            private readonly MemoryStream loopFile;
            private readonly WaveFileReader reader;
            private readonly VolumeWaveProvider16 provider;
            private readonly bool loop;
            private bool disposed;
            public WaveFormat WaveFormat => reader.WaveFormat;
            public float Volume { set { lock (gate) provider.Volume = value; } }

            /// <summary>ループ音は再生前に読み込み、再生中のファイルアクセスをなくす。</summary>
            public PcmSource(string path, bool loop, float volume)
            {
                try
                {
                    loopFile = loop ? new MemoryStream(File.ReadAllBytes(path), writable: false) : null;
                    reader = loop ? new WaveFileReader(loopFile) : new WaveFileReader(path);
                    provider = new VolumeWaveProvider16(reader) { Volume = volume };
                    this.loop = loop;
                }
                catch
                {
                    reader?.Dispose();
                    loopFile?.Dispose();
                    throw;
                }
            }

            public int Read(byte[] buffer, int offset, int count)
            {
                lock (gate)
                {
                    if (disposed) return 0;
                    int total = 0;
                    while (total < count)
                    {
                        int read = provider.Read(buffer, offset + total, count - total);
                        total += read;
                        if (read != 0) continue;
                        if (!loop || reader.Position == 0) break;
                        reader.Position = 0;
                    }
                    return total;
                }
            }

            public void Dispose()
            {
                lock (gate)
                {
                    if (disposed) return;
                    disposed = true;
                    try { reader.Dispose(); }
                    finally { loopFile?.Dispose(); }
                }
            }
        }
    }
}
