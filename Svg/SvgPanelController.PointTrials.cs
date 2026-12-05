#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tatehama_Interlocking_Panel.Communication;
using Tatehama_Interlocking_Panel.PointTrials;

namespace Tatehama_Interlocking_Panel.Svg;

public sealed partial class SvgPanelController
{
    /// <summary>発点選択前でも着点ボタンの対応付けと受信状態を確認する。</summary>
    public bool HasTrialDestination(SvgPart layer, string button)
    {
        if (layer == null || !values.TryGetValue("PhysicalButtons/" + button, out var value)
            || Integer(value, "IsRaised") is not (0 or 1)) return false;
        if (legacyButtons.TryGetValue(layer, out var legacy)) return legacy.DestinationName == button;
        return !IsIlluminatedLayer(layer) && labels[layer].Contains("Button") && GetEquipmentName(layer) == button;
    }

    /// <summary>受信反映後の盤面から、表示灯と軌道表示の状態を取得する。</summary>
    public IReadOnlyDictionary<TrialVisual, string> GetTrialObservationStates()
    {
        var result = new Dictionary<TrialVisual, string>();
        for (int index = 0; index < document.Layers.Count; index++)
        {
            var layer = document.Layers[index];
            if (IsCableFailure(GetEquipmentName(layer))) continue;
            var state = document.GetState(layer);
            foreach (var part in document.GetOperations(layer))
            {
                int value = part.Label switch
                {
                    "OtherLight" => state.OtherLight,
                    "AcrylicLight" => state.AcrylicLight,
                    "TrackLight" => state.TrackLight,
                    _ => -1
                };
                if (value >= 0 && IsTrialObservationVisible(part))
                    result.TryAdd(new(index.ToString(CultureInfo.InvariantCulture), part.Label), value.ToString(CultureInfo.InvariantCulture));
            }
        }
        return result;
    }

    /// <summary>実描画があり、親を含めて表示されている観測部品か確認する。</summary>
    private static bool IsTrialObservationVisible(SvgPart part)
    {
        if (part.Drawing == null || part.Drawing.Bounds.IsEmpty || part.Drawing.Bounds.Width <= 0 || part.Drawing.Bounds.Height <= 0) return false;
        for (var current = part; current != null; current = current.Parent)
            if (!current.Visible || current.InitialOpacity <= 0) return false;
        return true;
    }

    /// <summary>描画と同じ設備名解決で発点と着点の操作対象を列挙する。</summary>
    public TrialCatalog GetTrialCatalog()
    {
        var origins = new List<TrialOrigin>(); var destinations = new List<TrialDestination>();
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
        }
        return new(origins, destinations);
    }
}
