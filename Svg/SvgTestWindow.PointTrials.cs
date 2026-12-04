#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.PointTrials;

namespace Tatehama_Interlocking_Panel.Svg;

public sealed partial class SvgTestWindow
{
    private readonly StationaryMiddleHold trialHold = new();
    private readonly System.Diagnostics.Stopwatch trialTime = System.Diagnostics.Stopwatch.StartNew();
    private PointTrialWindow? trialWindow;
    private TrialSimulation? trialSimulation;
    private bool TrialRunning => trialWindow?.IsRunning == true;
    /// <summary>Explicit isolated entry; does not create StationSelectionWindow or connect/authenticate.</summary>
    public static SvgTestWindow CreatePointTrialDemo(string path)
    {
        var window = new SvgTestWindow(path, debugMode: false);
        window.trialSimulation = new TrialSimulation();
        window.Title = "TH999 合成模擬盤（外部接続なし）";
        return window;
    }
    private void PollTrialHold()
    {
        if (debugMode || closing || closed) return;
        if (Mouse.MiddleButton != MouseButtonState.Pressed) { trialHold.End(); return; }
        var point = Mouse.GetPosition(viewport);
        trialHold.Move(point.X, point.Y, trialTime.Elapsed);
        if (!trialHold.Poll(trialTime.Elapsed)) return;
        EndPan();
        OpenPointTrialWindow();
    }
    private void OpenPointTrialWindow()
    {
        if (trialWindow != null) { trialWindow.Activate(); return; }
        ITrialPanel? panel = trialSimulation != null && document != null ? new SimulationPanel(this, trialSimulation) : null;
        trialWindow = new PointTrialWindow(panel) { Owner = this };
        trialWindow.Closed += (_, _) => trialWindow = null;
        trialWindow.Show();
    }
    private void RefreshSimulation()
    {
        if (trialSimulation != null && controller != null) ApplySnapshot(trialSimulation.Snapshot, false);
    }
    private sealed class SimulationPanel(SvgTestWindow owner, TrialSimulation simulation) : ITrialPanel
    {
        private readonly Dictionary<string, PanelOperation> releases = new();
        public bool IsIsolatedSimulation => ReferenceEquals(owner.trialSimulation, simulation);
        public TrialFrame Current
        {
            get
            {
                bool clear = owner.document != null && owner.document.Layers.Where(l => l.Label == "TH999_CABLE-FAILURE")
                    .Select(l => owner.document.GetState(l).OtherLight == 0).SingleOrDefault();
                return simulation.Current with { CableClear = clear };
            }
        }
        public event Action<TrialFrame>? Received { add => simulation.Received += value; remove => simulation.Received -= value; }
        private SvgPart? Layer(string name) => owner.document.Layers.Where(l => l.Label == name).SingleOrDefault();
        public string? Validate(TrialRoute route)
        {
            var layer = Layer(route.OriginLayer);
            if (layer == null || !owner.controller.HasReceivedOperation(layer)) return "発点・てこの対象SVG設備なし";
            if (route.CancelLayer != null && (Layer(route.CancelLayer) is not SvgPart cancel || !owner.controller.IsRouteCancellationAction(cancel))) return "取消ボタンの対応根拠なし";
            if (route.Destination != null && (Layer(route.Destination) is not SvgPart destination || !owner.controller.HasReceivedOperation(destination))) return "着点の対象SVG設備なし";
            return null;
        }
        public async Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!IsIsolatedSimulation || owner.closed) return false;
            owner.RefreshSimulation();
            var layer = Layer(route.OriginLayer);
            if (layer == null) return false;
            PanelOperation? operation;
            if (restore && route.CancelLayer != null)
            {
                var cancel = Layer(route.CancelLayer);
                if (cancel == null) return false;
                owner.controller.HandleRouteCancellation(cancel, true);
                operation = owner.controller.HandleRouteCancellation(layer, true);
            }
            else if (restore)
            {
                if (!owner.document.IsLeverPositionAllowed(layer, 1)) return false;
                operation = PanelOperation.Lever(route.Lever, 1);
            }
            else operation = owner.controller.CreateOperation(layer, route.Direction == 2, false);
            if (operation == null || operation.Collection != "PhysicalLevers" || operation.Name != route.Lever
                || operation.Payload.GetProperty("State").GetInt32() != (restore ? 1 : route.Direction)) return false;
            var undo = owner.controller.RememberLocalOperation(layer, operation);
            bool sent = await simulation.SendAsync(operation, token);
            if (!sent) undo?.Invoke();
            owner.RefreshSimulation();
            return sent;
        }
        public async Task<bool> ButtonAsync(string name, bool pressed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!IsIsolatedSimulation || owner.closed) return false;
            owner.RefreshSimulation();
            var layer = Layer(name);
            if (layer == null || !owner.controller.HasReceivedOperation(layer)) return false;
            var operation = pressed ? owner.controller.CreateOperation(layer, false, false) : releases.GetValueOrDefault(name);
            if (operation == null || operation.Collection != "PhysicalButtons" || operation.Name != name
                || operation.Payload.GetProperty("IsRaised").GetInt32() != (pressed ? 1 : 0)) return false;
            if (pressed)
            {
                var release = owner.controller.CreateOperation(layer, false, false, true);
                if (release == null || release.Name != name) return false;
                releases[name] = release;
            }
            var undo = owner.controller.RememberLocalOperation(layer, operation);
            bool sent = await simulation.SendAsync(operation, token);
            if (!sent) undo?.Invoke();
            if (sent && !pressed) releases.Remove(name);
            owner.RefreshSimulation();
            return sent;
        }
        public async Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(IEnumerable<TrialVisual> parts, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); owner.RefreshSimulation();
            await Dispatcher.Yield(DispatcherPriority.Render);
            token.ThrowIfCancellationRequested();
            var captures = new Dictionary<TrialVisual, string>();
            foreach (var key in parts)
            {
                // Only explicitly mapped lamp/track drawings. No buttons, clock, cable or whole-screen pixels.
                if (key.Part is not ("OtherLight" or "AcrylicLight" or "TrackLight")) continue;
                var layer = Layer(key.Layer);
                if (layer == null) continue;
                var targets = owner.document.GetOperations(layer).Where(p => p.Label == key.Part).ToArray();
                if (targets.Length != 1 || targets[0].Drawing == null) continue;
                var target = targets[0];
                bool visible = true;
                for (var parent = target; parent != null; parent = parent.Parent) visible &= parent.Visible && parent.InitialOpacity > 0;
                if (!visible) continue;
                var bounds = target.Drawing.Bounds;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    context.PushTransform(new ScaleTransform(64 / bounds.Width, 64 / bounds.Height));
                    context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
                    context.DrawDrawing(target.Drawing);
                    context.Pop(); context.Pop();
                }
                var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[64 * 64 * 4]; bitmap.CopyPixels(pixels, 64 * 4, 0);
                captures[key] = Convert.ToHexString(SHA256.HashData(pixels));
            }
            return captures;
        }
    }
}
