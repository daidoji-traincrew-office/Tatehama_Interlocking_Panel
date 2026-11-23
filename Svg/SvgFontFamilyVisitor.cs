using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using SharpVectors.Renderers.Wpf;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>ユーザーフォントと、別ファミリーに分類される機械彫刻書体の狭幅かなを選択する。</summary>
    internal sealed class SvgFontFamilyVisitor : WpfFontFamilyVisitor
    {
        private static readonly FontFamily KanaFamily = new FontFamily("Kikai Chokoku JIS Kana");
        private static readonly Lazy<Dictionary<string, FontFamily>> UserFamilies = new Lazy<Dictionary<string, FontFamily>>(ReadUserFamilies);

        /// <summary>WPFのシステム一覧にないユーザーフォントも、選択処理へ引き渡せるよう登録する。</summary>
        public SvgFontFamilyVisitor(WpfDrawingSettings settings)
        {
            foreach (string name in UserFamilies.Value.Keys)
                settings.AddFontFamilyName(name, "Arial");
        }

        /// <summary>狭幅の実書体がある場合にかなを優先し、未収録文字は元の書体へ戻す。</summary>
        public override WpfFontFamilyInfo Visit(string fontName, WpfFontFamilyInfo familyInfo, WpfDrawingContext context)
        {
            if (UserFamilies.Value.TryGetValue(fontName, out var userFamily))
                return new WpfFontFamilyInfo(familyInfo.FontFamilyType, fontName, userFamily,
                    familyInfo.Weight, familyInfo.Style, familyInfo.Stretch) { Variant = familyInfo.Variant };

            bool isKikai = string.Equals(fontName, "Kikai Chokoku JIS", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fontName, "機械彫刻用標準書体", StringComparison.Ordinal);
            if (!isKikai || (familyInfo.Stretch != FontStretches.Condensed && familyInfo.Stretch != FontStretches.ExtraCondensed)
                || !KanaFamily.GetTypefaces().Any(typeface => typeface.Stretch == familyInfo.Stretch))
                return familyInfo;

            var family = new FontFamily(KanaFamily.Source + ", " + familyInfo.Family.Source);
            return new WpfFontFamilyInfo(familyInfo.FontFamilyType, fontName, family,
                familyInfo.Weight, familyInfo.Style, familyInfo.Stretch) { Variant = familyInfo.Variant };
        }

        /// <summary>ユーザーのフォント保存先から、システム一覧にない英語名・日本語名を一度だけ取得する。</summary>
        private static Dictionary<string, FontFamily> ReadUserFamilies()
        {
            var families = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            if (!Directory.Exists(directory)) return families;
            var systemNames = new HashSet<string>(Fonts.SystemFontFamilies.SelectMany(family => family.FamilyNames.Values), StringComparer.OrdinalIgnoreCase);
            foreach (var family in Fonts.GetFontFamilies(new Uri(directory + Path.DirectorySeparatorChar)))
                foreach (string name in family.FamilyNames.Values)
                    if (!systemNames.Contains(name)) families[name] = family;
            return families;
        }
    }
}
