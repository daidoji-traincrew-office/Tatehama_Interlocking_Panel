using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using SharpVectors.Renderers.Wpf;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>WPFで別ファミリーに分類される機械彫刻書体の狭幅かなを選択する。</summary>
    internal sealed class SvgFontFamilyVisitor : WpfFontFamilyVisitor
    {
        private static readonly FontFamily KanaFamily = new FontFamily("Kikai Chokoku JIS Kana");

        /// <summary>狭幅の実書体がある場合にかなを優先し、未収録文字は元の書体へ戻す。</summary>
        public override WpfFontFamilyInfo Visit(string fontName, WpfFontFamilyInfo familyInfo, WpfDrawingContext context)
        {
            bool isKikai = string.Equals(fontName, "Kikai Chokoku JIS", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fontName, "機械彫刻用標準書体", StringComparison.Ordinal);
            if (!isKikai || (familyInfo.Stretch != FontStretches.Condensed && familyInfo.Stretch != FontStretches.ExtraCondensed)
                || !KanaFamily.GetTypefaces().Any(typeface => typeface.Stretch == familyInfo.Stretch))
                return familyInfo;

            var family = new FontFamily(KanaFamily.Source + ", " + familyInfo.Family.Source);
            return new WpfFontFamilyInfo(familyInfo.FontFamilyType, fontName, family,
                familyInfo.Weight, familyInfo.Style, familyInfo.Stretch) { Variant = familyInfo.Variant };
        }
    }
}
