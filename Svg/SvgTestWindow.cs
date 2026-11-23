using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>通信を起動せずSVGの読込と操作を確認する専用画面。</summary>
    public sealed class SvgTestWindow : Window
    {
        private readonly SvgDrawingView image = new SvgDrawingView { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox layers = new ComboBox { Margin = new Thickness(4) };
        private readonly Button reload = new Button { Content = "再読込", IsEnabled = false, Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
        private readonly StackPanel controls = new StackPanel();
        private readonly TextBlock information = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        private readonly TextBox messages = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 100 };
        private readonly AudioPlayer audio = new AudioPlayer();
        private readonly ComboBox sounds = new ComboBox { Width = 190, Margin = new Thickness(4) };
        private readonly Slider zoom = new Slider { Minimum = 0.1, Maximum = 5, Value = 1, Width = 220, TickFrequency = 0.1 };
        private readonly ComboBox displayMode = new ComboBox { Width = 80, Margin = new Thickness(4), ItemsSource = new[] { "フィット", "自由" }, SelectedIndex = 0 };
        private readonly ScrollViewer viewport = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromRgb(0x4B, 0x64, 0x64))
        };
        private bool isPanning;
        private Point panStart;
        private Point panOffset;
        private SvgPanelDocument document;
        private string currentPath;
        private ReceiveWindow receiver;
        private NumberWindowPatternEditorWindow patternEditor;
        private readonly System.Collections.Generic.Dictionary<string, string> windowTexts = new();

        /// <summary>任意の初期SVGパスを指定して検証画面を作る。</summary>
        public SvgTestWindow(string initialPath = null)
        {
            Title = "SVG動作検証";
            Width = 1200;
            Height = 800;
            var root = new DockPanel();
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(toolbar, Dock.Top);
            var open = new Button { Content = "SVGを開く", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            open.Click += (_, _) => SelectFile();
            toolbar.Children.Add(open);
            reload.Click += (_, _) => LoadFile(currentPath);
            toolbar.Children.Add(reload);
            var editPatterns = new Button { Content = "文字パターン編集", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            editPatterns.Click += (_, _) => OpenPatternEditor();
            toolbar.Children.Add(editPatterns);
            var receive = new Button { Content = "通信受信検証", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            receive.Click += (_, _) =>
            {
                if (receiver == null)
                {
                    receiver = new ReceiveWindow();
                    receiver.Closed += (_, _) => receiver = null;
                    receiver.Show();
                }
                else receiver.Activate();
            };
            toolbar.Children.Add(receive);
            displayMode.SelectionChanged += (_, _) => ResetPlacement();
            toolbar.Children.Add(displayMode);
            toolbar.Children.Add(new TextBlock { Text = "ズーム", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) });
            zoom.IsEnabled = false;
            zoom.ValueChanged += (_, _) =>
            {
                if (!IsFit) image.LayoutTransform = new ScaleTransform(zoom.Value, zoom.Value);
            };
            toolbar.Children.Add(zoom);
            root.Children.Add(toolbar);
            var audioToolbar = CreateAudioToolbar();
            DockPanel.SetDock(audioToolbar, Dock.Top);
            root.Children.Add(audioToolbar);
            var sidebar = new DockPanel { Width = 340, Margin = new Thickness(5) };
            DockPanel.SetDock(sidebar, Dock.Right);
            var upper = new StackPanel();
            DockPanel.SetDock(upper, Dock.Top);
            upper.Children.Add(new TextBlock { Text = "操作レイヤー", Margin = new Thickness(4) });
            upper.Children.Add(layers);
            upper.Children.Add(information);
            upper.Children.Add(controls);
            upper.Children.Add(status);
            sidebar.Children.Add(upper);
            sidebar.Children.Add(messages);
            root.Children.Add(sidebar);
            var pageHost = new Grid();
            pageHost.SetBinding(MinWidthProperty, new Binding(nameof(ScrollViewer.ViewportWidth)) { Source = viewport });
            pageHost.SetBinding(MinHeightProperty, new Binding(nameof(ScrollViewer.ViewportHeight)) { Source = viewport });
            pageHost.Children.Add(image);
            viewport.Content = pageHost;
            viewport.SizeChanged += (_, _) => UpdateFit();
            viewport.ScrollChanged += (_, e) =>
            {
                if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0) UpdateFit();
            };
            viewport.PreviewMouseDown += StartPan;
            viewport.PreviewMouseMove += MovePan;
            viewport.PreviewMouseUp += FinishPan;
            viewport.LostMouseCapture += (_, _) => EndPan();
            viewport.PreviewMouseWheel += ZoomAtPointer;
            Deactivated += (_, _) => EndPan();
            root.Children.Add(viewport);
            Content = root;
            audio.PlaybackFailed += exception => MessageBox.Show(this, exception.Message, "音声再生エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            Closed += (_, _) => { patternEditor?.Close(); audio.Dispose(); };
            layers.SelectionChanged += (_, _) => ShowLayer();
            if (!string.IsNullOrWhiteSpace(initialPath)) Loaded += (_, _) => LoadFile(initialPath);
        }

        /// <summary>全ページを表示領域へ収めるモードかどうか。</summary>
        private bool IsFit => displayMode.SelectedIndex == 0;

        /// <summary>モード変更と再読み込み時に倍率とページ中央の配置を初期化する。</summary>
        private void ResetPlacement()
        {
            EndPan();
            zoom.IsEnabled = !IsFit;
            viewport.HorizontalScrollBarVisibility = IsFit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            viewport.VerticalScrollBarVisibility = IsFit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            if (IsFit)
            {
                viewport.UpdateLayout();
                UpdateFit();
                return;
            }
            zoom.Value = 1;
            image.LayoutTransform = new ScaleTransform(1, 1);
            viewport.UpdateLayout();
            viewport.ScrollToHorizontalOffset(viewport.ScrollableWidth / 2);
            viewport.ScrollToVerticalOffset(viewport.ScrollableHeight / 2);
        }

        /// <summary>スライダーの制限を使わず、ページ全体が収まる倍率へ追随する。</summary>
        private void UpdateFit()
        {
            if (!IsFit || document == null || document.PageBounds.IsEmpty) return;
            double width = document.PageBounds.Width;
            double height = document.PageBounds.Height;
            if (width <= 0 || height <= 0 || viewport.ViewportWidth <= 0 || viewport.ViewportHeight <= 0) return;
            double scale = Math.Min(viewport.ViewportWidth / width, viewport.ViewportHeight / height);
            var current = image.LayoutTransform as ScaleTransform;
            if (current == null || current.ScaleX != scale)
                image.LayoutTransform = new ScaleTransform(scale, scale);
        }

        /// <summary>中ボタンを押した位置とスクロール位置を保持してパンを開始する。</summary>
        private void StartPan(object sender, MouseButtonEventArgs e)
        {
            if (IsFit || e.ChangedButton != MouseButton.Middle || !viewport.CaptureMouse()) return;
            panStart = e.GetPosition(viewport);
            panOffset = new Point(viewport.HorizontalOffset, viewport.VerticalOffset);
            isPanning = true;
            viewport.Cursor = Cursors.SizeAll;
            e.Handled = true;
        }

        /// <summary>中ボタンドラッグの移動量に合わせて表示範囲を移動する。</summary>
        private void MovePan(object sender, MouseEventArgs e)
        {
            if (!isPanning) return;
            if (e.MiddleButton != MouseButtonState.Pressed)
            {
                EndPan();
                return;
            }
            Vector movement = e.GetPosition(viewport) - panStart;
            viewport.ScrollToHorizontalOffset(panOffset.X - movement.X);
            viewport.ScrollToVerticalOffset(panOffset.Y - movement.Y);
            e.Handled = true;
        }

        /// <summary>中ボタンを離したらパンを終了する。</summary>
        private void FinishPan(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || !isPanning) return;
            EndPan();
            e.Handled = true;
        }

        /// <summary>パン状態とマウスキャプチャを解除する。</summary>
        private void EndPan()
        {
            isPanning = false;
            viewport.Cursor = null;
            if (viewport.IsMouseCaptured) viewport.ReleaseMouseCapture();
        }

        /// <summary>ホイール入力でポインター位置を基準に拡大縮小し、スライダーにも反映する。</summary>
        private void ZoomAtPointer(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            if (IsFit) return;
            EndPan();
            Point imagePoint = e.GetPosition(image);
            Point pointer = e.GetPosition(viewport);
            zoom.Value = Math.Clamp(zoom.Value * Math.Pow(1.1, e.Delta / 120.0), zoom.Minimum, zoom.Maximum);
            viewport.UpdateLayout();
            Point transformed = image.TranslatePoint(imagePoint, viewport);
            viewport.ScrollToHorizontalOffset(viewport.HorizontalOffset + transformed.X - pointer.X);
            viewport.ScrollToVerticalOffset(viewport.VerticalOffset + transformed.Y - pointer.Y);
        }

        /// <summary>同梱音声の選択、再生、停止、音量操作を作成する。</summary>
        private StackPanel CreateAudioToolbar()
        {
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
            toolbar.Children.Add(new TextBlock { Text = "音声", Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center });
            string soundDirectory = Path.Combine(AppContext.BaseDirectory, "Sound");
            sounds.ItemsSource = Directory.Exists(soundDirectory)
                ? Directory.GetFiles(soundDirectory, "*.wav").Select(Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            if (sounds.Items.Count > 0) sounds.SelectedIndex = 0;
            toolbar.Children.Add(sounds);
            var play = new Button { Content = "再生", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            play.Click += (_, _) => PlaySound(false);
            toolbar.Children.Add(play);
            var loop = new Button { Content = "ループ", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            loop.Click += (_, _) => PlaySound(true);
            toolbar.Children.Add(loop);
            var stop = new Button { Content = "全停止", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            stop.Click += (_, _) => audio.StopAll();
            toolbar.Children.Add(stop);
            toolbar.Children.Add(new TextBlock { Text = "音量", Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center });
            var volume = new Slider { Minimum = 0, Maximum = 1, Value = audio.Volume, Width = 150, VerticalAlignment = VerticalAlignment.Center };
            volume.ValueChanged += (_, _) => audio.Volume = volume.Value;
            toolbar.Children.Add(volume);
            return toolbar;
        }

        /// <summary>選択した音声を単発またはループで追加再生する。</summary>
        private void PlaySound(bool loop)
        {
            if (!(sounds.SelectedItem is string fileName)) return;
            try
            {
                audio.Play(Path.Combine(AppContext.BaseDirectory, "Sound", fileName), loop);
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "音声再生エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>ファイル選択ダイアログを開く。</summary>
        private void SelectFile()
        {
            var dialog = new OpenFileDialog { Filter = "SVGファイル (*.svg)|*.svg", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) LoadFile(dialog.FileName);
        }

        /// <summary>共用文字パターンの編集画面を開き、表示済みの文字へ編集結果を反映する。</summary>
        private void OpenPatternEditor()
        {
            if (patternEditor != null) { patternEditor.Activate(); return; }
            patternEditor = new NumberWindowPatternEditorWindow { Owner = this };
            patternEditor.PatternsChanged += (_, _) =>
            {
                if (document == null) return;
                foreach (var layer in document.Layers)
                    if (windowTexts.TryGetValue(layer.InternalId, out string text)) document.SetNumberWindowText(layer, text);
                    else if (document.GetState(layer).NumberWindow == NumberWindowPattern.Digits)
                        document.SetNumberWindowPattern(layer, NumberWindowPattern.Digits);
            };
            patternEditor.Closed += (_, _) => patternEditor = null;
            patternEditor.Show();
        }

        /// <summary>新しいSVGを読み込み画面全体を更新する。</summary>
        private void LoadFile(string path)
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                var loadedDocument = new SvgPanelLoader().Load(fullPath);
                document = loadedDocument;
                windowTexts.Clear();
                currentPath = fullPath;
                reload.IsEnabled = true;
                image.SetDocument(document);
                layers.ItemsSource = document.Layers;
                layers.SelectedIndex = document.Layers.Count > 1 ? 1 : 0;
                messages.Text = string.Join(Environment.NewLine, document.Messages);
                if (NumberWindowCharacterPatterns.DefaultLoadError != null)
                    messages.AppendText(Environment.NewLine + "文字パターンは組込値を使用。" + NumberWindowCharacterPatterns.DefaultLoadError.Message);
                Title = "SVG動作検証 - " + Path.GetFileName(path);
                ResetPlacement();
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "SVG読み込みエラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>存在するラベルだけの操作UIを作成する。</summary>
        private void ShowLayer()
        {
            controls.Children.Clear();
            if (document == null || !(layers.SelectedItem is SvgPart layer)) return;
            var operations = document.GetOperations(layer).ToList();
            information.Text = $"レイヤー {layer.Label ?? layer.ElementName} / ID {layer.Id ?? "(未指定)"}\n" + string.Join(Environment.NewLine, operations.GroupBy(p => p.Label).Select(g => $"{g.Key} ×{g.Count()}\n  {string.Join(", ", g.Select(p => p.Id ?? "(ID未指定)" ))}"));
            foreach (var label in new[] { "Lever_Handle", "KeyLever_Handle", "KeyLever_Key" }.Where(label => operations.Any(p => p.Label == label)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
                row.Children.Add(new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center });
                foreach (int angle in new[] { -35, 0, 35 })
                {
                    var button = new Button { Content = (angle == -35 ? "L" : angle == 0 ? "N" : "R") + " " + angle + "°", Margin = new Thickness(2), Padding = new Thickness(4) };
                    button.Click += (_, _) => { document.SetAngle(layer, label, angle); UpdateState(layer); };
                    row.Children.Add(button);
                }
                controls.Children.Add(row);
            }
            var state = document.GetState(layer);
            if (operations.Any(p => p.Label == "KeyLever_Key")) AddToggle("キー表示", state.KeyVisible, value => document.SetKeyVisible(layer, value), layer);
            if (operations.Any(p => p.Label == "Button")) AddToggle("ボタン押下", state.ButtonPressed, value => document.SetButtonPressed(layer, value), layer);
            foreach (var label in new[] { "TrackLight", "OtherLight" }.Where(label => operations.Any(p => p.Label == label)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
                row.Children.Add(new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center });
                var combo = new ComboBox { Width = 145, ItemsSource = label == "TrackLight" ? new[] { "初期色", "消灯", "鎖錠", "在線" } : new[] { "初期色", "消灯", "信号・定位", "反位", "故障" }, SelectedIndex = (label == "TrackLight" ? state.TrackLight : state.OtherLight) + 1 };
                combo.SelectionChanged += (_, _) => { document.SetLight(layer, label, combo.SelectedIndex - 1); UpdateState(layer); };
                row.Children.Add(combo);
                controls.Children.Add(row);
            }
            if (operations.Any(p => p.Label == "NumberWindow"))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
                row.Children.Add(new TextBlock { Text = "NumberWindow", Width = 130, VerticalAlignment = VerticalAlignment.Center });
                var combo = new ComboBox { Width = 145, ItemsSource = new[] { "全消灯", "全点灯", "市松模様", "01234567" }, SelectedIndex = state.NumberWindow.HasValue ? (int)state.NumberWindow.Value : -1 };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex < 0 || combo.SelectedIndex > 3) return;
                    document.SetNumberWindowPattern(layer, (NumberWindowPattern)combo.SelectedIndex);
                    windowTexts.Remove(layer.InternalId);
                    UpdateState(layer);
                };
                row.Children.Add(combo);
                controls.Children.Add(row);
                var textRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
                var textInput = new TextBox { Width = 190, Text = windowTexts.TryGetValue(layer.InternalId, out string text) ? text : "", Margin = new Thickness(2) };
                var showText = new Button { Content = "文字表示", Margin = new Thickness(2), Padding = new Thickness(4) };
                showText.Click += (_, _) =>
                {
                    combo.SelectedIndex = -1;
                    windowTexts[layer.InternalId] = textInput.Text;
                    document.SetNumberWindowText(layer, textInput.Text);
                    UpdateState(layer);
                };
                textRow.Children.Add(textInput);
                textRow.Children.Add(showText);
                controls.Children.Add(textRow);
            }
            UpdateState(layer);
        }

        /// <summary>チェック操作を追加する。</summary>
        private void AddToggle(string label, bool initial, Action<bool> action, SvgPart layer)
        {
            var toggle = new CheckBox { Content = label, IsChecked = initial, Margin = new Thickness(4) };
            toggle.Click += (_, _) => { action(toggle.IsChecked == true); UpdateState(layer); };
            controls.Children.Add(toggle);
        }

        /// <summary>表示灯の状態名を取得する。</summary>
        private static string LightName(int value, bool other)
        {
            if (value < 0) return "初期色";
            return (other ? new[] { "消灯", "信号・定位", "反位", "故障" } : new[] { "消灯", "鎖錠", "在線" })[value];
        }

        /// <summary>現在の操作状態を表示する。</summary>
        private void UpdateState(SvgPart layer)
        {
            var state = document.GetState(layer);
            status.Text = $"現在状態\nレバー {state.LeverAngle}° / キーレバー {state.KeyLeverAngle}°\nキー {state.KeyAngle}° / 表示 {state.KeyVisible}\nボタン {state.ButtonPressed}\nTrackLight {LightName(state.TrackLight, false)} / OtherLight {LightName(state.OtherLight, true)}\nNumberWindow {state.NumberWindow?.ToString() ?? "任意パターン"}\n入れ子の変形は外側優先。詳細はログ参照。";
        }
    }
}
