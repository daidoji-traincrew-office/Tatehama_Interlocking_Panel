#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

public sealed record TrialOrigin(string Layer, string Lever, int Direction, string? CancelLayer);
public sealed record TrialDestination(string Layer, string Button);
public sealed record TrialSignalLight(TrialVisual Visual, string Signal);
public sealed record TrialPointLight(TrialVisual Visual, string Point, int State);
public sealed record TrialPointTrack(TrialVisual Visual, string Track, IReadOnlyDictionary<string, int> Conditions);
public sealed record TrialCatalog(IReadOnlyList<TrialOrigin> Origins, IReadOnlyList<TrialDestination> Destinations,
    IReadOnlyList<TrialPointLight> Lights, IReadOnlyList<TrialPointTrack> Tracks)
{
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
            var routes = new List<TrialRoute>(); var assigned = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, slot) in entries)
            {
                string routeName = name!;
                void RouteError(string message) => Error($"進路枠{slot + 1} {routeName}：" + message, slot + 3);
                if (!frame.Connected || !frame.Fresh || !frame.CableClear) { RouteError("現接続の必要データと断芯灯消灯を確認してください"); continue; }
                TrialMasterRoute? definition = null;
                if (master != null)
                {
                    var definitions = master.Routes.Where(d => d.Name == routeName).ToArray();
                    if (definitions.Length != 1) { RouteError("マスターの正式進路・直接鎖錠対応が存在しないか重複しています"); continue; }
                    definition = definitions[0];
                    if (definition.Error != null) { RouteError(definition.Error); continue; }
                }
                else if (entries.Length > 1 || targets.Count == 0)
                {
                    RouteError(entries.Length > 1 ? "手順不足：複数進路の順序は確定していますが、各進路の転てつ器・信号・軌道の割当根拠が必要です" : "根拠不足：点指定なし進路のラインライト・信号表示灯に対応するマスターが必要です"); continue;
                }
                var routePoints = definition?.Points ?? targets;
                if (routePoints.Any(p => !targets.TryGetValue(p.Key, out int value) || value != p.Value))
                { RouteError("直接鎖錠の転てつ器と試験行のN/R指定が一致しません。時点別の手順を確認してください"); continue; }
                foreach (var point in routePoints.Keys) assigned.Add(point);
                if (routePoints.Any(p => frame.Get("Points", p.Key, "State") is not ("0" or "1")))
                { RouteError("指定転てつ器が未受信または転換中です"); continue; }
                string? lever = frame.Get("Routes", routeName, "LeverName"), destination = frame.Get("Routes", routeName, "DestinationButtonName");
                string? direction = frame.Get("Routes", routeName, "LeverState");
                if (lever == null || direction is not ("0" or "2") || destination == null) { RouteError("進路名から正式なてこ・方向・着点を取得できません"); continue; }
                if (frame.Get("Routes", routeName, "IsRouteSecured") != "0" || frame.Get("PhysicalLevers", lever, "State") != "1"
                    || (destination != "" && frame.Get("PhysicalButtons", destination, "IsRaised") != "0"))
                { RouteError("初期条件不成立：既確保・操作済み・設備未受信"); continue; }
                var origins = catalog.Origins.Where(o => o.Lever == lever && o.Direction.ToString() == direction).ToArray();
                var destinations = catalog.Destinations.Where(d => d.Button == destination).ToArray();
                if (origins.Length != 1 || (destination != "" && destinations.Length != 1)) { RouteError("てこ・発点・着点のSVG対応が存在しないか複数候補です"); continue; }
                var pointLights = catalog.Lights.Where(l => routePoints.TryGetValue(l.Point, out var state) && state == l.State).ToArray();
                if (routePoints.Any(p => !pointLights.Any(l => l.Point == p.Key))) { RouteError("指定方向の転てつ器表示灯を解決できません"); continue; }
                var tracks = catalog.Tracks.Where(t => (definition != null ? definition.Tracks.Contains(t.Track) : t.Conditions.Count > 0)
                    && t.Conditions.All(c => targets.TryGetValue(c.Key, out var target) && target == c.Value)).ToArray();
                if (tracks.Length == 0 || routePoints.Any(p => !tracks.Any(t => t.Conditions.ContainsKey(p.Key))))
                { RouteError("正式進路に対応するラインライト／指定転てつ器の軌道分岐表示が不足しています"); continue; }
                var signalLights = definition == null ? Array.Empty<TrialSignalLight>() : catalog.Signals.Where(l => definition.Signals.Contains(l.Signal)).ToArray();
                if (definition != null && signalLights.Length == 0)
                { RouteError("当該進路だけを示す正式信号とSVG表示灯の対応がありません。誘導信号を通常信号で代用しません"); continue; }
                var trackNames = definition?.Tracks ?? tracks.Select(t => t.Track).Distinct(StringComparer.Ordinal).ToArray();
                if (trackNames.Count == 0 || trackNames.Any(t => frame.Get("TrackCircuits", t, "On") != "false" || frame.Get("TrackCircuits", t, "Lock") != "false"))
                { RouteError("対応軌道が未受信・在線中・鎖錠中です"); continue; }
                if (signalLights.Any(l => frame.Get("Signals", l.Signal, "Phase") != "1")) { RouteError("正式信号が停止現示でないか未受信です"); continue; }
                var required = routePoints.ToDictionary(p => new TrialField("Points", p.Key, "State"), p => p.Value.ToString());
                var restore = new Dictionary<TrialField, string>();
                foreach (var track in trackNames)
                {
                    required[new("TrackCircuits", track, "On")] = "false";
                    if (definition != null) required[new("TrackCircuits", track, "Lock")] = "true";
                    restore[new("TrackCircuits", track, "Lock")] = "false";
                }
                var evidence = definition == null ? trackNames.Select(t => new TrialTransition(new("TrackCircuits", t, "Lock"), "false", "true")).ToArray()
                    : signalLights.Select(l => l.Signal).Distinct(StringComparer.Ordinal).Select(s => new TrialTransition(new("Signals", s, "Phase"), "1", TrialTransition.Proceed)).ToArray();
                foreach (var signal in signalLights) restore[new("Signals", signal.Signal, "Phase")] = "1";
                var origin = origins[0];
                routes.Add(new TrialRoute(routeName, lever, int.Parse(direction), destination == "" ? null : destination, origin.Layer, origin.CancelLayer,
                    evidence, pointLights.Select(l => l.Visual).Concat(signalLights.Select(l => l.Visual)).Distinct().ToArray(), tracks.Select(t => t.Visual).Distinct().ToArray(),
                    definition?.Evidence ?? "TSV行の単一進路・指定転てつ器、受信Routes、通常盤controllerの転てつ器表示灯と条件付き軌道描画")
                { SourcePosition = slot, DestinationLayer = destination == "" ? null : destinations[0].Layer, RequiredStates = required, RestoreStates = restore,
                  RequiredLights = pointLights.Select(l => l.Visual).ToArray() });
            }
            if (rowErrors.Count == 0 && entries.Length > 0 && targets.Keys.Any(p => !assigned.Contains(p))) Error("割当不足の転てつ器：" + string.Join(", ", targets.Keys.Where(p => !assigned.Contains(p))));
            if (routes.SelectMany(r => r.Evidence).GroupBy(e => e.Field).Any(g => g.Count() > 1)) Error("進路間で成立証拠を共有しています。個別の証拠が必要です");
            if (routes.Select(r => r.Lever).Distinct().Count() != routes.Count || routes.Where(r => r.Destination != null).GroupBy(r => r.Destination).Any(g => g.Count() > 1)) Error("進路間の操作設備共有：時点別の操作手順が必要です");
            if (rowErrors.Count > 0)
            {
                errors.AddRange(rowErrors);
                routes = entries.Select(e => new TrialRoute(e.name!, "", 1, null, "", null, Array.Empty<TrialTransition>(), Array.Empty<TrialVisual>(), Array.Empty<TrialVisual>(), "") { SourcePosition = e.slot }).ToList();
            }
            rows.Add(new TrialRow(row.Row, row.Station, row.Number, routes, targets.Keys.ToArray())
                { PreflightError = rowErrors.Count == 0 ? null : string.Join(" / ", rowErrors.Select(e => e.Reason)) });
        }
        if (rows.Count == 0) errors.Add(new(1, 1, "選択駅の行がありません"));
        // Retain unresolved rows as explicit results; do not suppress other valid rows or stations.
        return new(rows.Any(r => r.PreflightError == null) ? new ResolvedTrialSource(rows) : null, errors);
    }
}
