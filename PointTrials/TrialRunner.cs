#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>試験表を行順に実行し、進路名順に結果を返す。操作した設備は行ごとに復旧する。</summary>
public sealed class TrialRunner
{
    private static readonly TimeSpan ResponseLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan OperationLimit = TimeSpan.FromSeconds(10);
    private readonly ITrialPanel panel;
    private readonly ITrialClock clock;
    private bool running;

    public event Action<string>? Progress;

    public TrialRunner(ITrialPanel panel, ITrialClock? clock = null)
    {
        this.panel = panel;
        this.clock = clock ?? new TrialClock();
    }

    /// <summary>指定駅の試験行を実行し、進路の初回のみ行の判定を反映する。</summary>
    public async Task<IReadOnlyList<TrialResult>> RunAsync(IPointTrialSource source, string station,
        Func<TrialRow, CancellationToken, Task<TrialVisualDecision>> judge, CancellationToken cancel)
    {
        if (running) throw new InvalidOperationException("試験は実行中です");
        running = true;
        try
        {
            var rows = (await source.ReadAsync(cancel)).Where(r => r.Station == station).ToArray();
            bool hasOperations = rows.Any(r => r.Routes.Count > 0 && r.Skipped.Count == 0);
            if (hasOperations && !panel.CanOperate) throw new InvalidOperationException("接続を確認してください");
            using var session = hasOperations
                ? panel.TryBeginTrial(station, rows.Where(r => r.Skipped.Count == 0).SelectMany(r => r.Routes).ToArray())
                    ?? throw new InvalidOperationException("他の操作・試験が実行中です")
                : null;

            var results = new List<TrialResult>();
            var firstRows = new Dictionary<string, int>(StringComparer.Ordinal);
            bool stopped = false;
            foreach (var row in rows)
            {
                var targets = row.Routes.Select((route, index) => (route.Name, Position: route.SourcePosition < 0 ? index : route.SourcePosition))
                    .Concat(row.Skipped.Select(skip => (Name: skip.Route, skip.Position))).OrderBy(target => target.Position)
                    .Select(target => (target.Name, target.Position, First: firstRows.TryAdd(target.Name, row.SourceRow))).ToArray();
                if (targets.Length == 0) continue;

                var judgment = stopped || cancel.IsCancellationRequested
                    ? new RowJudgment("未実行", "試験中止または設備の復旧未確認")
                    : row.Skipped.Count > 0 ? new("NG", string.Join(" / ", row.Skipped.Select(s => $"{s.Route}：{s.Reason}")))
                    : await RunRowAsync(row, targets.Any(target => target.First), judge, cancel);

                stopped |= !judgment.Restored;
                foreach (var (name, position, first) in targets)
                {
                    RowJudgment result = first ? judgment
                        : judgment.Operated && judgment.Restored ? new("操作のみ", $"初回判定は元行 {firstRows[name]}")
                        : new(judgment.Outcome == "NG" ? "操作NG" : judgment.Outcome, judgment.Reason);
                    results.Add(new TrialResult(row.SourceRow, row.Number, position, name, result.Outcome,
                        result.Reason, result.LightChanged, result.TrackChanged, result.VisualOk)
                        { Station = station, DisplayStation = row.DisplayStation });
                }
            }
            return results.OrderBy(r => r.Route, TrialNumberComparer.Instance).ThenBy(r => r.Number, TrialNumberComparer.Instance)
                .ThenBy(r => r.SourceRow).ThenBy(r => r.Position).ToArray();
        }
        finally { running = false; }
    }

