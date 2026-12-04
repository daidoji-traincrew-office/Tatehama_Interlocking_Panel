#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

public sealed record TrialOrigin(string Layer, string Lever, int Direction, string? CancelLayer);
public sealed record TrialDestination(string Layer, string Button);
public sealed record TrialPointLight(TrialVisual Visual, string Point, int State);
public sealed record TrialPointTrack(TrialVisual Visual, string Track, IReadOnlyDictionary<string, int> Conditions);
public sealed record TrialCatalog(IReadOnlyList<TrialOrigin> Origins, IReadOnlyList<TrialDestination> Destinations,
    IReadOnlyList<TrialPointLight> Lights, IReadOnlyList<TrialPointTrack> Tracks);
public sealed record TrialResolution(ResolvedTrialSource? Source, IReadOnlyList<TrialInputError> Errors);
public interface ITrialTablePanel { TrialResolution Resolve(PastedTrialTable table, string station); }
public sealed class ResolvedTrialSource(IReadOnlyList<TrialRow> rows) : IPointTrialSource
{
    public IReadOnlyList<TrialRow> Rows { get; } = rows;
    public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.FromResult(Rows); }
}

public static class TrialTableResolver
{
    public static TrialResolution Resolve(PastedTrialTable table, string station, TrialFrame frame, TrialCatalog catalog)
    {
        var errors = table.Errors.ToList(); var resolved = new List<TrialRow>();
        if (errors.Count > 0) return new(null, errors);
        foreach (var row in table.Rows.Where(r => r.Station == station))
        {
            void Error(string message, int column = 0) => errors.Add(new(row.Row, column, message));
            var routes = row.RouteCells.Select((name, slot) => (name, slot)).Where(r => r.name != null).ToArray();
            if (routes.Length == 0) { resolved.Add(new(row.Row, row.Station, row.Number, Array.Empty<TrialRoute>(), row.Points.Select(p => p.Name).ToArray())); continue; }
            if (!frame.Connected || !frame.Fresh || !frame.CableClear) { Error("現接続の必要データと断芯灯消灯を確認してください"); continue; }
            if (routes.Length != 1) { Error("複数進路に対する転てつ器・軌道の割当根拠が現行DTOにありません。行を分解・省略せず停止します"); continue; }
            if (row.Points.Count == 0) { Error("進路別のラインライト・信号表示灯の正式な対応と接続版を確認できません（転てつ器が空欄であること自体はエラーではありません）"); continue; }
            var targets = row.Points.ToDictionary(p => p.Name, p => p.State, StringComparer.Ordinal);
            bool missingPoint = false;
            foreach (var p in row.Points) if (frame.Get("Points", p.Name, "State") is not ("0" or "1")) { Error("指定転てつ器が未受信または転換中です", p.Column); missingPoint = true; }
            if (missingPoint) continue;
            var (name, slot) = routes[0];
            string? lever = frame.Get("Routes", name!, "LeverName"), destination = frame.Get("Routes", name!, "DestinationButtonName");
            string? direction = frame.Get("Routes", name!, "LeverState");
            if (lever == null || direction is not ("0" or "2") || destination == null) { Error("進路名から正式なてこ・方向・着点を取得できません", slot + 3); continue; }
            if (frame.Get("Routes", name!, "IsRouteSecured") != "0" || frame.Get("PhysicalLevers", lever, "State") != "1"
                || (destination != "" && frame.Get("PhysicalButtons", destination, "IsRaised") != "0"))
            { Error("初期条件不成立：既確保・操作済み・設備未受信", slot + 3); continue; }
            var origins = catalog.Origins.Where(o => o.Lever == lever && o.Direction.ToString() == direction).ToArray();
            var destinations = catalog.Destinations.Where(d => d.Button == destination).ToArray();
            if (origins.Length != 1 || (destination != "" && destinations.Length != 1)) { Error("てこ・発点・着点のSVG対応が存在しないか複数候補です", slot + 3); continue; }
            var lights = catalog.Lights.Where(l => targets.TryGetValue(l.Point, out var state) && state == l.State).ToArray();
            if (row.Points.Any(p => !lights.Any(l => l.Point == p.Name))) { Error("指定方向の転てつ器表示灯を解決できません"); continue; }
            // Only SVG branches whose every switch condition is explicitly specified in this row.
            var tracks = catalog.Tracks.Where(t => t.Conditions.Count > 0 && t.Conditions.All(c => targets.TryGetValue(c.Key, out var target) && target == c.Value)).ToArray();
            if (tracks.Length == 0 || row.Points.Any(p => !tracks.Any(t => t.Conditions.ContainsKey(p.Name)))) { Error("指定転てつ器条件に対応する軌道分岐表示が不足しています"); continue; }
            if (tracks.Any(t => frame.Get("TrackCircuits", t.Track, "On") != "false" || frame.Get("TrackCircuits", t.Track, "Lock") != "false"))
            { Error("対応軌道が未受信・在線中・鎖錠中です"); continue; }
            var required = row.Points.ToDictionary(p => new TrialField("Points", p.Name, "State"), p => p.State.ToString());
            foreach (var track in tracks) required[new("TrackCircuits", track.Track, "On")] = "false";
            var evidence = tracks.Select(t => t.Track).Distinct(StringComparer.Ordinal)
                .Select(t => new TrialTransition(new("TrackCircuits", t, "Lock"), "false", "true")).ToArray();
            var origin = origins[0];
            var route = new TrialRoute(name!, lever, int.Parse(direction), destination == "" ? null : destination, origin.Layer, origin.CancelLayer,
                evidence, lights.Select(l => l.Visual).Distinct().ToArray(), tracks.Select(t => t.Visual).Distinct().ToArray(),
                "TSV行の単一進路・指定転てつ器、受信Routes、通常盤controllerの転てつ器表示灯と条件付き軌道描画")
            { SourcePosition = slot, DestinationLayer = destination == "" ? null : destinations[0].Layer, RequiredStates = required };
            resolved.Add(new(row.Row, row.Station, row.Number, new[] { route }, row.Points.Select(p => p.Name).ToArray()));
        }
        if (!table.Rows.Any(r => r.Station == station)) errors.Add(new(1, 1, "選択駅の行がありません"));
        return new(errors.Count == 0 ? new ResolvedTrialSource(resolved) : null, errors);
    }
}
