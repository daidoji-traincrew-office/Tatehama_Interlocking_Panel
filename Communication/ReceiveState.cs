#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    private long? _lastDataReceiveTimestamp;
    private long? _lastSignalReceiveTimestamp;
    private JsonElement _scheduledData, _scheduledSignals;
    private long _connectionEpoch, _scheduledSequence;
    public long ConnectionEpoch { get { lock (_sync) return _connectionEpoch; } }
    public long ScheduledSequence { get { lock (_sync) return _scheduledSequence; } }
    public bool HasCurrentScheduledData { get { lock (_sync) return _scheduledData.ValueKind == JsonValueKind.Object
        && _scheduledSignals.ValueKind == JsonValueKind.Array && HasRecentScheduledData; } }
    public ReceiveSnapshot ScheduledSnapshot { get { lock (_sync) return new(_scheduledData, _scheduledSignals, _dataCount, _signalCount); } }
    public (long Epoch, long Sequence, bool Fresh, ReceiveSnapshot Snapshot) CaptureScheduled()
    { lock (_sync) return (_connectionEpoch, _scheduledSequence, HasCurrentScheduledData, ScheduledSnapshot); }
    public event Action? ScheduledChanged;
    // Keep ordinary display retention, but never reuse it as trial evidence after reconnect.
    public void BeginConnection()
    {
        lock (_sync) { _connectionEpoch++; _scheduledSequence++; _scheduledData = default; _scheduledSignals = default; }
        ScheduledChanged?.Invoke();
    }

    /// <summary>設備と信号の定時情報がどちらも5秒未満の受信間隔か取得する。</summary>
    public bool HasRecentScheduledData
    {
        get
        {
            lock (_sync)
                return _lastDataReceiveTimestamp is long dataTimestamp
                    && _lastSignalReceiveTimestamp is long signalTimestamp
                    && Stopwatch.GetElapsedTime(dataTimestamp) < TimeSpan.FromSeconds(5)
                    && Stopwatch.GetElapsedTime(signalTimestamp) < TimeSpan.FromSeconds(5);
        }
    }

    /// <summary>接続成立から両系統の初回受信まで5秒の猶予を設ける。</summary>
    public void StartScheduledReceiveMonitoring()
    {
        lock (_sync)
        {
            _lastDataReceiveTimestamp = Stopwatch.GetTimestamp();
            _lastSignalReceiveTimestamp = _lastDataReceiveTimestamp;
        }
    }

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
            _lastDataReceiveTimestamp = null;
            _lastSignalReceiveTimestamp = null;
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
        BeginConnection();
    }

    /// <summary>欠落とnullを保持扱いにして、トップレベルの値を更新する。</summary>
    public void AcceptData(JsonElement payload) => AcceptData(payload, null);
    public void AcceptData(JsonElement payload, long? expectedEpoch)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        ReceiveSnapshot snapshot;
        lock (_sync)
        {
            if (expectedEpoch.HasValue && expectedEpoch.Value != _connectionEpoch) return;
            _scheduledData = payload.Clone();
            _scheduledSequence++;
            foreach (var property in payload.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Null)
                    _properties[property.Name] = property.Value.Clone();
            }
            _dataCount++;
            _lastDataReceiveTimestamp = Stopwatch.GetTimestamp();
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
        ScheduledChanged?.Invoke();
    }

    /// <summary>信号一覧を配列単位で置換する。トップレベルnullは無視する。</summary>
    public void AcceptSignals(JsonElement payload) => AcceptSignals(payload, null);
    public void AcceptSignals(JsonElement payload, long? expectedEpoch)
    {
        if (payload.ValueKind != JsonValueKind.Array) return;
        ReceiveSnapshot snapshot;
        lock (_sync)
        {
            if (expectedEpoch.HasValue && expectedEpoch.Value != _connectionEpoch) return;
            _signals = payload.Clone();
            _scheduledSignals = payload.Clone();
            _scheduledSequence++;
            _signalCount++;
            _lastSignalReceiveTimestamp = Stopwatch.GetTimestamp();
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
        ScheduledChanged?.Invoke();
    }

    /// <summary>操作応答の一設備だけを統合し、同じ配列の他設備を保持する。</summary>
    public void AcceptOperationResponse(PanelOperation operation, JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object) return;
        string? name = null;
        foreach (var property in response.EnumerateObject())
            if (property.Name.Equals("Name", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                name = property.Value.GetString();
        if (name != operation.Name) return;
        ReceiveSnapshot snapshot;
        lock (_sync)
        {
            var items = new List<JsonElement>();
            if (_properties.TryGetValue(operation.Collection, out var existing) && existing.ValueKind == JsonValueKind.Array)
                foreach (var item in existing.EnumerateArray())
                {
                    bool replaced = false;
                    if (item.ValueKind == JsonValueKind.Object)
                        foreach (var property in item.EnumerateObject())
                            if (property.Name.Equals("Name", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == name)
                                replaced = true;
                    if (!replaced) items.Add(item);
                }
            items.Add(response.Clone());
            _properties[operation.Collection] = JsonSerializer.SerializeToElement(items);
            snapshot = CreateSnapshot();
        }
        Changed?.Invoke(snapshot);
    }

    /// <summary>ロックを取得した呼び出し元へ不変の値を返す。</summary>
    private ReceiveSnapshot CreateSnapshot() => new(JsonSerializer.SerializeToElement(_properties), _signals, _dataCount, _signalCount);
}
