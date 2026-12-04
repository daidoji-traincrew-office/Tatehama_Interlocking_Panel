#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.PointTrials;

// The source boundary deliberately has no Sheets URL, credentials or network implementation.
public interface IPointTrialSource
{
    Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken cancellationToken);
}
public sealed record TrialRow(int SourceRow, string Station, string Number, IReadOnlyList<TrialRoute> Routes,
    IReadOnlyList<string> ControlledPoints)
{
    public string DisplayStation { get; init; } = "";
    public string? PreflightError { get; init; }
    public IReadOnlyList<TrialSkip> Skipped { get; init; } = Array.Empty<TrialSkip>();
}
public sealed record TrialSkip(string Route, int Position, string Reason, string Outcome = "未実行")
{
    public const string GuidanceOutcome = "Skip";
    public const string GuidanceReason = "誘導進路：未実施・サーバー側対応待ち（OK/NG判定なし）";
}
public sealed record TrialField(string Collection, string Name, string Property);
public sealed record TrialTransition(TrialField Field, string Before, string After)
{
    public const string Proceed = "SignalProceed";
    public bool Matches(string? value) => After == Proceed
        ? Field.Collection == "Signals" && Field.Property == "Phase" && value is "2" or "3" or "4" or "5"
        : value == After;
}
public sealed record TrialVisual(string Layer, string Part, string View = "");
public sealed record TrialRoute(string Name, string Lever, int Direction, string? Destination,
    string OriginLayer, string? CancelLayer, IReadOnlyList<TrialTransition> Evidence,
    IReadOnlyList<TrialVisual> Lights, IReadOnlyList<TrialVisual> Tracks, string MappingEvidence)
{
    public string OperationRoute { get; init; } = Name;
    public string OriginView { get; init; } = "";
    public string DestinationView { get; init; } = "";
    public IReadOnlyList<TrialTransition> Corroboration { get; init; } = Array.Empty<TrialTransition>();
    public IReadOnlyDictionary<TrialField, string> RestoreStates { get; init; } = new Dictionary<TrialField, string>();
    public IReadOnlyList<TrialVisual> RequiredLights { get; init; } = Array.Empty<TrialVisual>();
    public int SourcePosition { get; init; } = -1;
    public string? DestinationLayer { get; init; }
    public IReadOnlyDictionary<TrialField, string> RequiredStates { get; init; } = new Dictionary<TrialField, string>();
}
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
    IDisposable? TryBeginTrial(string station);
    TrialFrame Current { get; }
    event Action<TrialFrame>? Received;
    string? Validate(TrialRoute route);
    bool HasCurrentVisuals(IEnumerable<TrialVisual> parts) => true;
    Task<bool> OperateAsync(TrialRoute route, bool restore, CancellationToken cancellationToken);
    Task<bool> ButtonAsync(string name, bool pressed, CancellationToken cancellationToken);
    // Captures actual rendered parts, not XML or mutable SvgLayerState references.
    Task<IReadOnlyDictionary<TrialVisual, string>> CaptureAsync(IEnumerable<TrialVisual> parts, CancellationToken cancellationToken);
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
