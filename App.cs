using System;
using System.IO;
using System.Windows;
using Tatehama_Interlocking_Panel.Svg;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>SVG連動盤の検証画面を起動するアプリケーション。</summary>
    public sealed class App : Application
    {
        /// <summary>指定されたSVG、または実行フォルダからリンクした浜園のSVGを開いて起動する。</summary>
        [STAThread]
        public static void Main(string[] args)
        {
            string defaultPath = Path.Combine(AppContext.BaseDirectory, "新連動盤", "TH70_浜園.svg");
            string path = args.Length > 0 ? Path.GetFullPath(args[0]) : defaultPath;
            var application = new App();
            application.Run(new SvgTestWindow(File.Exists(path) ? path : null));
        }
    }
}
