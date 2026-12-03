#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>仮のボタン式てこ。既存設備の受信値だけで灯と次の操作を決める。</summary>
public sealed record LegacyRouteButtonState(bool SourceLit, bool DestinationLit, PanelOperation? Press, PanelOperation? Release, PanelOperation? Cancel = null)
{
    public string? SourceName { get; init; }
    public int SourceDirection { get; init; }
    public string? DestinationName { get; init; }
    public bool DestinationPressed { get; init; }
    public IReadOnlyList<string> ActiveDestinations { get; init; } = Array.Empty<string>();
}

public static class LegacyRouteButton
{
    private static readonly Regex NamePattern = new(@"\A(?<station>TH[0-9]+)_(?:(?<route>[0-9]+[LR])(?:_(?<destination>[^_]+P))?|(?<destination>[^_]+P))\z", RegexOptions.CultureInvariant);
    private sealed record Route(string Lever, int Direction, string? Destination, int? Secured);

    /// <summary>発点を持つ仮ボタンの駅を返す。受信前でも取消待ちを一回で解除するために使う。</summary>
    public static string? GetOriginStation(string name, bool split)
    {
        var match = NamePattern.Match(name);
        return match.Success && match.Groups["route"].Length > 0
            && split == (match.Groups["destination"].Length > 0) ? match.Groups["station"].Value : null;
    }

    public static bool TryGetOrigin(string name, bool split, out string? lever, out int direction)
    {
        lever = null;
        direction = 1;
        var match = NamePattern.Match(name);
        if (GetOriginStation(name, split) is not string station) return false;
        string route = match.Groups["route"].Value;
        lever = station + "_" + route[..^1];
        direction = route.EndsWith("L", StringComparison.Ordinal) ? 0 : 2;
        return true;
    }

