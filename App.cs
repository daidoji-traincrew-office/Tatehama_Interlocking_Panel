using System;
using System.IO;
using System.Windows;
using Tatehama_Interlocking_Panel.Svg;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>SVG連動盤の検証画面を起動するアプリケーション。</summary>
    public sealed class App : Application
    {
        /// <summary>指定されたSVG、作業元のTH70、同梱サンプルの順で開いて起動する。</summary>
        [STAThread]
        public static void Main(string[] args)
        {
            const string sourcePath = @"E:\Soft\TATEHAMA_Tools\新連動盤\TH70.svg";
            string defaultPath = File.Exists(sourcePath) ? sourcePath : Path.Combine(AppContext.BaseDirectory, "Samples", "TH70.svg");
            string path = args.Length > 0 ? Path.GetFullPath(args[0]) : defaultPath;
            var application = new App();
            application.Run(new SvgTestWindow(File.Exists(path) ? path : null));
        }
    }
}
