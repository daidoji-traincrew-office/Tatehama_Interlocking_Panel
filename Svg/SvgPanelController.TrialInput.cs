using System;
using System.Linq;

namespace Tatehama_Interlocking_Panel.Svg;

public sealed partial class SvgPanelController
{
    /// <summary>発点・着点の表示方式によらず、試験が使用する設備への入力かを確認する。</summary>
    public bool IsTrialInputBlocked(SvgPart layer, Func<string, string, bool> isBlocked)
    {
        if (legacyButtons.TryGetValue(layer, out var legacy))
            return legacy.SourceName != null && isBlocked("PhysicalLevers", legacy.SourceName)
                || legacy.DestinationName != null && isBlocked("PhysicalButtons", legacy.DestinationName);
        string name = GetEquipmentName(layer);
        return labels[layer].Contains("Lever_Handle") && isBlocked("PhysicalLevers", name)
            || labels[layer].Contains("Button") && !IsIlluminatedLayer(layer) && isBlocked("PhysicalButtons", name);
    }
}
