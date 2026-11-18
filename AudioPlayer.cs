using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>WPFのメディア機能で単発音とループ音を同時再生する。作成したUIスレッドから操作する。</summary>
    public sealed class AudioPlayer : DispatcherObject, IDisposable
    {
        private readonly Dictionary<Guid, MediaPlayer> players = new Dictionary<Guid, MediaPlayer>();
        private double volume = 1;
        private bool disposed;

        /// <summary>非同期の音声読み込みまたは再生失敗を通知する。</summary>
        public event Action<Exception> PlaybackFailed;

        /// <summary>再生中の音声と今後再生する音声の音量を0～1で指定する。</summary>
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
                foreach (var player in players.Values) player.Volume = volume;
            }
        }

        /// <summary>音声ファイルを新しい再生枠で再生し、個別停止用の識別子を返す。</summary>
        public Guid Play(string path, bool loop = false)
        {
            VerifyAccess();
            ObjectDisposedException.ThrowIf(disposed, this);
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath)) throw new FileNotFoundException("音声ファイルが見つかりません。", fullPath);
            Guid id = Guid.NewGuid();
            var player = new MediaPlayer { Volume = volume };
            players.Add(id, player);
            player.MediaEnded += (_, _) =>
            {
                if (!players.ContainsKey(id)) return;
                if (loop)
                {
                    player.Position = TimeSpan.Zero;
                    player.Play();
                }
                else Stop(id);
            };
            player.MediaFailed += (_, args) =>
            {
                Stop(id);
                PlaybackFailed?.Invoke(args.ErrorException);
            };
            try
            {
                player.Open(new Uri(fullPath, UriKind.Absolute));
                player.Play();
                return id;
            }
            catch
            {
                Stop(id);
                throw;
            }
        }

        /// <summary>指定した再生枠を停止してメディアを解放する。</summary>
        public void Stop(Guid id)
        {
            VerifyAccess();
            if (!players.Remove(id, out var player)) return;
            player.Close();
        }

        /// <summary>再生中の音声をすべて停止してメディアを解放する。</summary>
        public void StopAll()
        {
            VerifyAccess();
            var activePlayers = new List<MediaPlayer>(players.Values);
            players.Clear();
            foreach (var player in activePlayers) player.Close();
        }

        /// <summary>すべての音声と再生資源を解放する。</summary>
        public void Dispose()
        {
            VerifyAccess();
            if (disposed) return;
            disposed = true;
            StopAll();
            PlaybackFailed = null;
        }
    }
}
