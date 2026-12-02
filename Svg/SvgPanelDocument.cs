using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SVG内の要素と初期描画情報。</summary>
    public sealed class SvgPart
    {
        /// <summary>SVGに指定された元のID。未指定時はnull。</summary>
        public string Id { get; internal set; }
        /// <summary>描画対応付けに用いる一意な内部ID。</summary>
        public string InternalId { get; internal set; }
        /// <summary>大文字小文字を区別したInkscapeラベル。</summary>
        public string Label { get; internal set; }
        /// <summary>SVG要素名。</summary>
        public string ElementName { get; internal set; }
        /// <summary>Inkscapeレイヤーかどうか。</summary>
        public bool IsLayer { get; internal set; }
        /// <summary>SVG階層の親要素。</summary>
        public SvgPart Parent { get; internal set; }
        /// <summary>描画順で保持する子要素。</summary>
        public List<SvgPart> Children { get; } = new List<SvgPart>();
        /// <summary>SVG内の出現順。</summary>
        public int DrawingOrder { get; internal set; }
        /// <summary>対応するWPFベクター描画。</summary>
        public Drawing Drawing { get; internal set; }
        /// <summary>SVGで宣言された非点灯・点灯ブラシ。未宣言の旧SVGはnull。</summary>
        internal Brush[] ButtonLampBrushes { get; set; }
        /// <summary>初期のローカル変換行列。</summary>
        public Matrix InitialTransform { get; internal set; } = Matrix.Identity;
        /// <summary>初期文書座標系の回転中心。</summary>
        public Point RotationCenter { get; internal set; }
        /// <summary>親座標系から初期文書座標系への行列。</summary>
        public Matrix ParentToWorld { get; internal set; } = Matrix.Identity;
        /// <summary>現在の自身の表示状態。</summary>
        public bool Visible { get; internal set; }
        /// <summary>読み込み時の自身の表示状態。</summary>
        public bool InitiallyVisible { get; internal set; }
        /// <summary>読み込み時の不透明度。</summary>
        public double InitialOpacity { get; internal set; } = 1;
        /// <summary>描画情報を保持する。</summary>
        public override string ToString() => $"{Label ?? ElementName} [{Id}]";
    }

    /// <summary>画面や通信に依存しないレイヤー単位の操作状態。</summary>
    public sealed class SvgLayerState
    {
        /// <summary>レバーの初期姿勢からの角度。</summary>
        public int LeverAngle { get; internal set; }
        /// <summary>キーレバーの初期姿勢からの角度。</summary>
        public int KeyLeverAngle { get; internal set; }
        /// <summary>キーの初期姿勢からの角度。</summary>
        public int KeyAngle { get; internal set; }
        /// <summary>キー自身の表示状態。</summary>
        public bool KeyVisible { get; internal set; } = true;
        /// <summary>ボタンの押下状態。</summary>
        public bool ButtonPressed { get; internal set; }
        public bool ButtonLamp { get; internal set; }
        public bool ButtonUpperLamp { get; internal set; }
        public bool ButtonLowerLamp { get; internal set; }
        /// <summary>軌道表示灯の操作状態。</summary>
        public int TrackLight { get; internal set; } = -1;
        /// <summary>アクリル表示灯の操作状態。</summary>
        public int AcrylicLight { get; internal set; } = -1;
        /// <summary>列番窓の検証パターン。任意配列設定時はnull。</summary>
        public NumberWindowPattern? NumberWindow { get; internal set; } = NumberWindowPattern.Off;
        /// <summary>その他表示灯の操作状態。</summary>
        public int OtherLight { get; internal set; } = -1;
    }

    /// <summary>読み込み済みDrawingと操作状態を管理する。</summary>
    public sealed class SvgPanelDocument
    {
        /// <summary>操作対象とするラベルの一覧。</summary>
        public static readonly string[] OperationLabels = { "Lever_Handle", "KeyLever_Handle", "KeyLever_Key", "Button", "SquareButton", "TrackLight", "OtherLight", "AcrylicLight", "NumberWindow", "ButtonLamp", "ButtonUpperLamp", "ButtonLowerLamp" };
        public static readonly string[] ButtonLampLabels = { "ButtonLamp", "ButtonUpperLamp", "ButtonLowerLamp" };
        private static readonly Brush[] TrackLightBrushes = { CreateLightBrush("#42484B"), CreateLightBrush("#DBFAB1"), CreateLightBrush("#FF8C8C") };
        private static readonly Brush[] OtherLightBrushes = { TrackLightBrushes[0], CreateLightBrush("#9CFA4E"), CreateLightBrush("#FEC9B1"), TrackLightBrushes[2], TrackLightBrushes[1] };
        private static readonly Brush[] AcrylicRedLightBrushes = { CreateLightBrush("#6E3A3A"), CreateLightBrush("#FF6A5E") };
        private static readonly Brush[] AcrylicWhiteLightBrushes = { CreateLightBrush("#C4BEB4"), CreateLightBrush("#FFF4CC") };
        private static readonly Brush[][] ButtonLightBrushes = {
            AcrylicWhiteLightBrushes,
            AcrylicRedLightBrushes,
            new[] { CreateLightBrush("#4f995a"), CreateLightBrush("#87ED70") },
            new[] { CreateLightBrush("#B6A438"), CreateLightBrush("#FFE451") }
        };
        private readonly Dictionary<SvgPart, SvgLayerState> states = new Dictionary<SvgPart, SvgLayerState>();
        private readonly Dictionary<SvgPart, List<SvgPart>> operations = new Dictionary<SvgPart, List<SvgPart>>();
        private readonly Dictionary<SvgPart, int> leverPositions = new Dictionary<SvgPart, int>();
        private readonly Dictionary<SvgPart, SvgNumberWindowDisplay> numberWindows = new();
        private readonly HashSet<Drawing> layerDrawings = new HashSet<Drawing>();
        private readonly Dictionary<Drawing, Brush> initialFills = new Dictionary<Drawing, Brush>();
        /// <summary>対応するWPFベクター描画。</summary>
        public DrawingGroup Drawing { get; internal set; }
        /// <summary>SVG要素の階層情報。</summary>
        public IReadOnlyList<SvgPart> Parts { get; internal set; }
        /// <summary>操作単位となるレイヤー一覧。</summary>
        public IReadOnlyList<SvgPart> Layers { get; internal set; }
        /// <summary>読み込み時の除外や制限のログ。</summary>
        public IReadOnlyList<string> Messages { get; internal set; }
        /// <summary>WPF描画座標でのSVGページ範囲。内容のはみ出しやフィルター領域を含まない。</summary>
        public Rect PageBounds { get; internal set; }
        /// <summary>読み込み時の描画範囲。</summary>
        public Rect Bounds { get; internal set; }

        /// <summary>操作用Drawingを保持する局所フィルター描画。</summary>
        internal SvgFilterRenderer FilterRenderer { get; set; }

        /// <summary>ベクターと局所filterを指定した画素密度で描画する。</summary>
        public void Draw(DrawingContext context, double pixelsPerUnit = 1) => FilterRenderer.Draw(context, pixelsPerUnit);

        /// <summary>指定レイヤーの現在状態を取得する。</summary>
        public SvgLayerState GetState(SvgPart layer) => states[layer];

        /// <summary>指定レイヤー直下の所属として扱う動作要素を取得する。</summary>
        public IEnumerable<SvgPart> GetOperations(SvgPart layer) => operations[layer];

        /// <summary>銘板で許可されたてこ位置か判定する。位置は左0、中立1、右2。</summary>
        public bool IsLeverPositionAllowed(SvgPart layer, int position)
            => position >= 0 && position <= 2 && (leverPositions[layer] & (1 << position)) != 0;

        /// <summary>操作方向にある次の許可位置を取得する。移動先がなければ-1。</summary>
        public int GetNextLeverPosition(SvgPart layer, int current, bool rightClick)
        {
            if (current < 0 || current > 2) return -1;
            int direction = rightClick ? 1 : -1;
            for (int position = current + direction; position >= 0 && position <= 2; position += direction)
                if (IsLeverPositionAllowed(layer, position)) return position;
            return -1;
        }

        /// <summary>凍結描画を呼出スレッド所有の可変描画へ複製し、操作対象を付け替える。</summary>
        internal void MakeEditable()
        {
            var editable = Drawing.Clone();
            var drawings = new Dictionary<Drawing, Drawing>();
            MapClonedDrawings(Drawing, editable, drawings);
            foreach (var part in Parts)
                if (part.Drawing != null) part.Drawing = drawings[part.Drawing];
            Drawing = editable;
            FilterRenderer = FilterRenderer.CloneFor(editable, drawings);
            Initialize();
        }

        /// <summary>元と複製の描画階層を同じ子順で対応付ける。</summary>
        private static void MapClonedDrawings(Drawing original, Drawing clone, Dictionary<Drawing, Drawing> drawings)
        {
            drawings[original] = clone;
            if (original is DrawingGroup originalGroup && clone is DrawingGroup cloneGroup)
                for (int index = 0; index < originalGroup.Children.Count; index++)
                    MapClonedDrawings(originalGroup.Children[index], cloneGroup.Children[index], drawings);
        }

        /// <summary>初期値と塗りを記録する。</summary>
        internal void Initialize()
        {
            foreach (var layer in Layers) leverPositions.Add(layer, 0);
            foreach (var plate in Parts)
            {
                int positions = plate.Label switch
                {
                    "Lever_Plate_LN" => 3,
                    "Lever_Plate_NR" => 6,
                    "Lever_Plate_LR" => 5,
                    "Lever_Plate_LNR" => 7,
                    _ => 0
                };
                if (positions != 0) leverPositions[GetLayer(plate)] |= positions;
            }
            foreach (var layer in Layers)
            {
                operations.Add(layer, Parts.Where(p => OperationLabels.Contains(p.Label, StringComparer.Ordinal) && GetLayer(p) == layer).ToList());
                // 銘板未設定の旧SVGでは、従来の片側てこ制限を保持する。
                if (leverPositions[layer] == 0) leverPositions[layer] = layer.Label switch
                {
                    "TH70_1" or "TH70_3" or "TH70_4" or "TH70_11" => 6,
                    "TH70_2" or "TH70_5" or "TH70_12" => 3,
                    _ => 7
                };
                if (layer.Drawing != null) layerDrawings.Add(layer.Drawing);
                var state = new SvgLayerState();
                var keys = GetOperations(layer).Where(p => p.Label == "KeyLever_Key").ToList();
                state.KeyVisible = keys.Count == 0 || keys.Any(p => p.InitiallyVisible);
                states.Add(layer, state);
            }
            CaptureFills(Drawing);
            foreach (var layer in Layers)
                foreach (var label in GetOperations(layer).Select(part => part.Label).Where(ButtonLampLabels.Contains).Distinct())
                    SetButtonLamp(layer, label, false);
            foreach (var window in Parts.Where(p => p.Label == "NumberWindow"))
                numberWindows.Add(window, new SvgNumberWindowDisplay(window));
        }

        /// <summary>動作ラベルごとの片側回転角度を取得する。</summary>
        public static int GetRotationAngle(string label) => label switch
        {
            "Lever_Handle" => 35,
            "KeyLever_Handle" or "KeyLever_Key" => 45,
            _ => throw new ArgumentException("回転対象のラベルではありません。", nameof(label))
        };

        /// <summary>レバー角度を初期姿勢から設定する。</summary>
        public void SetAngle(SvgPart layer, string label, int angle)
        {
            int rotationAngle = GetRotationAngle(label);
            if (angle != -rotationAngle && angle != 0 && angle != rotationAngle) throw new ArgumentOutOfRangeException(nameof(angle));
            var state = states[layer];
            switch (label)
            {
                case "Lever_Handle": state.LeverAngle = angle; break;
                case "KeyLever_Handle": state.KeyLeverAngle = angle; break;
                case "KeyLever_Key": state.KeyAngle = angle; break;
                default: throw new ArgumentException("回転対象のラベルではありません。", nameof(label));
            }
            ApplyTransform(layer, label, angle, 1);
        }

        /// <summary>キーの表示を角度とは独立して設定する。</summary>
        public void SetKeyVisible(SvgPart layer, bool visible)
        {
            states[layer].KeyVisible = visible;
            foreach (var part in GetOperations(layer).Where(p => p.Label == "KeyLever_Key"))
                if (part.Drawing is DrawingGroup group)
                {
                    double opacity = visible ? part.InitialOpacity : 0;
                    if (group.Opacity != opacity) group.Opacity = opacity;
                    part.Visible = visible;
                }
        }

        /// <summary>押しボタンを自身の中心に対して縮小する。</summary>
        public void SetButtonPressed(SvgPart layer, bool pressed)
        {
            states[layer].ButtonPressed = pressed;
            ApplyTransform(layer, "Button", 0, pressed ? 0.8 : 1);
            ApplyTransform(layer, "SquareButton", 0, pressed ? 0.95 : 1);
        }

        /// <summary>照光の有無によらず、角型の操作部を持つか判定する。</summary>
        public bool IsSquareButton(SvgPart layer) => GetOperations(layer).Any(p => p.Label == "SquareButton");

        /// <summary>押下・解放を行う操作部のラベルか判定する。</summary>
        public static bool IsButtonLabel(string label) => label == "Button" || label == "SquareButton";

        /// <summary>CTCPと同じ押音・離音のファイル名を返す。</summary>
        public static string SquareButtonSound(bool pressed) => pressed ? "pressButton.wav" : "releaseButton.wav";

        /// <summary>点灯式ボタンの一灯だけを変更する。押下・他の灯室・文字は変更しない。</summary>
        public void SetButtonLamp(SvgPart layer, string label, bool lit)
        {
            var state = states[layer];
            switch (label)
            {
                case "ButtonLamp": state.ButtonLamp = lit; break;
                case "ButtonUpperLamp": state.ButtonUpperLamp = lit; break;
                case "ButtonLowerLamp": state.ButtonLowerLamp = lit; break;
                default: throw new ArgumentException("点灯式ボタンの灯室ラベルではありません。", nameof(label));
            }
            foreach (var part in GetOperations(layer).Where(p => p.Label == label))
            {
                PaintButtonLight(part.Drawing, lit, ButtonLightBrushes[label == "ButtonLamp" ? 3 : label == "ButtonUpperLamp" ? 2 : 0], part.ButtonLampBrushes);
            }
        }

        /// <summary>表示灯の塗りを変更する。線の塗りは保持する。</summary>
        public void SetLight(SvgPart layer, string label, int value)
        {
            Brush[] brushes;
            if (label == "TrackLight") brushes = TrackLightBrushes;
            else if (label == "OtherLight") brushes = OtherLightBrushes;
            else if (label == "AcrylicLight") brushes = AcrylicRedLightBrushes;
            else throw new ArgumentException("表示灯のラベルではありません。", nameof(label));
            if (value < -1 || value >= brushes.Length) throw new ArgumentOutOfRangeException(nameof(value));
            if (label == "TrackLight") states[layer].TrackLight = value;
            else if (label == "OtherLight") states[layer].OtherLight = value;
            else states[layer].AcrylicLight = value;
            if (label == "AcrylicLight")
            {
                foreach (var part in GetOperations(layer).Where(p => p.Label == label)) PaintAcrylicLight(part.Drawing, value);
                return;
            }
            Brush brush = value < 0 ? null : brushes[value];
            foreach (var part in GetOperations(layer).Where(p => p.Label == label)) Paint(part.Drawing, brush);
        }

        /// <summary>選択レイヤーの全列番窓へ検証パターンを表示する。</summary>
        public void SetNumberWindowPattern(SvgPart layer, NumberWindowPattern pattern)
        {
            SetNumberWindowPattern(layer, SvgNumberWindowDisplay.CreatePattern(pattern));
            states[layer].NumberWindow = pattern;
        }

        /// <summary>選択レイヤーの全列番窓へ任意の[8桁,7行,5列]配列を表示する。</summary>
        public void SetNumberWindowPattern(SvgPart layer, bool[,,] pattern)
        {
            SvgNumberWindowDisplay.Validate(pattern);
            foreach (var window in GetOperations(layer).Where(p => p.Label == "NumberWindow")) numberWindows[window].SetPattern(pattern);
            states[layer].NumberWindow = null;
        }

        /// <summary>選択レイヤーの全列番窓へ先頭最低1桁、数字最低4桁に空白補完した列番の先頭8桁を表示する。</summary>
        public void SetNumberWindowText(SvgPart layer, string text, NumberWindowCharacterPatterns patterns = null)
        {
            SetNumberWindowPattern(layer, (patterns ?? NumberWindowCharacterPatterns.Default).CreateTrainNumberPattern(text));
        }
        /// <summary>所属する最も近いレイヤーを返す。</summary>
        private SvgPart GetLayer(SvgPart part)
        {
            for (var current = part; current != null; current = current.Parent)
                if (current.IsLayer) return current;
            return Layers[0];
        }

        /// <summary>動作ラベル入れ子への重複変形を除いて初期行列から操作する。</summary>
        private void ApplyTransform(SvgPart layer, string label, double angle, double scale)
        {
            foreach (var part in GetOperations(layer).Where(p => p.Label == label))
            {
                if (!(part.Drawing is DrawingGroup group)) continue;
                bool nested = false;
                for (var ancestor = part.Parent; ancestor != null && ancestor != layer; ancestor = ancestor.Parent)
                    if (SvgPanelLoader.IsTransformLabel(ancestor.Label) && GetLayer(ancestor) == layer) nested = true;
                var matrix = part.InitialTransform;
                if (!nested && part.ParentToWorld.HasInverse)
                {
                    var delta = Matrix.Identity;
                    delta.ScaleAt(scale, scale, part.RotationCenter.X, part.RotationCenter.Y);
                    delta.RotateAt(angle, part.RotationCenter.X, part.RotationCenter.Y);
                    matrix.Append(part.ParentToWorld);
                    matrix.Append(delta);
                    var inverse = part.ParentToWorld;
                    inverse.Invert();
                    matrix.Append(inverse);
                }
                if ((group.Transform?.Value ?? Matrix.Identity) != matrix) group.Transform = new MatrixTransform(matrix);
            }
        }

        /// <summary>塗りのある要素だけを変更するため初期値を保存する。</summary>
        private void CaptureFills(Drawing drawing)
        {
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children) CaptureFills(child);
            else if (drawing is GeometryDrawing geometry) initialFills[drawing] = geometry.Brush;
            else if (drawing is GlyphRunDrawing glyph) initialFills[drawing] = glyph.ForegroundBrush;
        }

        /// <summary>表示灯の固定色をスレッド間で共有できるブラシにする。</summary>
        private static Brush CreateLightBrush(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        /// <summary>初期色が赤または白のアクリル表示灯だけを個別に切り替える。</summary>
        private void PaintAcrylicLight(Drawing drawing, int value)
        {
            if (drawing is DrawingGroup group)
            {
                foreach (var child in group.Children)
                    if (!layerDrawings.Contains(child)) PaintAcrylicLight(child, value);
            }
            else if (drawing != null && initialFills.TryGetValue(drawing, out var initial) && initial is SolidColorBrush color)
            {
                Brush[] brushes;
                if (color.Color == ((SolidColorBrush)AcrylicRedLightBrushes[0]).Color) brushes = AcrylicRedLightBrushes;
                else if (color.Color == ((SolidColorBrush)AcrylicWhiteLightBrushes[0]).Color) brushes = AcrylicWhiteLightBrushes;
                else return;
                Brush fill = value <= 0 ? null : brushes[1];
                if (fill != null && color.Opacity != 1)
                {
                    fill = fill.Clone();
                    fill.Opacity = color.Opacity;
                    fill.Freeze();
                }
                Paint(drawing, fill);
            }
        }

        /// <summary>初期の消灯色で点灯色を選ぶ。色が不明なら灯の既定色とし、別レイヤーには波及させない。</summary>
        private void PaintButtonLight(Drawing drawing, bool lit, Brush[] fallback, Brush[] declared)
        {
            if (drawing is DrawingGroup group)
            {
                foreach (var child in group.Children)
                    if (!layerDrawings.Contains(child)) PaintButtonLight(child, lit, fallback, declared);
            }
            else if (drawing != null && initialFills.TryGetValue(drawing, out var initial))
            {
                var brushes = initial is SolidColorBrush color
                    ? ButtonLightBrushes.FirstOrDefault(pair => ((SolidColorBrush)pair[0]).Color == color.Color) : null;
                Brush fill = (declared ?? brushes ?? fallback)[lit ? 1 : 0];
                double opacity = initial?.Opacity ?? 1;
                if (opacity != 1)
                {
                    fill = fill.Clone();
                    fill.Opacity = opacity;
                    fill.Freeze();
                }
                if (drawing is GeometryDrawing geometry)
                {
                    geometry.Brush = fill;
                    // 灯面の線も塗りの色へ追従させる。線幅・線の透明度と他部品は保持する。
                    if (geometry.Pen?.Brush != null)
                    {
                        var pen = geometry.Pen.Clone();
                        var stroke = new SolidColorBrush(((SolidColorBrush)fill).Color) { Opacity = pen.Brush.Opacity };
                        stroke.Freeze();
                        pen.Brush = stroke;
                        geometry.Pen = pen;
                    }
                }
                else if (drawing is GlyphRunDrawing glyph) glyph.ForegroundBrush = fill;
            }
        }

        /// <summary>元々塗りのあるベクター要素の色を更新する。</summary>
        private void Paint(Drawing drawing, Brush brush)
        {
            if (drawing is DrawingGroup group)
            {
                foreach (var child in group.Children)
                    if (!layerDrawings.Contains(child)) Paint(child, brush);
            }
            else if (drawing != null && initialFills.TryGetValue(drawing, out var initial) && initial != null)
            {
                Brush fill = brush ?? initial;
                if (drawing is GeometryDrawing geometry && !ReferenceEquals(geometry.Brush, fill)) geometry.Brush = fill;
                else if (drawing is GlyphRunDrawing glyph && !ReferenceEquals(glyph.ForegroundBrush, fill)) glyph.ForegroundBrush = fill;
            }
        }
    }
}
