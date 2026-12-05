#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>試験順序を実行器へ渡す入力元。</summary>
public interface IPointTrialSource
{
    Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken cancellationToken);
}
/// <summary>元の順序と駅を保持する試験行。</summary>
public sealed record TrialRow(int SourceRow, string Station, string Number, IReadOnlyList<TrialRoute> Routes)
{
    public string DisplayStation { get; init; } = "";
    public IReadOnlyList<TrialSkip> Skipped { get; init; } = Array.Empty<TrialSkip>();
}
/// <summary>設備対応を解決できなかった元の進路枠。</summary>
public sealed record TrialSkip(string Route, int Position, string Reason);
/// <summary>受信設備のプロパティを識別する。</summary>
public sealed record TrialField(string Collection, string Name, string Property);
/// <summary>盤とレイヤー内の表示部品を識別する。</summary>
public sealed record TrialVisual(string Layer, string Part, string View = "");
/// <summary>受信進路に対応する通常盤の操作設備。</summary>
public sealed record TrialRoute(string Name, string Lever, int Direction, string? Destination,
    string OriginLayer, string? CancelLayer)
{
    /// <summary>てこなし総括でこの進路を設定する、同じ試験行の操作元進路。</summary>
    public string? CentralSource { get; init; }
    public string OriginView { get; init; } = "";
    public string DestinationView { get; init; } = "";
    public int SourcePosition { get; init; } = -1;
    public string? DestinationLayer { get; init; }
}
/// <summary>接続と設備状態を同じ受信時点で保持する。</summary>
public sealed record TrialFrame(long Epoch, long Sequence, bool Connected, bool Fresh, bool CableClear,
    IReadOnlyDictionary<TrialField, string> Values)
{
    public string? Get(TrialField key) => Values.TryGetValue(key, out var value) ? value : null;
    public string? Get(string collection, string name, string property) => Get(new(collection, name, property));
}
public sealed record TrialResult(int SourceRow, string Number, int Position, string Route,
    string Outcome, string Reason, bool? LightChanged = null, bool? TrackChanged = null, bool? VisualOk = null)
{
    public string Station { get; init; } = "";
    public string DisplayStation { get; init; } = "";
}
public sealed record TrialVisualDecision(bool Ok, string Reason);

/// <summary>通常盤の接続・操作・表示を試験実行器へ渡す境界。</summary>
public interface ITrialPanel
{
    bool CanOperate { get; }
    IDisposable? TryBeginTrial(string station, IReadOnlyList<TrialRoute> routes);
    TrialFrame Current { get; }
    event Action<TrialFrame>? Received;
    string? Validate(TrialRoute route);
    Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken cancellationToken);
    Task<bool> ButtonAsync(string name, bool pressed, CancellationToken cancellationToken);
    /// <summary>現在表示している盤の受信状態から表示灯と軌道表示の状態を取得する。</summary>
    Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(CancellationToken cancellationToken);
}
public interface ITrialClock
{
    TimeSpan Now { get; }
    Task DelayAsync(CancellationToken cancellationToken);
}
public sealed class TrialClock : ITrialClock
{
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    public TimeSpan Now => clock.Elapsed;
    public Task DelayAsync(CancellationToken cancellationToken) => Task.Delay(50, cancellationToken);
}

/// <summary>Pure input logic shared by the actual middle-button handlers and tests.</summary>
public sealed class StationaryMiddleHold
{
    private bool held, fired;
    private double x, y;
    private TimeSpan since;
    public void Begin(double px, double py, TimeSpan now) { held = true; fired = false; x = px; y = py; since = now; }
    public void Move(double px, double py, TimeSpan now)
    {
        if (held && (px != x || py != y)) { x = px; y = py; since = now; }
    }
    public bool Poll(TimeSpan now)
    {
        if (!held || fired || now - since < TimeSpan.FromSeconds(3)) return false;
        fired = true; return true;
    }
    public void End() { held = false; }
}
