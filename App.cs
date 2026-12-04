using System;
using System.IO;
using System.Windows;
using Tatehama_Interlocking_Panel.Svg;

namespace Tatehama_Interlocking_Panel
{
    /// <summary>SVG連動盤の駅選択画面を起動するアプリケーション。</summary>
    public sealed class App : Application
    {
        /// <summary>指定先または実行フォルダーにリンクしたSVGフォルダーから駅一覧を開く。</summary>
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--point-trial-demo")
            {
                new App().Run(SvgTestWindow.CreatePointTrialDemo(Path.Combine(AppContext.BaseDirectory, "Samples", "PointTrial.svg")));
                return;
            }
            string path = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, "新連動盤");
            string directory = File.Exists(path) ? Path.GetDirectoryName(path) : path;
            var application = new App();
            application.Run(new StationSelectionWindow(directory));
        }
    }
}
