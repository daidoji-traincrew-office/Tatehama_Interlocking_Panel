using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tatehama_Interlocking_Panel.Communication;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SVGの部品種類とレイヤー名を受信設備名へ対応付ける。</summary>
    public sealed partial class SvgPanelController
    {
        private readonly SvgPanelDocument document;
        private readonly NumberWindowCharacterPatterns patterns;
        private readonly Dictionary<SvgPart, string[]> labels;
        private readonly Dictionary<string, JsonElement> values = new();
        private readonly List<string> messages = new();
        private readonly Dictionary<string, IlluminatedButtonState> illuminated = new();
        private readonly Dictionary<SvgPart, LegacyRouteButtonState> legacyButtons = new();
        private readonly Dictionary<SvgPart, (bool? Source, bool? Destination, DateTimeOffset Until)> localEchoes = new();
        private readonly HashSet<string> squareDestinations = new(StringComparer.Ordinal);
        private readonly TimeProvider clock;
        private readonly HashSet<string> cancellationStations = new(StringComparer.Ordinal);
        private JsonElement nativeButtons;
        private static readonly Regex cancelButtonName = new(@"\A(?<station>TH[0-9]+)_CANCEL\z", RegexOptions.CultureInvariant);

        private bool TryRouteButtonShape(SvgPart layer, out bool split)
        {
            split = false;
            if (layer == null || !labels.TryGetValue(layer, out var parts)
                || !parts.Contains("SquareButton") || parts.Contains("Button")) return false;
            bool single = parts.Contains("ButtonLamp") && !parts.Contains("ButtonUpperLamp") && !parts.Contains("ButtonLowerLamp");
            split = !parts.Contains("ButtonLamp") && parts.Contains("ButtonUpperLamp") && parts.Contains("ButtonLowerLamp");
            return single || split;
        }

        private static bool AllowsLegacyButton(string name, JsonElement native) =>
            native.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || (native.ValueKind == JsonValueKind.Array && !native.EnumerateArray().Any(item => Text(item, "Name") == name));

        private string GetCancelStation(SvgPart layer)
        {
            if (!TryRouteButtonShape(layer, out bool split) || split) return null;
            string name = GetEquipmentName(layer);
            var match = cancelButtonName.Match(name);
            return match.Success && AllowsLegacyButton(name, nativeButtons) ? match.Groups["station"].Value : null;
        }

        /// <summary>取消待ちのローカル操作か。分割ボタンは発点として選び、正式設備には適用しない。</summary>
        public bool IsRouteCancellationAction(SvgPart layer)
        {
            if (GetCancelStation(layer) != null) return true;
            return TryRouteButtonShape(layer, out bool split) && AllowsLegacyButton(GetEquipmentName(layer), nativeButtons)
                && cancellationStations.Contains(LegacyRouteButton.GetOriginStation(GetEquipmentName(layer), split) ?? "");
        }

        /// <summary>取消を待機または一回だけ実行する。未開通・未受信・切断時も発点選択で待機を解除する。</summary>
        public PanelOperation HandleRouteCancellation(SvgPart layer, bool canSend)
        {
            string station = GetCancelStation(layer);
            if (station != null)
            {
                cancellationStations.Add(station);
                UpdateCancellationLamps();
                return null;
            }
            if (!IsRouteCancellationAction(layer) || !TryRouteButtonShape(layer, out bool split)) return null;
            station = LegacyRouteButton.GetOriginStation(GetEquipmentName(layer), split);
            cancellationStations.Remove(station);
            UpdateCancellationLamps();
            var operation = canSend && legacyButtons.TryGetValue(layer, out var state) ? state.Cancel : null;
            if (operation != null) localEchoes[layer] = (false, null, clock.GetUtcNow().AddSeconds(5));
            return operation;
        }

        private void UpdateCancellationLamps()
        {
            foreach (var layer in document.Layers)
            {
                string station = GetCancelStation(layer);
                if (station != null) document.SetButtonLamp(layer, "ButtonLamp", cancellationStations.Contains(station));
            }
        }

        /// <summary>既存てこ・着点へ仮接続している角型ボタンか。</summary>
        public bool IsLegacyRouteButton(SvgPart layer) => layer != null && legacyButtons.ContainsKey(layer);

        /// <summary>仮接続の押し離しは受信値から独立したローカル操作とする。</summary>
        public void SetLegacyButtonPressed(SvgPart layer, bool pressed)
        {
            if (document.GetState(layer).ButtonPressed == pressed) return;
            document.SetButtonPressed(layer, pressed);
            SoundRequested?.Invoke(SvgPanelDocument.SquareButtonSound(pressed));
            if (pressed && legacyButtons.TryGetValue(layer, out var state) && state.Press != null)
                localEchoes[layer] = state.Press.Collection == "PhysicalLevers"
                    ? (!state.SourceLit, null, clock.GetUtcNow().AddSeconds(5))
                    : (null, true, clock.GetUtcNow().AddSeconds(5));
        }

        /// <summary>失敗した操作の応答待ちを解除する。自動再送はしない。</summary>
        public void ForgetLocalEcho(SvgPart layer) => localEchoes.Remove(layer);

        private bool TryLegacyButton(SvgPart layer, string name, ReceiveSnapshot snapshot, out LegacyRouteButtonState state)
        {
            state = null;
            if (!TryRouteButtonShape(layer, out bool split)) return false;
            // 正式設備が存在する場合は種別不一致・不正値も含めて仮経路へ代替しない。
            var native = Property(snapshot.Data, "IlluminatedButtons");
            if (!AllowsLegacyButton(name, native)) return false;
            var panelButtons = document.Layers.Where(candidate => TryRouteButtonShape(candidate, out _)
                    && AllowsLegacyButton(GetEquipmentName(candidate), native))
                .Select(candidate => (GetEquipmentName(candidate), labels[candidate].Contains("ButtonUpperLamp"))).ToArray();
            return LegacyRouteButton.TryRead(snapshot, name, split, out state, panelButtons, (lever, direction) => OriginMode(lever, direction) != OriginKind.Lever);
        }

        private void ApplyLegacyButton(SvgPart layer, string name, LegacyRouteButtonState state, LegacyRouteButtonState previous, bool playSounds, bool localDestinationEcho)
        {
            legacyButtons[layer] = state;
            bool destinationLit = state.DestinationLit && !IsDestinationDeferred(state.DestinationName) && !pendingDestinations.Contains(state.DestinationName);
            if (labels[layer].Contains("ButtonLamp"))
                document.SetButtonLamp(layer, "ButtonLamp", name.EndsWith("P", StringComparison.Ordinal) ? destinationLit : state.SourceLit);
            else
            {
                document.SetButtonLamp(layer, "ButtonUpperLamp", state.SourceLit);
                document.SetButtonLamp(layer, "ButtonLowerLamp", destinationLit);
            }
            if (previous == null) return;
            bool sourceChanged = previous.SourceLit != state.SourceLit && !resolvedOrigins.Contains(state.SourceName);
            // 確保状態の変化は灯だけに反映する。着点の扱いは押下受信の立ち上がりで一回の押し離しにする。
            bool destinationChanged = !previous.DestinationPressed && state.DestinationPressed
                && squareDestinations.Contains(state.DestinationName) && !silencedDestinations.Contains(state.DestinationName);
            if (localEchoes.TryGetValue(layer, out var echo))
            {
                if (clock.GetUtcNow() > echo.Until) localEchoes.Remove(layer);
                else if ((sourceChanged && echo.Source == state.SourceLit) || (destinationChanged && echo.Destination == state.DestinationPressed))
                {
                    if (echo.Source == state.SourceLit) sourceChanged = false;
                    if (echo.Destination == state.DestinationPressed) destinationChanged = false;
                    localEchoes.Remove(layer);
                }
            }
            if (playSounds && (sourceChanged || (destinationChanged && !localDestinationEcho)))
            {
                SoundRequested?.Invoke(SvgPanelDocument.SquareButtonSound(true));
                SoundRequested?.Invoke(SvgPanelDocument.SquareButtonSound(false));
            }
        }


        private bool IsIlluminatedLayer(SvgPart layer) => layer != null && labels[layer].Any(SvgPanelDocument.ButtonLampLabels.Contains);

        private bool MatchesIlluminatedKind(SvgPart layer, IlluminatedButtonState state)
        {
            var parts = labels[layer];
            if (!parts.Contains("SquareButton") || parts.Contains("Button")) return false;
            return state.Kind == IlluminatedButtonKind.Single
                ? parts.Contains("ButtonLamp") && !parts.Contains("ButtonUpperLamp") && !parts.Contains("ButtonLowerLamp")
                : !parts.Contains("ButtonLamp") && parts.Contains("ButtonUpperLamp") && parts.Contains("ButtonLowerLamp");
        }
        private readonly Dictionary<SvgPart, string> equipmentNames = new();
        private readonly HashSet<string> correctionWarnings = new(StringComparer.Ordinal);
        private static readonly Regex trackPointConditions = new Regex(@"\A(?:W(?<point>[^WNR]+?)(?<state>[NR]))+\z", RegexOptions.CultureInvariant);
        private static readonly Regex remoteEquipmentStation = new Regex(@"\ATH[0-9]+-(?=(?<station>TH[0-9]+)_)", RegexOptions.CultureInvariant);

        /// <summary>受信データに対応がない表示対象を通知する。</summary>
        public IReadOnlyList<string> Messages => messages;
        /// <summary>確定した操作変化に対応するSound内のwav名を通知する。</summary>
        public event Action<string> SoundRequested;

        /// <summary>レイヤー所属の動作要素を記録する。</summary>
        public SvgPanelController(SvgPanelDocument document, NumberWindowCharacterPatterns patterns = null, TimeProvider clock = null, string panelStation = null)
        {
            this.document = document;
            this.clock = clock ?? TimeProvider.System;
            this.patterns = patterns;
            this.panelStation = Regex.IsMatch(panelStation ?? "", @"\ATH[0-9]+\z", RegexOptions.CultureInvariant) ? panelStation : null;
            labels = document.Layers.ToDictionary(layer => layer, layer => document.GetOperations(layer).Select(part => part.Label).Distinct().ToArray());
            TrialRemoteStations = ReadTrialRemoteStations().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var layer in document.Layers)
                if (labels[layer].Length > 0 && !IsCableFailure(layer.Label ?? "")) messages.Add($"受信データ未照合: {layer.Label}");
        }

        /// <summary>対象部品を持つレイヤーに同名の設備が受信されているか判定する。</summary>
        private bool HasPartValue(SvgPart layer, string part, string collection)
        {
            return layer != null && labels.TryGetValue(layer, out var parts) && parts.Contains(part)
                && values.ContainsKey(collection + "/" + GetEquipmentName(layer));
        }

        /// <summary>照合済みの設備名を優先し、遠制設備の駅番号を対象駅へ読み替える。</summary>
        private string GetEquipmentName(SvgPart layer)
        {
            return equipmentNames.TryGetValue(layer, out var equipmentName) ? equipmentName : remoteEquipmentStation.Replace(layer.Label ?? "", "");
        }

        /// <summary>元の名前を優先し、半角空白の除去で設備に一致するときだけ補正する。</summary>
        private void ResolveEquipmentNames(ReceiveSnapshot snapshot)
        {
            equipmentNames.Clear();
            foreach (var layer in document.Layers)
            {
                string original = remoteEquipmentStation.Replace(layer.Label ?? "", "");
                string corrected = original.Replace(" ", "");
                if (labels[layer].Length == 0 || original == corrected || HasEquipment(layer, original, snapshot)
                    || !HasEquipment(layer, corrected, snapshot, true)) continue;
                equipmentNames[layer] = corrected;
                correctionWarnings.Add($"警告: レイヤー名の半角空白を推測補正 [{layer.Label}] → [{corrected}]");
            }
        }

        /// <summary>レイヤー内の部品が設備名または軌道条件に対応するか確認する。</summary>
        private bool HasEquipment(SvgPart layer, string name, ReceiveSnapshot snapshot, bool requireUniqueTrack = false)
        {
            var operations = labels[layer];
            if (IsIlluminatedLayer(layer)) return (IlluminatedButtonState.TryRead(snapshot, name, out var button) && MatchesIlluminatedKind(layer, button)) || TryLegacyButton(layer, name, snapshot, out _);
            if (IsCableFailure(name)) return true;
            if (operations.Contains("Lever_Handle") && values.ContainsKey("PhysicalLevers/" + name)) return true;
            if ((operations.Contains("KeyLever_Handle") || operations.Contains("KeyLever_Key")) && values.ContainsKey("PhysicalKeyLevers/" + name)) return true;
            if (operations.Contains("Button") && values.ContainsKey("PhysicalButtons/" + name)) return true;
            if (operations.Contains("NumberWindow") && values.ContainsKey("Retsubans/" + name)) return true;
            if (operations.Contains("TrackLight") && TryLayerTrack(name, out _, out _, requireUniqueTrack)) return true;
            if (operations.Contains("TrackLight") && TryDirectionTrack(name, out _, out _, out _, out _)) return true;
            if (!operations.Contains("OtherLight") && !operations.Contains("AcrylicLight")) return false;
            if (values.ContainsKey("PhysicalKeyLevers/" + name) && (operations.Contains("KeyLever_Handle") || operations.Contains("KeyLever_Key"))) return true;
            if (TryDirectionLamp(name, out _, out _)) return true;
            if (TryPointCondition(name, out string pointName, out _) && values.ContainsKey("Points/" + pointName)) return true;
            var lamps = Property(snapshot.Data, "Lamps");
            if (lamps.ValueKind == JsonValueKind.Object && lamps.TryGetProperty(name, out var lamp)
                && (lamp.ValueKind == JsonValueKind.True || lamp.ValueKind == JsonValueKind.False)) return true;
            return snapshot.Signals.ValueKind == JsonValueKind.Array && snapshot.Signals.EnumerateArray().Any(signal => Text(signal, "Name") == name);
        }

        /// <summary>駅番号に依存せず通信異常表示のレイヤー名を判定する。</summary>
        private static bool IsCableFailure(string name)
        {
            return name.EndsWith("_CABLE-FAILURE", StringComparison.Ordinal);
        }

        /// <summary>転てつ器条件の末尾から通信名と定位・反位を取得する。</summary>
        private static bool TryPointCondition(string name, out string pointName, out int state)
        {
            pointName = null;
            state = name.EndsWith("N", StringComparison.Ordinal) ? 0 : name.EndsWith("R", StringComparison.Ordinal) ? 1 : -1;
            int condition = name.LastIndexOf("_W", StringComparison.Ordinal);
            if (state < 0 || condition < 0) return false;
            int stationEnd = name.IndexOf('_');
            pointName = name.Substring(0, stationEnd) + name.Substring(condition, name.Length - condition - 1).TrimEnd('_');
            return true;
        }

        /// <summary>不変の受信スナップショットをUIスレッドで表示する。</summary>
        public void Apply(ReceiveSnapshot snapshot, bool playSounds = true)
        {
            nativeButtons = Property(snapshot.Data, "IlluminatedButtons");
            var previousLegacy = new Dictionary<SvgPart, LegacyRouteButtonState>(legacyButtons);
            legacyButtons.Clear();
            var previousIlluminated = new Dictionary<string, IlluminatedButtonState>(illuminated);
            illuminated.Clear();
            var previousValues = new Dictionary<string, JsonElement>(values);
            values.Clear();
            foreach (string collection in new[] { "TrackCircuits", "Points", "PhysicalLevers", "PhysicalKeyLevers", "PhysicalButtons", "Retsubans", "Directions" })
            {
                var array = Property(snapshot.Data, collection);
                if (array.ValueKind != JsonValueKind.Array) continue;
                foreach (var value in array.EnumerateArray())
                {
                    string name = Text(value, "Name");
                    if (name == null) continue;
                    string key = collection + "/" + name;
                    values[key] = value;
                }
            }
            RememberDirections();
            directionTracks.Clear();
            ResolveEquipmentNames(snapshot);
            UpdateOriginPresentations(snapshot, previousValues, playSounds);
            var previousSquareDestinations = new HashSet<string>(squareDestinations, StringComparer.Ordinal);
            squareDestinations.Clear();
            // 先に全角ボタンを照合し、SVGのレイヤー順によらず従来着点の表示・音を抑える。
            foreach (var layer in document.Layers)
                if (TryLegacyButton(layer, GetEquipmentName(layer), snapshot, out var state))
                {
                    if (OriginMode(state.SourceName, state.SourceDirection) == OriginKind.Pending)
                        state = state with { SourceLit = false, ActiveDestinations = Array.Empty<string>() };
                    legacyButtons[layer] = state;
                    squareDestinations.UnionWith(state.ActiveDestinations);
                }
            var localDestinationEchoes = localEchoes.Where(item => item.Value.Destination == true && clock.GetUtcNow() <= item.Value.Until)
                .Select(item => legacyButtons.GetValueOrDefault(item.Key)?.DestinationName).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (playSounds)
                foreach (var item in values)
                {
                    bool squareDestination = item.Key.StartsWith("PhysicalButtons/", StringComparison.Ordinal)
                        && (squareDestinations.Contains(Text(item.Value, "Name")) || previousSquareDestinations.Contains(Text(item.Value, "Name")));
                    if (!squareDestination && !silencedDestinations.Contains(Text(item.Value, "Name")) && previousValues.TryGetValue(item.Key, out var previous))
                        PlayChange(item.Key.Substring(0, item.Key.IndexOf('/')), previous, item.Value);
                }
            messages.Clear();
            messages.AddRange(correctionWarnings);
            foreach (var layer in document.Layers)
            {
                string name = GetEquipmentName(layer);
                var operations = labels[layer];
                string cancelStation = GetCancelStation(layer);
                if (cancelStation != null)
                {
                    document.SetButtonLamp(layer, "ButtonLamp", cancellationStations.Contains(cancelStation));
                    continue;
                }
                bool mapped = IsCableFailure(name);
                if (operations.Contains("Lever_Handle") && values.TryGetValue("PhysicalLevers/" + name, out var lever) && Integer(lever, "State") >= 0 && Integer(lever, "State") <= 2)
                {
                    document.SetAngle(layer, "Lever_Handle", ShowConventionalLever(name, Integer(lever, "State"))
                        ? (Integer(lever, "State") - 1) * SvgPanelDocument.GetRotationAngle("Lever_Handle") : 0);
                    mapped = true;
                }
                if ((operations.Contains("KeyLever_Handle") || operations.Contains("KeyLever_Key")) && values.TryGetValue("PhysicalKeyLevers/" + name, out var keyLever) && Integer(keyLever, "State") >= 0 && Integer(keyLever, "State") <= 2)
                {
                    int angle = (Integer(keyLever, "State") - 1) * SvgPanelDocument.GetRotationAngle("KeyLever_Handle");
                    document.SetAngle(layer, "KeyLever_Handle", angle);
                    document.SetAngle(layer, "KeyLever_Key", angle);
                    document.SetKeyVisible(layer, Boolean(keyLever, "IsKeyInserted"));
                    mapped = true;
                }
                if (!IsIlluminatedLayer(layer) && operations.Contains("Button") && values.TryGetValue("PhysicalButtons/" + name, out var button))
                {
                    document.SetButtonPressed(layer, !squareDestinations.Contains(name) && !pendingDestinations.Contains(name) && Integer(button, "IsRaised") == 1);
                    mapped = true;
                }
                if (IsIlluminatedLayer(layer) && IlluminatedButtonState.TryRead(snapshot, name, out var litButton) && MatchesIlluminatedKind(layer, litButton))
                {
                    illuminated[name] = litButton;
                    document.SetButtonPressed(layer, litButton.IsPressed);
                    if (litButton.Kind == IlluminatedButtonKind.Single) document.SetButtonLamp(layer, "ButtonLamp", litButton.IsLit.Value);
                    else
                    {
                        document.SetButtonLamp(layer, "ButtonUpperLamp", litButton.UpperIsLit.Value);
                        document.SetButtonLamp(layer, "ButtonLowerLamp", litButton.LowerIsLit.Value);
                    }
                    if (playSounds && previousIlluminated.TryGetValue(name, out var before) && before.IsPressed != litButton.IsPressed)
                        SoundRequested?.Invoke(SvgPanelDocument.SquareButtonSound(litButton.IsPressed));
                    mapped = true;
                }
                if (previousLegacy.ContainsKey(layer) && !legacyButtons.ContainsKey(layer) && !illuminated.ContainsKey(name))
                    foreach (string lamp in SvgPanelDocument.ButtonLampLabels) document.SetButtonLamp(layer, lamp, false);
                if (legacyButtons.TryGetValue(layer, out var legacy))
                {
                    ApplyLegacyButton(layer, name, legacy, previousLegacy.GetValueOrDefault(layer), playSounds, localDestinationEchoes.Contains(legacy.DestinationName));
                    mapped = true;
                    if (legacy.Press == null && !legacy.SourceLit && !legacy.DestinationLit) messages.Add($"仮ボタン操作候補なし・複数候補: {layer.Label}");
                }
                if (operations.Contains("TrackLight") && TryDirectionTrack(name, out var directionTrack, out string directionName, out int directionSide, out bool directionEnabled))
                {
                    directionTracks[layer] = (directionTrack, directionName, directionSide, directionEnabled);
                    ApplyDirectionTrack(layer, directionTrack, directionName, directionSide, directionEnabled);
                    mapped = true;
                }
                else if (operations.Contains("TrackLight") && TryLayerTrack(name, out var track, out bool enabled))
                {
                    document.SetLight(layer, "TrackLight", !enabled ? 0 : Boolean(track, "On") ? 2 : Boolean(track, "Lock") ? 1 : 0);
                    mapped = true;
                }
                if (!IsCableFailure(name) && (operations.Contains("OtherLight") || operations.Contains("AcrylicLight"))) mapped |= ApplyLight(layer, name, snapshot);
                if (operations.Contains("NumberWindow") && values.TryGetValue("Retsubans/" + name, out var number))
                {
                    document.SetNumberWindowText(layer, Text(number, "Retsuban") ?? "", patterns);
                    mapped = true;
                }
                if (operations.Length > 0 && !mapped) messages.Add($"受信データ未照合: {layer.Label}");
            }
            FlushPendingOperationSounds();
        }

        /// <summary>軌道名の完全一致を優先し、分岐表示は全転てつ器条件が一致したときだけ有効にする。</summary>
        private bool TryLayerTrack(string name, out JsonElement track, out bool enabled, bool requireUniqueTrack = false)
        {
            enabled = true;
            if (TryTrack(name, out track, requireUniqueTrack)) return true;
            int condition = name.LastIndexOf("_W", StringComparison.Ordinal);
            if (condition < 0) return false;
            var match = trackPointConditions.Match(name.Substring(condition + 1));
            if (!match.Success) return false;
            if (!TryTrack(name.Substring(0, condition), out track, requireUniqueTrack)) return false;
            string station = name.Substring(0, name.IndexOf('_'));
            var points = match.Groups["point"].Captures;
            var states = match.Groups["state"].Captures;
            for (int index = 0; index < points.Count; index++)
            {
                string pointName = station + "_W" + points[index].Value.TrimEnd('_');
                int state = states[index].Value == "N" ? 0 : 1;
                if (!values.TryGetValue("Points/" + pointName, out var point) || Integer(point, "State") != state)
                {
                    enabled = false;
                    break;
                }
            }
            return true;
        }

        /// <summary>方向の接頭辞だけを除き、受信した軌道回路名と照合する。</summary>
        private bool TryTrack(string name, out JsonElement track, bool requireUnique = false)
        {
            if (values.TryGetValue("TrackCircuits/" + name, out track)) return true;
            bool found = false;
            foreach (var item in values)
            {
                if (!item.Key.StartsWith("TrackCircuits/", StringComparison.Ordinal)) continue;
                string receivedName = Text(item.Value, "Name") ?? "";
                if (receivedName.StartsWith("上り", StringComparison.Ordinal) || receivedName.StartsWith("下り", StringComparison.Ordinal))
                    receivedName = receivedName.Substring(2);
                if (receivedName == name)
                {
                    if (found && requireUnique)
                    {
                        track = default;
                        return false;
                    }
                    track = item.Value;
                    if (!requireUnique) return true;
                    found = true;
                }
            }
            return found;
        }

        /// <summary>同名の表示灯・信号と転てつ器の定位反位表示を反映する。</summary>
        private bool ApplyLight(SvgPart layer, string name, ReceiveSnapshot snapshot)
        {
            if ((labels[layer].Contains("KeyLever_Handle") || labels[layer].Contains("KeyLever_Key"))
                && values.TryGetValue("PhysicalKeyLevers/" + name, out var release))
            {
                SetLights(layer, Integer(release, "State") == 2, 4);
                return true;
            }
            if (TryDirectionLamp(name, out var direction, out int side))
            {
                int current = Integer(direction, "State");
                SetLights(layer, side == 1 ? current == 0 || current == 2 : current == side, 4);
                return true;
            }
            bool mapped = false;
            if (TryPointCondition(name, out string pointName, out int state) && values.TryGetValue("Points/" + pointName, out var point))
            {
                SetLights(layer, Integer(point, "State") == state, state == 0 ? 1 : 2);
                mapped = true;
            }
            var lamps = Property(snapshot.Data, "Lamps");
            if (lamps.ValueKind == JsonValueKind.Object)
                foreach (var lamp in lamps.EnumerateObject())
                    if (lamp.Name == name && (lamp.Value.ValueKind == JsonValueKind.True || lamp.Value.ValueKind == JsonValueKind.False))
                    {
                        int onState = name.EndsWith("_CHRRK", StringComparison.Ordinal) ? 4
                            : name.EndsWith("_CHRNK", StringComparison.Ordinal) ? 2
                            : name.EndsWith("TEK", StringComparison.Ordinal) ? 1 : 3;
                        SetLights(layer, lamp.Value.GetBoolean(), onState);
                        mapped = true;
                    }
            if (snapshot.Signals.ValueKind != JsonValueKind.Array) return mapped;
            foreach (var signal in snapshot.Signals.EnumerateArray())
                if (Text(signal, "Name") == name)
                {
                    SetLights(layer, Integer(signal, "Phase") > 1, name.Contains("入換", StringComparison.Ordinal) ? 4 : 1);
                    mapped = true;
                }
            return mapped;
        }

        /// <summary>レイヤーに含まれる表示灯だけを部品ごとの点灯状態へ切り替える。</summary>
        private void SetLights(SvgPart layer, bool on, int otherOnState)
        {
            if (labels[layer].Contains("OtherLight")) document.SetLight(layer, "OtherLight", on ? otherOnState : 0);
            if (labels[layer].Contains("AcrylicLight")) document.SetLight(layer, "AcrylicLight", on ? 1 : 0);
        }

        /// <summary>現在の実接続状態を通信異常表示灯へ反映する。</summary>
        public void UpdateConnection(bool connected)
        {
            foreach (var layer in document.Layers)
            {
                if (!IsCableFailure(GetEquipmentName(layer))) continue;
                if (labels[layer].Contains("OtherLight")) document.SetLight(layer, "OtherLight", connected ? 0 : 3);
                if (labels[layer].Contains("AcrylicLight")) document.SetLight(layer, "AcrylicLight", connected ? 0 : 1);
            }
        }

        /// <summary>操作部品に対応する同名設備を受信済みか判定する。</summary>
        public bool HasReceivedOperation(SvgPart layer)
        {
            if (IsLegacyRouteButton(layer)) return legacyButtons[layer].Press != null;
            if (IsIlluminatedLayer(layer)) return illuminated.TryGetValue(GetEquipmentName(layer), out var state) && MatchesIlluminatedKind(layer, state);
            return HasPartValue(layer, "Lever_Handle", "PhysicalLevers")
                || HasPartValue(layer, "KeyLever_Handle", "PhysicalKeyLevers")
                || HasPartValue(layer, "KeyLever_Key", "PhysicalKeyLevers")
                || HasPartValue(layer, "Button", "PhysicalButtons");
        }

        /// <summary>部品に対応する受信済み設備の操作を作り、無効状態と可動域外を除く。</summary>
        public PanelOperation CreateOperation(SvgPart layer, bool rightClick, bool shift, bool release = false)
        {
            if (layer == null) return null;
            if (legacyButtons.TryGetValue(layer, out var legacy)) return release ? legacy.Release : legacy.Press;
            string name = GetEquipmentName(layer);
            if (IsIlluminatedLayer(layer))
                return HasReceivedOperation(layer) ? PanelOperation.IlluminatedButton(name, !release) : null;
            if (HasPartValue(layer, "Button", "PhysicalButtons")) return PanelOperation.Button(name, !release);
            if (!release && (HasPartValue(layer, "KeyLever_Handle", "PhysicalKeyLevers") || HasPartValue(layer, "KeyLever_Key", "PhysicalKeyLevers")) && values.TryGetValue("PhysicalKeyLevers/" + name, out var keyLever))
            {
                int current = Integer(keyLever, "State");
                if (current < 0 || current > 2) return null;
                bool inserted = Boolean(keyLever, "IsKeyInserted");
                if (shift) return PanelOperation.KeyLever(name, current, !inserted);
                int target = rightClick ? 2 : 0;
                if (!document.IsLeverPositionAllowed(layer, target)) target = document.GetNextLeverPosition(layer, current, rightClick);
                return inserted && target >= 0 && current != target ? PanelOperation.KeyLever(name, target, true) : null;
            }
            if (release || !HasPartValue(layer, "Lever_Handle", "PhysicalLevers") || !values.TryGetValue("PhysicalLevers/" + name, out var lever)) return null;
            int currentState = Integer(lever, "State");
            if (currentState < 0 || currentState > 2) return null;
            int state = document.GetNextLeverPosition(layer, currentState, rightClick);
            return state >= 0 ? PanelOperation.Lever(name, state) : null;
        }

        /// <summary>受信済みの同一設備の変化に応じて従来の操作音を要求する。</summary>
        private void PlayChange(string collection, JsonElement previous, JsonElement current)
        {
            string name = Text(current, "Name");
            bool mapped = document.Layers.Any(layer => (collection switch
            {
                "PhysicalLevers" => GetEquipmentName(layer) == name && labels[layer].Contains("Lever_Handle"),
                "PhysicalButtons" => GetEquipmentName(layer) == name && !IsIlluminatedLayer(layer) && labels[layer].Contains("Button"),
                "PhysicalKeyLevers" => GetEquipmentName(layer) == name && (labels[layer].Contains("KeyLever_Handle") || labels[layer].Contains("KeyLever_Key")),
                _ => false
            }));
            if (!mapped) return;
            if (collection == "PhysicalLevers" && Integer(previous, "State") != Integer(current, "State")
                && !SuppressConventionalLeverSound(name, Integer(current, "State"))) Sound("switch", 8);
            if (collection == "PhysicalButtons" && Integer(previous, "IsRaised") != Integer(current, "IsRaised"))
                Sound(Integer(current, "IsRaised") == 1 ? "push" : "pull", 12);
            if (collection == "PhysicalKeyLevers")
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

