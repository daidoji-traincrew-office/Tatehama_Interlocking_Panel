using System;
using System.Text.Json;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>既存ハブへ送る操作と、その応答を格納する受信項目。</summary>
public sealed class PanelOperation
{
    /// <summary>既存ハブのメソッド名。</summary>
    public string Method { get; }
    /// <summary>受信ストアの対象配列名。</summary>
    public string Collection { get; }
    /// <summary>操作対象のサーバー名。</summary>
    public string Name { get; }
    /// <summary>既存DTOと同一のJSONペイロード。</summary>
    public JsonElement Payload { get; }

    /// <summary>対象とペイロードを変更不能な値として保持する。</summary>
    private PanelOperation(string method, string collection, string name, object payload)
    {
        Method = method;
        Collection = collection;
        Name = name;
        Payload = JsonSerializer.SerializeToElement(payload);
    }

    /// <summary>Left=0、Center=1、Right=2の物理てこ操作を作成する。</summary>
    public static PanelOperation Lever(string name, int state) => new("SetPhysicalLeverData", "PhysicalLevers", name, new { Name = name, State = state });

    /// <summary>Left=0、Normal=1、Right=2の物理鍵てこ操作を作成する。</summary>
    public static PanelOperation KeyLever(string name, int state, bool inserted) => new("SetPhysicalKeyLeverData", "PhysicalKeyLevers", name, new { Name = name, State = state, IsKeyInserted = inserted });

    /// <summary>点灯式ボタンの押下・解放。ランプの値は送信しない。</summary>
    public static PanelOperation IlluminatedButton(string name, bool pressed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new("SetIlluminatedButtonState", "IlluminatedButtons", name, new { Name = name, IsPressed = pressed });
    }

    /// <summary>Raise=0、Drop=1の着点ボタン操作を、従来と同じローカル操作時刻で作成する。</summary>
    public static PanelOperation Button(string name, bool pressed) => new("SetDestinationButtonState", "PhysicalButtons", name, new { Name = name, IsRaised = pressed ? 1 : 0, OperatedAt = DateTime.Now });
}
