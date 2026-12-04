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
    private readonly string trialViewId = Guid.NewGuid().ToString("N");
    private string trialPhysicalStation = "";
    private Func<IReadOnlyList<SvgTestWindow>>? trialPeers;
    public void ConfigureTrialGroup(string physicalStation, Func<IReadOnlyList<SvgTestWindow>> peers)
    { trialPhysicalStation = physicalStation; trialPeers = peers; }
    private IReadOnlyList<SvgTestWindow> TrialPeers => trialPeers?.Invoke() ?? new[] { this };
    private string TrialPhysicalStation => trialPhysicalStation != "" ? trialPhysicalStation
        : System.Text.RegularExpressions.Regex.Match(System.IO.Path.GetFileName(currentPath ?? ""), @"^[A-Za-z]+[0-9]+").Value;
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
        private readonly Dictionary<string, (SvgTestWindow Window, int Version)> views = new();
        private SvgTestWindow? View(string id) => views.TryGetValue(id, out var v) && !v.Window.closed && !v.Window.closing
            && v.Window.IsVisible && v.Window.loadVersion == v.Version && owner.TrialPeers.Contains(v.Window) && ReferenceEquals(v.Window.client, owner.client) ? v.Window : null;
        private ReceiveClient.TrialSession? session;
        private string station = "";
        private readonly Dictionary<string, PanelOperation> releases = new();
        private readonly Dictionary<string, (string Layer, string View)> destinationLayers = new();
        public TrialResolution Resolve(PastedTrialTable table, string station)
        {
            this.station = station;
            views.Clear();
            var scheduled = owner.client.State.CaptureScheduled();
            var catalogs = new List<TrialCatalog>();
            foreach (var window in owner.TrialPeers.Where(w => !w.closed && !w.closing && !w.debugMode && w.document != null
                && ReferenceEquals(w.client, owner.client) && w.TrialPhysicalStation == owner.TrialPhysicalStation))
            {
                window.ApplySnapshot(scheduled.Snapshot, false);
                views.Add(window.trialViewId, (window, window.loadVersion));
                var c = window.controller.GetTrialCatalog(scheduled.Snapshot);
                TrialVisual Visual(TrialVisual v) => v with { View = window.trialViewId };
                catalogs.Add(new(c.Origins.Select(o => o with { View = window.trialViewId }).ToArray(), c.Destinations.Select(d => d with { View = window.trialViewId }).ToArray(),
                    c.Lights.Select(l => l with { Visual = Visual(l.Visual) }).ToArray(), c.Tracks.Select(t => t with { Visual = Visual(t.Visual) }).ToArray())
                    { Signals = c.Signals.Select(l => l with { Visual = Visual(l.Visual) }).ToArray() });
            }
            var catalog = new TrialCatalog(catalogs.SelectMany(c => c.Origins).ToArray(), catalogs.SelectMany(c => c.Destinations).ToArray(),
                catalogs.SelectMany(c => c.Lights).ToArray(), catalogs.SelectMany(c => c.Tracks).ToArray())
                { Signals = catalogs.SelectMany(c => c.Signals).ToArray(), PhysicalStation = owner.TrialPhysicalStation };
            if (master != null && masterEpoch != Current.Epoch)
                return new(null, new[] { new TrialInputError(1, 0, "接続世代が変わりました。対応マスターと接続先を再確認して読み直してください") });
            var result = TrialTableResolver.Resolve(table, station, Current, catalog, master);
            if (result.Source != null)
            {
                var checkedRows = result.Source.Rows.Select(row =>
                {
                    var failed = row.Routes.Select(route => (route, Error: Validate(route))).Where(p => p.Error != null).ToArray();
                    return row with { Routes = row.Routes.Except(failed.Select(p => p.route)).ToArray(),
                        Skipped = row.Skipped.Concat(failed.Select(p => new TrialSkip(p.route.Name, p.route.SourcePosition, p.Error!))).ToArray() };
                }).ToArray();
                var validationErrors = checkedRows.SelectMany(r => r.Skipped.Select(skip => new TrialInputError(r.SourceRow, skip.Position + 3, skip.Route + "：" + skip.Reason)));
                result = new(new ResolvedTrialSource(checkedRows), result.Errors.Concat(validationErrors).Distinct().ToArray());
            }
            destinationLayers.Clear();
            if (result.Source != null)
                foreach (var route in result.Source.Rows.Where(r => r.PreflightError == null).SelectMany(r => r.Routes).Where(r => r.Destination != null))
                    destinationLayers[route.Destination!] = (route.DestinationLayer!, route.DestinationView);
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
                var lamps = views.Values.Where(v => View(v.Window.trialViewId) != null).SelectMany(v => v.Window.document.Layers
                    .Where(l => l.Label == owner.TrialPhysicalStation + "_CABLE-FAILURE").Select(l => (v.Window, Layer: l))).ToArray();
                bool clear = lamps.Length > 0 && lamps.GroupBy(l => l.Window).All(g => g.Count() == 1)
                    && lamps.All(l => l.Window.document.GetState(l.Layer).OtherLight == 0);
                return TrialFrameReader.Read(owner.client.State, owner.client.IsConnected, clear);
            }
        }
        public event Action<TrialFrame>? Received;
        public bool HasCurrentVisuals(IEnumerable<TrialVisual> parts) => parts.All(p => View(p.View) != null);
        private void OnScheduled() => Received?.Invoke(TrialFrameReader.Read(owner.client.State, owner.client.IsConnected,
            owner.client.IsConnected && owner.client.State.HasCurrentScheduledData));
        private void OnStatus(string _) => OnScheduled();
        public void Dispose()
        {
            owner.client.State.ScheduledChanged -= OnScheduled;
            owner.client.StatusChanged -= OnStatus;
            session?.Dispose();
        }
        private static SvgPart? Layer(SvgTestWindow window, string name)
        {
            var matches = window.document.Layers.Where(l => l.Label == name).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        public string? Validate(TrialRoute route)
        {
            var window = View(route.OriginView);
            if (window == null) return "操作元の盤が閉じたか表示世代が変わりました";
            var layer = Layer(window, route.OriginLayer);
            if (layer == null || !window.controller.HasReceivedOperation(layer)) return "発点・てこの対象SVG設備なし";
            var initialOperation = window.controller.CreateOperation(layer, route.Direction == 2, false);
            if (initialOperation == null || initialOperation.Collection != "PhysicalLevers" || initialOperation.Name != route.Lever
                || initialOperation.Payload.GetProperty("State").GetInt32() != route.Direction) return "発点の現在表示と定時受信の初期状態が一致しない";
            if (window.controller.IsLegacyRouteButton(layer) != (route.CancelLayer != null)) return "発点方式と取消ボタンの対応が不一致";
            if (route.CancelLayer != null && (Layer(window, route.CancelLayer) is not SvgPart cancel || !window.controller.IsRouteCancellationAction(cancel))) return "取消ボタンの対応根拠なし";
            var destinationWindow = View(route.DestinationView);
            if (route.Destination != null && (destinationWindow == null || Layer(destinationWindow, route.DestinationLayer ?? route.Destination) is not SvgPart destination || !destinationWindow.controller.HasTrialDestination(destination, route.Destination))) return "着点の対象SVG設備なし";
            return null;
        }
        public async Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate || owner.closed) return false;
            var window = View(route.OriginView);
            if (window == null) return false;
            window.RefreshTrialPanel();
            var layer = Layer(window, route.OriginLayer);
            if (layer == null) return false;
            PanelOperation? operation;
            if (restore && route.CancelLayer != null)
            {
                var cancel = Layer(window, route.CancelLayer);
                if (cancel == null) return false;
                window.controller.HandleRouteCancellation(cancel, true);
                operation = window.controller.HandleRouteCancellation(layer, true);
            }
            else if (restore)
            {
                if (!window.document.IsLeverPositionAllowed(layer, 1)) return false;
                operation = PanelOperation.Lever(route.Lever, 1);
            }
            else operation = window.controller.CreateOperation(layer, route.Direction == 2, false);
            if (operation == null || operation.Collection != "PhysicalLevers" || operation.Name != route.Lever
                || operation.Payload.GetProperty("State").GetInt32() != (restore ? 1 : route.Direction)) return false;
            var undo = window.controller.RememberLocalOperation(layer, operation);
            bool sent = session != null && await session.SendAsync(operation, token);
            if (!sent) undo?.Invoke();
            window.RefreshTrialPanel();
            return sent;
        }
        public async Task<bool> ButtonAsync(string name, bool pressed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate || owner.closed) return false;
            if (!destinationLayers.TryGetValue(name, out var binding)) return false;
            var window = View(binding.View);
            if (window == null) return false;
            window.RefreshTrialPanel();
            var layer = Layer(window, binding.Layer);
            // A secured square destination can no longer be pressed, but its owned press still needs release.
            if (layer == null || (pressed ? !window.controller.HasReceivedOperation(layer) : !window.controller.HasTrialDestination(layer, name))) return false;
            var operation = pressed ? window.controller.CreateOperation(layer, false, false) : releases.GetValueOrDefault(name);
            if (operation == null || operation.Collection != "PhysicalButtons" || operation.Name != name
                || operation.Payload.GetProperty("IsRaised").GetInt32() != (pressed ? 1 : 0)) return false;
            if (pressed)
            {
                var release = window.controller.CreateOperation(layer, false, false, true);
                if (release == null || release.Name != name) return false;
                releases[name] = release;
            }
            var undo = window.controller.RememberLocalOperation(layer, operation);
            bool sent = session != null && await session.SendAsync(operation, token);
            if (!sent) undo?.Invoke();
            if (sent && !pressed) releases.Remove(name);
            window.RefreshTrialPanel();
            return sent;
        }
        public async Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(IEnumerable<TrialVisual> parts, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await Dispatcher.Yield(DispatcherPriority.Render);
            token.ThrowIfCancellationRequested();
            var scheduled = owner.client.State.CaptureScheduled();
            var captures = new Dictionary<TrialVisual, string>();
            if (!scheduled.Fresh || !CanOperate) return captures;
            // Apply one scheduled snapshot to every participating open view before synchronously rendering either.
            foreach (var id in parts.Select(p => p.View).Distinct())
                View(id)?.ApplySnapshot(scheduled.Snapshot, false);
            foreach (var key in parts)
            {
                // Only explicitly mapped lamp/track drawings. No buttons, clock, cable or whole-screen pixels.
                if (key.Part is not ("OtherLight" or "AcrylicLight" or "TrackLight")) continue;
                var window = View(key.View);
                if (window == null) continue;
                var layer = Layer(window, key.Layer);
                if (layer == null) continue;
                var targets = window.document.GetOperations(layer).Where(p => p.Label == key.Part).ToArray();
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
            if (owner.client.State.ConnectionEpoch != scheduled.Epoch) captures.Clear();
            return captures;
        }
    }
}
