using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>列番窓の手動検証用パターン。</summary>
    public enum NumberWindowPattern
    {
        /// <summary>全消灯。</summary>
        Off,
        /// <summary>全点灯。</summary>
        On,
        /// <summary>市松模様。</summary>
        Checkerboard,
        /// <summary>左から01234567。</summary>
        Digits
    }

    /// <summary>SVGで配置された8桁の5×7ドットを操作する。</summary>
    internal sealed class SvgNumberWindowDisplay
    {
        private readonly List<(GeometryDrawing Drawing, int Digit, int Row, int Column)> dots = new();
        private static readonly Brush Lit = new SolidColorBrush(Color.FromRgb(230, 92, 36));
        private static readonly Brush Unlit = new SolidColorBrush(Color.FromRgb(100, 74, 67));
        private static readonly string[][] Numerals =
        {
            new[] { "01110", "10001", "10011", "10101", "11001", "10001", "01110" },
            new[] { "00100", "01100", "00100", "00100", "00100", "00100", "01110" },
            new[] { "01110", "10001", "00001", "00010", "00100", "01000", "11111" },
            new[] { "11110", "00001", "00001", "01110", "00001", "00001", "11110" },
            new[] { "00010", "00110", "01010", "10010", "11111", "00010", "00010" },
            new[] { "11111", "10000", "10000", "11110", "00001", "00001", "11110" },
            new[] { "01110", "10000", "10000", "11110", "10001", "10001", "01110" },
            new[] { "11111", "00001", "00010", "00100", "01000", "01000", "01000" }
        };

        /// <summary>ラベルからドットを対応付け、共通色で消灯する。</summary>
        internal SvgNumberWindowDisplay(SvgPart window)
        {
            var positions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in Descendants(window))
            {
                var match = Regex.Match(part.Label ?? "", @"^Dot_([0-7])_([0-6])_([0-4])$");
                if (!match.Success) continue;
                if (!positions.Add(part.Label)) throw new InvalidDataException($"ドットラベルが重複しています [{part.Label}]");
                int digit = int.Parse(match.Groups[1].Value);
                int row = int.Parse(match.Groups[2].Value);
                int column = int.Parse(match.Groups[3].Value);
                var drawings = GeometryDrawings(part.Drawing).Where(d => d.Brush != null).ToList();
                if (drawings.Count == 0) throw new InvalidDataException($"ドットの描画がありません [{part.Label}]");
                foreach (var drawing in drawings) dots.Add((drawing, digit, row, column));
            }
            if (positions.Count != 280) throw new InvalidDataException($"NumberWindowのドットラベルは280個必要です [{window.Id}] 現在{positions.Count}個");
            SetPattern(new bool[8, 7, 5]);
        }

        /// <summary>任意の8桁×7行×5列パターンを表示する。</summary>
        internal void SetPattern(bool[,,] pattern)
        {
            Validate(pattern);
            foreach (var dot in dots) dot.Drawing.Brush = pattern[dot.Digit, dot.Row, dot.Column] ? Lit : Unlit;
        }

        /// <summary>配列の軸とサイズを検証する。</summary>
        internal static void Validate(bool[,,] pattern)
        {
            if (pattern == null) throw new ArgumentNullException(nameof(pattern));
            if (pattern.GetLength(0) != 8 || pattern.GetLength(1) != 7 || pattern.GetLength(2) != 5)
                throw new ArgumentException("パターンは[8桁,7行,5列]で指定してください。", nameof(pattern));
        }

        /// <summary>検証用パターンを作る。SVG上の配置には影響しない。</summary>
        internal static bool[,,] CreatePattern(NumberWindowPattern pattern)
        {
            if (!Enum.IsDefined(pattern)) throw new ArgumentOutOfRangeException(nameof(pattern));
            var result = new bool[8, 7, 5];
            for (int digit = 0; digit < 8; digit++)
                for (int row = 0; row < 7; row++)
                    for (int column = 0; column < 5; column++)
                        result[digit, row, column] = pattern switch
                        {
                            NumberWindowPattern.On => true,
                            NumberWindowPattern.Checkerboard => (digit + row + column) % 2 == 0,
                            NumberWindowPattern.Digits => Numerals[digit][row][column] == '1',
                            _ => false
                        };
            return result;
        }

        /// <summary>窓内のSVG要素を描画順で走査する。</summary>
        private static IEnumerable<SvgPart> Descendants(SvgPart part)
        {
            foreach (var child in part.Children)
            {
                yield return child;
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }

        /// <summary>ドットの塗りを持つ描画を取得する。</summary>
        private static IEnumerable<GeometryDrawing> GeometryDrawings(Drawing drawing)
        {
            if (drawing is GeometryDrawing geometry) yield return geometry;
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children)
                    foreach (var descendant in GeometryDrawings(child)) yield return descendant;
        }
    }
}
