using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>画面ごとの通常位置と最大化状態をユーザー設定へ保存する。</summary>
    internal static class WindowPositionStore
    {
        private const int ShowNormal = 1;
        private const int ShowMaximized = 3;
        private const int RestoreToMaximized = 2;
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tatehama_Interlocking_Panel", "window-positions.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };
        private static readonly object Sync = new();
        private static readonly Dictionary<Window, Action> TrackedWindows = new();

        /// <summary>表示前に位置を復元し、終了時と10分ごとに配置と盤表示を保存する。</summary>
        public static void Track(Window window, Func<string> getKey, Func<PanelViewState> getView = null)
        {
            Action save = () => Save(window, getKey(), getView?.Invoke());
            TrackedWindows.Add(window, save);
            var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
            {
                Interval = TimeSpan.FromMinutes(10)
            };
            timer.Tick += (_, _) => save();
            window.Loaded += (_, _) => timer.Start();
            window.SourceInitialized += (_, _) => Restore(window, getKey());
            window.Closing += (_, _) => SaveWithOwnedWindows(window);
            window.Closed += (_, _) =>
            {
                timer.Stop();
                TrackedWindows.Remove(window);
            };
        }

        /// <summary>所有元の終了でClosingが省略される子画面も、ハンドルが有効な間に保存する。</summary>
        private static void SaveWithOwnedWindows(Window window)
        {
            if (TrackedWindows.TryGetValue(window, out var save)) save();
            foreach (Window ownedWindow in window.OwnedWindows) SaveWithOwnedWindows(ownedWindow);
        }

        /// <summary>用途とSVGファイル名を組み合わせ、配置先フォルダーに依存しないキーを作る。</summary>
        public static string SvgKey(bool debugMode, string path)
        {
            return (debugMode ? "debug:" : "panel:") + Path.GetFileName(path ?? "empty");
        }

        /// <summary>保存先が存在しない場合や設定が壊れている場合は初期配置を使用する。</summary>
        private static Dictionary<string, WindowSettings> Read()
        {
            try
            {
                var entries = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(SettingsPath), JsonOptions);
                var positions = new Dictionary<string, WindowSettings>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries ?? new())
                {
                    if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                    positions[entry.Key] = entry.Value.TryGetProperty(nameof(WindowSettings.Position), out _)
                        ? entry.Value.Deserialize<WindowSettings>(JsonOptions)
                        : new WindowSettings { Position = entry.Value.Deserialize<Placement>(JsonOptions) };
                }
                return positions;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is JsonException)
            {
                return new(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>SVGの読み込み完了後に復元する盤表示を取得する。</summary>
        public static PanelViewState ReadView(string key)
        {
            lock (Sync)
            {
                return Read().TryGetValue(key, out var settings) ? settings.View : null;
            }
        }

        /// <summary>Win32の配置復元で、モニター撤去後も表示可能な位置へ補正する。</summary>
        private static void Restore(Window window, string key)
        {
            lock (Sync)
            {
                if (!Read().TryGetValue(key, out var settings)) return;
                var placement = settings.Position;
                if ((long)placement.Right - placement.Left <= 0 || (long)placement.Bottom - placement.Top <= 0) return;
                placement.Length = Marshal.SizeOf<Placement>();
                placement.Flags = 0;
                placement.ShowCommand = placement.ShowCommand == ShowMaximized ? ShowMaximized : ShowNormal;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                SetWindowPlacement(new WindowInteropHelper(window).Handle, ref placement);
            }
        }

        /// <summary>最小化時も通常位置と復帰後の最大化状態を保存し、設定を置換する。</summary>
        private static void Save(Window window, string key, PanelViewState view)
        {
            var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || !GetWindowPlacement(handle, ref placement)) return;
            bool maximized = window.WindowState == WindowState.Maximized
                || (window.WindowState == WindowState.Minimized && (placement.Flags & RestoreToMaximized) != 0);
            placement.ShowCommand = maximized ? ShowMaximized : ShowNormal;
            placement.Flags = 0;
            lock (Sync)
            {
                string temporaryPath = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var positions = Read();
                    positions.TryGetValue(key, out var previous);
                    positions[key] = new WindowSettings { Position = placement, View = view ?? previous?.View };
                    Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                    File.WriteAllText(temporaryPath, JsonSerializer.Serialize(positions, JsonOptions));
                    File.Move(temporaryPath, SettingsPath, true);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
                finally
                {
                    try { File.Delete(temporaryPath); }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
                }
            }
        }

        /// <summary>ウィンドウ配置とSVGの表示状態を一緒に保存する設定。</summary>
        private sealed class WindowSettings
        {
            public Placement Position { get; set; }
            public PanelViewState View { get; set; }
        }

        /// <summary>SVGの表示モード、倍率とスクロール位置。</summary>
        internal sealed class PanelViewState
        {
            public bool IsFit { get; set; } = true;
            public double Zoom { get; set; } = 1;
            public double HorizontalOffset { get; set; }
            public double VerticalOffset { get; set; }
        }

        /// <summary>通常位置をワークスペース座標で保持するWin32のウィンドウ配置。</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Placement
        {
            public int Length;
            public int Flags;
            public int ShowCommand;
            public int MinimumX;
            public int MinimumY;
            public int MaximumX;
            public int MaximumY;
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        /// <summary>最小化前の位置を含むウィンドウ配置を取得する。</summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);

        /// <summary>画面外の座標を補正しながらウィンドウ配置を復元する。</summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
    }
}
