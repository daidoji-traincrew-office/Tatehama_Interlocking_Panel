#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>Station rows retain source order and duplicates. Every exit runs owned-equipment recovery.</summary>
public sealed class TrialRunner
{
    private readonly ITrialPanel panel;
    private readonly ITrialClock clock;
    private bool running;
    public event Action<string>? Progress;
    public TrialRunner(ITrialPanel panel, ITrialClock? clock = null) { this.panel = panel; this.clock = clock ?? new TrialClock(); }
    public async Task<IReadOnlyList<TrialResult>> RunAsync(IPointTrialSource source, string station,
        Func<TrialRow, CancellationToken, Task<TrialVisualDecision>> judge, CancellationToken cancel)
    {
        if (running) throw new InvalidOperationException("試験は実行中です");
        running = true;
        var results = new List<TrialResult>();
        try
        {
            var rows = (await source.ReadAsync(cancel)).Where(r => r.Station == station).ToArray();
            bool hasOperations = rows.Any(r => r.Routes.Count > 0);
            if (hasOperations && !panel.CanOperate) throw new InvalidOperationException("接続を確認してください");
            using var session = hasOperations
                ? panel.TryBeginTrial(station) ?? throw new InvalidOperationException("他の操作・試験が実行中です")
                : null; // All Skip: report every slot without acquiring control or inspecting live equipment.
            bool stopped = false;
            foreach (var row in rows)
            {
                foreach (var skip in row.Skipped) results.Add(new(row.SourceRow, row.Number, skip.Position, skip.Route, skip.Outcome, skip.Reason));
                if (row.Routes.Count == 0 && row.Skipped.Count > 0) continue;
                if (stopped || cancel.IsCancellationRequested)
                {
                    Add(row, "未実行", "中止または復旧未確認により停止"); continue;
                }
                if (row.PreflightError != null) { Add(row, "未実行", "事前検証：" + row.PreflightError); continue; }
                if (row.Routes.Count == 0) { Add(row, "対象なし", "進路欄は空欄または「なし」"); continue; }
                var pending = row with { Routes = row.Routes.Select((r, i) => r.SourcePosition < 0 ? r with { SourcePosition = i } : r).ToArray() };
                while (pending.Routes.Count > 0)
                {
                    // Recheck independent groups against one current frame before sending any command.
                    var frame = panel.Current;
                    if (frame.Connected && frame.Fresh && frame.CableClear && pending.Routes.Select(r => r.OperationRoute).Distinct().Count() > 1)
                    {
                        var rejected = new HashSet<TrialRoute>();
                        foreach (var group in pending.Routes.GroupBy(r => r.OperationRoute))
                        {
                            var error = Validate(pending with { Routes = group.ToArray() }, frame);
                            if (error == null) continue;
                            foreach (var route in group)
                            {
                                rejected.Add(route);
                                results.Add(new(row.SourceRow, row.Number, route.SourcePosition, route.Name, "未実行", "開始直前の再検証：" + error));
                            }
                        }
                        pending = pending with { Routes = pending.Routes.Where(r => !rejected.Contains(r)).ToArray() };
                        if (pending.Routes.Count == 0) break;
                    }
                    var result = await RunRowAsync(pending, judge, cancel);
                    var remaining = pending.Routes.Where(r => result.Results.Any(x => x.Position == Position(r, pending.Routes.ToList().IndexOf(r))
                        && x.Outcome == "未実行" && x.Reason.StartsWith("同一行の部分失敗", StringComparison.Ordinal))).ToArray();
                    if (!result.Restored || remaining.Length == 0 || cancel.IsCancellationRequested)
                    { results.AddRange(result.Results); stopped = !result.Restored; break; }
                    results.AddRange(result.Results.Where(x => !remaining.Any(r => Position(r, pending.Routes.ToList().IndexOf(r)) == x.Position)));
                    pending = pending with { Routes = remaining }; // Continue independent operations only after confirmed recovery.
                }
            }
            return results.Select(r => r with { Station = station, DisplayStation = rows.First(x => x.SourceRow == r.SourceRow).DisplayStation }).OrderBy(r => r.Route, StringComparer.Ordinal).ThenBy(r => r.SourceRow).ThenBy(r => r.Position).ToArray();
        }
        finally { running = false; }
        void Add(TrialRow row, string outcome, string reason)
        {
            if (row.Routes.Count == 0) results.Add(new(row.SourceRow, row.Number, -1, "", outcome, reason));
            for (int i = 0; i < row.Routes.Count; i++) results.Add(new(row.SourceRow, row.Number, Position(row.Routes[i], i), row.Routes[i].Name, outcome, reason));
        }
    }