    /// <summary>行内の全進路を設定し、初回の進路を含む場合は自動検査と目視判定を行う。</summary>
    private async Task<RowJudgment> RunRowAsync(TrialRow row, bool inspect,
        Func<TrialRow, CancellationToken, Task<TrialVisualDecision>> judge, CancellationToken cancel)
    {
        var initial = panel.Current;
        var routes = row.Routes.DistinctBy(r => r.Name).ToArray();
        var followers = routes.Where(route => route.CentralSource != null).ToLookup(route => route.CentralSource!);
        var owned = new List<(TrialRoute Route, long Sequence)>();
        var pressed = new Dictionary<string, (TrialRoute Route, long Sequence)>(StringComparer.Ordinal);
        var armed = new Dictionary<string, long>(StringComparer.Ordinal);
        var secured = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        var gate = new object();
        bool connectionChanged = false;
        bool operated = false;
        RowJudgment judgment;

        void Observe(TrialFrame frame)
        {
            lock (gate)
            {
                if (frame.Epoch != initial.Epoch || !frame.Connected)
                {
                    connectionChanged = true;
                    return;
                }
                if (!frame.Fresh) return;
                var receivedAt = clock.Now;
                foreach (var (route, sequence) in armed)
                    if (frame.Sequence > sequence && IsSecured(frame, route) == "1") secured.TryAdd(route, receivedAt);
            }
        }

        panel.Received += Observe;
        try
        {
            EnsureConnection();
            if (!initial.Fresh) throw new TrialFailure("定時データの受信を確認できない");

            var before = inspect ? await panel.CaptureAsync(cancel) : null;
            foreach (var route in routes.Where(route => route.CentralSource == null))
            {
                cancel.ThrowIfCancellationRequested();
                EnsureConnection();
                if (panel.Validate(route) is string error) throw new TrialFailure($"{route.Name}：{error}");

                // 着点を共用する進路は、先に扱った進路が扛上してから同じ着点を押し直す。
                if (route.Destination is string shared && pressed.TryGetValue(shared, out var previous))
                {
                    Progress?.Invoke($"行 {row.SourceRow} / {previous.Route.Name}：進路扛上を待機（15秒）");
                    await WaitForRoutesAsync([previous.Route.Name]);
                }

                using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                operation.CancelAfter(OperationLimit);
                await ReleaseSecuredButtonsAsync(operation.Token);
                if (route.Destination is string reused && owned.Any(entry => entry.Route.Destination == reused))
                    await WaitForButtonResetAsync(reused, operation.Token);

                var frame = panel.Current;
                if (!frame.Fresh || IsSecured(frame, route.Name) != "0"
                    || LeverState(frame, route) != "1"
                    || route.Destination is string target && (pressed.ContainsKey(target) || ButtonState(frame, target) != "0"))
                    throw new TrialFailure($"{route.Name}：進路・てこ・着点の初期状態を確認できない");
                foreach (var follower in followers[route.Name])
                    if (IsSecured(frame, follower.Name) != "0")
                        throw new TrialFailure($"{follower.Name}：進路の初期状態を確認できない");

                Progress?.Invoke($"行 {row.SourceRow} / {route.Name}：てこ・着点を操作");
                if (route.Destination == null) Arm(route, frame.Sequence);
                owned.Add((route, frame.Sequence));
                if (!await panel.OperateAsync(route, false, operation.Token))
                    throw new TrialFailure($"{route.Name}：てこ操作に失敗");

                if (route.Destination is string button)
                {
                    long sequence = panel.Current.Sequence;
                    Arm(route, sequence);
                    pressed.Add(button, (route, sequence));
                    if (!await panel.ButtonAsync(button, true, operation.Token))
                        throw new TrialFailure($"{route.Name}：着点操作に失敗");
                }
            }

            // 操作応答より先に届いた扛上も保持し、最後の着点操作から15秒間待つ。
            var responseDeadline = clock.Now + ResponseLimit;
            Progress?.Invoke($"行 {row.SourceRow}：進路扛上を待機（15秒）");
            await WaitForRoutesAsync(routes.Select(route => route.Name).ToArray(), responseDeadline);
            operated = true;

            judgment = before == null ? new("操作のみ", "操作完了") : await InspectAsync(before, responseDeadline);
        }
        catch (TrialFailure e) { judgment = new("NG", e.Message); }
        catch (OperationCanceledException)
        {
            judgment = cancel.IsCancellationRequested ? new("中止", "試験を中止") : new("NG", "操作の応答が時間内に届かなかった");
        }
        catch (Exception e)
        {
            judgment = new("NG", $"試験処理エラー：{e.GetType().Name}");
        }
        finally { panel.Received -= Observe; }

        judgment = judgment with { Operated = operated };
        if (owned.Count == 0) return judgment;
        Progress?.Invoke($"行 {row.SourceRow}：操作した設備を復旧");
        return await RestoreAsync()
            ? judgment
            : judgment with { Outcome = "NG", Reason = judgment.Reason + " / 設備の復旧未確認", Restored = false };

        /// <summary>表示灯と軌道回路が消灯から点灯に変わったことを確認する。</summary>
        async Task<RowJudgment> InspectAsync(IReadOnlyDictionary<TrialVisual, string> before, TimeSpan deadline)
        {
            bool lamp = false, track = false;
            var previous = before;
            // 扛上・信号現示・軌道表示は別々に届くため、操作後の同じ期限内で変化を保持する。
            while (clock.Now < deadline)
            {
                cancel.ThrowIfCancellationRequested();
                EnsureConnection();
                var after = await panel.CaptureAsync(cancel);
                EnsureConnection();
                if (clock.Now >= deadline) break;
                foreach (var (part, state) in after)
                {
                    if (state == "0" || !previous.TryGetValue(part, out var old) || old != "0") continue;
                    lamp |= part.Part is "OtherLight" or "AcrylicLight";
                    track |= part.Part == "TrackLight";
                }
                previous = after;
                if (lamp && track) break;
                await clock.DelayAsync(cancel);
            }
            if (!lamp || !track)
            {
                string missing = !lamp && !track ? "表示灯・軌道回路の点灯"
                    : !lamp ? "表示灯の点灯" : "軌道回路の点灯";
                return new("NG", $"{missing}を確認できない", lamp, track);
            }

            using var releaseLimit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            releaseLimit.CancelAfter(OperationLimit);
            await ReleaseSecuredButtonsAsync(releaseLimit.Token);

            Progress?.Invoke($"行 {row.SourceRow}：信号盤を目視確認");
            var decision = await judge(row, cancel);
            EnsureConnection();
            var reason = decision.Ok ? "目視OK" : string.IsNullOrWhiteSpace(decision.Reason) ? "目視NG" : $"目視NG：{decision.Reason}";
            return new(decision.Ok ? "OK" : "NG", reason, lamp, track, decision.Ok);
        }

        void Arm(TrialRoute route, long sequence)
        {
            lock (gate)
            {
                armed[route.Name] = sequence;
                // 総括先は送り元の操作で扛上するため、両方の受信を待つ。
                foreach (var follower in followers[route.Name]) armed[follower.Name] = sequence;
            }
        }

        void EnsureConnection()
        {
            lock (gate)
                if (connectionChanged || !panel.CanOperate) throw new TrialFailure("接続が切り替わったか切断された");
        }

        async Task WaitForRoutesAsync(IReadOnlyList<string> names, TimeSpan? responseDeadline = null)
        {
            var deadline = responseDeadline ?? clock.Now + ResponseLimit;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                EnsureConnection();
                string[] pending;
                lock (gate)
                    pending = names.Where(name => !secured.TryGetValue(name, out var receivedAt) || receivedAt >= deadline).ToArray();
                if (pending.Length == 0) return;
                if (clock.Now >= deadline)
                    throw new TrialFailure($"15秒タイムアウト：{string.Join("・", pending)} の扛上を確認できない");
                await clock.DelayAsync(cancel);
            }
        }

