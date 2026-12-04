using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SVGの手動検証とサーバー状態の表示・操作を行う画面。</summary>
    public sealed partial class SvgTestWindow : Window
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
        private readonly Border loadingOverlay = new Border { Visibility = Visibility.Collapsed, Background = Brushes.Transparent };
        private readonly ScrollViewer viewport = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0))
        };
        private bool isPanning;
        private Point panStart;
        private Point panOffset;
        private SvgPanelDocument document;
        private string currentPath;
        private ReceiveWindow receiver;
        private readonly ReceiveClient client;
        private readonly bool ownsClient;
        private readonly bool debugMode;
        private readonly System.Windows.Threading.DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private SvgTestWindow debugWindow;
        private readonly ComboBox dataMode = new() { Width = 125, Margin = new Thickness(4), ItemsSource = new[] { "手動モード", "サーバーデータ" }, SelectedIndex = 0 };
        private readonly TextBlock connectionStatus = new() { Text = "未接続", Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
        private SvgPanelController controller;
        private bool? displayedConnectionHealthy;
        private SvgPart pressedLayer;
        private PanelOperation pendingRelease;
        private bool localRouteButtonPressed;
        private bool localOnlyButtonPressed;
        private CancellationTokenSource loadCancellation;
        private int loadVersion;
        private bool closed;
        private bool closing;
        private Task pendingOperations = Task.CompletedTask;
        private NumberWindowPatternEditorWindow patternEditor;
        private readonly System.Collections.Generic.Dictionary<string, string> windowTexts = new();

        /// <summary>任意の初期SVGパスを指定して検証画面を作る。</summary>
        public SvgTestWindow(string initialPath = null, ReceiveClient sharedClient = null, bool debugMode = true)
        {
            client = sharedClient ?? new ReceiveClient();
            ownsClient = sharedClient == null;
            this.debugMode = debugMode;
            Title = WindowTitle.Create(string.IsNullOrWhiteSpace(initialPath)
                ? "準備中"
                : (debugMode ? "SVGデバッグ - " : "") + GetPanelName(initialPath));
            Width = 1200;
            Height = 800;
            WindowPositionStore.Track(this, () => WindowPositionStore.SvgKey(debugMode, currentPath ?? initialPath), CaptureView);
            PreviewKeyDown += ToggleDisplayMode;
            var root = new DockPanel();
            var toolbar = new WrapPanel { Orientation = Orientation.Horizontal };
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
                    receiver = new ReceiveWindow(client) { Owner = this };
                    receiver.Closed += (_, _) => receiver = null;
                    receiver.Show();
                }
                else receiver.Activate();
            };
            toolbar.Children.Add(receive);
            toolbar.Children.Add(dataMode);
            toolbar.Children.Add(connectionStatus);
            dataMode.SelectionChanged += (_, _) =>
            {
                ReleasePanelButton();
                controller?.ResetOriginPresentation();
                controls.IsEnabled = !IsServerMode;
                displayedConnectionHealthy = null;
                if (IsServerMode) ApplySnapshot(client.State.Snapshot, false);
                ShowLayer();
            };
            client.State.Changed += OnReceived;
            client.StatusChanged += OnConnectionStatus;
            connectionTimer.Tick += (_, _) =>
            {
                UpdateConnectionLight();
                PollTrialHold();
                if (!closing && !closed && IsServerMode) controller?.FlushPendingOperationSounds();
            };
            connectionTimer.Start();
            image.MouseDown += OperatePanel;
            image.MouseUp += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Right) ReleasePanelButton();
            };
            image.LostMouseCapture += (_, _) => ReleasePanelButton();
            Deactivated += (_, _) => ReleasePanelButton();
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
            if (!debugMode)
            {
                root.Children.Remove(toolbar);
                root.Children.Remove(audioToolbar);
                root.Children.Remove(sidebar);
                dataMode.SelectedIndex = 1;
                var debugHold = new DebugHoldGesture(this, OpenDebugWindow, () =>
                {
                    if (!string.IsNullOrWhiteSpace(currentPath)) LoadFile(currentPath);
                });
                viewport.MouseDown += (_, e) =>
                {
                    if (e.ChangedButton != MouseButton.Right || closing) return;
                    debugHold.Begin(e);
                    e.Handled = true;
                };
            }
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
            loadingOverlay.Child = new Border
            {
                Background = Brushes.White,
                Padding = new Thickness(24),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "読み込み中", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center }
            };
            var displayHost = new Grid();
            displayHost.Children.Add(viewport);
            displayHost.Children.Add(loadingOverlay);
            root.Children.Add(displayHost);
            Content = root;
            audio.PlaybackFailed += exception => MessageBox.Show(this, exception.Message, "音声再生エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            Closing += async (_, e) =>
            {
                if (closed) return;
                e.Cancel = true;
                if (closing) return;
                closing = true;
                trialHold.End();
                if (trialWindow != null) await trialWindow.StopAsync();
                trialWindow?.Close();
                connectionTimer.Stop();
                loadVersion++;
                loadCancellation?.Cancel();
                loadCancellation = null;
                SetLoading(false);
                IsEnabled = false;
                var release = pendingRelease;
                if (release == null) ReleasePanelButton();
                else
                {
                    pendingRelease = null;
                    pressedLayer = null;
                    if (image.IsMouseCaptured) image.ReleaseMouseCapture();
                }
                if (release != null) await client.SendOperationAsync(release);
                await pendingOperations;
                closed = true;
                client.State.Changed -= OnReceived;
                client.StatusChanged -= OnConnectionStatus;
                patternEditor?.Close();
                receiver?.Close();
                if (ownsClient) await client.DisposeAsync();
                audio.Dispose();
                _ = Dispatcher.BeginInvoke(new Action(Close));
            };
            layers.SelectionChanged += (_, _) => ShowLayer();
            if (!string.IsNullOrWhiteSpace(initialPath)) Loaded += (_, _) => LoadFile(initialPath);
        }

        /// <summary>サーバー受信値を使用するモードかを取得する。</summary>
        private bool IsServerMode => dataMode.SelectedIndex == 1;

        /// <summary>受信処理をUIスレッドへ移し、手動モードでは表示を維持する。</summary>
        private void OnReceived(ReceiveSnapshot snapshot)
        {
            Dispatcher.BeginInvoke(new Action(() => { if (!closed && !closing && IsServerMode) ApplySnapshot(client.State.Snapshot, true); }));
        }

        /// <summary>接続状態を表示し、ネットワーク異常灯へ反映する。</summary>
        private void OnConnectionStatus(string text)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed) return;
                connectionStatus.Text = text;
                UpdateConnectionLight();
            }));
        }

        /// <summary>実接続と定時受信の正常・異常が変わったときだけ通信異常表示灯へ反映する。</summary>
        private void UpdateConnectionLight()
        {
            if (closing || closed || !IsServerMode || controller == null) return;
            if (!client.IsConnected && trialSimulation == null) controller.ResetOriginPresentation();
            bool healthy = trialSimulation != null || (client.IsConnected && client.State.HasRecentScheduledData);
            if (displayedConnectionHealthy == healthy) return;
            controller.UpdateConnection(healthy);
            displayedConnectionHealthy = healthy;
        }

        /// <summary>受信値を表示し、選択レイヤーの情報も更新する。</summary>
        private void ApplySnapshot(ReceiveSnapshot snapshot, bool playSounds)
        {
            controller?.Apply(snapshot, playSounds);
            if (document != null && controller != null)
            {
                messages.Text = string.Join(Environment.NewLine, document.Messages.Concat(controller.Messages));
                if (NumberWindowCharacterPatterns.DefaultLoadError != null)
                    messages.AppendText(Environment.NewLine + "文字パターンは組込値を使用。" + NumberWindowCharacterPatterns.DefaultLoadError.Message);
            }
            // ローカルだけの押下は、受信の有無にかかわらずマウス解放まで維持する。
            if (pressedLayer != null && localOnlyButtonPressed) document?.SetButtonPressed(pressedLayer, true);
            if (pressedLayer != null && !localRouteButtonPressed && !localOnlyButtonPressed && pendingRelease == null && controller?.HasReceivedOperation(pressedLayer) == true)
            {
                pressedLayer = null;
                if (image.IsMouseCaptured) image.ReleaseMouseCapture();
            }
            UpdateConnectionLight();
            if (layers.SelectedItem is SvgPart layer) UpdateState(layer);
        }

        /// <summary>レイヤー全体の当たり判定から操作を行う。</summary>
        private void OperatePanel(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return;
            if (closing || pressedLayer != null || document == null || trialSimulation != null || TrialRunning) return;
            var layer = image.HitTestLayer(e.GetPosition(image));
            if (layer == null) return;
            layers.SelectedItem = layer;
            bool right = e.ChangedButton == MouseButton.Right;
            if (!debugMode)
            {
                bool operable = document.GetOperations(layer).Any(part => part.Label == "Lever_Handle"
                    || part.Label == "KeyLever_Handle" || part.Label == "KeyLever_Key" || SvgPanelDocument.IsButtonLabel(part.Label));
                if (!operable) return;
                e.Handled = true;
            }
            if (IsServerMode && controller.IsRouteCancellationAction(layer))
            {
                if (!image.CaptureMouse()) return;
                pressedLayer = layer;
                localOnlyButtonPressed = true;
                SetManualButton(layer, true);
                var cancellation = controller.HandleRouteCancellation(layer, client.IsConnected);
                UpdateState(layer);
                if (cancellation != null) SendOperation(cancellation, layer);
            }
            else if (IsServerMode && client.IsConnected && controller.HasReceivedOperation(layer))
            {
                var operation = controller.CreateOperation(layer, right, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                if (operation == null) return;
                if (controller.IsLegacyRouteButton(layer) || operation.Collection == "PhysicalButtons" || operation.Collection == "IlluminatedButtons")
                {
                    if (!image.CaptureMouse()) return;
                    pressedLayer = layer;
                    pendingRelease = controller.CreateOperation(layer, right, false, true);
                    localRouteButtonPressed = controller.IsLegacyRouteButton(layer);
                    if (localRouteButtonPressed)
                    {
                        controller.SetLegacyButtonPressed(layer, true);
                        UpdateState(layer);
                    }
                }
                SendOperation(operation, layer);
            }
            else
            {
                var operations = document.GetOperations(layer).ToList();
                if (!debugMode && !operations.Any(part => SvgPanelDocument.IsButtonLabel(part.Label))) return;
                var state = document.GetState(layer);
                bool keySoundPlayed = false;
                if (debugMode && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && operations.Any(part => part.Label == "KeyLever_Key"))
                    SetManualKeyVisible(layer, !state.KeyVisible);
                else if (debugMode) foreach (string label in new[] { "Lever_Handle", "KeyLever_Handle", "KeyLever_Key" })
                {
                    if (!operations.Any(part => part.Label == label)) continue;
                    int angle = label == "Lever_Handle" ? state.LeverAngle : label == "KeyLever_Handle" ? state.KeyLeverAngle : state.KeyAngle;
                    int rotationAngle = SvgPanelDocument.GetRotationAngle(label);
                    int target = document.GetNextLeverPosition(layer, angle / rotationAngle + 1, right);
                    if (target < 0) continue;
                    int targetAngle = (target - 1) * rotationAngle;
                    SetManualAngle(layer, label, targetAngle, label == "Lever_Handle" || !keySoundPlayed);
                    if (label != "Lever_Handle" && angle != targetAngle) keySoundPlayed = true;
                }
                if (operations.Any(part => SvgPanelDocument.IsButtonLabel(part.Label)) && image.CaptureMouse())
                {
                    pressedLayer = layer;
                    localOnlyButtonPressed = true;
                    SetManualButton(layer, true);
                }
                UpdateState(layer);
            }
            e.Handled = true;
        }

        /// <summary>現在のSVGに対応するデバッグ画面を一つだけ開く。</summary>
        private void OpenDebugWindow()
        {
            if (TrialRunning || trialSimulation != null) return;
            if (debugWindow != null) { debugWindow.Activate(); return; }
            debugWindow = new SvgTestWindow(currentPath, client) { Owner = this };
            debugWindow.Closed += (_, _) => debugWindow = null;
            debugWindow.Show();
        }

        /// <summary>キャプチャ喪失やモード切替でも押下した元のボタンを解放する。</summary>
        private void ReleasePanelButton()
        {
            var layer = pressedLayer;
            var operation = pendingRelease;
            bool local = localRouteButtonPressed;
            localRouteButtonPressed = false;
            localOnlyButtonPressed = false;
            pressedLayer = null;
            pendingRelease = null;
            if (image.IsMouseCaptured) image.ReleaseMouseCapture();
            if (layer == null) return;
            if (local && document != null) { controller.SetLegacyButtonPressed(layer, false); UpdateState(layer); }
            if (operation != null) SendOperation(operation, local ? layer : null);
            else if (!local && document != null) { SetManualButton(layer, false); UpdateState(layer); }
        }

        /// <summary>既存の通信契約で操作を送り、失敗を画面へ通知する。</summary>
        private void SendOperation(PanelOperation operation, SvgPart localLayer = null)
        {
            pendingOperations = Task.WhenAll(pendingOperations, SendOperationAsync(operation, localLayer));
        }

        /// <summary>送信完了を待機し、画面の終了前に操作を完了させる。</summary>
        private async Task SendOperationAsync(PanelOperation operation, SvgPart localLayer)
        {
            var operationController = controller;
            var forgetOrigin = operationController?.RememberLocalOperation(localLayer, operation);
            if (!await client.SendOperationAsync(operation) && !closed && !closing)
            {
                forgetOrigin?.Invoke();
                if (localLayer != null) operationController?.ForgetLocalEcho(localLayer);
                connectionStatus.Text = "操作を送信できませんでした";
            }
        }

        /// <summary>全ページを表示領域へ収めるモードかどうか。</summary>
        private bool IsFit => displayMode.SelectedIndex == 0;

        /// <summary>文字入力中以外のFキーでフィット表示と自由表示を切り替える。</summary>
        private void ToggleDisplayMode(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.F || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None
                || Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is PasswordBox || closing) return;
            displayMode.SelectedIndex = IsFit ? 1 : 0;
            e.Handled = true;
        }

        /// <summary>読み込み済みの盤の表示モード、倍率と現在位置を取得する。</summary>
        private WindowPositionStore.PanelViewState CaptureView()
        {
            if (document == null) return null;
            return new WindowPositionStore.PanelViewState
            {
                IsFit = IsFit,
                Zoom = zoom.Value,
                HorizontalOffset = viewport.HorizontalOffset,
                VerticalOffset = viewport.VerticalOffset
            };
        }

        /// <summary>保存済みの盤表示を復元し、不正な倍率や位置は初期値へ補正する。</summary>
        private void RestoreView(WindowPositionStore.PanelViewState view)
        {
            displayMode.SelectedIndex = view?.IsFit == false ? 1 : 0;
            ResetPlacement();
            if (IsFit || view == null) return;
            zoom.Value = double.IsFinite(view.Zoom) ? Math.Clamp(view.Zoom, zoom.Minimum, zoom.Maximum) : 1;
            viewport.UpdateLayout();
            viewport.ScrollToHorizontalOffset(double.IsFinite(view.HorizontalOffset) ? Math.Max(0, view.HorizontalOffset) : 0);
            viewport.ScrollToVerticalOffset(double.IsFinite(view.VerticalOffset) ? Math.Max(0, view.VerticalOffset) : 0);
        }

        /// <summary>表示モードに合わせて倍率とページ中央の配置を初期化する。</summary>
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
            if (closing || e.ChangedButton != MouseButton.Middle) return;
            var point = e.GetPosition(viewport);
            if (!debugMode) trialHold.Begin(point.X, point.Y, trialTime.Elapsed);
            if (IsFit) { if (!debugMode) { viewport.CaptureMouse(); e.Handled = true; } return; }
            if (!viewport.CaptureMouse()) { trialHold.End(); return; }
            panStart = e.GetPosition(viewport);
            panOffset = new Point(viewport.HorizontalOffset, viewport.VerticalOffset);
            isPanning = true;
            viewport.Cursor = Cursors.SizeAll;
            e.Handled = true;
        }

        /// <summary>中ボタンドラッグの移動量に合わせて表示範囲を移動する。</summary>
        private void MovePan(object sender, MouseEventArgs e)
        {
            var point = e.GetPosition(viewport);
            if (e.MiddleButton == MouseButtonState.Pressed) trialHold.Move(point.X, point.Y, trialTime.Elapsed);
            else trialHold.End();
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
            if (e.ChangedButton != MouseButton.Middle || (debugMode && !isPanning)) return;
            EndPan();
            e.Handled = true;
        }

        /// <summary>パン状態とマウスキャプチャを解除する。</summary>
        private void EndPan()
        {
            trialHold.End();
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

        /// <summary>操作音をSoundフォルダーから単発再生する。</summary>
        private void PlayOperationSound(string fileName)
        {
            try { audio.Play(Path.Combine(AppContext.BaseDirectory, "Sound", fileName), false); }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "音声再生エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>従来の候補から手動操作音を選ぶ。</summary>
        private void PlayManualSound(string prefix, int count) => PlayOperationSound($"{prefix}_{Random.Shared.Next(1, count + 1):00}.wav");

        /// <summary>手動てこの角度が変わったときに対応する操作音を鳴らす。</summary>
        private void SetManualAngle(SvgPart layer, string label, int angle, bool playSound = true)
        {
            if (!document.IsLeverPositionAllowed(layer, angle / SvgPanelDocument.GetRotationAngle(label) + 1)) return;
            var state = document.GetState(layer);
            int previous = label == "Lever_Handle" ? state.LeverAngle : label == "KeyLever_Handle" ? state.KeyLeverAngle : state.KeyAngle;
            document.SetAngle(layer, label, angle);
            if (previous == angle || !playSound) return;
            if (label != "Lever_Handle") PlayManualSound("keychain", 9);
            PlayManualSound("switch", 8);
        }

        /// <summary>手動ボタンの押下状態が変わったときだけ押下・解放音を鳴らす。</summary>
        private void SetManualButton(SvgPart layer, bool pressed)
        {
            bool previous = document.GetState(layer).ButtonPressed;
            document.SetButtonPressed(layer, pressed);
            if (previous != pressed)
            {
                if (document.IsSquareButton(layer)) PlayOperationSound(SvgPanelDocument.SquareButtonSound(pressed));
                else PlayManualSound(pressed ? "push" : "pull", 12);
            }
        }

        /// <summary>手動の鍵の挿抜時に従来の鍵束音と挿抜音を鳴らす。</summary>
        private void SetManualKeyVisible(SvgPart layer, bool visible)
        {
            bool previous = document.GetState(layer).KeyVisible;
            document.SetKeyVisible(layer, visible);
            if (previous == visible) return;
            PlayManualSound("keychain", 9);
            PlayManualSound(visible ? "insert" : "remove", 5);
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
                if (IsServerMode) { ApplySnapshot(client.State.Snapshot, false); return; }
                foreach (var layer in document.Layers)
                    if (windowTexts.TryGetValue(layer.InternalId, out string text)) document.SetNumberWindowText(layer, text);
                    else if (document.GetState(layer).NumberWindow == NumberWindowPattern.Digits)
                        document.SetNumberWindowPattern(layer, NumberWindowPattern.Digits);
            };
            patternEditor.Closed += (_, _) => patternEditor = null;
            patternEditor.Show();
        }

        /// <summary>SVGを別スレッドで読み込み、最新の要求だけをUIへ反映する。</summary>
        private async void LoadFile(string path)
        {
            if (closing || closed || TrialRunning) return;
            trialWindow?.Close();
            loadCancellation?.Cancel();
            using var cancellation = new CancellationTokenSource();
            loadCancellation = cancellation;
            int version = ++loadVersion;
            ReleasePanelButton();
            EndPan();
            SetLoading(true);
            try
            {
                string fullPath = Path.GetFullPath(path);
                Title = WindowTitle.Create((debugMode ? "SVGデバッグ - " : "") + GetPanelName(fullPath));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                cancellation.Token.ThrowIfCancellationRequested();
                var loadedDocument = await new SvgPanelLoader().LoadFrozenAsync(fullPath, cancellation.Token);
                if (closing || closed || version != loadVersion) return;
                var savedView = string.Equals(currentPath, fullPath, StringComparison.OrdinalIgnoreCase)
                    ? CaptureView()
                    : WindowPositionStore.ReadView(WindowPositionStore.SvgKey(debugMode, fullPath));
                loadedDocument.MakeEditable();
                ReleasePanelButton();
                document = loadedDocument;
                controller = new SvgPanelController(document);
                displayedConnectionHealthy = null;
                controller.SoundRequested += PlayOperationSound;
                if (!debugMode) ResetServerDisplay();
                windowTexts.Clear();
                currentPath = fullPath;
                reload.IsEnabled = true;
                image.SetDocument(document);
                layers.ItemsSource = document.Layers;
                layers.SelectedIndex = document.Layers.Count > 1 ? 1 : 0;
                messages.Text = string.Join(Environment.NewLine, document.Messages.Concat(controller.Messages));
                if (IsServerMode) ApplySnapshot(trialSimulation?.Snapshot ?? client.State.Snapshot, false);
                if (NumberWindowCharacterPatterns.DefaultLoadError != null)
                    messages.AppendText(Environment.NewLine + "文字パターンは組込値を使用。" + NumberWindowCharacterPatterns.DefaultLoadError.Message);
                Title = WindowTitle.Create((debugMode ? "SVGデバッグ - " : "") + GetPanelName(path));
                RestoreView(savedView);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception exception)
            {
                if (closing || closed || version != loadVersion) return;
                Title = document == null ? WindowTitle.Create("準備中") : WindowTitle.Create((debugMode ? "SVGデバッグ - " : "") + GetPanelName(currentPath));
                SetLoading(false);
                MessageBox.Show(this, exception.Message, "SVG読み込みエラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (version == loadVersion)
                {
                    loadCancellation = null;
                    SetLoading(false);
                }
            }
        }

        /// <summary>読み込み中の盤を半透明にし、操作を遮る進捗表示を切り替える。</summary>
        private void SetLoading(bool loading)
        {
            image.Opacity = loading ? 0.45 : 1;
            loadingOverlay.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>SVGファイル名から駅番号を除き、駅名と用途名をそのまま繋げる。</summary>
        private static string GetPanelName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            var match = Regex.Match(name, @"^[^_]*\d_(?<station>[^-]+)(?:-(?<purpose>.+))?$");
            return match.Success ? match.Groups["station"].Value + match.Groups["purpose"].Value : name;
        }

        /// <summary>受信前の通常画面を消灯・中立・ボタン解放の状態にする。</summary>
        private void ResetServerDisplay()
        {
            foreach (var layer in document.Layers)
            {
                document.SetAngle(layer, "Lever_Handle", 0);
                document.SetAngle(layer, "KeyLever_Handle", 0);
                document.SetAngle(layer, "KeyLever_Key", 0);
                document.SetButtonPressed(layer, false);
                document.SetLight(layer, "TrackLight", 0);
                document.SetLight(layer, "OtherLight", 0);
                document.SetLight(layer, "AcrylicLight", 0);
                foreach (string label in SvgPanelDocument.ButtonLampLabels) document.SetButtonLamp(layer, label, false);
                document.SetNumberWindowPattern(layer, NumberWindowPattern.Off);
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
                int rotationAngle = SvgPanelDocument.GetRotationAngle(label);
                foreach (int angle in new[] { -rotationAngle, 0, rotationAngle })
                {
                    var button = new Button { Content = (angle < 0 ? "L" : angle == 0 ? "N" : "R") + " " + angle + "°", Margin = new Thickness(2), Padding = new Thickness(4) };
                    button.IsEnabled = document.IsLeverPositionAllowed(layer, angle / rotationAngle + 1);
                    button.Click += (_, _) => { SetManualAngle(layer, label, angle); UpdateState(layer); };
                    row.Children.Add(button);
                }
                controls.Children.Add(row);
            }
            var state = document.GetState(layer);
            if (operations.Any(p => p.Label == "KeyLever_Key")) AddToggle("キー表示", state.KeyVisible, value => SetManualKeyVisible(layer, value), layer);
            if (operations.Any(p => SvgPanelDocument.IsButtonLabel(p.Label))) AddToggle("ボタン押下", state.ButtonPressed, value => SetManualButton(layer, value), layer);
            foreach (string label in SvgPanelDocument.ButtonLampLabels.Where(label => operations.Any(p => p.Label == label)))
            {
                bool lit = label == "ButtonLamp" ? state.ButtonLamp : label == "ButtonUpperLamp" ? state.ButtonUpperLamp : state.ButtonLowerLamp;
                string caption = label == "ButtonLamp" ? "単灯" : label == "ButtonUpperLamp" ? "上灯" : "下灯";
                AddToggle(caption + " 点灯", lit, value => document.SetButtonLamp(layer, label, value), layer);
            }
            foreach (var label in new[] { "TrackLight", "OtherLight", "AcrylicLight" }.Where(label => operations.Any(p => p.Label == label)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
                row.Children.Add(new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center });
                string[] lightNames = label switch
                {
                    "TrackLight" => new[] { "初期色", "消灯", "鎖錠", "在線" },
                    "OtherLight" => new[] { "初期色", "消灯", "本線信号・定位", "反位", "故障", "入換信号" },
                    _ => new[] { "初期色", "消灯", "点灯" }
                };
                int lightState = label switch
                {
                    "TrackLight" => state.TrackLight,
                    "OtherLight" => state.OtherLight,
                    _ => state.AcrylicLight
                };
                var combo = new ComboBox { Width = 145, ItemsSource = lightNames, SelectedIndex = lightState + 1 };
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
            return (other ? new[] { "消灯", "本線信号・定位", "反位", "故障", "入換信号" } : new[] { "消灯", "鎖錠", "在線" })[value];
        }

        /// <summary>現在の操作状態を表示する。</summary>
        private void UpdateState(SvgPart layer)
        {
            var state = document.GetState(layer);
            status.Text = $"現在状態\nレバー {state.LeverAngle}° / キーレバー {state.KeyLeverAngle}°\nキー {state.KeyAngle}° / 表示 {state.KeyVisible}\nボタン {state.ButtonPressed} / 単灯 {state.ButtonLamp} / 上 {state.ButtonUpperLamp} / 下 {state.ButtonLowerLamp}\nTrackLight {LightName(state.TrackLight, false)} / OtherLight {LightName(state.OtherLight, true)}\nAcrylicLight {(state.AcrylicLight < 0 ? "初期色" : state.AcrylicLight == 0 ? "消灯" : "点灯")}\nNumberWindow {state.NumberWindow?.ToString() ?? "任意パターン"}\n入れ子の変形は外側優先。詳細はログ参照。";
        }
    }
}
