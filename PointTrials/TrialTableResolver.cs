#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

public sealed record TrialOrigin(string Layer, string Lever, int Direction, string? CancelLayer, string View = "");
public sealed record TrialDestination(string Layer, string Button, string View = "");
public sealed record TrialSignalLight(TrialVisual Visual, string Signal);
public sealed record TrialPointLight(TrialVisual Visual, string Point, int State);
public sealed record TrialPointTrack(TrialVisual Visual, string Track, IReadOnlyDictionary<string, int> Conditions);
public sealed record TrialCatalog(IReadOnlyList<TrialOrigin> Origins, IReadOnlyList<TrialDestination> Destinations,
    IReadOnlyList<TrialPointLight> Lights, IReadOnlyList<TrialPointTrack> Tracks)
{
    public string PhysicalStation { get; init; } = "";
    public IReadOnlyList<TrialSignalLight> Signals { get; init; } = Array.Empty<TrialSignalLight>();
}
public sealed record TrialResolution(ResolvedTrialSource? Source, IReadOnlyList<TrialInputError> Errors);
public interface ITrialTablePanel { TrialResolution Resolve(PastedTrialTable table, string station); }
public interface ITrialMasterPanel { void SetMaster(TrialMaster? master); }
public sealed class ResolvedTrialSource(IReadOnlyList<TrialRow> rows) : IPointTrialSource
{
    public IReadOnlyList<TrialRow> Rows { get; } = rows;
    public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.FromResult(Rows); }
}

