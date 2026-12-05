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
    private string trialPhysicalStation = "";
    private readonly StationaryMiddleHold trialHold = new();
    private readonly System.Diagnostics.Stopwatch trialTime = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>試験でこの通常盤を参照できる駅番号を設定する。</summary>
    internal void ConfigureTrialStation(string physicalStation) => trialPhysicalStation = physicalStation;

    /// <summary>中ボタン長押しで共通のポイント試験窓を開く。</summary>
    private void PollTrialHold()
    {
        if (debugMode || closing || closed) return;
        if (Mouse.MiddleButton != MouseButtonState.Pressed) { trialHold.End(); return; }
        var point = Mouse.GetPosition(viewport);
        trialHold.Move(point.X, point.Y, trialTime.Elapsed);
        if (!trialHold.Poll(trialTime.Elapsed)) return;
        EndPan();
        (Owner as StationSelectionWindow)?.OpenPointTrialWindow(trialPhysicalStation);
    }

    /// <summary>共有通信を使い、選択駅で現在開いている盤の操作と表示を扱う。</summary>
    internal sealed class TrialPanel : ITrialPanel, ITrialTablePanel, ITrialStationControlPanel, IDisposable
    {
        private readonly ReceiveClient client;
        private readonly Func<IReadOnlyList<SvgTestWindow>> openWindows;
        private ReceiveClient.TrialSession? session;
        private string viewStation;
        private readonly HashSet<string> operatedLevers = new();
        private readonly Dictionary<string, PanelOperation> releases = new();
        private (TrialRoute Route, bool IsSquare)? pendingDestination;
        public string Station { get; }

        /// <summary>開いている通常盤の駅と、そこから扱える遠制駅を取得する。</summary>
        public IReadOnlyList<string> OpenStations
        {
            get
            {
                var panels = OpenPanels();
                return panels.Select(window => window.trialPhysicalStation)
                    .Concat(panels.SelectMany(window => window.controller.TrialRemoteStations))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        /// <summary>共有通信の受信状態と開いている通常盤を参照できるようにする。</summary>
        internal TrialPanel(ReceiveClient client, Func<IReadOnlyList<SvgTestWindow>> openWindows, string station)
        {
            this.client = client;
            this.openWindows = openWindows;
            Station = viewStation = station;
            client.State.ScheduledChanged += OnScheduled;
            client.StatusChanged += OnStatus;
        }

        /// <summary>選択駅の試験表を受信進路と照合し、SVG設備は操作時に探す。</summary>
        public TrialResolution Resolve(PastedTrialTable table, string station, IReadOnlyDictionary<string, string?>? destinationOverrides = null,
            IReadOnlyList<TrialCentralPair>? centralPairs = null)
        {
            var physicalStation = FindDisplayStation(OpenPanels(), station);
            if (physicalStation == null) return new(null, [new(1, 1, "選択駅を扱える通常盤を開いてください")]);
            return TrialTableResolver.ResolveLive(table, station, Current, physicalStation, destinationOverrides, centralPairs);
        }

        public bool CanOperate => client.IsConnected;

        /// <summary>選択された試験行が操作する設備を試験用に確保する。</summary>
        public IDisposable? TryBeginTrial(string station, IReadOnlyList<TrialRoute> routes)
        {
            viewStation = station;
            operatedLevers.Clear();
            releases.Clear();
            pendingDestination = null;
            var operations = routes.Where(route => route.CentralSource == null).ToArray();
            return session = client.TryBeginTrial(operations.Select(route => route.Lever), operations.Select(route => route.Destination).OfType<string>());
        }

        /// <summary>定時受信の駅扱・集中表示灯から現在の扱いを取得する。</summary>
        public bool? IsStationControl(string station)
        {
            var scheduled = client.State.CaptureScheduled();
            return CanOperate && scheduled.Fresh ? ReadStationControl(scheduled.Snapshot.Data, station) : null;
        }

        /// <summary>受信済みのCTC切換てこを駅扱側に倒す。</summary>
        public Task<bool> RequestStationControlAsync(string station, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var scheduled = client.State.CaptureScheduled();
            if (!CanOperate || !scheduled.Fresh || client.IsTrialRunning) return Task.FromResult(false);
            var control = ReadStationControl(scheduled.Snapshot.Data, station);
            if (control != false) return Task.FromResult(control == true);

            string name = $"{station}_81";
            var keys = TrialFrameReader.Property(scheduled.Snapshot.Data, "PhysicalKeyLevers");
            if (keys.ValueKind != JsonValueKind.Array) return Task.FromResult(false);
            var matches = FindControlKeys(keys, name).Take(2).ToArray();
            if (matches.Length != 1) return Task.FromResult(false);
            var state = TrialFrameReader.Property(matches[0], "State");
            if (state.ValueKind != JsonValueKind.Number || !state.TryGetInt32(out int position) || position is not (0 or 2)) return Task.FromResult(false);
            return client.SendOperationAsync(PanelOperation.KeyLever(name, 0, true), token);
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

        public TrialFrame Current => TrialFrameReader.Read(client.State, CanOperate, CanOperate);
        public event Action<TrialFrame>? Received;
        private void OnScheduled() => Received?.Invoke(Current);
        private void OnStatus(string _) => OnScheduled();
        public void Dispose()
        {
            client.State.ScheduledChanged -= OnScheduled;
            client.StatusChanged -= OnStatus;
            session?.Dispose();
        }
        /// <summary>共有通信を使う読み込み済みの通常盤を取得する。</summary>
        private SvgTestWindow[] OpenPanels() => openWindows().Where(window =>
            !window.closed && !window.closing && !window.debugMode && window.IsVisible
            && window.controller != null && ReferenceEquals(window.client, client)).ToArray();

        /// <summary>選択駅の通常盤を優先し、なければ遠制てこがある盤の駅を取得する。</summary>
        private static string? FindDisplayStation(IReadOnlyList<SvgTestWindow> panels, string station)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            return (panels.FirstOrDefault(window => comparer.Equals(window.trialPhysicalStation, station))
                ?? panels.FirstOrDefault(window => window.controller.TrialRemoteStations.Contains(station, comparer)))
                ?.trialPhysicalStation;
        }

        /// <summary>操作盤と表示盤を含む、試験対象駅を扱う通常盤を取得する。</summary>
        private IEnumerable<SvgTestWindow> OpenTrialPanels()
        {
            var panels = OpenPanels();
            var physicalStation = FindDisplayStation(panels, viewStation);
            return panels.Where(window => StringComparer.OrdinalIgnoreCase.Equals(window.trialPhysicalStation, physicalStation));
        }

        /// <summary>現在の受信値を反映してから、開いている盤の発点と着点を取得する。</summary>
        private IEnumerable<(SvgTestWindow Window, TrialCatalog Catalog)> ReadControls()
        {
            var scheduled = client.State.CaptureScheduled();
            foreach (var window in OpenTrialPanels())
            {
                window.ApplySnapshot(scheduled.Snapshot, false);
                yield return (window, window.controller.GetTrialCatalog(window.currentPath));
            }
        }

        /// <summary>選択駅の開いている盤をまとめ、進路を操作できる発点と着点を探す。</summary>
        private static (TrialOrigin? Origin, TrialDestination? Destination, string? Error) FindControls(
            IReadOnlyList<(SvgTestWindow Window, TrialCatalog Catalog)> controls, TrialRoute route, bool? useSquare = null)
        {
            var catalog = new TrialCatalog(controls.SelectMany(item => item.Catalog.Origins).ToArray(),
                controls.SelectMany(item => item.Catalog.Destinations).ToArray());
            return catalog.FindControls(route.Lever, route.Direction, route.Destination, useSquare);
        }

        /// <summary>照合済みの設備を、その設備を列挙した盤のレイヤーに対応付ける。</summary>
        private static (SvgPanelController Controller, SvgPart Layer) FindLayer(
            IEnumerable<(SvgTestWindow Window, TrialCatalog Catalog)> controls, string view, string layer)
        {
            var window = controls.First(item => item.Window.currentPath == view).Window;
            return (window.controller, window.document.Layers.First(part => part.Label == layer));
        }

        /// <summary>現在の通常盤で進路の操作設備が揃っているか確認する。</summary>
        public string? Validate(TrialRoute route)
        {
            var controls = ReadControls().ToArray();
            var (origin, destination, error) = FindControls(controls, route);
            if (origin == null) return error;
            var originLayer = FindLayer(controls, origin.View, origin.Layer);
            if (!originLayer.Controller.HasReceivedOperation(originLayer.Layer))
                return "てこ・発点のSVG対応が存在しないか複数候補です";
            if (destination != null)
            {
                var destinationLayer = FindLayer(controls, destination.View, destination.Layer);
                if (!destinationLayer.Controller.HasTrialDestination(destinationLayer.Layer, destination.Button))
                    return "着点のSVG対応が存在しないか複数候補です";
            }
            return null;
        }

        /// <summary>現在の盤でてこを操作し、試験が操作したてこは受信設備名で復旧する。</summary>
        public async Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate || session == null) return false;
            if (restore)
                return operatedLevers.Contains(route.Lever) && await session.SendAsync(PanelOperation.Lever(route.Lever, 1), token);

            pendingDestination = null;
            var controls = ReadControls().ToArray();
            var (selectedOrigin, destination, _) = FindControls(controls, route);
            if (selectedOrigin == null) return false;
            var origin = FindLayer(controls, selectedOrigin.View, selectedOrigin.Layer);
            var operation = origin.Controller.CreateOperation(origin.Layer, route.Direction == 2, false);
            if (operation == null || operation.Collection != "PhysicalLevers" || operation.Name != route.Lever
                || operation.Payload.GetProperty("State").GetInt32() != route.Direction) return false;
            operatedLevers.Add(route.Lever);
            var undo = origin.Controller.RememberLocalOperation(origin.Layer, operation);
            bool sent = false;
            try
            {
                sent = await session.SendAsync(operation, token);
                if (sent && destination != null) pendingDestination = (route, destination.IsSquare);
                return sent;
            }
            finally { if (!sent) undo(); }
        }

        /// <summary>現在の盤で着点を押し、解放には押したときに確認した操作を使う。</summary>
        public async Task<bool> ButtonAsync(string name, bool pressed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanOperate || session == null) return false;
            if (!pressed)
            {
                if (!releases.TryGetValue(name, out var saved) || !await session.SendAsync(saved, token)) return false;
                releases.Remove(name);
                return true;
            }

            var pending = pendingDestination;
            pendingDestination = null;
            if (pending is not { } selection || selection.Route.Destination != name) return false;
            if (selection.IsSquare && !await WaitForSquareOriginAsync(selection.Route, token)) return false;
            var controls = ReadControls().ToArray();
            var (_, selectedDestination, _) = FindControls(controls, selection.Route, selection.IsSquare);
            if (selectedDestination == null) return false;
            var destination = FindLayer(controls, selectedDestination.View, selectedDestination.Layer);
            var operation = destination.Controller.CreateOperation(destination.Layer, false, false);
            if (operation == null || operation.Collection != "PhysicalButtons" || operation.Name != name
                || operation.Payload.GetProperty("IsRaised").GetInt32() != 1) return false;
            var release = destination.Controller.CreateOperation(destination.Layer, false, false, true);
            if (release == null || release.Collection != "PhysicalButtons" || release.Name != name
                || release.Payload.GetProperty("IsRaised").GetInt32() != 0) return false;
            releases[name] = release;
            return await session.SendAsync(operation, token);
        }

        /// <summary>角ボタンの着点操作が可能になるまで、発点操作の定時受信を待つ。</summary>
        private async Task<bool> WaitForSquareOriginAsync(TrialRoute route, CancellationToken token)
        {
            string direction = route.Direction.ToString();
            long epoch = client.State.ConnectionEpoch;
            while (CanOperate && client.State.ConnectionEpoch == epoch)
            {
                token.ThrowIfCancellationRequested();
                var frame = Current;
                if (frame.Fresh && frame.Get("PhysicalLevers", route.Lever, "State") == direction) return true;
                await Task.Delay(50, token);
            }
            return false;
        }

        /// <summary>同じ定時受信を試験対象の全盤に反映し、表示状態を記録する。</summary>
        public async Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await Dispatcher.Yield(DispatcherPriority.Render);
            token.ThrowIfCancellationRequested();
            var scheduled = client.State.CaptureScheduled();
            var captures = new Dictionary<TrialVisual, string>();
            if (!CanOperate) return captures;
            foreach (var window in OpenTrialPanels())
            {
                window.ApplySnapshot(scheduled.Snapshot, false);
                foreach (var (part, state) in window.controller.GetTrialObservationStates())
                    captures.TryAdd(part with { View = window.currentPath }, state);
            }
            if (client.State.ConnectionEpoch != scheduled.Epoch) captures.Clear();
            return captures;
        }
    }
}
