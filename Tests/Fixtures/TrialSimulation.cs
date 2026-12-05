#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>外部データに依存しない架空設備の試験順序。</summary>
public sealed class SyntheticTrialSource : IPointTrialSource
{
    public const string Station = "TH999";
    /// <summary>架空進路の操作設備を返す。</summary>
    public static TrialRoute Route(int n, bool buttons = false) => new(
        $"TH999_{n}R", $"TH999_{n}", 2, $"TH999_{n}P", buttons ? $"TH999_{n}R" : $"TH999_{n}", buttons ? "TH999_CANCEL" : null);
    public Task<IReadOnlyList<TrialRow>> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<TrialRow>>(new[] {
            new TrialRow(1, Station, "1", new[] { Route(1), Route(2, true) }),
            new TrialRow(2, Station, "1", new[] { Route(1) }) });
    }
}

/// <summary>受信設備と操作応答をメモリ上で再現する。</summary>
public sealed class TrialSimulation
{
    private readonly TrialRoute[] routes = { SyntheticTrialSource.Route(1), SyntheticTrialSource.Route(2, true) };
    private readonly Dictionary<TrialField, string> values = new();
    private long sequence;
    private string PointName(TrialRoute route) => "TH999_W" + (20 + Array.IndexOf(routes, route) + 1);
    /// <summary>合成試験の軌道設備名を返す。</summary>
    private string TrackName(TrialRoute route) => "TH999_" + (Array.IndexOf(routes, route) + 1) + "T";
    /// <summary>合成試験の表示灯設備名を返す。</summary>
    private string LampName(TrialRoute route) => "TH999_DEMO" + (Array.IndexOf(routes, route) + 1);
    public TrialFrame Current { get; private set; }
    public event Action<TrialFrame>? Received;
    public ReceiveSnapshot Snapshot { get; private set; } = new(default, default, 0, 0);
    public TrialSimulation()
    {
        foreach (var r in routes)
        {
            Set("Routes", r.Name, "LeverName", r.Lever); Set("Routes", r.Name, "LeverState", r.Direction.ToString());
            Set("Routes", r.Name, "DestinationButtonName", r.Destination!); Set("Routes", r.Name, "IsRouteSecured", "0");
            Set("Points", PointName(r), "State", "0");
            Set("PhysicalLevers", r.Lever, "State", "1"); Set("PhysicalButtons", r.Destination!, "IsRaised", "0");
            Set("TrackCircuits", TrackName(r), "Lock", "false"); Set("Lamps", LampName(r), "Value", "false");
        }
        Current = new(1, 0, true, true, true, new Dictionary<TrialField, string>(values));
        Publish();
    }
    private void Set(string collection, string name, string property, string value) => values[new(collection, name, property)] = value;
    private string Get(string collection, string name, string property) => values[new(collection, name, property)];
    public void Publish()
    {
        sequence++;
        Snapshot = new(JsonSerializer.SerializeToElement(new {
            Routes = routes.Select(r => new { RouteName = r.Name, LeverName = r.Lever, LeverState = r.Direction,
                DestinationButtonName = r.Destination, IsRouteSecured = int.Parse(Get("Routes", r.Name, "IsRouteSecured")) }),
            PhysicalLevers = routes.Select(r => new { Name = r.Lever, State = int.Parse(Get("PhysicalLevers", r.Lever, "State")) }),
            PhysicalButtons = routes.Select(r => new { Name = r.Destination, IsRaised = int.Parse(Get("PhysicalButtons", r.Destination!, "IsRaised")) }),
            TrackCircuits = routes.Select(r => new { Name = TrackName(r), On = false, Lock = Get("TrackCircuits", TrackName(r), "Lock") == "true" }),
            Lamps = routes.ToDictionary(r => LampName(r), r => Get("Lamps", LampName(r), "Value") == "true"),
            Points = routes.Select(r => new { Name = PointName(r), State = int.Parse(Get("Points", PointName(r), "State")) }), IlluminatedButtons = Array.Empty<object>()
        }), JsonSerializer.SerializeToElement(routes.Select((r, i) => new { Name = "TH999_SIGNAL_" + (i + 1), Phase = Get("Routes", r.Name, "IsRouteSecured") == "1" ? 3 : 1 })), sequence, sequence);
        Current = new(1, sequence, true, true, true, new Dictionary<TrialField, string>(values));
        Received?.Invoke(Current);
    }
    public Task<bool> SendAsync(PanelOperation operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var route = routes.SingleOrDefault(r => operation.Collection == "PhysicalLevers" ? r.Lever == operation.Name : r.Destination == operation.Name);
        if (route == null) return Task.FromResult(false);
        if (operation.Collection == "PhysicalLevers")
        {
            int target = operation.Payload.GetProperty("State").GetInt32();
            if (target != 1 && target != route.Direction) return Task.FromResult(false);
            Set("PhysicalLevers", route.Lever, "State", target.ToString());
            if (target == 1) Effect(route, false);
        }
        else if (operation.Collection == "PhysicalButtons")
        {
            int pressed = operation.Payload.GetProperty("IsRaised").GetInt32();
            Set("PhysicalButtons", route.Destination!, "IsRaised", pressed.ToString());
            if (pressed == 1 && Get("PhysicalLevers", route.Lever, "State") == route.Direction.ToString()) Effect(route, true);
        }
        else return Task.FromResult(false);
        Publish(); // Deliberately before the response: exercises early notification handling.
        return Task.FromResult(true);
    }
    public void ResetPoints()
    {
        foreach (var route in routes) Set("Points", PointName(route), "State", "0");
        Publish();
    }
    private void Effect(TrialRoute route, bool secured)
    {
        if (secured) Set("Points", PointName(route), "State", "1");
        Set("Routes", route.Name, "IsRouteSecured", secured ? "1" : "0");
        Set("TrackCircuits", TrackName(route), "Lock", secured ? "true" : "false");
        Set("Lamps", LampName(route), "Value", secured ? "true" : "false");
    }
}
