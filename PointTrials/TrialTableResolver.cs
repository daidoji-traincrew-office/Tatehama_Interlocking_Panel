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
public sealed record TrialDestination(string Layer, string Button, string View = "")
{
    /// <summary>角ボタンの発点から操作する着点か。</summary>
    public bool IsSquare { get; init; }
}
/// <summary>通常盤から得た発点と着点の一覧。</summary>
public sealed record TrialCatalog(IReadOnlyList<TrialOrigin> Origins, IReadOnlyList<TrialDestination> Destinations)
{
    public string PhysicalStation { get; init; } = "";

    /// <summary>同じ盤の角ボタン一組、またはてこ・丸ボタン一組を進路に対応付ける。</summary>
    internal (TrialOrigin? Origin, TrialDestination? Destination, string? Error) FindControls(
        string lever, int direction, string? button, bool? useSquare = null)
    {
        var origins = Origins.Where(origin => origin.Lever == lever && origin.Direction == direction).ToArray();
        var destinations = Destinations.Where(destination => destination.Button == button).ToArray();
        if (button != null && useSquare != false)
        {
            var pairs = (from origin in origins
                         where origin.CancelLayer != null
                         from destination in destinations
                         where destination.IsSquare && destination.View == origin.View && destination.Layer != origin.Layer
                         select (origin, destination)).Take(2).ToArray();
            if (pairs.Length == 1) return (pairs[0].origin, pairs[0].destination, null);
            if (pairs.Length > 1 || useSquare == true)
                return (null, null, "発点・着点の角ボタンの組が存在しないか複数候補です");
        }

        var levers = origins.Where(origin => origin.CancelLayer == null).ToArray();
        if (button == null && levers.Length == 0) levers = origins;
        if (levers.Length != 1) return (null, null, "てこ・発点のSVG対応が存在しないか複数候補です");
        if (button == null) return (levers[0], null, null);
        var round = destinations.Where(destination => !destination.IsSquare).Take(2).ToArray();
        return round.Length == 1 ? (levers[0], round[0], null) : (null, null, "着点のSVG対応が存在しないか複数候補です");
    }
}
/// <summary>試験順序と操作設備の照合結果。</summary>
public sealed record TrialResolution(ResolvedTrialSource? Source, IReadOnlyList<TrialInputError> Errors);
/// <summary>通常盤の駅と試験順序の照合処理。</summary>
public interface ITrialTablePanel
{
    string Station => "";
    /// <summary>現在開いている通常盤で試験できる駅番号。</summary>
    IReadOnlyList<string> OpenStations => Array.Empty<string>();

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
        => Resolve(table, station, frame, catalog.PhysicalStation, catalog, destinationOverrides, centralPairs);

    /// <summary>操作時に開いている盤と照合する試験向けに、受信データから進路と設備名を解決する。</summary>
    internal static TrialResolution ResolveLive(PastedTrialTable table, string station, TrialFrame frame, string physicalStation,
        IReadOnlyDictionary<string, string?>? destinationOverrides, IReadOnlyList<TrialCentralPair>? centralPairs)
        => Resolve(table, station, frame, physicalStation, null, destinationOverrides, centralPairs);

    /// <summary>受信データを照合し、設備一覧があればSVG上の対応も確認する。</summary>
    private static TrialResolution Resolve(PastedTrialTable table, string station, TrialFrame frame, string physicalStation,
        TrialCatalog? catalog, IReadOnlyDictionary<string, string?>? destinationOverrides, IReadOnlyList<TrialCentralPair>? centralPairs)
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
                TrialOrigin? origin = null;
                TrialDestination? target = null;
                if (!frame.Connected || !frame.Fresh)
                    failure = "定時データを受信できません";
                else if (string.IsNullOrEmpty(lever) || direction is not ("0" or "2") || destination == null
                    || frame.Get("Routes", name, "IsRouteSecured") is not ("0" or "1"))
                    failure = "受信進路名からてこ・方向・着点・進路確保状態を取得できません";
                else
                {
                    if (catalog != null)
                        (origin, target, failure) = catalog.FindControls(lever, int.Parse(direction), destination == "" ? null : destination);
                    if (failure == null && (frame.Get("PhysicalLevers", lever, "State") is not ("0" or "1" or "2")
                        || (destination != "" && frame.Get("PhysicalButtons", destination, "IsRaised") is not ("0" or "1"))))
                        failure = "操作設備の状態を受信できません";
                }
                if (failure != null)
                {
                    string reason = $"{row.Station} / No {row.Number} / 進路枠{slot + 1} {name}：{failure}";
                    errors.Add(new(row.Row, slot + 3, reason));
                    skipped.Add(new(name, slot, reason));
                    continue;
                }
                routes.Add(new(name, lever!, int.Parse(direction!), destination == "" ? null : destination,
                    origin?.Layer ?? "", origin?.CancelLayer)
                {
                    SourcePosition = slot, OriginView = origin?.View ?? "",
                    DestinationView = target?.View ?? "",
                    DestinationLayer = target?.Layer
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
                { Skipped = skipped, DisplayStation = physicalStation });
        }
        if (rows.Count == 0) errors.Add(new(1, 1, "選択駅の行がありません"));
        return new(rows.Count > 0 ? new ResolvedTrialSource(rows) : null, errors);
    }
}