public static class TrialTableResolver
{
    public static TrialResolution Resolve(PastedTrialTable table, string station, TrialFrame frame, TrialCatalog catalog, TrialMaster? master = null)
    {
        var errors = table.Errors.ToList(); var rows = new List<TrialRow>();
        if (!table.IsValid) return new(null, errors);
        foreach (var row in table.Rows.Where(r => r.Station == station))
        {
            var rowErrors = new List<TrialInputError>();
            void Error(string message, int column = 0) => rowErrors.Add(new(row.Row, column, $"{row.Station} / No {row.Number}：" + message));
            var entries = row.RouteCells.Select((name, slot) => (name, slot)).Where(r => r.name != null).ToArray();
            var targets = row.Points.ToDictionary(p => p.Name, p => p.State, StringComparer.Ordinal);
            var routes = new List<TrialRoute>();
            var policySkips = new Dictionary<int, TrialSkip>();
            bool stationHasPanel = catalog.PhysicalStation == "" || catalog.PhysicalStation == station
                || catalog.Origins.Any(o => entries.Any(e => frame.Get("Routes", e.name!, "LeverName") == o.Lever));
            foreach (var (name, slot) in entries)
            {
                string routeName = name!;
                void RouteError(string message) => Error($"進路枠{slot + 1} {routeName}：" + message, slot + 3);
                // Policy is based on formal local master type, before live-state or display checks.
                // Receipt of a key does not authorize guidance testing or automatically lift this policy.
                if (master == null) { RouteError("根拠不足：誘導を除外する正式進路種別と設備対応のローカルマスターが必要です"); continue; }
                var definitions = master.Routes.Where(d => d.Name == routeName).ToArray();
                if (definitions.Length != 1) { RouteError("マスターの正式進路・直接鎖錠対応が存在しないか重複しています"); continue; }
                var definition = definitions[0];
                if (definition.IsGuidance)
                {
                    policySkips[slot] = new(routeName, slot, TrialSkip.GuidanceReason + " / " + definition.Evidence, TrialSkip.GuidanceOutcome);
                    continue;
                }
                // An absent target slot must not hide a guidance member of the same physical operation.
                var dependency = master.CentralPairs.Where(p => p.Source == routeName || p.Target == routeName)
                    .SelectMany(p => new[] { p.Source, p.Target }).Distinct()
                    .Select(n => master.Routes.Where(d => d.Name == n).ToArray())
                    .FirstOrDefault(d => d.Length == 1 && d[0].IsGuidance);
                if (dependency != null)
                {
                    policySkips[slot] = new(routeName, slot, $"不可分なてこなし総括操作：{dependency[0].Name} が {TrialSkip.GuidanceReason} / {dependency[0].Evidence}", TrialSkip.GuidanceOutcome);
                    continue;
                }
                if (definition.Kind == "") { RouteError("正式進路種別が未確認です。誘導の除外を確認できません"); continue; }
                if (!frame.Connected || !frame.Fresh || !frame.CableClear) { RouteError("現接続の必要データと断芯灯消灯を確認してください"); continue; }
                if (!stationHasPanel) { RouteError($"対象外：論理駅 {station} の必要盤／遠制操作設備を物理表示元 {catalog.PhysicalStation} で確認できません"); continue; }
                if (definition.Error != null) { RouteError(definition.Error); continue; }
                string operationRoute = routeName;
                var pair = master?.CentralPairs.SingleOrDefault(p => p.Target == routeName);
                TrialMasterRoute? operationDefinition = definition;
                if (pair != null)
                {
                    if (!entries.Any(e => e.name == pair.Source && e.slot < slot)) { RouteError("てこなし総括元が同じ行の先行枠にありません"); continue; }
                    operationRoute = pair.Source;
                    var operationDefinitions = master!.Routes.Where(r => r.Name == operationRoute).ToArray();
                    operationDefinition = operationDefinitions.Length == 1 ? operationDefinitions[0] : null;
                    if (operationDefinition == null || operationDefinition.Error != null) { RouteError("総括元の操作条件を確定できません"); continue; }
                }
                if (operationDefinition?.Points.Any(p => targets.TryGetValue(p.Key, out int value) && value != p.Value) == true)
                { RouteError("操作群の直接鎖錠と行の期待N/Rが不一致です。全操作後の確認対象を照合してください"); continue; }
                var routePoints = definition?.Points ?? targets;
                if (routePoints.Any(p => targets.TryGetValue(p.Key, out int value) && value != p.Value))
                { RouteError("直接鎖錠とTSVのN/Rが逆です。全操作後の期待方向と参照版を照合してください"); continue; }
                var resolvedTargets = new Dictionary<string, int>(targets, StringComparer.Ordinal);
                foreach (var point in routePoints.Concat(operationDefinition?.Points ?? routePoints)) resolvedTargets.TryAdd(point.Key, point.Value);
                if (resolvedTargets.Any(p => frame.Get("Points", p.Key, "State") is not ("0" or "1")))
                { RouteError("指定転てつ器が未受信または転換中です"); continue; }
                string? lever = frame.Get("Routes", operationRoute, "LeverName"), destination = frame.Get("Routes", operationRoute, "DestinationButtonName");
                string? direction = frame.Get("Routes", operationRoute, "LeverState");
                if (lever == null || direction is not ("0" or "2") || destination == null) { RouteError("進路名から正式なてこ・方向・着点を取得できません"); continue; }
                if (frame.Get("Routes", operationRoute, "IsRouteSecured") != "0" || frame.Get("PhysicalLevers", lever, "State") != "1"
                    || (destination != "" && frame.Get("PhysicalButtons", destination, "IsRaised") != "0"))
                { RouteError("初期条件不成立：既確保・操作済み・設備未受信"); continue; }
                var origins = catalog.Origins.Where(o => o.Lever == lever && o.Direction.ToString() == direction).ToArray();
                var destinations = catalog.Destinations.Where(d => d.Button == destination).ToArray();
                if (origins.Length != 1 || (destination != "" && destinations.Length != 1)) { RouteError("てこ・発点・着点のSVG対応が存在しないか複数候補です"); continue; }
                var pointLights = catalog.Lights.Where(l => routePoints.TryGetValue(l.Point, out var state) && state == l.State).ToArray();
                if (routePoints.Any(p => !pointLights.Any(l => l.Point == p.Key))) { RouteError("指定方向の転てつ器表示灯を解決できません"); continue; }
                var tracks = catalog.Tracks.Where(t => (definition != null ? definition.Tracks.Contains(t.Track) : t.Conditions.Count > 0)
                    && t.Conditions.All(c => resolvedTargets.TryGetValue(c.Key, out var target) && target == c.Value)).ToArray();
                if (tracks.Length == 0 || routePoints.Any(p => !tracks.Any(t => t.Conditions.ContainsKey(p.Key))))
                { RouteError("正式進路に対応するラインライト／指定転てつ器の軌道分岐表示が不足しています"); continue; }
                IReadOnlyList<string> signalNames = definition?.Signals ?? Array.Empty<string>();
                var corroboration = new List<TrialTransition>();
                if (definition != null && signalNames.Count == 0)
                {
                    var central = master!.CentralPairs.SingleOrDefault(p => p.Source == routeName);
                    var children = central == null ? Array.Empty<TrialMasterRoute>() : master.Routes.Where(d => d.Name == central.Target && d.Error == null).ToArray();
                    if (children.Length == 1 && children[0].Signals.Count > 0)
                    {
                        // Shared source signal identifies the selected branch only with its exclusive central target signal.
                        signalNames = definition.SharedSignals;
                        corroboration.AddRange(children[0].Signals.Select(n => new TrialTransition(new("Signals", n, "Phase"), "1", TrialTransition.Proceed)));
                    }
                }
                var signalLights = catalog.Signals.Where(l => signalNames.Contains(l.Signal)).ToArray();
                var observedSignals = signalNames.Where(n => frame.Get("Signals", n, "Phase") != null).ToArray();
                if (definition != null && (observedSignals.Length == 0 || (signalLights.Length == 0 && pointLights.Length == 0)))
                { RouteError("当該進路だけを示す正式信号とSVG表示灯の対応がありません。誘導信号を通常信号で代用しません"); continue; }
                var groupPair = master?.CentralPairs.SingleOrDefault(p => p.Source == operationRoute);
                var groupDefinitions = groupPair == null ? Array.Empty<TrialMasterRoute>() : master!.Routes.Where(d => d.Name == groupPair.Source || d.Name == groupPair.Target).ToArray();
                if (groupPair != null && (groupDefinitions.Length != 2 || groupDefinitions.Any(d => d.Error != null || d.Kind == "")))
                { RouteError("不可分な総括操作群の復旧対象を確定できません"); continue; }
                var groupPoints = groupDefinitions.SelectMany(d => d.Points).GroupBy(p => p.Key).ToArray();
                if (groupPoints.Any(g => g.Select(p => p.Value).Distinct().Count() != 1
                    || (resolvedTargets.TryGetValue(g.Key, out int target) && target != g.First().Value)))
                { RouteError("不可分な総括操作群の期待N/Rが不一致です"); continue; }
                foreach (var point in groupPoints) resolvedTargets.TryAdd(point.Key, point.First().Value);
                if (resolvedTargets.Any(p => frame.Get("Points", p.Key, "State") is not ("0" or "1")))
                { RouteError("総括操作群の転てつ器が未受信または転換中です"); continue; }
                IReadOnlyList<string> trackNames = (definition?.Tracks ?? tracks.Select(t => t.Track)).Concat(groupDefinitions.SelectMany(d => d.Tracks)).Distinct(StringComparer.Ordinal).ToArray();
                var groupSignals = groupDefinitions.SelectMany(d => d.Signals.Count > 0 ? d.Signals : d.SharedSignals).Distinct(StringComparer.Ordinal).ToArray();
                if (groupSignals.Any(n => frame.Get("Signals", n, "Phase") != "1")) { RouteError("総括操作群の復旧対象信号が停止現示でないか未受信です"); continue; }
                if (trackNames.Count == 0 || trackNames.Any(t => frame.Get("TrackCircuits", t, "On") != "false" || frame.Get("TrackCircuits", t, "Lock") != "false"))
                { RouteError("対応軌道が未受信・在線中・鎖錠中です"); continue; }
                if (observedSignals.Any(n => frame.Get("Signals", n, "Phase") != "1") || corroboration.Any(e => frame.Get(e.Field) != e.Before)) { RouteError("正式信号が停止現示でないか未受信です"); continue; }
                var required = resolvedTargets.ToDictionary(p => new TrialField("Points", p.Key, "State"), p => p.Value.ToString());
                var restore = new Dictionary<TrialField, string>();
                foreach (var track in trackNames)
                {
                    required[new("TrackCircuits", track, "On")] = "false";
                    if (definition != null) required[new("TrackCircuits", track, "Lock")] = "true";
                    restore[new("TrackCircuits", track, "Lock")] = "false";
                }
                var evidence = definition == null ? trackNames.Select(t => new TrialTransition(new("TrackCircuits", t, "Lock"), "false", "true")).ToArray()
                    : observedSignals.Select(s => new TrialTransition(new("Signals", s, "Phase"), "1", TrialTransition.Proceed)).ToArray();
                foreach (var signal in groupSignals) restore[new("Signals", signal, "Phase")] = "1";
                foreach (var proof in corroboration) restore[proof.Field] = proof.Before;
                foreach (var signal in observedSignals) restore[new("Signals", signal, "Phase")] = "1";
                var origin = origins[0];
                routes.Add(new TrialRoute(routeName, lever, int.Parse(direction), destination == "" ? null : destination, origin.Layer, origin.CancelLayer,
                    evidence, pointLights.Select(l => l.Visual).Concat(signalLights.Select(l => l.Visual)).Distinct().ToArray(), tracks.Select(t => t.Visual).Distinct().ToArray(),
                    definition?.Evidence ?? "TSV行の単一進路・指定転てつ器、受信Routes、通常盤controllerの転てつ器表示灯と条件付き軌道描画")
                { OperationRoute = operationRoute, OriginView = origin.View, DestinationView = destination == "" ? "" : destinations[0].View, Corroboration = corroboration,
                  SourcePosition = slot, DestinationLayer = destination == "" ? null : destinations[0].Layer, RequiredStates = required, RestoreStates = restore,
                  RequiredLights = pointLights.Select(l => l.Visual).ToArray() });
            }
            // Sharing an operation is allowed only for an explicit no-lever central pair.
            var conflicted = routes.Where(r => routes.Any(other => other != r && (other.Name == r.Name || (other.OperationRoute != r.OperationRoute
                && (other.Lever == r.Lever || (r.Destination != null && other.Destination == r.Destination)
                    || r.Evidence.Any(e => other.Evidence.Any(o => o.Field == e.Field))))))).ToArray();
            foreach (var route in conflicted)
            {
                rowErrors.Add(new(row.Row, route.SourcePosition + 3, $"{row.Station} / No {row.Number} / {route.Name}：進路間で操作設備または成立証拠を共有しています"));
                routes.Remove(route);
            }
            // Preserve every source slot, including unsupported members; never send an invented sibling operation.
            var skipped = entries.Where(e => !routes.Any(r => r.SourcePosition == e.slot)).Select(e =>
                policySkips.TryGetValue(e.slot, out var policy) ? policy : new TrialSkip(e.name!, e.slot, string.Join(" / ", rowErrors.Where(x => x.Column == e.slot + 3).Select(x => x.Reason)), stationHasPanel ? "未実行" : "対象外")).ToArray();
            errors.AddRange(rowErrors);
            rows.Add(new TrialRow(row.Row, row.Station, row.Number, routes, targets.Keys.ToArray()) { Skipped = skipped, DisplayStation = catalog.PhysicalStation });
        }
        if (rows.Count == 0) errors.Add(new(1, 1, "選択駅の行がありません"));
        // Retain unresolved rows as explicit results; do not suppress other valid rows or stations.
        return new(rows.Count > 0 ? new ResolvedTrialSource(rows) : null, errors);
    }
}