        async Task WaitForButtonResetAsync(string button, CancellationToken token)
        {
            var deadline = clock.Now + OperationLimit;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnsureConnection();
                var current = panel.Current;
                if (current.Fresh && ButtonState(current, button) == "0") return;
                if (clock.Now >= deadline) throw new TrialFailure($"{button}：着点の復帰を確認できない");
                await clock.DelayAsync(token);
            }
        }

        async Task ReleaseSecuredButtonsAsync(CancellationToken token)
        {
            foreach (var (button, (route, pressSequence)) in pressed)
            {
                lock (gate)
                    if (!secured.ContainsKey(route.Name)) continue;
                var current = panel.Current;
                if (!current.Fresh || current.Sequence <= pressSequence) continue;
                if (ButtonState(current, button) != "0" && !await panel.ButtonAsync(button, false, token))
                    throw new TrialFailure($"{route.Name}：着点解除に失敗");
                pressed.Remove(button);
            }
        }

        async Task<bool> RestoreAsync()
        {
            using var limit = new CancellationTokenSource(OperationLimit);
            try
            {
                EnsureConnection();
                var frame = panel.Current;
                if (frame.Epoch != initial.Epoch) return false;

                long confirmationSequence = initial.Sequence;
                foreach (var (button, (_, pressSequence)) in pressed)
                {
                    EnsureConnection();
                    frame = panel.Current;
                    if (frame.Epoch != initial.Epoch) return false;
                    if (frame.Sequence > pressSequence && ButtonState(frame, button) == "0") continue;
                    confirmationSequence = Math.Max(confirmationSequence, frame.Sequence);
                    await panel.ButtonAsync(button, false, limit.Token);
                }
                foreach (var (route, operationSequence) in owned.AsEnumerable().Reverse())
                {
                    EnsureConnection();
                    frame = panel.Current;
                    if (frame.Epoch != initial.Epoch) return false;
                    if (frame.Sequence > operationSequence && IsRestored(route, frame)) continue;
                    confirmationSequence = Math.Max(confirmationSequence, frame.Sequence);
                    await panel.OperateAsync(route, true, limit.Token);
                }

                var restoreDeadline = clock.Now + OperationLimit;
                while (true)
                {
                    EnsureConnection();
                    frame = panel.Current;
                    if (frame.Epoch != initial.Epoch) return false;
                    if (frame.Fresh && frame.Sequence > confirmationSequence && owned.All(operation =>
                        IsRestored(operation.Route, frame) && followers[operation.Route.Name].All(route => IsSecured(frame, route.Name) == "0"))) return true;
                    if (clock.Now >= restoreDeadline) return false;
                    await clock.DelayAsync(limit.Token);
                }
            }
            catch (Exception) { return false; }
        }
    }

    private static string? IsSecured(TrialFrame frame, string route) => frame.Get("Routes", route, "IsRouteSecured");
    private static string? LeverState(TrialFrame frame, TrialRoute route) => frame.Get("PhysicalLevers", route.Lever, "State");
    private static string? ButtonState(TrialFrame frame, string button) => frame.Get("PhysicalButtons", button, "IsRaised");
    private static bool IsRestored(TrialRoute route, TrialFrame frame) => LeverState(frame, route) == "1"
        && IsSecured(frame, route.Name) == "0"
        && (route.Destination == null || ButtonState(frame, route.Destination) == "0");

    private sealed record RowJudgment(string Outcome, string Reason, bool? LightChanged = null,
        bool? TrackChanged = null, bool? VisualOk = null, bool Restored = true, bool Operated = false);

    private sealed class TrialFailure(string message) : Exception(message);
}
