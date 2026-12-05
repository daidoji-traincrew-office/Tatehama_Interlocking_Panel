using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>単線の解放・方向表示をSVG名と受信設備から組み立てる。</summary>
    public sealed partial class SvgPanelController
    {
        private readonly string panelStation;
        private static readonly Regex directionLampName = new(@"\A(?<station>TH[0-9]+)_(?<number>[0-9]+)(?<side>[LRF])\z", RegexOptions.CultureInvariant);
        private static readonly Regex directionTrackName = new(@"\A(?<track>.+)_F(?<number>[0-9]+)(?<side>[LR]?)\z", RegexOptions.CultureInvariant);
        private static readonly Regex stationPrefix = new(@"\A(?<station>TH[0-9]+)_", RegexOptions.CultureInvariant);
        private readonly Dictionary<string, (int State, long Changed)> directions = new(StringComparer.Ordinal);
        private readonly Dictionary<SvgPart, (JsonElement Track, string Direction, int Side, bool Enabled)> directionTracks = new();

        /// <summary>初回受信と方向変化の時刻だけを記録する。同値の定時受信では延長しない。</summary>
        private void RememberDirections()
        {
            foreach (string name in directions.Keys.Where(name => !values.ContainsKey(name)).ToArray())
                directions.Remove(name);
            foreach (var item in values)
            {
                if (!item.Key.StartsWith("Directions/", StringComparison.Ordinal)) continue;
                int state = Integer(item.Value, "State");
                if (!directions.TryGetValue(item.Key, out var previous) || previous.State != state)
                    directions[item.Key] = (state, clock.GetTimestamp());
            }
        }

        /// <summary>方向てこの左・右・中央表示名を同じ方向設備へ照合する。</summary>
        private bool TryDirectionLamp(string name, out JsonElement direction, out int side)
        {
            direction = default;
            side = 1;
            var match = directionLampName.Match(name);
            if (!match.Success) return false;
            side = match.Groups["side"].Value == "L" ? 0 : match.Groups["side"].Value == "R" ? 2 : 1;
            return values.TryGetValue("Directions/" + match.Groups["station"].Value + "_" + match.Groups["number"].Value + "F", out direction);
        }

        /// <summary>軌道名の末尾F番号を方向設備へ照合する。駅番号なしの軌道はSVGファイルの駅を使う。</summary>
        private bool TryDirectionTrack(string name, out JsonElement track, out string direction, out int side, out bool enabled)
        {
            track = default;
            enabled = true;
            direction = null;
            side = 1;
            var match = directionTrackName.Match(name);
            if (!match.Success) return false;
            string trackName = match.Groups["track"].Value;
            bool hasTrack = TryLayerTrack(trackName, out track, out enabled, true);
            var station = stationPrefix.Match(trackName);
            string stationName = station.Success ? station.Groups["station"].Value : panelStation;
            string suffix = "_" + match.Groups["number"].Value + "F";
            if (!string.IsNullOrEmpty(stationName)) direction = "Directions/" + stationName + suffix;
            else
            {
                foreach (string key in values.Keys)
                {
                    if (!key.StartsWith("Directions/", StringComparison.Ordinal) || !key.EndsWith(suffix, StringComparison.Ordinal)) continue;
                    if (direction != null) return false;
                    direction = key;
                }
            }
            side = match.Groups["side"].Value == "L" ? 0 : match.Groups["side"].Value == "R" ? 2 : 1;
            return hasTrack || (direction != null && values.ContainsKey(direction));
        }

        /// <summary>旧盤と同じ方向ゲートと変化後2秒の赤表示を反映する。鎖錠値は使用しない。</summary>
        private void ApplyDirectionTrack(SvgPart layer, JsonElement track, string direction, int side, bool enabled)
        {
            int light = Boolean(track, "On") ? 2 : 1;
            if (track.ValueKind == JsonValueKind.Object && direction != null
                && values.ContainsKey(direction) && directions.TryGetValue(direction, out var state))
                light = side != 1 && side != state.State ? 0
                    : clock.GetElapsedTime(state.Changed) < TimeSpan.FromSeconds(2) ? 2 : light;
            if (!enabled) light = 0;
            if (document.GetState(layer).TrackLight != light) document.SetLight(layer, "TrackLight", light);
        }

        /// <summary>受信間隔に依存せず方向変化から2秒後の表示を更新する。接続正常時のみ呼び出す。</summary>
        public void RefreshDirectionLights()
        {
            foreach (var item in directionTracks)
                ApplyDirectionTrack(item.Key, item.Value.Track, item.Value.Direction, item.Value.Side, item.Value.Enabled);
        }
    }
}