    private async Task<(IReadOnlyList<TrialResult> Results, bool Restored)> RunRowAsync(TrialRow row,
        Func<TrialRow, CancellationToken, Task<TrialVisualDecision>> judge, CancellationToken cancel)
    {
        string outcome = "NG", reason = "未完了";
        bool? lightChanged = null, trackChanged = null, visualOk = null;
        var initial = panel.Current;
        var owned = new List<TrialRoute>();
        var decisions = new Dictionary<TrialRoute, TrialResult>();
        var pressed = new HashSet<string>(StringComparer.Ordinal);
        var secured = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<TrialField>();
        var active = new HashSet<string>(StringComparer.Ordinal);
        var gate = new object();
        bool invalidSession = false;
        bool waitingForData = false;
        TimeSpan? evidenceDeadline = null;
        long lastSequence = initial.Sequence;
        var latest = initial;
        var lastInTime = initial;
        void Observe(TrialFrame frame)
        {
            lock (gate)
            {
                if (frame.Epoch != initial.Epoch || !frame.Connected || !frame.Fresh || !frame.CableClear) invalidSession = true;
                if (frame.Epoch != initial.Epoch || frame.Sequence <= lastSequence) return;
                lastSequence = frame.Sequence;
                var previous = latest;
                latest = frame;
                if (!evidenceDeadline.HasValue || clock.Now < evidenceDeadline.Value) lastInTime = frame;
                foreach (var route in row.Routes.Where(r => active.Contains(r.Name)))
                {
                    if (previous.Get("Routes", route.OperationRoute, "IsRouteSecured") == "0" && frame.Get("Routes", route.OperationRoute, "IsRouteSecured") == "1") secured.Add(route.Name);
                    if (evidenceDeadline.HasValue && clock.Now >= evidenceDeadline.Value) continue;
                    foreach (var evidence in route.Evidence.Concat(route.Corroboration))
                        if (!evidence.Matches(previous.Get(evidence.Field)) && evidence.Matches(frame.Get(evidence.Field))) seen.Add(evidence.Field);
                }
            }
        }
        panel.Received += Observe; // Before baseline capture or any operation.
        try
        {
            var error = Validate(row, initial);
            if (error != null) throw new TrialFailure(error);
            var visuals = row.Routes.SelectMany(r => r.Lights.Concat(r.Tracks)).Distinct().ToArray();
            var before = await panel.CaptureAsync(visuals, cancel);
            if (visuals.Any(v => !before.ContainsKey(v))) throw new TrialFailure("対象SVG部品が存在しないか描画不能");
            // The first operation can produce a later route's independent evidence too.
            // Start observing every target together, while ownership remains per attempted operation.
            lock (gate) foreach (var target in row.Routes) active.Add(target.Name);
            foreach (var route in row.Routes.GroupBy(r => r.OperationRoute).Select(g => g.First()))
            {
                EnsureSession();
                cancel.ThrowIfCancellationRequested();
                Progress?.Invoke($"行 {row.SourceRow} / No {row.Number}：{route.Name} を指定");
                owned.Add(route); // Even a failed response can mean the operation was applied.
                using var operationLimit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                operationLimit.CancelAfter(TimeSpan.FromSeconds(10));
                if (!await panel.OperateAsync(route, false, operationLimit.Token)) throw new TrialFailure("てこ・発点操作の失敗または結果不明");
                if (route.Destination != null)
                {
                    pressed.Add(route.Destination);
                    if (!await panel.ButtonAsync(route.Destination, true, operationLimit.Token)) throw new TrialFailure("着点操作の失敗または結果不明");
                }
                await ReleaseSecuredAsync(cancel);
            }
            var deadline = clock.Now + TimeSpan.FromSeconds(15); // Exactly once, after all operations.
            evidenceDeadline = deadline;
            waitingForData = true;
            using var waitLimit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            waitLimit.CancelAfter(TimeSpan.FromSeconds(15));
            Progress?.Invoke($"行 {row.SourceRow}：対象データ変化を待機（15秒）");
            bool Complete(TrialRoute r)
            {
                bool Matches(TrialFrame frame) => r.RequiredStates.All(s => frame.Get(s.Key) == s.Value)
                    && r.Evidence.Any(e => seen.Contains(e.Field) && e.Matches(frame.Get(e.Field)))
                    && r.Corroboration.All(e => seen.Contains(e.Field) && e.Matches(frame.Get(e.Field)));
                lock (gate) return panel.HasCurrentVisuals(r.Lights.Concat(r.Tracks)) && Matches(latest) && Matches(lastInTime);
            }
            while (true)
            {
                cancel.ThrowIfCancellationRequested(); EnsureSession();
                if (clock.Now >= deadline || waitLimit.IsCancellationRequested) break;
                try
                {
                    await ReleaseSecuredAsync(waitLimit.Token);
                    if (clock.Now >= deadline || waitLimit.IsCancellationRequested) break;
                    if (row.Routes.All(Complete)) break;
                    await clock.DelayAsync(waitLimit.Token);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested && waitLimit.IsCancellationRequested) { break; }
            }
            waitingForData = false;
            var qualified = row.Routes.Where(Complete).ToArray();
            foreach (var route in row.Routes.Except(qualified)) Record(route, "NG", "15秒タイムアウト：対象進路のデータ変化を確認できない");
            var after = await panel.CaptureAsync(qualified.SelectMany(r => r.Lights.Concat(r.Tracks)).Distinct(), cancel);
            EnsureSession();
            foreach (var route in qualified)
            {
                if (!Complete(route)) { Record(route, "NG", "対象データが期待状態から変化：判定を中断"); continue; }
                if (route.Lights.Concat(route.Tracks).Any(v => !after.ContainsKey(v))) { Record(route, "NG", "対象SVG部品の描画を確認できない"); continue; }
                bool lamp = route.Lights.Any(Changed) && (route.RequiredLights.Count == 0 || route.RequiredLights.Any(Changed));
                bool track = route.Tracks.Any(Changed);
                if (!lamp || !track) { Record(route, "NG", "SVG差分異常：当該進路の表示灯と軌道回路の両方に変化が必要", lamp, track); continue; }
                Progress?.Invoke($"行 {row.SourceRow} / {route.Name}：通常盤を確認して目視OK / NG");
                using var judgmentCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                var judgment = judge(row with { Routes = new[] { route } }, judgmentCancel.Token);
                try
                {
                    while (!judgment.IsCompleted)
                    {
                        EnsureSession();
                        if (!Complete(route)) break;
                        await ReleaseSecuredAsync(cancel); await clock.DelayAsync(cancel);
                    }
                    EnsureSession();
                    if (!Complete(route)) { Record(route, "NG", "対象データが期待状態から変化：目視判定を中断", lamp, track); continue; }
                    var decision = await judgment;
                    EnsureSession();
                    if (!Complete(route)) { Record(route, "NG", "対象データが期待状態から変化：目視判定を中断", lamp, track); continue; }
                    Record(route, decision.Ok ? "OK" : "NG", decision.Ok ? "データ変化・灯/軌道SVG差分・目視OK" : "目視NG：" + decision.Reason, lamp, track, decision.Ok);
                }
                finally { judgmentCancel.Cancel(); }
            }
            bool Changed(TrialVisual key) => before.TryGetValue(key, out var a) && after.TryGetValue(key, out var b) && a != b;
        }
        catch (OperationCanceledException) { reason = cancel.IsCancellationRequested ? "中止" : waitingForData ? "15秒タイムアウト：対象進路のデータ変化を確認できない" : "操作時間上限：送信結果不明"; outcome = cancel.IsCancellationRequested ? "中止" : "NG"; }
        catch (TrialFailure e) { reason = e.Message; }
        catch (Exception) { reason = "試験処理エラー：結果不明"; }
        finally { panel.Received -= Observe; }

        bool restored = owned.Count == 0;
        if (owned.Count > 0)
        {
            Progress?.Invoke($"行 {row.SourceRow}：試験で操作した設備を復旧");
            using var recoveryLimit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                EnsureSession();
                foreach (var button in pressed.ToArray())
                {
                    if (panel.Current.Get("PhysicalButtons", button, "IsRaised") != "0"
                        && !await panel.ButtonAsync(button, false, recoveryLimit.Token)) throw new TrialFailure("着点解除失敗");
                }
                long recoverySequence = panel.Current.Sequence;
                bool recoverySent = false;
                foreach (var route in owned.AsEnumerable().Reverse())
                {
                    // An uncertain send can be confirmed as already neutral by a new frame.
                    if (panel.Current.Sequence > initial.Sequence && IsRestored(route, panel.Current)) continue;
                    recoverySent = true;
                    if (!await panel.OperateAsync(route, true, recoveryLimit.Token)) throw new TrialFailure("復旧操作失敗");
                }
                var limit = clock.Now + TimeSpan.FromSeconds(10);
                while (true)
                {
                    EnsureSession();
                    var frame = panel.Current;
                    if (frame.Sequence > (recoverySent ? recoverySequence : initial.Sequence) && owned.All(r => IsRestored(r, frame))) { restored = true; break; }
                    if (clock.Now >= limit) break;
                    await clock.DelayAsync(recoveryLimit.Token);
                }
            }
            catch (Exception) { restored = false; }
        }
        if (!restored) { outcome = "NG"; reason += " / 復旧未確認：停止"; }
        return (row.Routes.Select((r, i) => !restored
            ? new TrialResult(row.SourceRow, row.Number, Position(r, i), r.Name, "NG", (decisions.GetValueOrDefault(r)?.Reason ?? reason) + " / 復旧未確認：停止")
            : decisions.TryGetValue(r, out var decision) ? decision
            : owned.Count > 0 && !owned.Any(o => o.OperationRoute == r.OperationRoute)
            ? new TrialResult(row.SourceRow, row.Number, Position(r, i), r.Name, "未実行", "同一行の部分失敗により未指定 / " + reason)
            : new TrialResult(row.SourceRow, row.Number, Position(r, i), r.Name, outcome, reason, lightChanged, trackChanged, visualOk)).ToArray(), restored);

