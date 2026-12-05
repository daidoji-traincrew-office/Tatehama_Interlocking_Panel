#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>定時配信から進路・操作設備の状態を読み取る。</summary>
public static class TrialFrameReader
{
    /// <summary>欠落した値と同名の設備は対応付けに使わない。</summary>
    public static TrialFrame Read(ReceiveState state, bool connected, bool cableClear)
    {
        var scheduled = state.CaptureScheduled();
        var values = new Dictionary<TrialField, string>();
        bool valid = true;
        foreach (var collection in new[] { "Routes", "PhysicalLevers", "PhysicalButtons" })
        {
            var array = Property(scheduled.Snapshot.Data, collection);
            if (array.ValueKind == JsonValueKind.Undefined) continue;
            if (array.ValueKind != JsonValueKind.Array) { valid = false; continue; }

            var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var duplicates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in array.EnumerateArray())
            {
                string nameKey = collection == "Routes" ? "RouteName" : "Name";
                var name = Property(item, nameKey);
                if (name.ValueKind != JsonValueKind.String) { valid = false; continue; }
                string key = name.GetString()!;
                if (!entries.TryAdd(key, item)) { duplicates.Add(key); valid = false; }
            }
            foreach (var (name, item) in entries)
            {
                if (duplicates.Contains(name)) continue;
                var fields = collection switch
                {
                    "Routes" => new[] { "LeverName", "LeverState", "DestinationButtonName", "IsRouteSecured" },
                    "PhysicalLevers" => new[] { "State" },
                    _ => new[] { "IsRaised" }
                };
                foreach (var field in fields)
                {
                    var property = Property(item, field);
                    if (property.ValueKind == JsonValueKind.String) values[new(collection, name, field)] = property.GetString()!;
                    else if (property.ValueKind == JsonValueKind.Number) values[new(collection, name, field)] = property.GetRawText();
                    else if (property.ValueKind == JsonValueKind.Null && field == "DestinationButtonName") values[new(collection, name, field)] = "";
                }
            }
        }
        return new(scheduled.Epoch, scheduled.Sequence, connected, scheduled.Fresh && valid, cableClear, values);
    }

    /// <summary>配信のプロパティ名を大文字小文字の差を吸収して読み取る。</summary>
    internal static JsonElement Property(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return default;
        foreach (var property in obj.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }
}
