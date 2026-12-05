#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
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
    /// <summary>この信号盤のポイント試験窓を開く。</summary>
    private void OpenPointTrialWindow(string? dataDirectory = null)
    {
        if (trialWindow != null) { trialWindow.Activate(); return; }
        var panel = document != null ? new ConnectedPanel(this) : null;
        trialWindow = new PointTrialWindow(panel, dataDirectory) { Owner = this };
        trialWindow.Closed += (_, _) => { panel?.Dispose(); trialWindow = null; };
        trialWindow.Show();
    }
    private void RefreshTrialPanel() => ApplySnapshot(client.State.Snapshot, false);
    private sealed class ConnectedPanel : ITrialPanel, ITrialTablePanel, ITrialStationControlPanel, IDisposable
    {
        private readonly SvgTestWindow owner;
        private readonly Dictionary<string, (SvgTestWindow Window, int Version)> views = new();
        private SvgTestWindow? View(string id) => views.TryGetValue(id, out var v) && !v.Window.closed && !v.Window.closing
            && v.Window.IsVisible && v.Window.loadVersion == v.Version && owner.TrialPeers.Contains(v.Window) && ReferenceEquals(v.Window.client, owner.client) ? v.Window : null;
        private ReceiveClient.TrialSession? session;
        private readonly Dictionary<string, PanelOperation> releases = new();
        private readonly Dictionary<string, (string Layer, string View)> destinationLayers = new();
        public string Station => owner.TrialPhysicalStation;

        /// <summary>表示中の同駅盤から、試験表の進路を操作する設備を探す。</summary>
        public TrialResolution Resolve(PastedTrialTable table, string station, IReadOnlyDictionary<string, string?>? destinationOverrides = null,
            IReadOnlyList<TrialCentralPair>? centralPairs = null)
        {
            views.Clear();
            var scheduled = owner.client.State.CaptureScheduled();
            var origins = new List<TrialOrigin>();
            var destinations = new List<TrialDestination>();
            foreach (var window in owner.TrialPeers.Where(w => !w.closed && !w.closing && !w.debugMode && w.document != null
                && w.IsVisible && ReferenceEquals(w.client, owner.client) && w.TrialPhysicalStation == Station))
            {
                window.ApplySnapshot(scheduled.Snapshot, false);
                views.Add(window.trialViewId, (window, window.loadVersion));
                var c = window.controller.GetTrialCatalog();
                origins.AddRange(c.Origins.Select(o => o with { View = window.trialViewId }));
                destinations.AddRange(c.Destinations.Select(d => d with { View = window.trialViewId }));
            }
            var catalog = new TrialCatalog(origins, destinations) { PhysicalStation = Station };
            var result = TrialTableResolver.Resolve(table, station, Current, catalog, destinationOverrides, centralPairs);
            destinationLayers.Clear();
            if (result.Source != null)
                foreach (var route in result.Source.Rows.SelectMany(r => r.Routes).Where(r => r.Destination != null))
                    destinationLayers[route.Destination!] = (route.DestinationLayer!, route.DestinationView);
            return result;
        }
        public ConnectedPanel(SvgTestWindow owner)
        {
            this.owner = owner;
            owner.client.State.ScheduledChanged += OnScheduled;
            owner.client.StatusChanged += OnStatus;
        }
        public bool CanOperate => owner.client.IsConnected && !owner.closed && !owner.closing;
        /// <summary>選択された試験行が操作する設備を試験用に確保する。</summary>
        public IDisposable? TryBeginTrial(string station, IReadOnlyList<TrialRoute> routes)
        {
            releases.Clear();
            var operations = routes.Where(route => route.CentralSource == null).ToArray();
            return session = owner.client.TryBeginTrial(operations.Select(route => route.Lever), operations.Select(route => route.Destination).OfType<string>());
        }

        /// <summary>定時受信の駅扱・集中表示灯から現在の扱いを取得する。</summary>
        public bool? IsStationControl(string station)
        {
            var scheduled = owner.client.State.CaptureScheduled();
            return CanOperate && scheduled.Fresh ? ReadStationControl(scheduled.Snapshot.Data, station) : null;
        }

        /// <summary>受信済みのCTC切換てこを駅扱側に倒す。</summary>
        public Task<bool> RequestStationControlAsync(string station, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var scheduled = owner.client.State.CaptureScheduled();
            if (!CanOperate || !scheduled.Fresh || owner.client.IsTrialRunning) return Task.FromResult(false);
            var control = ReadStationControl(scheduled.Snapshot.Data, station);
            if (control != false) return Task.FromResult(control == true);

            string name = $"{station}_81";
            var keys = TrialFrameReader.Property(scheduled.Snapshot.Data, "PhysicalKeyLevers");
            if (keys.ValueKind != JsonValueKind.Array) return Task.FromResult(false);
            var matches = FindControlKeys(keys, name).Take(2).ToArray();
            if (matches.Length != 1) return Task.FromResult(false);
            var state = TrialFrameReader.Property(matches[0], "State");
            if (state.ValueKind != JsonValueKind.Number || !state.TryGetInt32(out int position) || position is not (0 or 2)) return Task.FromResult(false);
            return owner.client.SendOperationAsync(PanelOperation.KeyLever(name, 0, true), token);
        }

        /// <summary>表示灯で現在の扱いを確認し、集中設備のない駅は駅扱とする。</summary>
        private static bool? ReadStationControl(JsonElement data, string station)
        {
            var lamps = TrialFrameReader.Property(data, "Lamps");
            if (lamps.ValueKind != JsonValueKind.Object) return null;
            var local = TrialFrameReader.Property(lamps, $"{station}_CHRNK").ValueKind;
            var central = TrialFrameReader.Property(lamps, $"{station}_CHRRK").ValueKind;
            if (local == JsonValueKind.Undefined && central == JsonValueKind.Undefined)
            {
                var keys = TrialFrameReader.Property(data, "PhysicalKeyLevers");
                if (keys.ValueKind == JsonValueKind.Array && !FindControlKeys(keys, $"{station}_81").Any()) return true;
            }
            return (local, central) switch
            {
                (JsonValueKind.True, JsonValueKind.False) => true,
                (JsonValueKind.False, JsonValueKind.True) => false,
                _ => null
            };
        }

        /// <summary>受信済みの鍵てこから、指定したCTC切換てこを探す。</summary>
        private static IEnumerable<JsonElement> FindControlKeys(JsonElement keys, string name) => keys.EnumerateArray().Where(key =>
        {
            var keyName = TrialFrameReader.Property(key, "Name");
            return keyName.ValueKind == JsonValueKind.String && keyName.GetString() == name;
        });

        public TrialFrame Current => TrialFrameReader.Read(owner.client.State, owner.client.IsConnected, owner.client.IsConnected);
        public event Action<TrialFrame>? Received;
        private void OnScheduled() => Received?.Invoke(Current);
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
            window.RefreshTrialPanel();
            var layer = Layer(window, route.OriginLayer);
            if (layer == null || !window.controller.HasReceivedOperation(layer)) return "発点・てこの対象SVG設備なし";
            if (route.CancelLayer != null && (Layer(window, route.CancelLayer) is not SvgPart cancel || !window.controller.IsRouteCancellationAction(cancel))) return "取消ボタンの対象SVG設備なし";
            var destinationWindow = View(route.DestinationView);
            if (route.Destination is string name)
            {
                destinationWindow?.RefreshTrialPanel();
                if (destinationWindow == null || Layer(destinationWindow, route.DestinationLayer ?? name) is not SvgPart destination
                    || !destinationWindow.controller.HasTrialDestination(destination, name)) return "着点の対象SVG設備なし";
            }
            return null;
        }
        public async Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate) return false;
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
            if (!CanOperate) return false;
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
        /// <summary>同じ定時受信を試験対象の全盤に反映し、表示状態を記録する。</summary>
        public async Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await Dispatcher.Yield(DispatcherPriority.Render);
            token.ThrowIfCancellationRequested();
            var scheduled = owner.client.State.CaptureScheduled();
            var captures = new Dictionary<TrialVisual, string>();
            if (!CanOperate) return captures;
            foreach (var id in views.Keys)
            {
                var window = View(id);
                if (window == null) continue;
                window.ApplySnapshot(scheduled.Snapshot, false);
                foreach (var (part, state) in window.controller.GetTrialObservationStates())
                    captures.Add(part with { View = id }, state);
            }
            if (owner.client.State.ConnectionEpoch != scheduled.Epoch) captures.Clear();
            return captures;
        }
    }
}
