using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.Svg
{
    public sealed partial class SvgPanelController
    {
        private enum OriginKind { Pending, Square, Lever }
        private sealed class OriginPresentation
        {
            public int Direction;
            public OriginKind Kind;
            public bool Local;
            public bool Seen;
            public DateTimeOffset AwaitUntil;
        }
        private sealed record DeferredDestination(string Lever, OriginPresentation Origin, string Destination, DateTimeOffset Due)
        {
            public bool WasSecured { get; set; }
        }
        private readonly Dictionary<string, OriginPresentation> originPresentations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, OriginPresentation> previousOriginPresentations = new(StringComparer.Ordinal);
        private readonly HashSet<string> pendingDestinations = new(StringComparer.Ordinal);
        private readonly HashSet<string> resolvedOrigins = new(StringComparer.Ordinal);
        private readonly HashSet<string> silencedDestinations = new(StringComparer.Ordinal);
        private readonly HashSet<string> silentDestinationReleases = new(StringComparer.Ordinal);
        private readonly List<DeferredDestination> deferredDestinations = new();

        private OriginKind? OriginMode(string lever, int direction) => lever != null
            && originPresentations.TryGetValue(lever, out var origin) && origin.Direction == direction ? origin.Kind : null;

        private bool HasBothOriginControls(string lever, int direction) => document.Layers.Any(layer =>
            labels[layer].Contains("Lever_Handle") && GetEquipmentName(layer) == lever)
            && document.Layers.Any(layer => TryRouteButtonShape(layer, out bool split)
                && AllowsLegacyButton(GetEquipmentName(layer), nativeButtons)
                && LegacyRouteButton.TryGetOrigin(GetEquipmentName(layer), split, out var name, out int position)
                && name == lever && position == direction);

        /// <summary>送信直前に操作元を記憶する。失敗時は返された処理で、その操作の記憶だけを戻す。</summary>
        public Action RememberLocalOperation(SvgPart layer, PanelOperation operation)
        {
            if (layer == null || operation?.Collection != "PhysicalLevers") return () => { };
            int direction = Integer(operation.Payload, "State");
            if (direction is not (0 or 2) || !HasBothOriginControls(operation.Name, direction)) return () => { };
            originPresentations.TryGetValue(operation.Name, out var previous);
            var origin = new OriginPresentation { Direction = direction,
                Kind = IsLegacyRouteButton(layer) ? OriginKind.Square : OriginKind.Lever,
                Local = true, AwaitUntil = clock.GetUtcNow().AddSeconds(5) };
            originPresentations[operation.Name] = origin;
            return () =>
            {
                if (!originPresentations.TryGetValue(operation.Name, out var current) || !ReferenceEquals(current, origin)) return;
                if (previous == null) originPresentations.Remove(operation.Name);
                else originPresentations[operation.Name] = previous;
            };
        }

        /// <summary>画面切替・切断時は操作元の記憶と未再生の音を破棄する。</summary>
        public void ResetOriginPresentation()
        {
            originPresentations.Clear();
            previousOriginPresentations.Clear();
            deferredDestinations.Clear();
            silentDestinationReleases.Clear();
            silencedDestinations.Clear();
            pendingDestinations.Clear();
            resolvedOrigins.Clear();
        }

        /// <summary>UIタイマーから呼び、発点音から1秒経過した着点音だけを再生する。</summary>
        public void FlushPendingOperationSounds()
        {
            foreach (var pending in deferredDestinations.ToArray())
            {
                if (!originPresentations.TryGetValue(pending.Lever, out var origin) || !ReferenceEquals(origin, pending.Origin))
                {
                    deferredDestinations.Remove(pending);
                    continue;
                }
                if (clock.GetUtcNow() < pending.Due) continue;
                deferredDestinations.Remove(pending);
                if (origin.Kind == OriginKind.Square)
                {
                    // 最新の受信灯状態を、同じUI処理で音より先に反映する。
                    foreach (var item in legacyButtons.Where(item => item.Value.DestinationName == pending.Destination))
                        document.SetButtonLamp(item.Key, labels[item.Key].Contains("ButtonLamp") ? "ButtonLamp" : "ButtonLowerLamp", item.Value.DestinationLit);
                    SquareClick();
                }
                else { Sound("push", 12); Sound("pull", 12); }
            }
        }

        private bool IsDestinationDeferred(string name) => deferredDestinations.Any(pending => pending.Destination == name
            && originPresentations.TryGetValue(pending.Lever, out var origin) && ReferenceEquals(origin, pending.Origin));

        private void SquareClick()
        {
            SoundRequested?.Invoke(SvgPanelDocument.SquareButtonSound(true));
            SoundRequested?.Invoke(SvgPanelDocument.SquareButtonSound(false));
        }

        private void UpdateOriginPresentations(ReceiveSnapshot snapshot, Dictionary<string, JsonElement> previousValues, bool playSounds)
        {
            previousOriginPresentations.Clear();
            foreach (var item in originPresentations) previousOriginPresentations[item.Key] = item.Value;
            pendingDestinations.Clear();
            resolvedOrigins.Clear();
            silencedDestinations.Clear();
            silencedDestinations.UnionWith(silentDestinationReleases);
            foreach (string name in silentDestinationReleases.ToArray())
                if (!values.TryGetValue("PhysicalButtons/" + name, out var button) || Integer(button, "IsRaised") != 1)
                    silentDestinationReleases.Remove(name);

            var squareDestinationsOnPanel = document.Layers.Where(layer => TryRouteButtonShape(layer, out _)
                    && AllowsLegacyButton(GetEquipmentName(layer), nativeButtons))
                .Select(layer => GetEquipmentName(layer)).Where(name => name.EndsWith("P", StringComparison.Ordinal))
                .Select(name => name.Substring(0, name.IndexOf('_')) + "_" + name.Substring(name.LastIndexOf('_') + 1)).ToHashSet(StringComparer.Ordinal);
            var routesValue = Property(snapshot.Data, "Routes");
            var routes = routesValue.ValueKind == JsonValueKind.Array ? routesValue.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
            var activeNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in values.Where(item => item.Key.StartsWith("PhysicalLevers/", StringComparison.Ordinal)))
            {
                string lever = Text(value.Value, "Name");
                int direction = Integer(value.Value, "State");
                originPresentations.TryGetValue(lever, out var origin);
                // 送信前に記憶した操作は、古い定位スナップショットだけでは取り消さない。
                if (origin is { Local: true, Seen: false } && clock.GetUtcNow() <= origin.AwaitUntil && direction == 1)
                {
                    activeNames.Add(lever);
                    continue;
                }
                if (direction is not (0 or 2) || !HasBothOriginControls(lever, direction)) continue;
                activeNames.Add(lever);
                if (origin == null || origin.Direction != direction
                    || (origin.Local && !origin.Seen && clock.GetUtcNow() > origin.AwaitUntil))
                {
                    origin = new OriginPresentation { Direction = direction, Kind = OriginKind.Pending };
                    originPresentations[lever] = origin;
                }
                origin.Seen = true;
                if (origin.Kind != OriginKind.Pending) continue;
                var candidates = routes.Where(route => Text(route, "LeverName") == lever && Integer(route, "LeverState") == direction)
                    .Select(route => (Name: Text(route, "DestinationButtonName"), Secured: Integer(route, "IsRouteSecured") == 1))
                    .Where(route => route.Name != null && (route.Secured
                        || (values.TryGetValue("PhysicalButtons/" + route.Name, out var button) && Integer(button, "IsRaised") == 1)))
                    .Distinct().ToArray();
                var kinds = candidates.Select(route => squareDestinationsOnPanel.Contains(route.Name) ? OriginKind.Square : OriginKind.Lever).Distinct().ToArray();
                if (kinds.Length != 1) continue; // 着点がなく、または方式が競合するときは推測しない。
                origin.Kind = kinds[0];
                resolvedOrigins.Add(lever);
                foreach (var route in candidates) silencedDestinations.Add(route.Name);
                bool hadPrevious = previousValues.TryGetValue(value.Key, out _);
                if (!playSounds || !hadPrevious) continue;
                if (origin.Kind == OriginKind.Square) SquareClick(); else Sound("switch", 8);
                foreach (var route in candidates.DistinctBy(route => route.Name))
                {
                    if (!values.TryGetValue("PhysicalButtons/" + route.Name, out var button) || Integer(button, "IsRaised") != 1) continue;
                    // 進路確保中だけの変化では着点音を作らない。
                    silentDestinationReleases.Add(route.Name);
                    deferredDestinations.Add(new(lever, origin, route.Name, clock.GetUtcNow().AddSeconds(1)) { WasSecured = route.Secured });
                }
            }
            foreach (string name in originPresentations.Keys.Where(name => !activeNames.Contains(name)).ToArray())
                originPresentations.Remove(name);
            foreach (var item in originPresentations.Where(item => item.Value.Kind == OriginKind.Pending && item.Value.Seen))
                pendingDestinations.UnionWith(routes.Where(route => Text(route, "LeverName") == item.Key
                        && Integer(route, "LeverState") == item.Value.Direction)
                    .Select(route => Text(route, "DestinationButtonName")).OfType<string>());
            silencedDestinations.UnionWith(pendingDestinations);
            foreach (var pending in deferredDestinations.ToArray())
            {
                bool secured = routes.Any(route => Text(route, "LeverName") == pending.Lever
                    && Integer(route, "LeverState") == pending.Origin.Direction && Text(route, "DestinationButtonName") == pending.Destination
                    && Integer(route, "IsRouteSecured") == 1);
                if (pending.WasSecured && !secured) deferredDestinations.Remove(pending);
                else pending.WasSecured |= secured;
            }
            if (!playSounds) deferredDestinations.Clear();
        }

        private bool ShowConventionalLever(string name, int direction) => OriginMode(name, direction) is not (OriginKind.Pending or OriginKind.Square);
        private bool SuppressConventionalLeverSound(string name, int direction)
        {
            if (resolvedOrigins.Contains(name)) return true;
            var mode = OriginMode(name, direction);
            if (mode != null) return mode != OriginKind.Lever;
            return previousOriginPresentations.TryGetValue(name, out var previous) && previous.Kind != OriginKind.Lever;
        }
    }
}
