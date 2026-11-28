using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>右ボタンの2秒長押しでデバッグを開き、5連打で再読込する。</summary>
    internal sealed class DebugHoldGesture
    {
        private readonly Window window;
        private readonly Action openDebug;
        private readonly Action reload;
        private readonly DispatcherTimer timer;
        private Point start;
        private long pressedAt;
        private long lastClickAt;
        private int clickCount;
        private bool shortClickPending;

        /// <summary>解除、移動、ウィンドウ切替で長押しを中止する。</summary>
        public DebugHoldGesture(Window window, Action openDebug, Action reload)
        {
            this.window = window;
            this.openDebug = openDebug;
            this.reload = reload;
            timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            timer.Tick += OnElapsed;
            window.PreviewMouseDown += (_, e) =>
            {
                timer.Stop();
                if (e.ChangedButton != MouseButton.Right || shortClickPending) clickCount = 0;
                shortClickPending = false;
            };
            window.PreviewMouseUp += OnReleased;
            window.PreviewMouseMove += (_, e) =>
            {
                if (shortClickPending && (e.RightButton != MouseButtonState.Pressed || HasMoved(e.GetPosition(window)))) CancelPress();
            };
            window.MouseLeave += (_, _) => CancelPress();
            window.Deactivated += (_, _) => CancelPress();
            window.LocationChanged += (_, _) => CancelPress();
            window.SizeChanged += (_, _) => CancelPress();
            window.Closing += (_, _) => CancelPress();
            window.Closed += (_, _) => CancelPress();
        }

        /// <summary>通常操作に使われなかった右ボタンの長押しを開始する。</summary>
        public void Begin(MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed) return;
            start = e.GetPosition(window);
            pressedAt = Environment.TickCount64;
            shortClickPending = true;
            timer.Stop();
            timer.Start();
        }

        /// <summary>長押しと未完了の短押しを中止し、連打をリセットする。</summary>
        private void CancelPress()
        {
            timer.Stop();
            shortClickPending = false;
            clickCount = 0;
        }

        /// <summary>500ミリ秒以内の短押しが5回続いたときに再読込する。</summary>
        private void OnReleased(object sender, MouseButtonEventArgs e)
        {
            timer.Stop();
            long now = Environment.TickCount64;
            if (e.ChangedButton != MouseButton.Right || !shortClickPending
                || now - pressedAt > 500 || HasMoved(e.GetPosition(window)))
            {
                CancelPress();
                return;
            }
            shortClickPending = false;
            clickCount = now - lastClickAt <= 500 ? clickCount + 1 : 1;
            lastClickAt = now;
            if (clickCount < 5) return;
            clickCount = 0;
            reload();
        }

        /// <summary>手ぶれの範囲を超えた移動を判定する。</summary>
        private bool HasMoved(Point point)
        {
            return Math.Abs(point.X - start.X) > SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(point.Y - start.Y) > SystemParameters.MinimumVerticalDragDistance;
        }

        /// <summary>押下が継続していることを確認して一度だけ発動する。</summary>
        private void OnElapsed(object sender, EventArgs e)
        {
            timer.Stop();
            shortClickPending = false;
            clickCount = 0;
            if (window.IsActive && window.IsEnabled && Mouse.RightButton == MouseButtonState.Pressed
                && !HasMoved(Mouse.GetPosition(window))) openDebug();
        }
    }
}
