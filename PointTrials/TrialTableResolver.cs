#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>通常盤の発点操作に対応するSVG設備。</summary>
public sealed record TrialOrigin(string Layer, string Lever, int Direction, string? CancelLayer, string View = "");
/// <summary>通常盤の着点操作に対応するSVG設備。</summary>
public sealed record TrialDestination(string Layer, string Button, string View = "");
/// <summary>通常盤から得た発点と着点の一覧。</summary>
public sealed record TrialCatalog(IReadOnlyList<TrialOrigin> Origins, IReadOnlyList<TrialDestination> Destinations)
{
    public string PhysicalStation { get; init; } = "";
}
/// <summary>試験順序と操作設備の照合結果。</summary>
public sealed record TrialResolution(ResolvedTrialSource? Source, IReadOnlyList<TrialInputError> Errors);
/// <summary>通常盤の駅と試験順序の照合処理。</summary>
public interface ITrialTablePanel
{
    string Station => "";
    TrialResolution Resolve(PastedTrialTable table, string station, IReadOnlyDictionary<string, string?>? destinationOverrides = null,
        IReadOnlyList<TrialCentralPair>? centralPairs = null);
}
/// <summary>照合済みの試験順序を実行器へ渡す。</summary>
public sealed class ResolvedTrialSource(IReadOnlyList<TrialRow> rows) : IPointTrialSource
{
    public IReadOnlyList<TrialRow> Rows { get; } = rows;
    public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.FromResult(Rows); }
}

/// <summary>受信した進路名と通常盤の操作設備を照合する。</summary>
public static class TrialTableResolver
{
    /// <summary>元の行順と進路枠を保ち、不足する対応はNGとして残す。</summary>
    public static TrialResolution Resolve(PastedTrialTable table, string station, TrialFrame frame, TrialCatalog catalog,
        IReadOnlyDictionary<string, string?>? destinationOverrides = null, IReadOnlyList<TrialCentralPair>? centralPairs = null)
    {
        var errors = table.Errors.ToList();
        if (!table.IsValid) return new(null, errors);
        var rows = new List<TrialRow>();
        foreach (var row in table.Rows.Where(r => r.Station == station))
        {
            var routes = new List<TrialRoute>();
            var skipped = new List<TrialSkip>();
            foreach (var (name, slot) in row.RouteCells.Select((name, slot) => (name, slot)))
            {
                if (name == null) continue;
                var pair = centralPairs?.SingleOrDefault(p => p.Target == name);
                if (pair != null)
                {
                    string? centralFailure = !frame.Connected || !frame.Fresh ? "定時データを受信できません"
                        : frame.Get("Routes", name, "IsRouteSecured") is not ("0" or "1") ? "総括制御先の進路確保状態を取得できません"
                        : !row.RouteCells.Contains(pair.Source) ? "同じ試験行に総括制御元の進路がありません" : null;
                    if (centralFailure == null)
                        routes.Add(new(name, "", 1, null, "", null) { SourcePosition = slot, CentralSource = pair.Source });
                    else
                    {
                        string reason = $"{row.Station} / No {row.Number} / 進路枠{slot + 1} {name}：{centralFailure}";
                        errors.Add(new(row.Row, slot + 3, reason));
                        skipped.Add(new(name, slot, reason));
                    }
                    continue;
                }
                string? failure = null;
                string? lever = frame.Get("Routes", name, "LeverName");
                string? direction = frame.Get("Routes", name, "LeverState");
                string? destination = frame.Get("Routes", name, "DestinationButtonName");
                bool overridden = destinationOverrides != null && destinationOverrides.ContainsKey(name);
                if (overridden) destination = destinationOverrides![name] ?? "";
                var origins = catalog.Origins.Where(o => o.Lever == lever && o.Direction.ToString() == direction).ToArray();
                var destinations = catalog.Destinations.Where(d => d.Button == destination).ToArray();
                if (!frame.Connected || !frame.Fresh)
                    failure = "定時データを受信できません";
                else if (string.IsNullOrEmpty(lever) || direction is not ("0" or "2") || destination == null
                    || frame.Get("Routes", name, "IsRouteSecured") is not ("0" or "1"))
                    failure = "受信進路名からてこ・方向・着点・進路確保状態を取得できません";
                else if (origins.Length != 1)
                    failure = "てこ・発点のSVG対応が存在しないか複数候補です";
                else if (destination != "" && destinations.Length != 1)
                    failure = "着点のSVG対応が存在しないか複数候補です";
                else if (frame.Get("PhysicalLevers", lever, "State") is not ("0" or "1" or "2")
                    || (destination != "" && frame.Get("PhysicalButtons", destination, "IsRaised") is not ("0" or "1")))
                    failure = "操作設備の状態を受信できません";
                if (failure != null)
                {
                    string reason = $"{row.Station} / No {row.Number} / 進路枠{slot + 1} {name}：{failure}";
                    errors.Add(new(row.Row, slot + 3, reason));
                    skipped.Add(new(name, slot, reason));
                    continue;
                }
                var origin = origins[0];
                routes.Add(new(name, lever!, int.Parse(direction!), destination == "" ? null : destination,
                    origin.Layer, origin.CancelLayer)
                {
                    SourcePosition = slot, OriginView = origin.View,
                    DestinationView = destination == "" ? "" : destinations[0].View,
                    DestinationLayer = destination == "" ? null : destinations[0].Layer
                });
            }
            foreach (var target in routes.Where(r => r.CentralSource != null && !routes.Any(source => source.Name == r.CentralSource && source.CentralSource == null)).ToArray())
            {
                string reason = $"{row.Station} / No {row.Number} / 進路枠{target.SourcePosition + 1} {target.Name}：総括制御元の操作設備を解決できません";
                errors.Add(new(row.Row, target.SourcePosition + 3, reason));
                skipped.Add(new(target.Name, target.SourcePosition, reason));
                routes.Remove(target);
            }
            rows.Add(new(row.Row, row.Station, row.Number, routes)
                { Skipped = skipped, DisplayStation = catalog.PhysicalStation });
        }
        if (rows.Count == 0) errors.Add(new(1, 1, "選択駅の行がありません"));
        return new(rows.Count > 0 ? new ResolvedTrialSource(rows) : null, errors);
    }
}
