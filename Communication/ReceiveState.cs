#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Tatehama_Interlocking_Panel.Communication;

/// <summary>受信したJSONを通信契約のまま保持するスナップショット。</summary>
public sealed record ReceiveSnapshot(JsonElement Data, JsonElement Signals, long DataCount, long SignalCount);

/// <summary>設備データの部分更新と信号データの全置換を同期して管理する。</summary>
public sealed class ReceiveState
{
    private readonly object _sync = new();
    private readonly Dictionary<string, JsonElement> _properties = new(StringComparer.OrdinalIgnoreCase);
    private JsonElement _signals = JsonSerializer.SerializeToElement(Array.Empty<object>());
    private long _dataCount;
    private long _signalCount;

    /// <summary>通信スレッドから受信後に通知する。</summary>
    public event Action<ReceiveSnapshot>? Changed;

    /// <summary>現在の独立したJSONスナップショットを取得する。</summary>
    public ReceiveSnapshot Snapshot
    {
        get { lock (_sync) return CreateSnapshot(); }
    }

    /// <summary>接続先の変更時に受信内容と回数をリセットする。</summary>
    public void Clear()
    {
        ReceiveSnapshot snapshot;
        lock (_sync)
        {
            _properties.Clear();
            _signals = JsonSerializer.SerializeToElement(Array.Empty<object>());
            _dataCount = 0;
            _signalCount = 0;
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
    }

    /// <summary>欠落とnullを保持扱いにして、トップレベルの値を更新する。</summary>
    public void AcceptData(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        ReceiveSnapshot snapshot;
        lock (_sync)
        {
            foreach (var property in payload.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Null)
                    _properties[property.Name] = property.Value.Clone();
            }
            _dataCount++;
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
    }

    /// <summary>信号一覧を配列単位で置換する。トップレベルnullは無視する。</summary>
    public void AcceptSignals(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Array) return;
        ReceiveSnapshot snapshot;
        lock (_sync)
        {
            _signals = payload.Clone();
            _signalCount++;
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
    }

    /// <summary>ロックを取得した呼び出し元へ不変の値を返す。</summary>
    private ReceiveSnapshot CreateSnapshot() => new(JsonSerializer.SerializeToElement(_properties), _signals, _dataCount, _signalCount);
}
