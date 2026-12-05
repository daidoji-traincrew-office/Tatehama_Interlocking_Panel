using System;
using System.IO;
using System.Windows.Threading;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>共通の音声再生器を借り、連続または250ms間隔の断続ブザーを鳴らす。</summary>
    public sealed class BuzzerPlayer : IDisposable
    {
        private readonly AudioPlayer audio;
        private readonly DispatcherTimer timer;
        private Guid? loopId;
        private Guid? endId;
        private int frequency;
        private bool intermittent;
        private bool muted;
        private bool disposed;

        /// <summary>指定した音声再生器と同じUIスレッドで操作するブザーを作成する。</summary>
        public BuzzerPlayer(AudioPlayer audio)
        {
            ArgumentNullException.ThrowIfNull(audio);
            audio.VerifyAccess();
            this.audio = audio;
            timer = new DispatcherTimer(DispatcherPriority.Normal, audio.Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += ToggleMute;
            audio.PlaybackEnded += OnPlaybackEnded;
        }

        /// <summary>指定周波数のブザーを鳴らす。同じ設定で鳴動中なら再開始しない。</summary>
        public void Start(int frequency, bool intermittent = false)
        {
            audio.VerifyAccess();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
            if (loopId.HasValue && this.frequency == frequency && this.intermittent == intermittent) return;
            StopPlayback();
            this.frequency = frequency;
            this.intermittent = intermittent;
            loopId = audio.Play(SoundPath("loop"), true);
            if (intermittent) timer.Start();
        }

        /// <summary>鳴動を止め、有音位相なら終了音を一度再生する。終了音は自然終了まで残す。</summary>
        public void Stop()
        {
            audio.VerifyAccess();
            if (disposed || !loopId.HasValue) return;
            timer.Stop();
            bool playEnd = !muted;
            Guid id = loopId.Value;
            loopId = null;
            muted = false;
            audio.Stop(id);
            if (playEnd) endId = audio.Play(SoundPath("end"));
        }

        /// <summary>自身のループと終了音を停止する。借用した音声再生器は破棄しない。</summary>
        public void Dispose()
        {
            audio.VerifyAccess();
            if (disposed) return;
            disposed = true;
            try { StopPlayback(); }
            finally
            {
                timer.Tick -= ToggleMute;
                audio.PlaybackEnded -= OnPlaybackEnded;
            }
        }

        /// <summary>同梱ブザー素材の絶対パスを返す。</summary>
        private string SoundPath(string suffix) =>
            Path.Combine(AppContext.BaseDirectory, "Sound", $"bz_{frequency}Hz_{suffix}.wav");

        /// <summary>自分の再生枠だけを停止し、断続タイマーを解除する。</summary>
        private void StopPlayback()
        {
            timer.Stop();
            Guid? loop = loopId;
            Guid? end = endId;
            loopId = endId = null;
            muted = false;
            try { if (loop.HasValue) audio.Stop(loop.Value); }
            finally { if (end.HasValue) audio.Stop(end.Value); }
        }

        /// <summary>断続ブザーの有音と無音を切り替える。</summary>
        private void ToggleMute(object sender, EventArgs e)
        {
            if (!loopId.HasValue) { timer.Stop(); return; }
            muted = !muted;
            audio.SetMuted(loopId.Value, muted);
        }

        /// <summary>音声の終了や故障、外部からの停止に合わせて保持状態を解除する。</summary>
        private void OnPlaybackEnded(Guid id)
        {
            if (endId == id) endId = null;
            if (loopId != id) return;
            loopId = null;
            muted = false;
            timer.Stop();
        }
    }
}
