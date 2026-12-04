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
    private bool TrialRunning => client.IsTrialRunning;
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
    private void OpenPointTrialWindow(Func<Window, string?>? selectFile = null, Func<Window, string?>? selectMaster = null)
    {
        if (trialWindow != null) { trialWindow.Activate(); return; }
        var panel = document != null ? new ConnectedPanel(this) : null;
        trialWindow = new PointTrialWindow(panel, selectFile, selectMaster) { Owner = this };
        trialWindow.Closed += (_, _) => { panel?.Dispose(); trialWindow = null; };
        trialWindow.Show();
    }
    private void RefreshTrialPanel() => ApplySnapshot(client.State.Snapshot, false);
    private sealed class ConnectedPanel : ITrialPanel, ITrialTablePanel, ITrialMasterPanel, IDisposable
    {
        private readonly SvgTestWindow owner;
        private TrialMaster? master;
        private long masterEpoch;
        public void SetMaster(TrialMaster? value)
        {
            long epoch = owner.client.State.CaptureScheduled().Epoch;
            if (value != null && masterEpoch != epoch) throw new System.IO.InvalidDataException("対応マスターの読込中に接続世代が変わりました。読み直してください");
            master = value; masterEpoch = epoch;
        }
        private ReceiveClient.TrialSession? session;
        private string station = "";
        private readonly Dictionary<string, PanelOperation> releases = new();
        private readonly Dictionary<string, string> destinationLayers = new();
        public TrialResolution Resolve(PastedTrialTable table, string station)
        {
            this.station = station;
            owner.RefreshTrialPanel();
            if (master != null && masterEpoch != Current.Epoch)
                return new(null, new[] { new TrialInputError(1, 0, "接続世代が変わりました。対応マスターと接続先を再確認して読み直してください") });
            var result = TrialTableResolver.Resolve(table, station, Current, owner.controller.GetTrialCatalog(owner.client.State.Snapshot), master);
            if (result.Source != null)
            {
                var checkedRows = result.Source.Rows.Select(row =>
                {
                    if (row.PreflightError != null) return row;
                    var failures = row.Routes.Select(route => (route, Error: Validate(route))).Where(p => p.Error != null)
                        .Select(p => $"{row.Station} / No {row.Number} / 進路枠{p.route.SourcePosition + 1} {p.route.Name}：{p.Error}").ToArray();
                    return failures.Length == 0 ? row : row with { PreflightError = string.Join(" / ", failures) };
                }).ToArray();
                var validationErrors = checkedRows.Where(r => r.PreflightError != null && !result.Errors.Any(e => e.Row == r.SourceRow))
                    .Select(r => new TrialInputError(r.SourceRow, 0, r.PreflightError!)).ToArray();
                result = new(checkedRows.Any(r => r.PreflightError == null) ? new ResolvedTrialSource(checkedRows) : null, result.Errors.Concat(validationErrors).ToArray());
            }
            destinationLayers.Clear();
            if (result.Source != null)
                foreach (var route in result.Source.Rows.Where(r => r.PreflightError == null).SelectMany(r => r.Routes).Where(r => r.Destination != null))
                    destinationLayers[route.Destination!] = route.DestinationLayer!;
            return result;
        }
        public ConnectedPanel(SvgTestWindow owner)
        {
            this.owner = owner;
            owner.client.State.ScheduledChanged += OnScheduled;
            owner.client.StatusChanged += OnStatus;
        }
        public bool CanOperate => owner.client.IsConnected && !owner.closed;
        public IDisposable? TryBeginTrial(string station)
        {
            this.station = station;
            releases.Clear();
            return session = owner.client.TryBeginTrial();
        }
        public TrialFrame Current
        {
            get
            {
                var lamps = owner.document.Layers.Where(l => l.Label == station + "_CABLE-FAILURE").ToArray();
                bool clear = lamps.Length == 1 && owner.document.GetState(lamps[0]).OtherLight == 0;
                return TrialFrameReader.Read(owner.client.State, owner.client.IsConnected, clear);
            }
        }
        public event Action<TrialFrame>? Received;
        private void OnScheduled() => Received?.Invoke(TrialFrameReader.Read(owner.client.State, owner.client.IsConnected,
            owner.client.IsConnected && owner.client.State.HasCurrentScheduledData));
        private void OnStatus(string _) => OnScheduled();
        public void Dispose()
        {
            owner.client.State.ScheduledChanged -= OnScheduled;
            owner.client.StatusChanged -= OnStatus;
            session?.Dispose();
        }
        private SvgPart? Layer(string name)
        {
            var matches = owner.document.Layers.Where(l => l.Label == name).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        public string? Validate(TrialRoute route)
        {
            var layer = Layer(route.OriginLayer);
            if (layer == null || !owner.controller.HasReceivedOperation(layer)) return "発点・てこの対象SVG設備なし";
            var initialOperation = owner.controller.CreateOperation(layer, route.Direction == 2, false);
            if (initialOperation == null || initialOperation.Collection != "PhysicalLevers" || initialOperation.Name != route.Lever
                || initialOperation.Payload.GetProperty("State").GetInt32() != route.Direction) return "発点の現在表示と定時受信の初期状態が一致しない";
            if (owner.controller.IsLegacyRouteButton(layer) != (route.CancelLayer != null)) return "発点方式と取消ボタンの対応が不一致";
            if (route.CancelLayer != null && (Layer(route.CancelLayer) is not SvgPart cancel || !owner.controller.IsRouteCancellationAction(cancel))) return "取消ボタンの対応根拠なし";
            if (route.Destination != null && (Layer(route.DestinationLayer ?? route.Destination) is not SvgPart destination || !owner.controller.HasTrialDestination(destination, route.Destination))) return "着点の対象SVG設備なし";
            return null;
        }
        public async Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate || owner.closed) return false;
            owner.RefreshTrialPanel();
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
            bool sent = session != null && await session.SendAsync(operation, token);
            if (!sent) undo?.Invoke();
            owner.RefreshTrialPanel();
            return sent;
        }
        public async Task<bool> ButtonAsync(string name, bool pressed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate || owner.closed) return false;
            owner.RefreshTrialPanel();
            var layer = Layer(destinationLayers.GetValueOrDefault(name) ?? name);
            // A secured square destination can no longer be pressed, but its owned press still needs release.
            if (layer == null || (pressed ? !owner.controller.HasReceivedOperation(layer) : !owner.controller.HasTrialDestination(layer, name))) return false;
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
            bool sent = session != null && await session.SendAsync(operation, token);
            if (!sent) undo?.Invoke();
            if (sent && !pressed) releases.Remove(name);
            owner.RefreshTrialPanel();
            return sent;
        }
        public async Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(IEnumerable<TrialVisual> parts, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); owner.RefreshTrialPanel();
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
                if (targets.Length == 0 || targets.Any(t => t.Drawing == null)) continue;
                // A single equipment layer may contain several TrackLight strokes. Capture all of them.
                var drawing = new DrawingGroup();
                foreach (var part in targets) drawing.Children.Add(part.Drawing);
                bool visible = true;
                foreach (var target in targets)
                    for (var parent = target; parent != null; parent = parent.Parent) visible &= parent.Visible && parent.InitialOpacity > 0;
                if (!visible) continue;
                var bounds = drawing.Bounds;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    context.PushTransform(new ScaleTransform(64 / bounds.Width, 64 / bounds.Height));
                    context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
                    context.DrawDrawing(drawing);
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
