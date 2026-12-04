#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Tatehama_Interlocking_Panel.PointTrials;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.Svg;

public sealed partial class SvgPanelController
{
    // Square destination press becomes available only after its origin is selected.
    // Preflight checks its binding and received state without requiring a current press action.
    public bool HasTrialDestination(SvgPart layer, string button)
    {
        if (layer == null || !values.TryGetValue("PhysicalButtons/" + button, out var value)
            || Integer(value, "IsRaised") is not (0 or 1)) return false;
        if (legacyButtons.TryGetValue(layer, out var legacy)) return legacy.DestinationName == button;
        return !IsIlluminatedLayer(layer) && labels[layer].Contains("Button") && GetEquipmentName(layer) == button;
    }

    // Read-only catalog built from the same equipment resolution and branch syntax as rendering.
    public TrialCatalog GetTrialCatalog(ReceiveSnapshot snapshot)
    {
        var signalNames = new HashSet<string>(StringComparer.Ordinal);
        var signalLights = new List<TrialSignalLight>();
        var overriddenLights = new HashSet<string>(StringComparer.Ordinal);
        var lampData = Property(snapshot.Data, "Lamps");
        if (lampData.ValueKind == JsonValueKind.Object)
            foreach (var lamp in lampData.EnumerateObject())
                if (lamp.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) overriddenLights.Add(lamp.Name);
        if (snapshot.Signals.ValueKind == JsonValueKind.Array)
            foreach (var signal in snapshot.Signals.EnumerateArray())
                if (Text(signal, "Name") is string signalName) { overriddenLights.Add(signalName); signalNames.Add(signalName); }
        var origins = new List<TrialOrigin>(); var destinations = new List<TrialDestination>();
        var lights = new List<TrialPointLight>(); var tracks = new List<TrialPointTrack>();
        foreach (var layer in document.Layers)
        {
            if (string.IsNullOrEmpty(layer.Label) || document.Layers.Count(l => l.Label == layer.Label) != 1) continue;
            string name = GetEquipmentName(layer);
            var parts = labels[layer];
            if (parts.Contains("Lever_Handle") && values.ContainsKey("PhysicalLevers/" + name))
                foreach (int direction in new[] { 0, 2 })
                    if (document.IsLeverPositionAllowed(layer, direction) && document.IsLeverPositionAllowed(layer, 1))
                        origins.Add(new(layer.Label, name, direction, null));
            if (legacyButtons.TryGetValue(layer, out var legacy))
            {
                if (legacy.SourceName != null && TryRouteButtonShape(layer, out bool split))
                {
                    string? station = LegacyRouteButton.GetOriginStation(name, split);
                    var cancels = document.Layers.Where(l => station != null && GetCancelStation(l) == station).ToArray();
                    if (cancels.Length == 1) origins.Add(new(layer.Label, legacy.SourceName, legacy.SourceDirection, cancels[0].Label));
                }
                if (legacy.DestinationName != null) destinations.Add(new(layer.Label, legacy.DestinationName));
            }
            else if (parts.Contains("Button") && !IsIlluminatedLayer(layer) && values.ContainsKey("PhysicalButtons/" + name))
                destinations.Add(new(layer.Label, name));
            if (signalNames.Contains(name))
                foreach (var part in new[] { "OtherLight", "AcrylicLight" })
                    if (document.GetOperations(layer).Any(p => p.Label == part)) signalLights.Add(new(new(layer.Label, part), name));
            if (!overriddenLights.Contains(name) && TryPointCondition(name, out string point, out int state) && values.ContainsKey("Points/" + point))
                foreach (var part in new[] { "OtherLight", "AcrylicLight" })
                    if (document.GetOperations(layer).Count(p => p.Label == part) > 0)
                        lights.Add(new(new(layer.Label, part), point, state));
            if (!document.GetOperations(layer).Any(p => p.Label == "TrackLight")) continue;
            if (TryTrack(name, out var plainTrack, true))
            {
                if (Text(plainTrack, "Name") is string plainName) tracks.Add(new(new(layer.Label, "TrackLight"), plainName, new Dictionary<string, int>()));
                continue;
            }
            int condition = name.LastIndexOf("_W", StringComparison.Ordinal);
            if (condition < 0 || !TryTrack(name[..condition], out var track, true)) continue;
            var match = trackPointConditions.Match(name[(condition + 1)..]);
            if (!match.Success || Text(track, "Name") is not string trackName) continue;
            var conditions = new Dictionary<string, int>(StringComparer.Ordinal);
            var pointNumbers = match.Groups["point"].Captures; var states = match.Groups["state"].Captures;
            bool valid = true;
            for (int i = 0; i < pointNumbers.Count; i++)
            {
                string key = name[..name.IndexOf('_')] + "_W" + pointNumbers[i].Value.TrimEnd('_');
                if (!values.ContainsKey("Points/" + key) || !conditions.TryAdd(key, states[i].Value == "N" ? 0 : 1)) valid = false;
            }
            if (valid) tracks.Add(new(new(layer.Label, "TrackLight"), trackName, conditions));
        }
        return new(origins, destinations, lights, tracks) { Signals = signalLights };
    }
}
