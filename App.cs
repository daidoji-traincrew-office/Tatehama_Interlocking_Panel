using System;
using System.IO;
using System.Windows;
using Tatehama_Interlocking_Panel.Svg;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>SVG連動盤の検証画面を起動するアプリケーション。</summary>
    public sealed class App : Application
    {
        /// <summary>指定されたSVGまたは同梱サンプルを開いて起動する。</summary>
        [STAThread]
        public static void Main(string[] args)
        {
            string path = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, "Samples", "Svg動作検証.svg");
            var application = new App();
            application.Run(new SvgTestWindow(File.Exists(path) ? path : null));
        }
    }
}
