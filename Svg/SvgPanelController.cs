using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>確認済みのTH70通信名をSVGの表示と操作へ対応付ける。</summary>
    public sealed class SvgPanelController
    {
        private readonly SvgPanelDocument document;
        private readonly NumberWindowCharacterPatterns patterns;
        private readonly Dictionary<SvgPart, string[]> labels;
        private readonly Dictionary<string, JsonElement> values = new();
        private readonly HashSet<string> levers = new() { "TH70_1", "TH70_2", "TH70_3", "TH70_4", "TH70_5", "TH70_11", "TH70_12", "TH70_21" };
        private readonly HashSet<string> buttons = new() { "TH70_TP", "TH70_AP", "TH70_BP", "TH70_SP" };
        private readonly HashSet<string> keyLevers = new() { "TH70_81" };
        private readonly List<string> messages = new();

        /// <summary>未確定の通信名と表示対象を通知する。</summary>
        public IReadOnlyList<string> Messages => messages;
        /// <summary>確定した操作変化に対応するSound内のwav名を通知する。</summary>
        public event Action<string> SoundRequested;

        /// <summary>レイヤー所属の動作要素を記録する。</summary>
        public SvgPanelController(SvgPanelDocument document, NumberWindowCharacterPatterns patterns = null)
        {
            this.document = document;
            this.patterns = patterns;
            labels = document.Layers.ToDictionary(layer => layer, layer => document.GetOperations(layer).Select(part => part.Label).Distinct().ToArray());
            foreach (var layer in document.Layers)
                if (labels[layer].Length > 0 && !IsMapped(layer)) messages.Add($"通信未接続: {layer.Label}");
        }

        /// <summary>通信名が確定しているレイヤーかを判定する。</summary>
        private bool IsMapped(SvgPart layer)
        {
            string name = layer.Label ?? "";
            return levers.Contains(name) || keyLevers.Contains(name) || buttons.Contains(name) || TrackName(name) != null
                || name.StartsWith("浜園", StringComparison.Ordinal) || name.StartsWith("TH70_TTC_", StringComparison.Ordinal)
                || name == "TH70_W21_N" || name == "TH70_W21_R"
                || name == "TH70_CTC-FAILURE" || name == "TH70_W-FAILURE" || name == "TH70_PWR-FAILURE"
                || name == "TH70_CHRNK" || name == "TH70_CHRRK"
                || name == "TH70_30TEK" || name == "TH70_60TEK" || IsCableFailure(name);
        }

        /// <summary>駅番号に依存せず通信異常表示のレイヤー名を判定する。</summary>
        private static bool IsCableFailure(string name)
        {
            return name.EndsWith("_CABLE-FAILURE", StringComparison.Ordinal);
        }

        /// <summary>旧卓で定義された軌道回路名へ変換する。</summary>
        private static string TrackName(string name)
        {
            if (name.Length > 1 && name.EndsWith("T", StringComparison.Ordinal) && name.Substring(0, name.Length - 1).All(char.IsDigit)) return name;
            if (name.StartsWith("TH70_", StringComparison.Ordinal) || name.StartsWith("TH71_", StringComparison.Ordinal))
            {
                int condition = name.IndexOf("_W", 5, StringComparison.Ordinal);
                string track = condition < 0 ? name : name.Substring(0, condition);
                if (track.EndsWith("T", StringComparison.Ordinal)) return track;
            }
            return null;
        }

        /// <summary>不変の受信スナップショットをUIスレッドで表示する。</summary>
        public void Apply(ReceiveSnapshot snapshot, bool playSounds = true)
        {
            var previousValues = new Dictionary<string, JsonElement>(values);
            values.Clear();
            foreach (string collection in new[] { "TrackCircuits", "Points", "PhysicalLevers", "PhysicalKeyLevers", "PhysicalButtons", "Retsubans" })
            {
                var array = Property(snapshot.Data, collection);
                if (array.ValueKind != JsonValueKind.Array) continue;
                foreach (var value in array.EnumerateArray())
                {
                    string name = Text(value, "Name");
                    if (name == null) continue;
                    string key = collection + "/" + name;
                    if (playSounds && previousValues.TryGetValue(key, out var previous)) PlayChange(collection, previous, value);
                    values[key] = value;
                }
            }
            foreach (var layer in document.Layers)
            {
                string name = layer.Label ?? "";
                var operations = labels[layer];
                if (levers.Contains(name) && values.TryGetValue("PhysicalLevers/" + name, out var lever) && Integer(lever, "State") >= 0 && Integer(lever, "State") <= 2)
                    document.SetAngle(layer, "Lever_Handle", (Integer(lever, "State") - 1) * SvgPanelDocument.GetRotationAngle("Lever_Handle"));
                if (keyLevers.Contains(name) && values.TryGetValue("PhysicalKeyLevers/" + name, out var keyLever) && Integer(keyLever, "State") >= 0 && Integer(keyLever, "State") <= 2)
                {
                    int angle = (Integer(keyLever, "State") - 1) * SvgPanelDocument.GetRotationAngle("KeyLever_Handle");
                    document.SetAngle(layer, "KeyLever_Handle", angle);
                    document.SetAngle(layer, "KeyLever_Key", angle);
                    document.SetKeyVisible(layer, Boolean(keyLever, "IsKeyInserted"));
                }
                if (buttons.Contains(name) && values.TryGetValue("PhysicalButtons/" + name, out var button))
                    document.SetButtonPressed(layer, Integer(button, "IsRaised") == 1);
                string trackName = TrackName(name);
                if (operations.Contains("TrackLight") && trackName != null && TryTrack(trackName, out var track))
                {
                    bool enabled = true;
                    if (name.Contains("_W21", StringComparison.Ordinal))
                        enabled = values.TryGetValue("Points/TH70_W21", out var point) && Integer(point, "State") == (name.EndsWith("N", StringComparison.Ordinal) ? 0 : 1);
                    document.SetLight(layer, "TrackLight", !enabled ? 0 : Boolean(track, "On") ? 2 : Boolean(track, "Lock") ? 1 : 0);
                }
                if (operations.Contains("OtherLight")) ApplyLight(layer, name, snapshot);
                if (operations.Contains("NumberWindow") && values.TryGetValue("Retsubans/" + name, out var number))
                    document.SetNumberWindowText(layer, Text(number, "Retsuban") ?? "", patterns);
            }
        }

        /// <summary>方向の接頭辞だけを除き、受信した軌道回路名と照合する。</summary>
        private bool TryTrack(string name, out JsonElement track)
        {
            foreach (var item in values)
            {
                if (!item.Key.StartsWith("TrackCircuits/", StringComparison.Ordinal)) continue;
                string receivedName = Text(item.Value, "Name") ?? "";
                if (receivedName.StartsWith("上り", StringComparison.Ordinal) || receivedName.StartsWith("下り", StringComparison.Ordinal))
                    receivedName = receivedName.Substring(2);
                if (receivedName == name)
                {
                    track = item.Value;
                    return true;
                }
            }
            track = default;
            return false;
        }

        /// <summary>確定済みの表示灯条件を反映する。</summary>
        private void ApplyLight(SvgPart layer, string name, ReceiveSnapshot snapshot)
        {
            if ((name == "TH70_W21_N" || name == "TH70_W21_R") && values.TryGetValue("Points/TH70_W21", out var point))
                document.SetLight(layer, "OtherLight", Integer(point, "State") == (name.EndsWith("N", StringComparison.Ordinal) ? 0 : 1) ? (name.EndsWith("N", StringComparison.Ordinal) ? 1 : 2) : 0);
            if (name == "TH70_CTC-FAILURE" || name == "TH70_W-FAILURE" || name == "TH70_PWR-FAILURE" || name == "TH70_30TEK" || name == "TH70_60TEK" || name == "TH70_CHRNK" || name == "TH70_CHRRK")
            {
                var lamp = Property(Property(snapshot.Data, "Lamps"), name);
                if (lamp.ValueKind == JsonValueKind.True || lamp.ValueKind == JsonValueKind.False)
                {
                    int onState = name switch
                    {
                        "TH70_30TEK" or "TH70_60TEK" => 1,
                        "TH70_CHRRK" => 4,
                        "TH70_CHRNK" => 2,
                        _ => 3
                    };
                    document.SetLight(layer, "OtherLight", lamp.GetBoolean() ? onState : 0);
                }
            }
            if (!name.StartsWith("浜園", StringComparison.Ordinal) || snapshot.Signals.ValueKind != JsonValueKind.Array) return;
            foreach (var signal in snapshot.Signals.EnumerateArray())
                if (Text(signal, "Name") == name)
                    document.SetLight(layer, "OtherLight", Integer(signal, "Phase") > 1 ? (name.Contains("入換", StringComparison.Ordinal) ? 4 : 1) : 0);
        }

        /// <summary>現在の実接続状態を通信異常表示灯へ反映する。</summary>
        public void UpdateConnection(bool connected)
        {
            foreach (var layer in document.Layers)
            {
                if (!IsCableFailure(layer.Label ?? "")) continue;
                if (labels[layer].Contains("OtherLight")) document.SetLight(layer, "OtherLight", connected ? 0 : 3);
                if (labels[layer].Contains("AcrylicLight")) document.SetLight(layer, "AcrylicLight", connected ? 0 : 1);
            }
        }

        /// <summary>確認済みの操作対象について、サーバー状態を受信済みか判定する。</summary>
        public bool HasReceivedOperation(SvgPart layer)
        {
            string name = layer?.Label ?? "";
            return (levers.Contains(name) && values.ContainsKey("PhysicalLevers/" + name))
                || (keyLevers.Contains(name) && values.ContainsKey("PhysicalKeyLevers/" + name))
                || (buttons.Contains(name) && values.ContainsKey("PhysicalButtons/" + name));
        }

        /// <summary>確認済み設備の操作を作る。てこの未受信・無効状態と可動域外は操作しない。</summary>
        public PanelOperation CreateOperation(SvgPart layer, bool rightClick, bool shift, bool release = false)
        {
            if (layer == null) return null;
            string name = layer.Label ?? "";
            if (buttons.Contains(name)) return PanelOperation.Button(name, !release);
            if (!release && keyLevers.Contains(name) && values.TryGetValue("PhysicalKeyLevers/" + name, out var keyLever))
            {
                int current = Integer(keyLever, "State");
                if (current < 0 || current > 2) return null;
                bool inserted = Boolean(keyLever, "IsKeyInserted");
                if (shift) return PanelOperation.KeyLever(name, current, !inserted);
                int target = rightClick ? 2 : 0;
                return inserted && current != target ? PanelOperation.KeyLever(name, target, true) : null;
            }
            if (release || !levers.Contains(name) || !values.TryGetValue("PhysicalLevers/" + name, out var lever)) return null;
            int currentState = Integer(lever, "State");
            if (currentState < 0 || currentState > 2) return null;
            int state = currentState + (rightClick ? 1 : -1);
            int minimum = name == "TH70_2" || name == "TH70_5" || name == "TH70_12" || name == "TH70_21" ? 0 : 1;
            int maximum = name == "TH70_2" || name == "TH70_5" || name == "TH70_12" ? 1 : 2;
            return state >= minimum && state <= maximum ? PanelOperation.Lever(name, state) : null;
        }

        /// <summary>受信済みの同一設備の変化に応じて従来の操作音を要求する。</summary>
        private void PlayChange(string collection, JsonElement previous, JsonElement current)
        {
            string name = Text(current, "Name");
            if (collection == "PhysicalLevers" && levers.Contains(name) && Integer(previous, "State") != Integer(current, "State")) Sound("switch", 8);
            if (collection == "PhysicalButtons" && buttons.Contains(name) && Integer(previous, "IsRaised") != Integer(current, "IsRaised"))
                Sound(Integer(current, "IsRaised") == 1 ? "push" : "pull", 12);
            if (collection == "PhysicalKeyLevers" && keyLevers.Contains(name))
            {
                bool visibilityChanged = Boolean(previous, "IsKeyInserted") != Boolean(current, "IsKeyInserted");
                bool angleChanged = Integer(previous, "State") != Integer(current, "State");
                if (visibilityChanged || angleChanged) Sound("keychain", 9);
                if (visibilityChanged) Sound(Boolean(current, "IsKeyInserted") ? "insert" : "remove", 5);
                else if (angleChanged) Sound("switch", 8);
            }
        }

        /// <summary>従来と同じ候補の中から操作音を選ぶ。</summary>
        private void Sound(string prefix, int count) => SoundRequested?.Invoke($"{prefix}_{Random.Shared.Next(1, count + 1):00}.wav");

        /// <summary>大小文字を区別せずJSONプロパティを読む。</summary>
        private static JsonElement Property(JsonElement value, string name)
        {
            if (value.ValueKind == JsonValueKind.Object)
                foreach (var property in value.EnumerateObject())
                    if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
            return default;
        }

        /// <summary>文字列プロパティを取得する。</summary>
        private static string Text(JsonElement value, string name)
        {
            var item = Property(value, name);
            return item.ValueKind == JsonValueKind.String ? item.GetString() : null;
        }
        /// <summary>整数状態を取得する。未定義は無効値。</summary>
        private static int Integer(JsonElement value, string name)
        {
            var item = Property(value, name);
            return item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int number) ? number : -1;
        }
        /// <summary>真偽プロパティを取得する。</summary>
        private static bool Boolean(JsonElement value, string name) => Property(value, name).ValueKind == JsonValueKind.True;
    }
}

