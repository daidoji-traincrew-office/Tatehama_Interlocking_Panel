#nullable enable
using System;
using System.Text.Json;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>サーバー契約と同じ灯室構成。SVG部品の種類とは独立する。</summary>
public enum IlluminatedButtonKind { Single = 0, Split = 1 }

/// <summary>存在しない灯室はnull。未受信を消灯や解放と同一視しない。</summary>
public sealed record IlluminatedButtonState(
    string Name, IlluminatedButtonKind Kind, bool IsPressed,
    bool? IsLit, bool? UpperIsLit, bool? LowerIsLit)
{
    /// <summary>スナップショットから名前で取得する。未受信・不正な形はfalse。</summary>
    public static bool TryRead(ReceiveSnapshot snapshot, string name, out IlluminatedButtonState? state)
    {
        state = null;
        if (!TryProperty(snapshot.Data, "IlluminatedButtons", out var buttons) || buttons.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var button in buttons.EnumerateArray())
        {
            if (!TryProperty(button, "Name", out var itemName) || itemName.ValueKind != JsonValueKind.String || itemName.GetString() != name)
                continue;
            if (!TryProperty(button, "Kind", out var kindValue) || kindValue.ValueKind != JsonValueKind.Number || !kindValue.TryGetInt32(out var kind) ||
                !TryProperty(button, "IsPressed", out var pressed) || !TryBool(pressed, out var isPressed))
                return false;
            if (kind == (int)IlluminatedButtonKind.Single &&
                TryProperty(button, "IsLit", out var single) && TryBool(single, out var isLit) &&
                AbsentLamp(button, "UpperIsLit") && AbsentLamp(button, "LowerIsLit"))
            {
                state = new(name, IlluminatedButtonKind.Single, isPressed, isLit, null, null);
                return true;
            }
            if (kind == (int)IlluminatedButtonKind.Split && AbsentLamp(button, "IsLit") &&
                TryProperty(button, "UpperIsLit", out var upper) && TryBool(upper, out var upperIsLit) &&
                TryProperty(button, "LowerIsLit", out var lower) && TryBool(lower, out var lowerIsLit))
            {
                state = new(name, IlluminatedButtonKind.Split, isPressed, null, upperIsLit, lowerIsLit);
                return true;
            }
            return false;
        }
        return false;
    }

    private static bool AbsentLamp(JsonElement item, string name) =>
        !TryProperty(item, name, out var value) || value.ValueKind == JsonValueKind.Null;

    private static bool TryBool(JsonElement value, out bool result)
    {
        result = value.ValueKind == JsonValueKind.True;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
    }

    private static bool TryProperty(JsonElement item, string name, out JsonElement value)
    {
        if (item.ValueKind == JsonValueKind.Object)
            foreach (var property in item.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        value = default;
        return false;
    }
}
