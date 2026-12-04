#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>定時配信だけを読む。欠落・null・設備名重複を推測で埋めない。</summary>
public static class TrialFrameReader
{
    public static TrialFrame Read(ReceiveState state, bool connected, bool cableClear)
    {
        var scheduled = state.CaptureScheduled();
        var values = new Dictionary<TrialField, string>();
        bool valid = true;
        var data = scheduled.Snapshot.Data;
        foreach (var collection in new[] { "Routes", "PhysicalLevers", "PhysicalButtons", "Points", "TrackCircuits" })
        {
            var array = Property(data, collection);
            if (array.ValueKind == JsonValueKind.Undefined) continue;
            ReadArray(collection, array, collection == "Routes" ? "RouteName" : "Name");
        }
        var lamps = Property(data, "Lamps");
        if (lamps.ValueKind == JsonValueKind.Object)
            foreach (var lamp in lamps.EnumerateObject())
                if (!values.TryAdd(new("Lamps", lamp.Name, "Value"), lamp.Value.GetRawText()) || lamp.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) valid = false;
        ReadArray("Signals", scheduled.Snapshot.Signals, "Name");
        return new(scheduled.Epoch, scheduled.Sequence, connected, scheduled.Fresh && valid, cableClear, values);

        void ReadArray(string collection, JsonElement array, string nameKey)
        {
            if (array.ValueKind != JsonValueKind.Array) { valid = false; return; }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in array.EnumerateArray())
            {
                var name = Property(item, nameKey);
                if (name.ValueKind != JsonValueKind.String || !names.Add(name.GetString()!)) { valid = false; continue; }
                foreach (var property in item.EnumerateObject())
                {
                    string? key = property.Name.ToLowerInvariant() switch {
                        "levername" => "LeverName", "leverstate" => "LeverState", "destinationbuttonname" => "DestinationButtonName",
                        "isroutesecured" => "IsRouteSecured", "state" => "State", "israised" => "IsRaised",
                        "on" => "On", "lock" => "Lock", "phase" => "Phase", _ => null };
                    if (key == null) continue;
                    var value = property.Value;
                    if (value.ValueKind == JsonValueKind.Null && key != "DestinationButtonName") continue;
                    var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ValueKind == JsonValueKind.Null ? "" : value.GetRawText();
                    if (!values.TryAdd(new(collection, name.GetString()!, key), text)) valid = false;
                }
            }
        }
    }
    private static JsonElement Property(JsonElement obj, string name)
    {
        if (obj.ValueKind == JsonValueKind.Object)
            foreach (var p in obj.EnumerateObject()) if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return default;
    }
}
