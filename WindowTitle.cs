namespace Tatehama_Interlocking_Panel
{
    /// <summary>連動盤の各ウィンドウに共通のソフト名と運転会名を付ける。</summary>
    internal static class WindowTitle
    {
        /// <summary>ウィンドウ名称を共通のタイトル形式に整える。</summary>
        internal static string Create(string name) => name + " | 連動盤 - 館浜ダイヤ運転会";
    }
}
