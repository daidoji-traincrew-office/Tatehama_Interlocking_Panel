namespace Tatehama_Interlocking_Panel
{
    /// <summary>ローカルのServerAddress.csが未配置の場合に使う接続先定義。</summary>
    public static class ServerAddress
    {
        /// <summary>接続先のサーバーアドレス。</summary>
        public static string SignalAddress => "";

        /// <summary>共用するバージョン情報。</summary>
        public static string Version => "";

        /// <summary>デバッグ接続を使用するかどうか。</summary>
        public static bool IsDebug => false;
    }
}