    /// <summary>単灯は発点か着点、分割灯は上が発点・下が着点。欠落や不明状態は操作可能にしない。</summary>
    public static bool TryRead(ReceiveSnapshot snapshot, string name, bool split, out LegacyRouteButtonState? result, IReadOnlyCollection<(string Name, bool Split)>? panelButtons = null, Func<string, int, bool>? useSquareOrigin = null)
    {
        result = null;
        var match = NamePattern.Match(name);
        if (!match.Success) return false;
        string station = match.Groups["station"].Value;
        string route = match.Groups["route"].Value;
        string destination = match.Groups["destination"].Value;
        if (split != (route.Length > 0 && destination.Length > 0)) return false;
        string? sourceName = route.Length == 0 ? null : station + "_" + route[..^1];
        int sourceDirection = route.EndsWith("L", StringComparison.Ordinal) ? 0 : 2;
        string? destinationName = destination.Length == 0 ? null : station + "_" + destination;
        var data = snapshot.Data;
        var array = Property(data, "Routes");
        if (array.ValueKind != JsonValueKind.Array) return false;
        var routes = new List<Route>();
        foreach (var item in array.EnumerateArray())
        {
            string? lever = Text(item, "LeverName");
            int? direction = Integer(item, "LeverState");
            string? dest = Text(item, "DestinationButtonName");
            int? secured = Integer(item, "IsRouteSecured");
            if (lever == null || direction is not (0 or 2) || secured is not (null or 0 or 1)) return false;
            routes.Add(new Route(lever, direction.Value, dest, secured));
        }
        if (panelButtons != null)
        {
            var panelOrigins = new HashSet<(string Lever, int Direction)>();
            var panelDestinations = new HashSet<string>(StringComparer.Ordinal);
            foreach (var button in panelButtons)
            {
                var buttonMatch = NamePattern.Match(button.Name);
                if (!buttonMatch.Success) continue;
                string buttonStation = buttonMatch.Groups["station"].Value;
                string buttonRoute = buttonMatch.Groups["route"].Value;
                string buttonDestination = buttonMatch.Groups["destination"].Value;
                if (button.Split != (buttonRoute.Length > 0 && buttonDestination.Length > 0)) continue;
                if (buttonRoute.Length > 0)
                    panelOrigins.Add((buttonStation + "_" + buttonRoute[..^1], buttonRoute.EndsWith("L", StringComparison.Ordinal) ? 0 : 2));
                if (buttonDestination.Length > 0) panelDestinations.Add(buttonStation + "_" + buttonDestination);
            }
            // 発点と着点がともに盤上の角ボタンに対応する進路だけを扱い、従来方式と跨いで組にしない。
            routes.RemoveAll(r => !panelOrigins.Contains((r.Lever, r.Direction)) || r.Destination == null || !panelDestinations.Contains(r.Destination));
        }
        if (useSquareOrigin != null) routes.RemoveAll(r => !useSquareOrigin(r.Lever, r.Direction));
        var origins = routes.Where(r => (sourceName != null && r.Lever == sourceName && r.Direction == sourceDirection)
            || (destinationName != null && r.Destination == destinationName)).Select(r => (r.Lever, r.Direction)).ToHashSet();
        var relevant = routes.Where(r => origins.Contains((r.Lever, r.Direction))).ToArray();
        if (relevant.Length == 0 || relevant.Any(r => r.Secured == null)) return false;
        var levers = ReadStates(data, "PhysicalLevers", "State", 2);
        var buttons = ReadStates(data, "PhysicalButtons", "IsRaised", 1);
        if (levers == null || buttons == null) return false;
        if (sourceName != null && !levers.ContainsKey(sourceName)) return false;
        if (destinationName != null && !buttons.ContainsKey(destinationName)) return false;
        // 着点候補の発点情報が欠けた場合、他の発点を推測して選ばない。
        if (relevant.Any(r => !levers.ContainsKey(r.Lever))) return false;
        bool hasSourceRoute = sourceName != null && routes.Any(r => r.Lever == sourceName && r.Direction == sourceDirection);
        bool sourceLit = hasSourceRoute && levers[sourceName!] == sourceDirection;
        bool destinationLit = destinationName != null && routes.Any(r => r.Destination == destinationName && r.Secured == 1);
        PanelOperation? press = null;
        PanelOperation? release = null;
        if (!sourceLit && !destinationLit)
        {
            var candidates = destinationName == null ? Array.Empty<Route>() : routes
                .Where(r => r.Destination == destinationName && levers.GetValueOrDefault(r.Lever, -1) == r.Direction
                    && !routes.Any(other => other.Lever == r.Lever && other.Direction == r.Direction && other.Secured == 1))
                .DistinctBy(r => (r.Lever, r.Direction)).ToArray();
            if (candidates.Length == 1)
            {
                press = PanelOperation.Button(destinationName!, true);
                release = PanelOperation.Button(destinationName!, false);
            }
            else if (candidates.Length == 0 && hasSourceRoute)
                press = PanelOperation.Lever(sourceName!, sourceDirection);
            // 複数の未確定発点に対応するときは、勝手に一つを選ばない。
        }
        result = new(sourceLit, destinationLit, press, release, sourceLit ? PanelOperation.Lever(sourceName!, 1) : null)
        {
            SourceName = sourceName,
            SourceDirection = sourceDirection,
            DestinationName = destinationName,
            DestinationPressed = destinationName != null && buttons[destinationName] == 1,
            // この角ボタンが発点の間だけ、対応する従来着点ボタンの表示・音を角ボタンへ寄せる。
            ActiveDestinations = sourceLit ? routes.Where(r => r.Lever == sourceName && r.Direction == sourceDirection)
                .Select(r => r.Destination).OfType<string>().Distinct().ToArray() : Array.Empty<string>()
        };
        return true;
    }

    private static Dictionary<string, int>? ReadStates(JsonElement data, string collection, string state, int max)
    {
        var array = Property(data, collection);
        if (array.ValueKind != JsonValueKind.Array) return null;
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            string? name = Text(item, "Name");
            int? value = Integer(item, state);
            if (name == null || value == null || value < 0 || value > max || !result.TryAdd(name, value.Value)) return null;
        }
        return result;
    }

    private static JsonElement Property(JsonElement value, string name)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }
    private static string? Text(JsonElement value, string name) => Property(value, name) is var p && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static int? Integer(JsonElement value, string name) => Property(value, name) is var p && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int n) ? n : null;
}