        void Record(TrialRoute r, string result, string detail, bool? lamps = null, bool? tracks = null, bool? visual = null)
            => decisions[r] = new(row.SourceRow, row.Number, Position(r, row.Routes.ToList().IndexOf(r)), r.Name, result, detail, lamps, tracks, visual);

        bool IsRestored(TrialRoute r, TrialFrame frame) => frame.Get("PhysicalLevers", r.Lever, "State") == "1"
            && frame.Get("Routes", r.OperationRoute, "IsRouteSecured") == "0"
            && (r.Destination == null || frame.Get("PhysicalButtons", r.Destination, "IsRaised") == "0")
            // Returning levers does not command switches back to their previous position.
            && row.Routes.Where(x => x.OperationRoute == r.OperationRoute).SelectMany(x => x.RestoreStates).All(s => frame.Get(s.Key) == s.Value)
            && r.Evidence.Where(e => e.Field.Collection == "TrackCircuits" && e.Field.Property == "Lock")
                .All(e => frame.Get(e.Field) == initial.Get(e.Field));

        void EnsureSession()
        {
            var current = panel.Current;
            bool invalid; lock (gate) invalid = invalidSession;
            if (!panel.CanOperate || invalid || current.Epoch != initial.Epoch || !current.Connected || !current.Fresh || !current.CableClear)
                throw new TrialFailure("断芯・切断・再接続・必要データ欠落：試験中断");
        }
        async Task ReleaseSecuredAsync(CancellationToken token)
        {
            foreach (var route in owned)
            {
                if (route.Destination == null || !pressed.Contains(route.Destination)) continue;
                bool ready; lock (gate) ready = secured.Contains(route.Name);
                if (!ready) continue; // The initial scheduled value can still be 0 after the press response.
                var buttonState = panel.Current.Get("PhysicalButtons", route.Destination, "IsRaised");
                if (buttonState == "0") { pressed.Remove(route.Destination); continue; }
                if (buttonState != "1") throw new TrialFailure("着点の受信状態が不明");
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                if (!await panel.ButtonAsync(route.Destination, false, limit.Token)) throw new TrialFailure("着点圧下解除失敗");
                pressed.Remove(route.Destination);
            }
        }
    }

    private string? Validate(TrialRow row, TrialFrame frame)
    {
        if (!frame.Connected || !frame.Fresh || !frame.CableClear || frame.Sequence <= 0) return "断芯または現接続で必要データ未受信";
        if (row.Routes.Count is < 1 or > 3) return "進路数は1～3件が必要";
        if (row.Routes.Select(r => r.Name).Distinct().Count() != row.Routes.Count
            || row.Routes.GroupBy(r => r.Lever).Any(g => g.Select(r => r.OperationRoute).Distinct().Count() > 1)
            || row.Routes.Where(r => r.Destination != null).GroupBy(r => r.Destination).Any(g => g.Select(r => r.OperationRoute).Distinct().Count() > 1))
            return "行内の操作設備共有：一意の対応根拠が必要";
        var evidence = row.Routes.SelectMany(r => r.Evidence).ToArray();
        if (evidence.Select(e => e.Field).Distinct().Count() != evidence.Length) return "進路間の観測設備共有：個別の対応根拠が必要";
        foreach (var point in row.ControlledPoints)
            if (frame.Get("Points", point, "State") is not ("0" or "1")) return "制御転てつ器が未受信または転換中";
        foreach (var r in row.Routes)
        {
            if (string.IsNullOrWhiteSpace(r.MappingEvidence) || r.Evidence.Count == 0 || r.Lights.Count == 0 || r.Tracks.Count == 0)
                return "対象設備と受信項目・SVG部品の対応根拠なし";
            if (r.Lights.Any(v => v.Part is not ("OtherLight" or "AcrylicLight")) || r.Tracks.Any(v => v.Part != "TrackLight")
                || r.Lights.Concat(r.Tracks).Any(v => v.Layer.EndsWith("_CABLE-FAILURE", StringComparison.Ordinal))) return "SVG分類または対象部品が不正";
            if (r.Direction is not (0 or 2) || frame.Get("Routes", r.OperationRoute, "LeverName") != r.Lever
                || frame.Get("Routes", r.OperationRoute, "LeverState") != r.Direction.ToString()
                || frame.Get("Routes", r.OperationRoute, "DestinationButtonName") != (r.Destination ?? "")) return "進路名と正式な操作設備の対応が不一致";
            if (frame.Get("Routes", r.OperationRoute, "IsRouteSecured") != "0" || frame.Get("PhysicalLevers", r.Lever, "State") != "1"
                || (r.Destination != null && frame.Get("PhysicalButtons", r.Destination, "IsRaised") != "0")) return "初期条件不成立：既確保・操作済み・設備未受信";
            if (r.RequiredStates.Any(s => frame.Get(s.Key) == null)) return "完了条件の設備データ未受信";
            if (r.RequiredStates.Keys.Any(k => k.Collection == "Points" && k.Property == "State" && frame.Get(k) is not ("0" or "1")))
                return "確認対象転てつ器が未受信または転換中";
            if (r.RestoreStates.Any(s => frame.Get(s.Key) != s.Value)) return "操作群の初期停止・解錠条件が不成立";
            foreach (var e in r.Evidence.Concat(r.Corroboration))
                if (e.Before == e.After || frame.Get(e.Field) != e.Before || e.Field.Collection is not ("TrackCircuits" or "Points" or "Lamps" or "Signals"))
                    return "観測対象の初期値・許容遷移が不正または未受信";
            var error = panel.Validate(r); if (error != null) return error;
        }
        return null;
    }
    private static int Position(TrialRoute route, int fallback) => route.SourcePosition >= 0 ? route.SourcePosition : fallback;
    private sealed class TrialFailure(string message) : Exception(message);
}
